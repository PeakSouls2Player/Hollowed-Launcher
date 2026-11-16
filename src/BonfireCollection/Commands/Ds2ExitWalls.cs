using System.Numerics;
using BonfireCollection.Model;
using SoulsFormats;

namespace BonfireCollection.Commands;

/// <summary>
/// ds2-exit-walls ds2-PRIMARY: invisible walls where a merged map leads on to a DS2 map that isn't ported yet (Path to
/// Shaded Woods -> Shaded Woods, Huntsman's Copse -> Earthen Peak, Grave of Saints -> the Gutter, ...): beyond them DS2
/// would stream the next map in; here there is nothing, so walking on dropped into the void. For each such
/// ConnectCollision, the member's open navmesh edges inside that collision's bounds (+2 m) are the walkable border; each
/// edge gets a 3 m vertical quad (collision only, nothing drawn) in collision model h98_9kNN (k = the member, NN its
/// wall number; MsbNames.Member reads k back). ds2-msb places every h98 model, solid only while member k is loaded (its
/// hit bit H_k). An edge is never walled where it meets another navmesh (a passage) or lies on ANOTHER member's
/// navmesh (within 1 m): DS2 maps overlap in space (Things Betwixt / Path to Shaded Woods), and the Path's wall stood
/// across Things Betwixt's walkway (h98_9002, 2026-10-29).
/// </summary>
public static class Ds2ExitWalls
{
    public static string Name(int member, int index) => $"h98_9{member}{index:00}";

    /// <summary>One navmesh file's triangles: vertices, faces (a, b, c) and their neighbour faces (-1 = open edge).</summary>
    public sealed record Nav(int Member, string File, Vector3[] V, int[][] Faces, int[][] Neighbours);

    /// <summary>Every n*.nav of a group model dir (member k's meshes are n{k}xxx).</summary>
    public static List<Nav> ReadNavs(string modelDir)
    {
        var navs = new List<Nav>();
        foreach (string nav in Directory.GetFiles(Path.Combine(modelDir, "navmesh"), "n*.nav").OrderBy(f => f, StringComparer.Ordinal))
        {
            int member = int.Parse(Path.GetFileNameWithoutExtension(nav)[1..]) / 1000;
            using var r = new BinaryReader(File.OpenRead(nav));
            r.ReadBytes(8);
            var v = new Vector3[r.ReadInt32()];
            for (int i = 0; i < v.Length; i++) v[i] = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            int n = r.ReadInt32();
            var faces = new int[n][]; var nbs = new int[n][];
            for (int f = 0; f < n; f++)
            {
                faces[f] = new[] { r.ReadInt32(), r.ReadInt32(), r.ReadInt32() };
                nbs[f] = new[] { r.ReadInt32(), r.ReadInt32(), r.ReadInt32() };
                r.ReadUInt32();
            }
            navs.Add(new Nav(member, nav, v, faces, nbs));
        }
        return navs;
    }

    /// <summary>Distance from p to triangle abc (closest point, Ericson's Real-Time Collision Detection 5.1.5).</summary>
    public static float PointTriangle(Vector3 p, Vector3 a, Vector3 b, Vector3 c)
    {
        Vector3 ab = b - a, ac = c - a, ap = p - a;
        float d1 = Vector3.Dot(ab, ap), d2 = Vector3.Dot(ac, ap);
        if (d1 <= 0 && d2 <= 0) return Vector3.Distance(p, a);
        Vector3 bp = p - b; float d3 = Vector3.Dot(ab, bp), d4 = Vector3.Dot(ac, bp);
        if (d3 >= 0 && d4 <= d3) return Vector3.Distance(p, b);
        float vc = d1 * d4 - d3 * d2;
        if (vc <= 0 && d1 >= 0 && d3 <= 0) return Vector3.Distance(p, a + d1 / (d1 - d3) * ab);
        Vector3 cp = p - c; float d5 = Vector3.Dot(ab, cp), d6 = Vector3.Dot(ac, cp);
        if (d6 >= 0 && d5 <= d6) return Vector3.Distance(p, c);
        float vb = d5 * d2 - d1 * d6;
        if (vb <= 0 && d2 >= 0 && d6 <= 0) return Vector3.Distance(p, a + d2 / (d2 - d6) * ac);
        float va = d3 * d6 - d5 * d4;
        if (va <= 0 && d4 - d3 >= 0 && d5 - d6 >= 0) return Vector3.Distance(p, b + (d4 - d3) / (d4 - d3 + (d5 - d6)) * (c - b));
        float den = 1 / (va + vb + vc);
        return Vector3.Distance(p, a + ab * (vb * den) + ac * (vc * den));
    }

    /// <summary>Navmesh triangles of all members on a 4 m XZ grid: "is this point on member m's navmesh (within d)?"</summary>
    public sealed class NavIndex
    {
        readonly Dictionary<(int, int), List<(int Member, Vector3 A, Vector3 B, Vector3 C)>> grid = new();
        const float Cell = 4f;
        public NavIndex(IEnumerable<Nav> navs)
        {
            foreach (var n in navs)
                foreach (var f in n.Faces)
                {
                    Vector3 a = n.V[f[0]], b = n.V[f[1]], c = n.V[f[2]];
                    var lo = Vector3.Min(a, Vector3.Min(b, c)); var hi = Vector3.Max(a, Vector3.Max(b, c));
                    for (int x = (int)MathF.Floor(lo.X / Cell); x <= (int)MathF.Floor(hi.X / Cell); x++)
                        for (int z = (int)MathF.Floor(lo.Z / Cell); z <= (int)MathF.Floor(hi.Z / Cell); z++)
                            (grid.TryGetValue((x, z), out var l) ? l : grid[(x, z)] = new()).Add((n.Member, a, b, c));
                }
        }
        /// <summary>The nearest member other than <paramref name="except"/> whose navmesh lies within d of p, else -1.</summary>
        public int OtherMemberNear(Vector3 p, int except, float d)
        {
            int cx = (int)MathF.Floor(p.X / Cell), cz = (int)MathF.Floor(p.Z / Cell);
            for (int dx = -1; dx <= 1; dx++) for (int dz = -1; dz <= 1; dz++)
                if (grid.TryGetValue((cx + dx, cz + dz), out var l))
                    foreach (var t in l)
                        if (t.Member != except && PointTriangle(p, t.A, t.B, t.C) < d) return t.Member;
            return -1;
        }
    }

    public static int Run(string[] args)
    {
        string modelDir = Path.Combine(Ds1Collision.ModelDir, args[1]), data = Ds2Collision.DefaultData;
        string primary = args[1]["ds2-".Length..];
        var members = Ds2Group.Members(MapIds.Target("ds2-" + primary));
        string collDir = Path.Combine(modelDir, "collision", "h");
        foreach (string old in Directory.GetFiles(collDir, "h98_9*.tri")) File.Delete(old);
        // open navmesh edges per member
        var navs = ReadNavs(modelDir);
        var navIndex = new NavIndex(navs);
        var open = new Dictionary<int, List<(Vector3 A, Vector3 B)>>();
        var meshEdges = new List<(int Mesh, Vector3 Mid)>();   // every open edge with its navmesh file (seams inside a map too)
        for (int meshNo = 0; meshNo < navs.Count; meshNo++)
        {
            var nv = navs[meshNo];
            var list = open.TryGetValue(nv.Member, out var l) ? l : open[nv.Member] = new();
            for (int f = 0; f < nv.Faces.Length; f++)
                for (int e = 0; e < 3; e++)
                    if (nv.Neighbours[f][e] < 0)
                    {
                        Vector3 a = nv.V[nv.Faces[f][e]], b = nv.V[nv.Faces[f][(e + 1) % 3]];
                        list.Add((a, b)); meshEdges.Add((meshNo, (a + b) / 2));
                    }
        }
        // a border edge that meets another merged map (a seam: an open edge of another member within 1 m) is a passage
        // between ported maps, never walled
        // (DS2 splits a map into many navmeshes: their borders are open edges too, and passages)
        var grid = meshEdges.GroupBy(o => ((int)MathF.Floor(o.Mid.X), (int)MathF.Floor(o.Mid.Z))).ToDictionary(g => g.Key, g => g.ToList());
        bool Seam(int member, Vector3 m)
        {
            int cx = (int)MathF.Floor(m.X), cz = (int)MathF.Floor(m.Z);
            int own = meshEdges.Count(o => Vector3.DistanceSquared(o.Mid, m) < 1e-6f) > 0 ? meshEdges.First(o => Vector3.DistanceSquared(o.Mid, m) < 1e-6f).Mesh : -1;
            for (int dx = -1; dx <= 1; dx++) for (int dz = -1; dz <= 1; dz++)
                if (grid.TryGetValue((cx + dx, cz + dz), out var cell) && cell.Any(o => o.Mesh != own && Vector3.Distance(o.Mid, m) < 1.5f)) return true;
            return false;
        }
        int walls = 0, quads = 0, seams = 0, onOther = 0;
        var report = new List<string>();
        for (int k = 0; k < members.Count; k++)
        {
            int index = 0;
            var msb = MSB2.Read(Path.Combine(data, "map", members[k], members[k] + ".msb"));
            foreach (var g in msb.Parts.ConnectCollisions.GroupBy(c => $"m{c.MapID[0]:00}_{c.MapID[1]:00}_{c.MapID[2]:00}_{c.MapID[3]:00}"))
            {
                if (members.Contains(g.Key)) continue;
                var tris = new List<TriFile.Tri>();
                var done = new HashSet<(Vector3, Vector3)>();
                int skippedOther = 0;
                foreach (var cc in g)
                {
                    var coll = msb.Parts.Collisions.FirstOrDefault(c => c.Name == cc.CollisionName);
                    if (coll == null) continue;
                    string file = Path.Combine(collDir, Ds2Group.Collision(coll.ModelName, k) + ".tri");
                    if (!File.Exists(file)) continue;
                    var pts = TriFile.Read(file).SelectMany(t => new[] { t.A, t.B, t.C }).ToList();
                    if (pts.Count == 0) continue;
                    var lo = pts.Aggregate(Vector3.Min) - new Vector3(2); var hi = pts.Aggregate(Vector3.Max) + new Vector3(2);
                    foreach (var (a, b) in open.GetValueOrDefault(k, new()))
                    {
                        var m = (a + b) / 2;
                        if (m.X < lo.X || m.Y < lo.Y || m.Z < lo.Z || m.X > hi.X || m.Y > hi.Y || m.Z > hi.Z) continue;
                        if (!done.Add((a, b))) continue;   // two ConnectCollisions over one edge: one quad
                        if (Seam(k, m)) { seams++; continue; }
                        // on another member's walkable ground (overlapping DS2 maps): a wall here blocks that area's path
                        if (navIndex.OtherMemberNear(m, k, 1f) >= 0 || navIndex.OtherMemberNear(a, k, 1f) >= 0 && navIndex.OtherMemberNear(b, k, 1f) >= 0) { onOther++; skippedOther++; continue; }
                        var up = new Vector3(0, 3, 0); var down = new Vector3(0, 0.5f, 0);
                        tris.Add(new TriFile.Tri(a - down, b - down, b + up, 2)); tris.Add(new TriFile.Tri(a - down, b + up, a + up, 2));
                        tris.Add(new TriFile.Tri(b - down, a - down, b + up, 2)); tris.Add(new TriFile.Tri(a - down, a + up, b + up, 2));   // both faces
                    }
                }
                string extra = skippedOther > 0 ? $" ({skippedOther} edges on another area's navmesh left open)" : "";
                if (tris.Count == 0) { report.Add($"{members[k]} -> {g.Key}: no walkable border found{extra}"); continue; }
                if (index > 99) { report.Add($"{members[k]} -> {g.Key}: more than 100 walls for one member, skipped"); continue; }
                string name = Name(k, index++);
                TriFile.Write(Path.Combine(collDir, name + ".tri"), tris);
                report.Add($"{members[k]} -> {g.Key}: wall {name}, {tris.Count / 4} edge segments{extra}");
                walls++; quads += tris.Count / 4;
            }
        }
        Console.WriteLine($"{args[1]}: {walls} exit walls ({quads} segments) toward maps not ported yet; {seams} border edges left open (passages to merged maps), {onOther} on another area's navmesh");
        foreach (var r in report) Console.WriteLine("  " + r);
        return 0;
    }
}
