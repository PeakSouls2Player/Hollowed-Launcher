using System.Numerics;
using DSCollection.Launcher.Model.Models;

namespace DSCollection.Launcher.Model.Hubs;

/// <summary>
/// Where a hub's baked light can be read on the ground: the highest lightmapped map surface under a point. The bonfire
/// object has no baked light of its own (the game lights objects from probes near them); its ash is lit with the light
/// baked into the ground it lies on, so it sits in the scene instead of standing out lit by the scene's lamps alone.
/// </summary>
public static class HubGround
{
    /// <summary>A spot on a map piece's lightmap: the model, its material and the light UV (atlas rect applied).</summary>
    public readonly record struct LightSpot(PartModel Model, PartMaterial Material, float U, float V, float Y);

    /// <summary>
    /// The highest lightmapped surface straight below (<paramref name="x"/>, <paramref name="z"/>) whose height is at
    /// most <paramref name="top"/> (roofs and arches above are skipped). Sky, sea and distant pieces are left out.
    /// Null where no baked piece lies under the point.
    /// </summary>
    public static LightSpot? Under(HubMap map, float x, float z, float top)
    {
        LightSpot? best = null;
        var bounds = new Dictionary<PartModel, (Vector3 Min, Vector3 Max)>(ReferenceEqualityComparer.Instance);
        foreach (var piece in map.Pieces)
        {
            if (piece.Far || !piece.Model.Materials.Any(m => m.Lightmap != null)) continue;
            if (!bounds.TryGetValue(piece.Model, out var b)) bounds[piece.Model] = b = BoundsOf(piece.Model);
            var (lo, hi) = Placed(b, piece.Transform);
            if (x < lo.X || x > hi.X || z < lo.Z || z > hi.Z || lo.Y > top) continue;
            foreach (var mesh in piece.Model.Meshes)
            {
                if (mesh.LightUvs == null || mesh.Material >= piece.Model.Materials.Count) continue;
                var mat = piece.Model.Materials[mesh.Material];
                if (mat.Lightmap == null) continue;
                var p = mesh.Positions;
                for (int t = 0; t + 2 < mesh.Indices.Length; t += 3)
                {
                    int i0 = mesh.Indices[t], i1 = mesh.Indices[t + 1], i2 = mesh.Indices[t + 2];
                    var a = Vector3.Transform(new Vector3(p[i0 * 3], p[i0 * 3 + 1], p[i0 * 3 + 2]), piece.Transform);
                    var c1 = Vector3.Transform(new Vector3(p[i1 * 3], p[i1 * 3 + 1], p[i1 * 3 + 2]), piece.Transform);
                    var c2 = Vector3.Transform(new Vector3(p[i2 * 3], p[i2 * 3 + 1], p[i2 * 3 + 2]), piece.Transform);
                    if (Barycentric(x, z, a, c1, c2) is not { } w) continue;
                    float y = a.Y * w.X + c1.Y * w.Y + c2.Y * w.Z;
                    if (y > top || best is { } known && known.Y >= y) continue;
                    var l = mesh.LightUvs;
                    float u = l[i0 * 2] * w.X + l[i1 * 2] * w.Y + l[i2 * 2] * w.Z;
                    float v = l[i0 * 2 + 1] * w.X + l[i1 * 2 + 1] * w.Y + l[i2 * 2 + 1] * w.Z;
                    if (mat.LightmapRect is { Length: 4 } r) { u = u * r[0] + r[2]; v = v * r[1] + r[3]; }
                    best = new LightSpot(piece.Model, mat, u, v, y);
                }
            }
        }
        return best;
    }

    /// <summary>The weights of (x, z) in triangle a b c seen from above, or null when it lies outside.</summary>
    public static Vector3? Barycentric(float x, float z, Vector3 a, Vector3 b, Vector3 c)
    {
        float d = (b.Z - c.Z) * (a.X - c.X) + (c.X - b.X) * (a.Z - c.Z);
        if (MathF.Abs(d) < 1e-9f) return null;
        float wa = ((b.Z - c.Z) * (x - c.X) + (c.X - b.X) * (z - c.Z)) / d;
        float wb = ((c.Z - a.Z) * (x - c.X) + (a.X - c.X) * (z - c.Z)) / d;
        float wc = 1 - wa - wb;
        const float e = -1e-5f;
        return wa >= e && wb >= e && wc >= e ? new Vector3(wa, wb, wc) : null;
    }

    static (Vector3, Vector3) BoundsOf(PartModel model)
    {
        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);
        foreach (var m in model.Meshes)
            for (int i = 0; i + 2 < m.Positions.Length; i += 3)
            {
                var v = new Vector3(m.Positions[i], m.Positions[i + 1], m.Positions[i + 2]);
                min = Vector3.Min(min, v);
                max = Vector3.Max(max, v);
            }
        return (min, max);
    }

    static (Vector3, Vector3) Placed((Vector3 Min, Vector3 Max) b, Matrix4x4 t)
    {
        var lo = new Vector3(float.MaxValue);
        var hi = new Vector3(float.MinValue);
        for (int k = 0; k < 8; k++)
        {
            var corner = Vector3.Transform(new Vector3((k & 1) == 0 ? b.Min.X : b.Max.X, (k & 2) == 0 ? b.Min.Y : b.Max.Y, (k & 4) == 0 ? b.Min.Z : b.Max.Z), t);
            lo = Vector3.Min(lo, corner);
            hi = Vector3.Max(hi, corner);
        }
        return (lo, hi);
    }

    /// <summary>
    /// The meshes of the bonfire object that lie in the ash (the mound, its skirt and decal, the bones): low and flat,
    /// under <paramref name="maxHeight"/> metres tall. The coiled sword stands much taller and keeps the object lighting.
    /// </summary>
    public static bool IsAsh(PartMesh mesh, float maxHeight = 0.5f)
    {
        float lo = float.MaxValue, hi = float.MinValue;
        for (int i = 1; i < mesh.Positions.Length; i += 3)
        {
            lo = MathF.Min(lo, mesh.Positions[i]);
            hi = MathF.Max(hi, mesh.Positions[i]);
        }
        return hi - lo < maxHeight;
    }
}
