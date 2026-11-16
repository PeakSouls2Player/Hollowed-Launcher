using System.Numerics;
using HKX2;
using SoulsFormats;

namespace BonfireHavok;

/// <summary>
/// navmesh-prove [--data DIR] [--queries N]
/// Phase 0.4 gate: rebuilds every vanilla DS3 navmesh from its own polygons with NavMeshBuilder, writes it with HKX2
/// and reads it back, then compares ours with vanilla:
/// - structure: NavMesh.Check link and tree invariants;
/// - adjacency: each face's set of neighbour faces is identical;
/// - point queries: N points on random faces, located through each mesh's own face TREE, must land on the same face;
/// - path queries: N random face pairs, shortest path (A* over face centres through shared edges) must have the same
///   reachability and the same length.
/// The rebuild takes vanilla's own edge links (vanilla leaves ~1% of shared edges unlinked, mostly slivers under
/// 0.2 m, and its own linking rule is a generator choice, not part of the file format).
/// </summary>
public static class NavProof
{
    public static int Run(string[] args)
    {
        string data = @"C:\Modding\BonfireCollection\data\ds3";
        int queries = 200;
        for (int i = 1; i < args.Length; i++)
        {
            if (args[i] == "--data") data = args[++i];
            else if (args[i] == "--queries") queries = int.Parse(args[++i]);
        }
        var rng = new Random(99);
        long files = 0, faces = 0, structure = 0, adjacency = 0, points = 0, pointBad = 0, paths = 0, pathBad = 0, failures = 0;
        var problems = new List<string>();
        void Problem(string p) { if (problems.Count < 15) problems.Add(p); }

        foreach (string mapDir in Directory.GetDirectories(System.IO.Path.Combine(data, "map"), "m??_??_??_??").Order())
        {
            string nvm = System.IO.Path.Combine(mapDir, $"{System.IO.Path.GetFileName(mapDir)}.nvmhktbnd.dcx");
            if (!File.Exists(nvm)) continue;
            foreach (var f in BND4.Read(nvm).Files)
            {
                files++;
                string name = System.IO.Path.GetFileName(f.Name);
                try
                {
                    var raw = f.Bytes;
                    var v = NavMesh.Get(Program.Read((DCX.Is(raw) ? DCX.Decompress(raw) : raw).ToArray()));
                    if (v.Mesh.m_faces.Count == 0) continue;
                    faces += v.Mesh.m_faces.Count;
                    var polys = NavMesh.Faces(v.Mesh).Select((fv, i) => new NavMeshBuilder.Polygon(fv.Select(x => NavMesh.V3(v.Mesh.m_vertices[x])).ToArray(), v.Mesh.m_faceData[i])).ToList();
                    var o = NavMesh.Get(Program.Read(Program.Write(NavMeshBuilder.Build(
                        v.Mesh.m_vertices.Select(NavMesh.V3).ToList(), NavMesh.Faces(v.Mesh), v.Mesh.m_faceData.ToList(),
                        v.Mesh.m_edges.Select(e => e.m_oppositeEdge == uint.MaxValue ? -1 : (int)e.m_oppositeEdge).ToList()))));

                    var vanillaProblems = NavMesh.Check(v).Where(p => !p.Contains("non-convex")).ToHashSet();
                    var pr = NavMesh.Check(o).Where(p => !p.Contains("non-convex") && !vanillaProblems.Contains(p)).ToList();
                    if (pr.Count > 0) { structure++; Problem($"{name}: {string.Join("; ", pr)}"); }

                    var nv = Neighbours(v.Mesh); var no = Neighbours(o.Mesh);
                    int adj = Enumerable.Range(0, nv.Length).Count(i => !nv[i].SetEquals(no[i]));
                    if (adj > 0) { adjacency++; Problem($"{name}: {adj} faces with different neighbours"); }

                    var tv = NavMesh.DecodeTree(v.Tree!); var to = NavMesh.DecodeTree(o.Tree!);
                    for (int q = 0; q < queries; q++)
                    {
                        int fi = rng.Next(polys.Count);
                        var p = Interior(polys[fi].Points, rng) + new Vector3(0, 0.3f, 0);
                        points++;
                        int a = Locate(v.Mesh, tv, p), b = Locate(o.Mesh, to, p);
                        if (a != b) { pointBad++; if (pointBad <= 5) Problem($"{name}: point on face {fi} located {a} vs {b}"); }

                        int s = rng.Next(polys.Count), t = rng.Next(polys.Count);
                        paths++;
                        float la = ShortestPath(v.Mesh, nv, s, t), lb = ShortestPath(o.Mesh, no, s, t);
                        if (MathF.Abs(la - lb) > 1e-3f) { pathBad++; if (pathBad <= 5) Problem($"{name}: path {s}->{t} {la} vs {lb}"); }
                    }
                }
                catch (Exception e) { failures++; Problem($"{name}: {e.GetType().Name}: {e.Message}"); }
            }
        }
        Console.WriteLine($"navmeshes {files}, faces {faces:N0}, failures {failures}, structure problems {structure}, adjacency differences {adjacency}");
        Console.WriteLine($"point queries {points:N0}: {pointBad} differ; path queries {paths:N0}: {pathBad} differ");
        foreach (var p in problems) Console.WriteLine("  " + p);
        return failures + structure + adjacency + pointBad + pathBad > 0 ? 2 : 0;
    }

    static HashSet<int>[] Neighbours(hkaiNavMesh m) => m.m_faces.Select(f =>
        Enumerable.Range(f.m_startEdgeIndex, f.m_numEdges).Select(e => m.m_edges[e].m_oppositeFace)
            .Where(x => x != uint.MaxValue).Select(x => (int)x).ToHashSet()).ToArray();

    static Vector3 Interior(Vector3[] poly, Random rng)
    {
        int k = 1 + rng.Next(poly.Length - 2);
        float u = rng.NextSingle(), w = rng.NextSingle();
        if (u + w > 1) { u = 1 - u; w = 1 - w; }
        return poly[0] + (poly[k] - poly[0]) * u + (poly[k + 1] - poly[0]) * w;
    }

    /// <summary>The face under p (nearest below within 2 m, by XZ point-in-polygon), searched through the face tree.</summary>
    static int Locate(hkaiNavMesh m, StaticTree.Node[] tree, Vector3 p)
    {
        int best = -1; float bestDy = 2f;
        Visit(0);
        return best;

        void Visit(int i)
        {
            var n = tree[i];
            if (p.X < n.Min.X - 1e-3f || p.X > n.Max.X + 1e-3f || p.Z < n.Min.Z - 1e-3f || p.Z > n.Max.Z + 1e-3f || p.Y < n.Min.Y - 1e-3f || p.Y - 2f > n.Max.Y) return;
            if (n.Leaf)
            {
                var f = m.m_faces[n.Value];
                var poly = Enumerable.Range(f.m_startEdgeIndex, f.m_numEdges).Select(e => NavMesh.V3(m.m_vertices[m.m_edges[e].m_a])).ToArray();
                if (!InsideXZ(poly, p)) return;
                float y = HeightAt(poly, p);
                float dy = p.Y - y;
                // overlapping faces at the same height: lowest face index wins, so the answer doesn't depend on tree order
                if (dy >= -1e-3f && (dy < bestDy - 1e-4f || (dy < bestDy + 1e-4f && n.Value < best))) { bestDy = Math.Min(dy, bestDy); best = n.Value; }
                return;
            }
            Visit(i + 1);
            Visit(i + 2 * n.Value);
        }
    }

    static bool InsideXZ(Vector3[] poly, Vector3 p)
    {
        bool inside = false;
        for (int i = 0, j = poly.Length - 1; i < poly.Length; j = i++)
            if ((poly[i].Z > p.Z) != (poly[j].Z > p.Z) && p.X < (poly[j].X - poly[i].X) * (p.Z - poly[i].Z) / (poly[j].Z - poly[i].Z) + poly[i].X)
                inside = !inside;
        return inside;
    }

    static float HeightAt(Vector3[] poly, Vector3 p)
    {
        var n = Vector3.Cross(poly[1] - poly[0], poly[2] - poly[0]);
        if (MathF.Abs(n.Y) < 1e-6f) return poly.Average(x => x.Y);
        return poly[0].Y - (n.X * (p.X - poly[0].X) + n.Z * (p.Z - poly[0].Z)) / n.Y;
    }

    static Vector3 Centre(hkaiNavMesh m, int f)
    {
        var face = m.m_faces[f];
        var c = Vector3.Zero;
        for (int e = face.m_startEdgeIndex; e < face.m_startEdgeIndex + face.m_numEdges; e++) c += NavMesh.V3(m.m_vertices[m.m_edges[e].m_a]);
        return c / face.m_numEdges;
    }

    /// <summary>Dijkstra over face centres; returns -1 when unreachable.</summary>
    static float ShortestPath(hkaiNavMesh m, HashSet<int>[] nb, int s, int t)
    {
        var dist = new Dictionary<int, float> { [s] = 0 };
        var pq = new PriorityQueue<int, float>();
        pq.Enqueue(s, 0);
        while (pq.TryDequeue(out int f, out float d))
        {
            if (f == t) return d;
            if (d > dist[f]) continue;
            var cf = Centre(m, f);
            foreach (int n in nb[f])
            {
                float nd = d + Vector3.Distance(cf, Centre(m, n));
                if (!dist.TryGetValue(n, out float od) || nd < od) { dist[n] = nd; pq.Enqueue(n, nd); }
            }
        }
        return -1;
    }
}
