using System.Numerics;

namespace DSCollection.Launcher.Model.Models;

/// <summary>
/// Bare skin baked into an armour piece: the ported DS2 gear's bd_1001_m_*_d ("BD_body_M": the neck, arms and hands
/// round a DS2 chest or gauntlet) and the ported DS1 gear's *_bd_m_body(_m)_a ("体"); and, on DS3's body, DSR's own
/// armour, which reuses DSR's body textures (bd_m_body, bd_m_body_m, bd_f_body: 452 of DSR's 952 armour parts, Hollow
/// Soldier's and Balder's bare arms among them). The old games had no body under
/// their armour, so a chest carries its own neck and a gauntlet its own wrists. Drawn over DS3's body, that skin lies a
/// little off the character's own (MIKE's c1460 set: a wider, smoother neck below the DS3 face, DS3's chest poking
/// through it in a light triangle). <see cref="Trim"/> keeps it only where the character's own skin is not shown.
/// </summary>
public static class BakedSkin
{
    /// <summary>Whether an albedo is one of the old games' bare-skin textures.</summary>
    /// <param name="onDs3Body">The character's body is DS3's (skin tinted with the save's colour): DSR's own body textures
    /// inside its armour count too. On DSR's own body they stay as they are, matching that body.</param>
    public static bool IsAlbedo(string albedo, bool onDs3Body = false) =>
        onDs3Body && DsrBody.Contains(albedo)
        // DS2's FaceGen face colour (Ds2FaceGen): drawn in the same skin as DS2's body.
        || albedo.StartsWith("fg_", StringComparison.OrdinalIgnoreCase) && albedo.EndsWith("_gen_d", StringComparison.OrdinalIgnoreCase)
        || albedo.StartsWith("bd_1001_", StringComparison.OrdinalIgnoreCase)
        || albedo.EndsWith("_bd_m_body_a", StringComparison.OrdinalIgnoreCase) || albedo.EndsWith("_bd_m_body_m_a", StringComparison.OrdinalIgnoreCase)
        || albedo.EndsWith("_bd_f_body_a", StringComparison.OrdinalIgnoreCase) || albedo.EndsWith("_bd_f_body_f_a", StringComparison.OrdinalIgnoreCase);

    static readonly HashSet<string> DsrBody = new(StringComparer.OrdinalIgnoreCase) { "bd_m_body", "bd_m_body_m", "bd_f_body", "bd_f_body_m" };

    /// <summary>Whether a character is drawn on DS3's body: some part of it is DS3's character-creation skin.</summary>
    public static bool OnDs3Body(IEnumerable<PlacedPart> parts) => parts.Any(p => p.Meshes.Any(m =>
        m.Material < p.Model.Materials.Count && p.Model.Materials[m.Material].Mtd.Contains("ChrCustom_Skin", StringComparison.OrdinalIgnoreCase)));

    static bool IsBaked(PartModel part, PartMesh mesh, bool onDs3Body) =>
        mesh.Material < part.Materials.Count && part.Materials[mesh.Material].Albedo is string a && IsAlbedo(a, onDs3Body);

    static readonly HashSet<string> ItemRoles = new(StringComparer.OrdinalIgnoreCase) { "Head", "Chest", "Hands", "Legs", "RightWeapon", "LeftWeapon" };

    static bool IsSkinMtd(PartModel part, PartMesh mesh)
    {
        if (mesh.Material >= part.Materials.Count) return false;
        string mtd = part.Materials[mesh.Material].Mtd ?? "";
        return mtd.Contains("Skin", StringComparison.OrdinalIgnoreCase) || mtd.Contains("Ps_Body", StringComparison.OrdinalIgnoreCase)
               || part.Materials[mesh.Material].Albedo is string a && IsAlbedo(a, true);
    }

    /// <summary>The character's own skin: body and face parts (not armour or weapons) in a skin material.</summary>
    static bool IsOwnSkin(PlacedPart part, PartMesh mesh)
    {
        if (ItemRoles.Contains(part.Role) || mesh.Material >= part.Model.Materials.Count) return false;
        string mtd = part.Model.Materials[mesh.Material].Mtd ?? "";
        return mtd.Contains("Skin", StringComparison.OrdinalIgnoreCase) || mtd.Contains("Ps_Body", StringComparison.OrdinalIgnoreCase)
               || mtd.Contains("Ps_FaceGen", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Drops the triangles of armour's baked skin that lie on the character's own shown skin: straight in or out from
    /// each corner (along its normal, within <paramref name="reach"/>) the first thing met is that skin. There the face,
    /// neck and chest become one skin. Where other armour comes first (a robe's lining behind an open collar) the baked
    /// skin stays, or the lining would show through a hole.
    /// Positions are compared as posed. Parts without baked skin are returned as they are.
    /// </summary>
    public static IReadOnlyList<PlacedPart> Trim(IReadOnlyList<PlacedPart> parts, float reach = 0.045f)
    {
        bool ds3 = OnDs3Body(parts);
        bool IsBaked(PartModel part, PartMesh mesh) => BakedSkin.IsBaked(part, mesh, ds3);
        if (!parts.Any(p => ItemRoles.Contains(p.Role) && p.Meshes.Any(m => IsBaked(p.Model, m)))) return parts;
        var own = new Grid(reach);
        foreach (var p in parts)
            foreach (var m in p.Meshes)
                if (IsOwnSkin(p, m))
                    for (int i = 0; i + 2 < m.Indices.Length; i += 3)
                        own.Add(At(m, m.Indices[i]), At(m, m.Indices[i + 1]), At(m, m.Indices[i + 2]));
        if (own.IsEmpty) return parts;
        // Everything else armour draws, as a cover between baked skin and the body (weapons are not in the way).
        var cover = new Grid(reach);
        foreach (var p in parts)
            if (ItemRoles.Contains(p.Role) && !p.Role.EndsWith("Weapon", StringComparison.OrdinalIgnoreCase))
                foreach (var m in p.Meshes)
                    if (!IsBaked(p.Model, m))
                        for (int i = 0; i + 2 < m.Indices.Length; i += 3)
                            cover.Add(At(m, m.Indices[i]), At(m, m.Indices[i + 1]), At(m, m.Indices[i + 2]));

        var result = new List<PlacedPart>(parts.Count);
        foreach (var p in parts)
        {
            if (!ItemRoles.Contains(p.Role) || !p.Meshes.Any(m => IsBaked(p.Model, m))) { result.Add(p); continue; }
            var visible = new List<int>();
            var meshes = new List<PartMesh>();
            for (int k = 0; k < p.Meshes.Count; k++)
            {
                var m = p.Meshes[k];
                if (IsBaked(p.Model, m))
                {
                    var near = new bool[m.VertexCount];
                    for (int v = 0; v < near.Length; v++)
                    {
                        var at = At(m, v);
                        var n = new Vector3(m.Normals[v * 3], m.Normals[v * 3 + 1], m.Normals[v * 3 + 2]);
                        if (n.LengthSquared() < 1e-12f) continue;
                        n = Vector3.Normalize(n);
                        foreach (var dir in new[] { -n, n })
                            if (own.Ray(at, dir) is float t && !(cover.Ray(at, dir) is float c && c < t)) { near[v] = true; break; }
                    }
                    var kept = new List<int>(m.Indices.Length);
                    for (int i = 0; i + 2 < m.Indices.Length; i += 3)
                        if (!(near[m.Indices[i]] && near[m.Indices[i + 1]] && near[m.Indices[i + 2]]))
                            kept.AddRange([m.Indices[i], m.Indices[i + 1], m.Indices[i + 2]]);
                    if (kept.Count == 0) continue;
                    if (kept.Count < m.Indices.Length) m = m with { Indices = kept.ToArray() };
                }
                visible.Add(p.VisibleMeshes[k]);
                meshes.Add(m);
            }
            result.Add(p with { VisibleMeshes = visible, Meshes = meshes });
        }
        return result;
    }

    /// <summary>
    /// A body part with every triangle that <paramref name="cover"/> covers taken out: a triangle goes when each of its
    /// corners, looking out along its normal, meets the cover within <paramref name="reach"/>, or has the cover just behind
    /// it (within <paramref name="inside"/>: a piece cut tighter than the body, trousers drawn inside its thighs). Only the
    /// body's skin is kept (DS2's bare legs carry a cloth of their own), unless it has none. Null when nothing is left.
    /// </summary>
    /// <remarks>Skin lying within <paramref name="near"/> of the piece's surface in any direction is covered too: a body
    /// fuller than the piece fitted over it (DS2's upper arm in the Lothric Knight's fitted sleeve, turned with a held sword)
    /// stood a little out through it, beside the sleeve rather than along its own normal.</remarks>
    public static PlacedPart? HideUnder(PlacedPart body, IEnumerable<PlacedPart> cover, float reach = 0.06f, float inside = 0.08f,
        float near = 0.035f)
    {
        bool anySkin = body.Meshes.Any(m => IsSkinMtd(body.Model, m));
        var grid = new Grid(reach);
        var points = new Dictionary<(int, int, int), List<Vector3>>();
        (int, int, int) Cell(Vector3 p) => ((int)MathF.Floor(p.X / near), (int)MathF.Floor(p.Y / near), (int)MathF.Floor(p.Z / near));
        void Point(Vector3 p)
        {
            var c = Cell(p);
            if (!points.TryGetValue(c, out var l)) points[c] = l = [];
            l.Add(p);
        }
        foreach (var p in cover)
            foreach (var m in p.Meshes)
                for (int i = 0; i + 2 < m.Indices.Length; i += 3)
                {
                    var a = Vector3.Transform(At(m, m.Indices[i]), p.Transform);
                    var b = Vector3.Transform(At(m, m.Indices[i + 1]), p.Transform);
                    var c = Vector3.Transform(At(m, m.Indices[i + 2]), p.Transform);
                    grid.Add(a, b, c);
                    Point(a); Point(b); Point(c); Point((a + b + c) / 3);
                }
        if (grid.IsEmpty) return body;
        // Only surface behind the skin (against its normal): skin standing out through a piece, not skin beside a piece's
        // edge with the piece in front of it (the thighs beside DS3's Loincloth stayed whole).
        bool Near(Vector3 p, Vector3 n)
        {
            var (x, y, z) = Cell(p);
            for (int dx = -1; dx <= 1; dx++)
                for (int dy = -1; dy <= 1; dy++)
                    for (int dz = -1; dz <= 1; dz++)
                        if (points.TryGetValue((x + dx, y + dy, z + dz), out var l))
                            foreach (var q in l)
                                if (Vector3.DistanceSquared(p, q) < near * near && Vector3.Dot(q - p, n) < 0.005f) return true;
            return false;
        }
        var visible = new List<int>();
        var meshes = new List<PartMesh>();
        for (int k = 0; k < body.Meshes.Count; k++)
        {
            var m = body.Meshes[k];
            if (anySkin && !IsSkinMtd(body.Model, m)) continue;
            var covered = new bool[m.VertexCount];
            for (int v = 0; v < covered.Length; v++)
            {
                var n = new Vector3(m.Normals[v * 3], m.Normals[v * 3 + 1], m.Normals[v * 3 + 2]);
                if (n.LengthSquared() < 1e-12f) continue;
                var at = Vector3.Transform(At(m, v), body.Transform);
                n = Vector3.Normalize(n);
                covered[v] = grid.Ray(at, n) != null || grid.Ray(at, -n) is float t && t < inside || Near(at, n);
            }
            var kept = new List<int>(m.Indices.Length);
            for (int i = 0; i + 2 < m.Indices.Length; i += 3)
                if (!(covered[m.Indices[i]] && covered[m.Indices[i + 1]] && covered[m.Indices[i + 2]]))
                    kept.AddRange([m.Indices[i], m.Indices[i + 1], m.Indices[i + 2]]);
            if (kept.Count == 0) continue;
            visible.Add(body.VisibleMeshes[k]);
            meshes.Add(kept.Count == m.Indices.Length ? m : m with { Indices = kept.ToArray() });
        }
        return meshes.Count == 0 ? null : body with { VisibleMeshes = visible, Meshes = meshes };
    }

    /// <summary>
    /// <paramref name="body"/> less its triangles lying in the gap between two pieces: every corner within <paramref name="reach"/>
    /// of both <paramref name="a"/> and <paramref name="b"/> (a fitted chest's sleeve and a fitted gauntlet's cuff, with the
    /// body's elbow showing between them). Skin near only one of them stays: the forearm above a short glove, the arm beside a
    /// sleeveless chest. Null when nothing is left.
    /// </summary>
    public static PlacedPart? HideBetween(PlacedPart body, IReadOnlyCollection<PlacedPart> a, IReadOnlyCollection<PlacedPart> b, float reach = 0.06f)
    {
        if (a.Count == 0 || b.Count == 0) return body;
        var na = new Points(a, reach);
        var nb = new Points(b, reach);
        var visible = new List<int>();
        var meshes = new List<PartMesh>();
        for (int k = 0; k < body.Meshes.Count; k++)
        {
            var m = body.Meshes[k];
            var gap = new bool[m.VertexCount];
            for (int v = 0; v < gap.Length; v++)
            {
                var at = Vector3.Transform(At(m, v), body.Transform);
                gap[v] = na.Near(at) && nb.Near(at);
            }
            var kept = new List<int>(m.Indices.Length);
            for (int i = 0; i + 2 < m.Indices.Length; i += 3)
                if (!(gap[m.Indices[i]] && gap[m.Indices[i + 1]] && gap[m.Indices[i + 2]]))
                    kept.AddRange([m.Indices[i], m.Indices[i + 1], m.Indices[i + 2]]);
            if (kept.Count == 0) continue;
            visible.Add(body.VisibleMeshes[k]);
            meshes.Add(kept.Count == m.Indices.Length ? m : m with { Indices = kept.ToArray() });
        }
        return meshes.Count == 0 ? null : body with { VisibleMeshes = visible, Meshes = meshes };
    }

    /// <summary>The corners and middles of some parts' triangles, for "is a point within reach of them".</summary>
    sealed class Points
    {
        readonly float _reach;
        readonly Dictionary<(int, int, int), List<Vector3>> _cells = new();

        public Points(IEnumerable<PlacedPart> parts, float reach)
        {
            _reach = reach;
            foreach (var p in parts)
                foreach (var m in p.Meshes)
                    for (int i = 0; i + 2 < m.Indices.Length; i += 3)
                    {
                        var a = Vector3.Transform(At(m, m.Indices[i]), p.Transform);
                        var b = Vector3.Transform(At(m, m.Indices[i + 1]), p.Transform);
                        var c = Vector3.Transform(At(m, m.Indices[i + 2]), p.Transform);
                        Add(a); Add(b); Add(c); Add((a + b + c) / 3);
                    }
        }

        (int, int, int) Cell(Vector3 p) => ((int)MathF.Floor(p.X / _reach), (int)MathF.Floor(p.Y / _reach), (int)MathF.Floor(p.Z / _reach));

        void Add(Vector3 p)
        {
            var c = Cell(p);
            if (!_cells.TryGetValue(c, out var l)) _cells[c] = l = [];
            l.Add(p);
        }

        public bool Near(Vector3 p)
        {
            var (x, y, z) = Cell(p);
            for (int dx = -1; dx <= 1; dx++)
                for (int dy = -1; dy <= 1; dy++)
                    for (int dz = -1; dz <= 1; dz++)
                        if (_cells.TryGetValue((x + dx, y + dy, z + dz), out var l))
                            foreach (var q in l)
                                if (Vector3.DistanceSquared(p, q) < _reach * _reach) return true;
            return false;
        }
    }

    static Vector3 At(PartMesh m, int v) => new(m.Positions[v * 3], m.Positions[v * 3 + 1], m.Positions[v * 3 + 2]);

    /// <summary>Triangles in cells of the reach's size, for "is this point within reach of any of them".</summary>
    sealed class Grid(float reach)
    {
        readonly Dictionary<(int, int, int), List<(Vector3 A, Vector3 B, Vector3 C)>> _cells = new();
        public bool IsEmpty => _cells.Count == 0;

        (int, int, int) Cell(Vector3 p) => ((int)MathF.Floor(p.X / reach), (int)MathF.Floor(p.Y / reach), (int)MathF.Floor(p.Z / reach));

        public void Add(Vector3 a, Vector3 b, Vector3 c)
        {
            var lo = Cell(Vector3.Min(a, Vector3.Min(b, c)) - new Vector3(reach));
            var hi = Cell(Vector3.Max(a, Vector3.Max(b, c)) + new Vector3(reach));
            for (int x = lo.Item1; x <= hi.Item1; x++)
                for (int y = lo.Item2; y <= hi.Item2; y++)
                    for (int z = lo.Item3; z <= hi.Item3; z++)
                    {
                        if (!_cells.TryGetValue((x, y, z), out var list)) _cells[(x, y, z)] = list = [];
                        list.Add((a, b, c));
                    }
        }

        /// <summary>How far along dir (from just off p) the first of these triangles is, within reach; null when none is.</summary>
        public float? Ray(Vector3 p, Vector3 dir)
        {
            if (!_cells.TryGetValue(Cell(p), out var list)) return null;
            float? best = null;
            foreach (var t in list)
                if (Hit(p, dir, t.A, t.B, t.C, reach) is float d && d > 0.001f && (best == null || d < best)) best = d;
            return best;
        }

        static float? Hit(Vector3 origin, Vector3 dir, Vector3 a, Vector3 b, Vector3 c, float maxDistance)
        {
            var e1 = b - a;
            var e2 = c - a;
            var pv = Vector3.Cross(dir, e2);
            float det = Vector3.Dot(e1, pv);
            if (MathF.Abs(det) < 1e-12f) return null;
            float inv = 1f / det;
            var s = origin - a;
            float u = Vector3.Dot(s, pv) * inv;
            if (u < 0 || u > 1) return null;
            var qv = Vector3.Cross(s, e1);
            float v = Vector3.Dot(dir, qv) * inv;
            if (v < 0 || u + v > 1) return null;
            float t = Vector3.Dot(e2, qv) * inv;
            return t > 0 && t < maxDistance ? t : null;
        }
    }
}
