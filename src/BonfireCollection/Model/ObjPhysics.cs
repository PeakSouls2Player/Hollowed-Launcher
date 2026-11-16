using System.Numerics;
using Lordran.Tools.Formats.Havok;

namespace BonfireCollection.Model;

/// <summary>
/// DS1 (DSR) object physics -> neutral bodies: every hkpRigidBody of an object's physics tagfile as a named body with
/// its motion type (hkpMotion: 4 keyframed, 5 fixed, else dynamic), its transform and its shape turned into
/// triangles: boxes, convex-translate/transform wrappers, convex vertex sets (convex hull), spheres and cylinders
/// (tessellated) and FromSoft's MOPP meshes. File "LBOD" v1: u32 bodies; per body: name (u16 length + UTF-8),
/// i32 motion, 16 floats transform (row-major, translation last), u32 triangles, 9 floats + i32 material each.
/// </summary>
public static class ObjPhysics
{
    public sealed record Body(string Name, int Motion, Matrix4x4 Transform, List<TriFile.Tri> Tris);

    static HkTagfile.HkObj O(object? v) => (HkTagfile.HkObj)v!;
    static List<object?> L(object? v) => v as List<object?> ?? new();
    static float[] F(object? v) => L(v).Select(x => Convert.ToSingle(x)).ToArray();

    public static List<Body> Read(byte[] tagfile, List<string> unsupported)
    {
        var tag = new HkTagfile(tagfile);
        var bodies = new List<Body>();
        var physics = O(O(L(tag.Root!["namedVariants"])[0])["variant"]);
        foreach (var sys in L(physics["systems"]).Cast<HkTagfile.HkObj>())
            foreach (var rb in L(sys["rigidBodies"]).Cast<HkTagfile.HkObj>())
            {
                var motion = O(rb["motion"]);
                int motionType = Convert.ToInt32(motion["type"] ?? 5);
                var t = F(O(motion["motionState"])["transform"]);
                var m = t.Length == 16 ? new Matrix4x4(t[0], t[1], t[2], t[3], t[4], t[5], t[6], t[7], t[8], t[9], t[10], t[11], t[12], t[13], t[14], 1) : Matrix4x4.Identity;
                var tris = new List<TriFile.Tri>();
                Shape(O(O(rb["collidable"])["shape"]), Matrix4x4.Identity, tris, unsupported);
                bodies.Add(new Body((rb["name"] as string ?? "").Trim(), motionType, m, tris));
            }
        return bodies;
    }

    const int Material = 2; // DS1 object bodies carry no hit material: stone

    static void Shape(HkTagfile.HkObj s, Matrix4x4 local, List<TriFile.Tri> tris, List<string> unsupported)
    {
        switch (s.Type.Name)
        {
            case "hkpBoxShape":
            {
                var h = F(s["halfExtents"]); float r = Convert.ToSingle(s["radius"] ?? 0f);
                var e = new Vector3(h[0] + r, h[1] + r, h[2] + r);
                var c = new[] { -1, 1 }.SelectMany(x => new[] { -1, 1 }.SelectMany(y => new[] { -1, 1 }.Select(z => new Vector3(x, y, z) * e))).ToList();
                Hull(c, local, tris);
                break;
            }
            case "hkpConvexTranslateShape":
            {
                var tr = F(s["translation"]);
                Shape(O(O(s["childShape"])["childShape"]), Matrix4x4.CreateTranslation(tr[0], tr[1], tr[2]) * local, tris, unsupported);
                break;
            }
            case "hkpConvexTransformShape":
            {
                var tf = F(s["transform"]);
                var m = tf.Length >= 16 ? new Matrix4x4(tf[0], tf[1], tf[2], 0, tf[4], tf[5], tf[6], 0, tf[8], tf[9], tf[10], 0, tf[12], tf[13], tf[14], 1) : Matrix4x4.Identity;
                Shape(O(O(s["childShape"])["childShape"]), m * local, tris, unsupported);
                break;
            }
            case "hkpConvexVerticesShape":
            {
                // rotated vertices are stored 4 at a time as (xxxx, yyyy, zzzz) columns
                int n = Convert.ToInt32(s["numVertices"] ?? 0);
                var pts = new List<Vector3>();
                var rot = L(s["rotatedVertices"]);
                for (int i = 0; i < rot.Count && pts.Count < n; i++)
                {
                    var flat = Flatten(rot[i]).ToArray();
                    var cols = flat.Length >= 12 ? new List<float[]> { flat[0..4], flat[4..8], flat[8..12] } : new();
                    for (int k = 0; k < 4 && pts.Count < n && cols.Count >= 3; k++) pts.Add(new Vector3(cols[0][k], cols[1][k], cols[2][k]));
                }
                if (pts.Count < 4) { unsupported.Add("hkpConvexVerticesShape (vertices unreadable)"); break; }
                Hull(pts, local, tris);
                break;
            }
            case "hkpSphereShape":
            {
                float r = Convert.ToSingle(s["radius"] ?? 0.5f);
                var pts = new List<Vector3>();
                for (int i = 0; i <= 6; i++) for (int j = 0; j < 12; j++)
                {
                    float th = MathF.PI * i / 6, ph = 2 * MathF.PI * j / 12;
                    pts.Add(new Vector3(MathF.Sin(th) * MathF.Cos(ph), MathF.Cos(th), MathF.Sin(th) * MathF.Sin(ph)) * r);
                }
                Hull(pts.Distinct().ToList(), local, tris);
                break;
            }
            case "hkpCylinderShape":
            {
                var a = F(s["vertexA"]); var b = F(s["vertexB"]); float r = Convert.ToSingle(s["cylRadius"] ?? s["radius"] ?? 0.5f);
                var pa = new Vector3(a[0], a[1], a[2]); var pb = new Vector3(b[0], b[1], b[2]);
                var axis = Vector3.Normalize(pb - pa);
                var u = Vector3.Normalize(Vector3.Cross(axis, MathF.Abs(axis.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX)); var v = Vector3.Cross(axis, u);
                var pts = new List<Vector3>();
                for (int j = 0; j < 12; j++) { var d = (MathF.Cos(2 * MathF.PI * j / 12) * u + MathF.Sin(2 * MathF.PI * j / 12) * v) * r; pts.Add(pa + d); pts.Add(pb + d); }
                Hull(pts, local, tris);
                break;
            }
            case "hkpMoppBvTreeShape":
                Shape(O(O(s["child"])["childShape"]), local, tris, unsupported);
                break;
            case "CustomParamStorageExtendedMeshShape":
            case "hkpStorageExtendedMeshShape":
            {
                var storage = L(s["meshstorage"]).Cast<HkTagfile.HkObj>().ToList();
                var subparts = L(s["trianglesSubparts"]).Cast<HkTagfile.HkObj>().ToList();
                for (int i = 0; i < storage.Count; i++)
                {
                    var verts = L(storage[i]["vertices"]).Select(x => { var p = F(x); return new Vector3(p[0], p[1], p[2]); }).ToList();
                    var idx = L(storage[i]["indices16"]).Select(Convert.ToInt32).ToList();
                    if (idx.Count == 0) idx = L(storage[i]["indices32"]).Select(Convert.ToInt32).ToList();
                    int nt = i < subparts.Count ? Convert.ToInt32(subparts[i]["numTriangleShapes"]) : idx.Count / 4;
                    int step = nt > 0 && idx.Count >= nt * 4 ? 4 : 3;
                    for (int t = 0; t + 2 < idx.Count && t / step < nt; t += step)
                        if (idx[t] < verts.Count && idx[t + 1] < verts.Count && idx[t + 2] < verts.Count)
                            tris.Add(new TriFile.Tri(Vector3.Transform(verts[idx[t]], local), Vector3.Transform(verts[idx[t + 1]], local), Vector3.Transform(verts[idx[t + 2]], local), Material));
                }
                break;
            }
            case "hkpListShape":
                foreach (var ci in L(s["childInfo"]).Cast<HkTagfile.HkObj>()) Shape(O(ci["shape"]), local, tris, unsupported);
                break;
            default:
                unsupported.Add(s.Type.Name);
                break;
        }
    }

    /// <summary>Every number inside a tagfile value (struct, list, nested lists), in order.</summary>
    static IEnumerable<float> Flatten(object? v)
    {
        switch (v)
        {
            case null: yield break;
            case HkTagfile.HkObj o: foreach (var x in o.Fields.Values) foreach (var f in Flatten(x)) yield return f; break;
            case List<object?> l: foreach (var x in l) foreach (var f in Flatten(x)) yield return f; break;
            case float[] fa: foreach (var f in fa) yield return f; break;
            case string: yield break;
            default: if (v is IConvertible) yield return Convert.ToSingle(v); break;
        }
    }

    /// <summary>Convex hull of a small point set (gift-wrapping over all triples; fine for &lt;= ~100 points), outward winding.</summary>
    static void Hull(List<Vector3> pts, Matrix4x4 local, List<TriFile.Tri> tris)
    {
        pts = pts.Select(p => Vector3.Transform(p, local)).ToList();
        var centre = pts.Aggregate(Vector3.Zero, (a, b) => a + b) / pts.Count;
        const float eps = 1e-4f;
        var faces = new HashSet<(int, int, int)>();
        for (int i = 0; i < pts.Count; i++)
            for (int j = i + 1; j < pts.Count; j++)
                for (int k = j + 1; k < pts.Count; k++)
                {
                    var n = Vector3.Cross(pts[j] - pts[i], pts[k] - pts[i]);
                    if (n.LengthSquared() < 1e-10f) continue;
                    n = Vector3.Normalize(n);
                    float d = Vector3.Dot(n, pts[i]);
                    bool above = false, below = false;
                    foreach (var p in pts) { float s = Vector3.Dot(n, p) - d; if (s > eps) above = true; else if (s < -eps) below = true; if (above && below) break; }
                    if (above && below) continue;
                    // outward: centre must be behind the plane
                    var tri = Vector3.Dot(n, centre) - d > 0 ? (i, k, j) : (i, j, k);
                    faces.Add(tri);
                }
        // coplanar point sets give several triangulations of one face; that's harmless for a collision mesh
        foreach (var (a, b, c) in faces) tris.Add(new TriFile.Tri(pts[a], pts[b], pts[c], Material));
    }

    public static void Write(string path, IReadOnlyList<Body> bodies)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var w = new BinaryWriter(File.Create(path));
        w.Write("LBOD"u8); w.Write(1); w.Write(bodies.Count);
        foreach (var b in bodies)
        {
            var name = System.Text.Encoding.UTF8.GetBytes(b.Name); w.Write((ushort)name.Length); w.Write(name);
            w.Write(b.Motion);
            var m = b.Transform;
            foreach (float f in new[] { m.M11, m.M12, m.M13, m.M14, m.M21, m.M22, m.M23, m.M24, m.M31, m.M32, m.M33, m.M34, m.M41, m.M42, m.M43, m.M44 }) w.Write(f);
            w.Write(b.Tris.Count);
            foreach (var t in b.Tris) { foreach (var v in new[] { t.A, t.B, t.C }) { w.Write(v.X); w.Write(v.Y); w.Write(v.Z); } w.Write(t.Material); }
        }
    }
}
