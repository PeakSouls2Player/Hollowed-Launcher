using System.Numerics;

namespace BonfireCollection.Commands;

/// <summary>
/// nav-reach ds2-MAP X Y Z: can you walk from (X, Y, Z) to every merged area? All member navmeshes (n{k}xxx.nav) are
/// welded by vertex position (5 cm) into one graph, faces linked through shared edges (within a mesh and across meshes
/// and maps), and walked from the face under the start point. Prints per member how much of its walkable surface is
/// reachable, and the edges where a reachable surface ends next to another member's surface within 1 m (a likely gap
/// to bridge). An area at 0% can't be walked into from the start.
/// </summary>
public static class NavReach
{
    public static int Run(string[] args)
    {
        string dir = Path.Combine(Ds1Collision.ModelDir, args[1], "navmesh");
        var start = new Vector3(float.Parse(args[2]), float.Parse(args[3]), float.Parse(args[4]));
        var verts = new List<Vector3>(); var key = new Dictionary<(int, int, int), int>();
        int V(Vector3 p) { var k = ((int)MathF.Round(p.X * 20), (int)MathF.Round(p.Y * 20), (int)MathF.Round(p.Z * 20)); if (!key.TryGetValue(k, out int i)) { i = verts.Count; verts.Add(p); key[k] = i; } return i; }
        var faces = new List<(int A, int B, int C, int Member)>();
        foreach (string nav in Directory.GetFiles(dir, "n*.nav"))
        {
            int member = int.Parse(Path.GetFileNameWithoutExtension(nav)[1..]) / 1000;
            using var r = new BinaryReader(File.OpenRead(nav));
            r.ReadBytes(8);
            var local = new int[r.ReadInt32()];
            for (int i = 0; i < local.Length; i++) local[i] = V(new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle()));
            int n = r.ReadInt32();
            for (int f = 0; f < n; f++) { faces.Add((local[r.ReadInt32()], local[r.ReadInt32()], local[r.ReadInt32()], member)); r.ReadBytes(16); }
        }
        var edges = new Dictionary<(int, int), List<int>>();
        for (int f = 0; f < faces.Count; f++)
            foreach (var (p, q) in new[] { (faces[f].A, faces[f].B), (faces[f].B, faces[f].C), (faces[f].C, faces[f].A) })
            {
                var e = p < q ? (p, q) : (q, p);
                if (!edges.TryGetValue(e, out var l)) edges[e] = l = new();
                l.Add(f);
            }
        // DS2 keeps one navmesh per map: maps join where their open edges meet (within 1 m, 0.6 m in height), not by
        // shared vertices. Those seams become links too; each is checked on the collision floor (every 0.25 m along the
        // step from one edge to the other), so a link means the player can walk across.
        var probe = new Lordran.Tools.Build.Maps.FloorProbe(Directory.GetFiles(Path.Combine(Ds1Collision.ModelDir, args[1], "collision", "h"), "*.tri")
            .SelectMany(fp => BonfireCollection.Model.TriFile.Read(fp).Select(t => new Lordran.Tools.Build.Maps.FloorProbe.Tri(t.A, t.B, t.C, ""))));
        bool Walkable(Vector3 a, Vector3 b)
        {
            int steps = Math.Max(1, (int)(Vector3.Distance(a, b) / 0.25f));
            for (int s = 0; s <= steps; s++) { var p = Vector3.Lerp(a, b, s / (float)steps); if (!probe.Down(p.X, p.Z).Any(h => MathF.Abs(h.Y - p.Y) < 0.6f)) return false; }
            return true;
        }
        var openEdges = edges.Where(e => e.Value.Count == 1).Select(e => (Mid: (verts[e.Key.Item1] + verts[e.Key.Item2]) / 2, Face: e.Value[0])).ToList();
        var grid = openEdges.GroupBy(o => ((int)MathF.Floor(o.Mid.X), (int)MathF.Floor(o.Mid.Z))).ToDictionary(g => g.Key, g => g.ToList());
        var seams = new Dictionary<int, List<int>>();
        int seamCount = 0, blocked = 0;
        foreach (var o in openEdges)
        {
            int cx = (int)MathF.Floor(o.Mid.X), cz = (int)MathF.Floor(o.Mid.Z);
            for (int dx = -1; dx <= 1; dx++) for (int dz = -1; dz <= 1; dz++)
                if (grid.TryGetValue((cx + dx, cz + dz), out var cell))
                    foreach (var p in cell)
                    {
                        if (faces[p.Face].Member == faces[o.Face].Member || Vector3.Distance(p.Mid, o.Mid) > 1f || MathF.Abs(p.Mid.Y - o.Mid.Y) > 0.6f) continue;
                        if (!Walkable(o.Mid, p.Mid)) { blocked++; continue; }
                        if (!seams.TryGetValue(o.Face, out var l)) seams[o.Face] = l = new();
                        l.Add(p.Face); seamCount++;
                    }
        }
        Console.WriteLine($"{seamCount / 2} walkable seams between maps ({blocked / 2} near-misses with no floor between)");
        // start face: the nearest face centre below/around the start point
        Vector3 Centre(int f) => (verts[faces[f].A] + verts[faces[f].B] + verts[faces[f].C]) / 3;
        int first = Enumerable.Range(0, faces.Count).OrderBy(f => Vector3.DistanceSquared(Centre(f), start)).First();
        var seen = new bool[faces.Count]; var queue = new Queue<int>(); queue.Enqueue(first); seen[first] = true;
        while (queue.Count > 0)
        {
            int f = queue.Dequeue();
            foreach (var (p, q) in new[] { (faces[f].A, faces[f].B), (faces[f].B, faces[f].C), (faces[f].C, faces[f].A) })
                foreach (int g in edges[p < q ? (p, q) : (q, p)]) if (!seen[g]) { seen[g] = true; queue.Enqueue(g); }
            if (seams.TryGetValue(f, out var across)) foreach (int g in across) if (!seen[g]) { seen[g] = true; queue.Enqueue(g); }
        }
        foreach (var g in faces.Select((f, i) => (f.Member, i)).GroupBy(x => x.Member).OrderBy(g => g.Key))
            Console.WriteLine($"member {g.Key}: {g.Count(x => seen[x.i])}/{g.Count()} faces reachable from the start ({100.0 * g.Count(x => seen[x.i]) / g.Count():0.0}%)");
        // near misses: open edges of reachable faces within 1 m of an unreached face of another member
        var open = edges.Where(e => e.Value.Count == 1 && seen[e.Value[0]]).Select(e => (verts[e.Key.Item1] + verts[e.Key.Item2]) / 2).ToList();
        var unreached = Enumerable.Range(0, faces.Count).Where(f => !seen[f]).Select(f => (Centre(f), faces[f].Member)).ToList();
        int gaps = 0;
        foreach (var m in open)
        {
            var hit = unreached.FirstOrDefault(u => Vector3.Distance(u.Item1, m) < 1.5f);
            if (hit.Item1 != default && gaps++ < 15) Console.WriteLine($"  gap near {m:0.0} -> member {hit.Member}");
        }
        Console.WriteLine($"{gaps} gap points between reachable and unreached walkable surface");
        return 0;
    }
}
