using System.Numerics;
using SoulsFormats;

namespace GearPort;

/// <summary>
/// Fist weapons' frames (2026-11-17, Michael: "The bone fists should look like they're being worn as the player's hands").
/// <list type="bullet">
/// <item>DS2 models its fists and claws in their own frame, not its sword frame: the attach dummy 1 points forward -Y with
/// up -X (wp_3400-3530 Caestus, Bone Fist, Claws, Malformed/Manikin Claws, Work Hook; also 5660, 6430, 6440) where a
/// sword's points -X with up +Y. Knuckles and claws run along -Z, the grip (thumb to little finger) along X, the
/// palm/back-of-hand axis along Y. OBSERVED: DS2 Caestus wp_3500 is DSR's Caestus WP_A_1000 vertex for vertex under
/// (x, y, z) → (z, −x, −y); DS2 Manikin Claws wp_3430 under the same map has DS3's Manikin Claws wp_a_1102 bounding box
/// (claws to -0.6 along -X, bulk on -Z). DS2 sword frame → DS3/DSR stays (x, y, z) → (z, y, −x).</item>
/// <item>DS3/DSR fists: knuckles along -X, grip along Y, palm axis Z (the right fist's bulk on -Z). DS3's paired fists
/// (isDualBlade) draw file 201 in the left hand: vanilla's WP_A_NNNN_1 is the right model mirrored in Z (wp_a_1100,
/// 1101, 1102, 1103, 1105).</item>
/// </list>
/// </summary>
public static class FistFrame
{
    static Vector3 Snap(Vector3 v)
    {
        var a = new[] { v.X, v.Y, v.Z };
        int i = Enumerable.Range(0, 3).MaxBy(k => MathF.Abs(a[k]));
        var r = Vector3.Zero;
        if (i == 0) r.X = MathF.Sign(a[0]); else if (i == 1) r.Y = MathF.Sign(a[1]); else r.Z = MathF.Sign(a[2]);
        return r;
    }

    /// <summary>True when a DS2 weapon FLVER's attach dummy 1 is in the fist frame (forward -Y, up -X, snapped).</summary>
    public static bool IsDs2Fist(FLVER2 ds2) =>
        ds2.Dummies.FirstOrDefault(d => d.ReferenceID == 1) is { } d && Snap(d.Forward) == -Vector3.UnitY && Snap(d.Upward) == -Vector3.UnitX;

    /// <summary>DS2 fist frame → DS3/DSR: (x, y, z) → (z, −x, −y) (a rotation).</summary>
    public static Vector3 FromDs2(Vector3 p) => new(p.Z, -p.X, -p.Y);

    /// <summary>DS3/DSR → DS2 fist frame, the inverse: (x, y, z) → (−y, −z, x).</summary>
    public static Vector3 ToDs2(Vector3 p) => new(-p.Y, -p.Z, p.X);

    /// <summary>A DS3 left-hand model (file 201) from the right one (200): mirrored in Z as vanilla's are. Positions, normals,
    /// tangents and bitangents get z negated, tangent/bitangent handedness (w) flips, every triangle's winding reverses so
    /// faces stay outward; dummies mirror too; bounding boxes follow. Node names stay (vanilla's _1 keeps the right one's); the binder
    /// entry is named NAME_1.flver by the caller.</summary>
    public static FLVER2 MirrorZ(FLVER2 right)
    {
        var fl = FLVER2.Read(right.Write());   // deep copy
        static Vector3 M(Vector3 v) => new(v.X, v.Y, -v.Z);
        static Vector4 M4(Vector4 v) => new(v.X, v.Y, -v.Z, -v.W);
        foreach (var m in fl.Meshes)
        {
            foreach (var v in m.Vertices)
            {
                v.Position = M(v.Position); v.Normal = M(v.Normal);
                for (int i = 0; i < v.Tangents.Count; i++) v.Tangents[i] = M4(v.Tangents[i]);
                v.Bitangent = M4(v.Bitangent);
            }
            foreach (var fs in m.FaceSets)
            {
                if (fs.TriangleStrip) fs.Indices = fs.Triangulate(allowPrimitiveRestarts: true, includeDegenerateFaces: false);
                fs.TriangleStrip = false;
                for (int i = 0; i + 2 < fs.Indices.Count; i += 3) (fs.Indices[i + 1], fs.Indices[i + 2]) = (fs.Indices[i + 2], fs.Indices[i + 1]);
            }
            if (m.BoundingBox != null && m.Vertices.Count > 0)
            {
                m.BoundingBox.Min = m.Vertices.Select(v => v.Position).Aggregate(Vector3.Min);
                m.BoundingBox.Max = m.Vertices.Select(v => v.Position).Aggregate(Vector3.Max);
            }
        }
        foreach (var d in fl.Dummies) { d.Position = M(d.Position); d.Forward = M(d.Forward); d.Upward = M(d.Upward); }
        foreach (var n in fl.Nodes)
            if (n.BoundingBoxMin.X <= n.BoundingBoxMax.X)
            {
                Vector3 a = M(n.BoundingBoxMin), b = M(n.BoundingBoxMax);
                (n.BoundingBoxMin, n.BoundingBoxMax) = (Vector3.Min(a, b), Vector3.Max(a, b));
            }
        var all = fl.Meshes.SelectMany(m => m.Vertices).Select(v => v.Position).ToList();
        if (all.Count > 0) { fl.Header.BoundingBoxMin = all.Aggregate(Vector3.Min); fl.Header.BoundingBoxMax = all.Aggregate(Vector3.Max); }
        return fl;
    }
}
