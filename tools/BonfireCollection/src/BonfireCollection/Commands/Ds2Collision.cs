using System.Numerics;
using BonfireCollection.Model;
using Lordran.Tools.Formats.Havok;
using SoulsFormats;

namespace BonfireCollection.Commands;

/// <summary>
/// ds2-collision mAA_BB_00_00 [--data DIR] [--probe]: DS2 SotFS map collision -> the neutral model
/// (data\model\ds2-mAA_BB_00_00\collision\{h,l}\hAA_NNNN.tri), materials already as DS3 HitMtrlParam ids (BonfireHavok
/// ds3-collision --ds3-materials). DS2 collision (EchoesOfLordran notes, "Collision (DS2 = DSR classes)"): packfile
/// v11 hk_2014.1.0-r1, hkpRigidBody -> hkpMoppBvTreeShape -> CustomParamStorageExtendedMeshShape with one mesh storage
/// per hit material; each subpart's CustomMeshParameter.primitiveDataBuffer = [0, MaterialParam id, 0, 11].
/// The hkxbhd's first file is the map's .acb (skipped). Checks: indices in range, no NaN.
/// </summary>
public static class Ds2Collision
{
    public const string DefaultData = @"C:\Modding\BonfireCollection\data\ds2";

    /// <summary>DS2 MaterialParam -> DS3 HitMtrlParam (by name; DS2 ids from the notes, DS3 from Smithbox row names).</summary>
    public static int Material(int ds2) => ds2 switch
    {
        2 or 3 => 11,   // iron, heavy iron -> Iron
        4 => 8,         // tree -> Trees
        5 => 20,        // water -> Water (Puddle)
        6 => 9,         // swamp -> Swamp
        7 => 4,         // wood -> Wood
        8 => 12,        // raw meat -> Flesh
        12 => 14,       // bone -> Bone
        19 => 2,        // stone -> Stone
        20 => 3,        // soil -> Soil
        21 => 28,       // carpet -> Carpet
        22 => 5,        // grass -> Grassland
        23 => 6,        // gravel -> Gravel
        26 => 15,       // ash -> Ash
        27 => 23,       // poison swamp -> Poison Swamp (shallow)
        30 => 7,        // lava -> Fire
        _ => 2,         // 1 "none" and anything unknown -> Stone
    };

    public static int Run(string[] args)
    {
        string map = args[1], data = DefaultData;
        bool probe = false;
        for (int i = 2; i < args.Length; i++) { if (args[i] == "--data") data = args[++i]; else if (args[i] == "--probe") probe = true; }
        // a map merged into another's slot (Ds2Group) writes into the primary's model, moved by its MapOffset delta and
        // renamed into its own hAA range
        var (primary, gk) = Ds2Group.Of(map);
        var delta = Ds2Group.Delta(map, data);
        string outRoot = Path.Combine(Ds1Collision.ModelDir, "ds2-" + primary, "collision");
        // Majula's collision parts all sit at the origin, but the Forest's and Things Betwixt's are placed (position,
        // rotation): each model's MSB placement is baked into its vertices (DS3 bodies stay at the origin)
        var placed = MSB2.Read(Path.Combine(data, "map", map, map + ".msb")).Parts.Collisions.GroupBy(p => p.ModelName, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
        int multi = 0, skippedFiles = 0;
        int bad = 0; long tris = 0; int bodies = 0;
        var mats = new SortedDictionary<int, int>();
        foreach (string kind in new[] { "h", "l" })
        {
            string bhd = Path.Combine(data, "model", "map", $"{kind}{map[1..]}.hkxbhd");
            if (!File.Exists(bhd)) continue;
            foreach (var f in BXF4.Read(bhd, Path.ChangeExtension(bhd, ".hkxbdt")).Files)
            {
                if (!f.Name.EndsWith(".hkx.dcx", StringComparison.OrdinalIgnoreCase) && !f.Name.EndsWith(".hkx", StringComparison.OrdinalIgnoreCase)) continue;
                byte[] bytes = DCX.Is(f.Bytes) ? DCX.Decompress(f.Bytes).ToArray() : f.Bytes;
                var root = new HkPackfile(bytes).ReadRoot();
                if (probe) { Probe(root, f.Name); probe = false; }
                List<TriFile.Tri> list;
                int dropped;
                try { list = Triangles(root, out dropped); }
                catch (ArgumentOutOfRangeException) { skippedFiles++; continue; }   // no rigid body system (Huntsman's Copse has some)
                string ds2Model = Path.GetFileName(f.Name).Split('.')[0];
                // the model's MSB placement (l models are named like their h twins) and the group offset
                var m = Matrix4x4.Identity;
                if (placed.TryGetValue("h" + ds2Model[1..], out var parts))
                {
                    m = Placement(parts[0].Position, parts[0].Rotation, parts[0].Scale);
                    if (parts.Count > 1) multi++;
                }
                // the Forest's MSB places collisions in world coordinates (at its MapOffset): no group offset on top
                m *= Matrix4x4.CreateTranslation(Ds2Group.PartDelta(map, data));
                if (!m.IsIdentity) list = list.Select(t => new TriFile.Tri(Vector3.Transform(t.A, m), Vector3.Transform(t.B, m), Vector3.Transform(t.C, m), t.Material)).ToList();
                bad += dropped;
                foreach (var t in list) mats[t.Material] = mats.GetValueOrDefault(t.Material) + 1;
                string name = Ds2Group.Collision(ds2Model, gk);      // h10_0400 style
                TriFile.Write(Path.Combine(outRoot, kind, name + ".tri"), list);
                tris += list.Count; bodies++;
            }
        }
        Console.WriteLine($"{map}{(gk > 0 ? $" (into {primary} as member {gk}, moved {delta})" : "")}: {bodies} collision files, {tris:N0} triangles, DS3 materials {string.Join(" ", mats.Select(m => $"{m.Key}:{m.Value}"))} -> {outRoot}");
        if (bad > 0) Console.WriteLine($"  {bad} triangles dropped (index out of range or NaN)");
        if (multi > 0) Console.WriteLine($"  {multi} collision models placed more than once: only the first placement is baked");
        if (skippedFiles > 0) Console.WriteLine($"  {skippedFiles} collision files without a rigid body system skipped");
        return bad > 0 ? 2 : 0;
    }

    /// <summary>An MSB part's placement (row vectors): scale, rotation X then Z then Y (degrees, as FLVER nodes and
    /// MSB parts store them), translation.</summary>
    public static Matrix4x4 Placement(Vector3 pos, Vector3 rotDeg, Vector3 scale)
    {
        const float D = MathF.PI / 180;
        return Matrix4x4.CreateScale(scale) * Matrix4x4.CreateRotationX(rotDeg.X * D) * Matrix4x4.CreateRotationZ(rotDeg.Z * D) * Matrix4x4.CreateRotationY(rotDeg.Y * D) * Matrix4x4.CreateTranslation(pos);
    }

    internal static List<TriFile.Tri> Triangles(HkPObj root, out int dropped)
    {
        dropped = 0;
        var result = new List<TriFile.Tri>();
        var sys = (HkPObj)((HkPObj)root.List("namedVariants")[0]!)["variant"]!;
        foreach (HkPObj s in sys.List("systems"))
            foreach (HkPObj rb in s.List("rigidBodies"))
            {
                if (rb.Get("collidable")["shape"] is not HkPObj mopp || mopp.Class != "hkpMoppBvTreeShape") continue;
                var mesh = (HkPObj)mopp.Get("child")["childShape"]!;
                var storage = mesh.List("meshstorage").Cast<HkPObj>().ToList();
                var materials = mesh["materialArray"] as List<object?>;   // CustomMeshParameter per storage
                for (int i = 0; i < storage.Count; i++)
                {
                    var st = storage[i];
                    int material = 2;
                    if (materials != null && i < materials.Count && materials[i] is HkPObj cp && cp["primitiveDataBuffer"] is List<object?> buf && buf.Count > 1)
                        material = Material(Convert.ToInt32(buf[1]));
                    var verts = st.List("vertices").Select(v => { var a = (float[])v!; return new Vector3(a[0], a[1], a[2]); }).ToList();
                    var idx = st.List("indices16").Select(x => Convert.ToInt32(x)).ToList();
                    if (idx.Count == 0 && st["indices32"] is List<object?> i32) idx = i32.Select(x => Convert.ToInt32(x)).ToList();
                    int step = idx.Count % 4 == 0 ? 4 : 3;
                    for (int t = 0; t + 2 < idx.Count; t += step)
                    {
                        if (idx[t] >= verts.Count || idx[t + 1] >= verts.Count || idx[t + 2] >= verts.Count) { dropped++; continue; }
                        Vector3 a = verts[idx[t]], b = verts[idx[t + 1]], c = verts[idx[t + 2]];
                        if (float.IsNaN(a.X + b.X + c.X + a.Y + b.Y + c.Y + a.Z + b.Z + c.Z)) { dropped++; continue; }
                        result.Add(new TriFile.Tri(a, b, c, material));
                    }
                }
            }
        return result;
    }

    static void Probe(HkPObj root, string name)
    {
        var seen = new HashSet<HkPObj>(ReferenceEqualityComparer.Instance);
        void Walk(object? o, string path, int depth)
        {
            if (o is HkPObj p)
            {
                if (!seen.Add(p) || depth > 7) return;
                Console.WriteLine($"{new string(' ', depth * 2)}{path}: {p.Class} [{string.Join(", ", p.Fields.Select(kv => kv.Key + (kv.Value is List<object?> l ? $"[{l.Count}]" : kv.Value is HkPObj ? "" : "=" + kv.Value)))}]");
                foreach (var (k, v) in p.Fields) Walk(v, k, depth + 1);
            }
            else if (o is List<object?> list) { int i = 0; foreach (var x in list.Take(2)) Walk(x, $"{path}[{i++}]", depth); }
        }
        Console.WriteLine($"probe {name}");
        var sys = (HkPObj)((HkPObj)root.List("namedVariants")[0]!)["variant"]!;
        var rb = (HkPObj)((HkPObj)sys.List("systems")[0]!).List("rigidBodies")[0]!;
        Console.WriteLine("transform " + string.Join(",", (float[])rb.Get("motion").Get("motionState")["transform"]!));
        var mesh = (HkPObj)((HkPObj)rb.Get("collidable")["shape"]!).Get("child")["childShape"]!;
        Walk(mesh, "mesh", 0);
    }
}
