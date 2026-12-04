using System.Numerics;

namespace DSCollection.Launcher.Model.Models;

/// <summary>
/// Whether a helmet physically covers a piece of skin: most of its points, looking straight out from the skin, hit
/// the helmet within a hand's width. Used to undo helmet hiding rules that hide a face an open helm leaves bare.
/// </summary>
internal sealed class HelmCover
{
    readonly List<(Vector3 A, Vector3 B, Vector3 C, Vector3 N)> _tris = [];

    /// <param name="drawn">The meshes that are really drawn (null: all of them).</param>
    public HelmCover(PartModel helm, Func<PartMesh, bool>? drawn = null)
    {
        foreach (var m in helm.Meshes.Where(m => drawn == null || drawn(m)))
            for (int i = 0; i + 2 < m.Indices.Length; i += 3)
                _tris.Add((At(m, m.Indices[i]), At(m, m.Indices[i + 1]), At(m, m.Indices[i + 2]),
                    Normal(m, m.Indices[i]) + Normal(m, m.Indices[i + 1]) + Normal(m, m.Indices[i + 2])));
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

    /// <remarks>With <paramref name="inside"/>, a point with the helmet just behind it (within <see cref="Inside"/>) counts too: the
    /// skin stands out through a helmet cut tighter than the head, which the game hides by its masks. Looking only outwards,
    /// DS3's Black Knight, Silver Knight and Ruin helms (closed shells narrower than the bare head) left the face and scalp
    /// shown, drawn over the shell, with only the horns, crest and neck guard standing out of the skin.</remarks>
    /// <param name="share">The share of the points that must be covered.</param>
    /// <param name="inside">Whether a helmet just behind the skin counts (for a game's own mask rules only: a head fitted
    /// from another game sits inside the helmet, and would lose its face).</param>
    /// <param name="facing">With <paramref name="inside"/>, whether that surface must face the way the skin does (see
    /// <see cref="Facing"/>). A ported legging's surfaces face every way (Traveling Merchant Boots): there it need not.</param>
    public bool Covers(IReadOnlyCollection<(Vector3 P, Vector3 N)> points, float share = 0.6f, bool inside = false, bool facing = true) =>
        points.Count > 0 && points.Count(p => _tris.Any(t => Hit(p.P + p.N * 0.002f, p.N, t.A, t.B, t.C, 0.12f))
                                              || inside && _tris.Any(t => (!facing || Vector3.Dot(t.N, p.N) > Facing * t.N.Length())
                                                                          && Hit(p.P - p.N * 0.002f, -p.N, t.A, t.B, t.C, Inside))) >= points.Count * share;

    /// <summary>How far inside the skin a helmet's surface still counts as covering it.</summary>
    const float Inside = 0.06f;

    /// <summary>How nearly a helmet's surface just behind the skin must face the same way: a shell the skin stands out
    /// through runs alongside it. The far side of an open helm does not (Cale's Helm, whose cheek guards are a few
    /// centimetres behind the brow, took the upper face away and left a black hole).</summary>
    const float Facing = 0.5f;

    static Vector3 At(PartMesh m, int v) => new(m.Positions[v * 3], m.Positions[v * 3 + 1], m.Positions[v * 3 + 2]);

    static Vector3 Normal(PartMesh m, int v) => m.Normals.Length >= (v + 1) * 3 ? new(m.Normals[v * 3], m.Normals[v * 3 + 1], m.Normals[v * 3 + 2]) : Vector3.Zero;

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
