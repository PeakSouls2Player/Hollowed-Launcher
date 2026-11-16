using System.Numerics;

namespace DSCollection.Launcher.Model.Models;

/// <summary>
/// Whether a helmet physically covers a piece of skin: most of its points, looking straight out from the skin, hit
/// the helmet within a hand's width. Used to undo helmet hiding rules that hide a face an open helm leaves bare.
/// </summary>
internal sealed class HelmCover
{
    readonly List<(Vector3 A, Vector3 B, Vector3 C)> _tris = [];

    /// <param name="drawn">The meshes that are really drawn (null: all of them).</param>
    public HelmCover(PartModel helm, Func<PartMesh, bool>? drawn = null)
    {
        foreach (var m in helm.Meshes.Where(m => drawn == null || drawn(m)))
            for (int i = 0; i + 2 < m.Indices.Length; i += 3)
                _tris.Add((At(m, m.Indices[i]), At(m, m.Indices[i + 1]), At(m, m.Indices[i + 2])));
    }

    public bool IsEmpty => _tris.Count == 0;

    /// <summary>Up to about 60 points of a mesh with their outward normals.</summary>
    public static IEnumerable<(Vector3 P, Vector3 N)> Sample(PartMesh m)
    {
        int step = Math.Max(1, m.VertexCount / 60);
        for (int v = 0; v < m.VertexCount; v += step)
        {
            var n = new Vector3(m.Normals[v * 3], m.Normals[v * 3 + 1], m.Normals[v * 3 + 2]);
            if (n.LengthSquared() > 0) yield return (At(m, v), Vector3.Normalize(n));
        }
    }

    public bool Covers(IReadOnlyCollection<(Vector3 P, Vector3 N)> points) =>
        points.Count > 0 && points.Count(p => _tris.Any(t => Hit(p.P + p.N * 0.002f, p.N, t.A, t.B, t.C, 0.12f))) >= points.Count * 0.6f;

    static Vector3 At(PartMesh m, int v) => new(m.Positions[v * 3], m.Positions[v * 3 + 1], m.Positions[v * 3 + 2]);

    static bool Hit(Vector3 origin, Vector3 dir, Vector3 a, Vector3 b, Vector3 c, float maxDistance)
    {
        var e1 = b - a;
        var e2 = c - a;
        var p = Vector3.Cross(dir, e2);
        float det = Vector3.Dot(e1, p);
        if (MathF.Abs(det) < 1e-9f) return false;
        float inv = 1f / det;
        var s = origin - a;
        float u = Vector3.Dot(s, p) * inv;
        if (u < 0 || u > 1) return false;
        var q = Vector3.Cross(s, e1);
        float v = Vector3.Dot(dir, q) * inv;
        if (v < 0 || u + v > 1) return false;
        float t = Vector3.Dot(e2, q) * inv;
        return t > 0 && t < maxDistance;
    }
}
