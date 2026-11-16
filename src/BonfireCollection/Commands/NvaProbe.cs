using System.Numerics;
using SoulsFormats;

namespace BonfireCollection.Commands;

/// <summary>nva-probe MAP: tests hypotheses about a vanilla DS3 NVA against the map's navmeshes (nav-dump output).</summary>
public static class NvaProbe
{
    sealed class Nav
    {
        public List<Vector3> V = new();
        public List<(int Start, int Count, int Cluster)> F = new();
        public List<(int A, int B, uint Opp, uint OppFace, byte Flags)> E = new();
        public List<(uint This, uint Opp, List<(int F, int E, int OF, int OE)> C)> S = new();
    }

    static Nav Load(string path)
    {
        using var r = new BinaryReader(File.OpenRead(path));
        var n = new Nav();
        int nv = r.ReadInt32(); for (int i = 0; i < nv; i++) n.V.Add(new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle()));
        int nf = r.ReadInt32(); for (int i = 0; i < nf; i++) n.F.Add((r.ReadInt32(), r.ReadUInt16(), r.ReadInt16()));
        int ne = r.ReadInt32(); for (int i = 0; i < ne; i++) n.E.Add((r.ReadInt32(), r.ReadInt32(), r.ReadUInt32(), r.ReadUInt32(), r.ReadByte()));
        int ns = r.ReadInt32();
        for (int i = 0; i < ns; i++)
        {
            uint t = r.ReadUInt32(), o = r.ReadUInt32(); int c = r.ReadInt32();
            var list = new List<(int, int, int, int)>();
            for (int k = 0; k < c; k++) list.Add((r.ReadInt32(), r.ReadInt32(), r.ReadInt32(), r.ReadInt32()));
            n.S.Add((t, o, list));
        }
        return n;
    }

    public static int Run(string[] args)
    {
        string map = args[1];
        var nva = NVA.Read(Path.Combine(Program.DataDir, "map", map, $"{map}.nva.dcx"));
        var navs = Directory.GetFiles(Path.Combine(Program.DataDir, "survey", "nav", map), "*.lnv3")
            .ToDictionary(p => int.Parse(Path.GetFileNameWithoutExtension(p).Split('_')[^1]), Load);

        int up = 0, dn = 0;
        foreach (var m in navs.Values)
            foreach (var fc in m.F)
            {
                var nrm = Vector3.Zero;
                for (int k = 0; k < fc.Count; k++) { var e = m.E[fc.Start + k]; nrm += Vector3.Cross(m.V[e.A], m.V[e.B]); }
                if (nrm.Y >= 0) up++; else dn++;
            }
        Console.WriteLine($"vanilla face winding: normal up {up}, down {dn}");
        int vc = 0, off = 0, running = 0;
        foreach (var n in nva.Navmeshes)
        {
            if (navs.TryGetValue(n.ModelID, out var m) && m.V.Count == n.VertexCount) vc++;
            if (n.Unk38 == running) off++;
            running += n.VertexCount;
        }
        Console.WriteLine($"navmeshes {nva.Navmeshes.Count} (files {navs.Count}): VertexCount == mesh vertices {vc}; Unk38 == running offset {off}; sum {running} vs entries1 {nva.Entries1.Count}");

        var n0 = nva.Navmeshes.First(n => n.VertexCount > 0 && n.NameReferenceIDs.Count > 0);
        var m0 = navs[n0.ModelID];
        var e1 = nva.Entries1.Skip(n0.Unk38).Take(n0.VertexCount).Select(e => e.Unk00).ToList();
        Console.WriteLine($"entries1 of {n0.NameID}: {string.Join(" ", e1.Take(30))}");
        Console.WriteLine($"entries1 overall: min {nva.Entries1.Min(e => e.Unk00)} max {nva.Entries1.Max(e => e.Unk00)} distinct {nva.Entries1.Select(e => e.Unk00).Distinct().Count()}");
        // candidates: faces using the vertex, edges from it, boundary edges at it, cluster of first face using it
        var facesUsing = new int[m0.V.Count]; var boundaryAt = new int[m0.V.Count]; var clusterOf = Enumerable.Repeat(-1, m0.V.Count).ToArray();
        for (int f = 0; f < m0.F.Count; f++)
            for (int k = 0; k < m0.F[f].Count; k++)
            {
                var e = m0.E[m0.F[f].Start + k];
                facesUsing[e.A]++;
                if (e.Opp == uint.MaxValue) boundaryAt[e.A]++;
                if (clusterOf[e.A] < 0) clusterOf[e.A] = m0.F[f].Cluster;
            }
        Console.WriteLine($"faces using vertex: {string.Join(" ", facesUsing.Take(30))}");
        Console.WriteLine($"boundary edges at vertex: {string.Join(" ", boundaryAt.Take(30))}");
        Console.WriteLine($"cluster of vertex: {string.Join(" ", clusterOf.Take(30))}");

        // connectors vs streaming sets
        foreach (var c in nva.Connectors.Where(c => c.Points.Count > 0).Take(3))
        {
            var mainNav = nva.Navmeshes.First(x => x.NameID == c.MainNameID); var tgtNav = nva.Navmeshes.First(x => x.NameID == c.TargetNameID);
            var mm = navs[mainNav.ModelID]; var tm = navs[tgtNav.ModelID];
            Console.WriteLine($"connector {c.MainNameID}->{c.TargetNameID}: main V{mm.V.Count} F{mm.F.Count} E{mm.E.Count}, target V{tm.V.Count} F{tm.F.Count} E{tm.E.Count}; conditions {string.Join(" ", c.Conditions.Select(x => $"({x.Condition1},{x.Condition2})"))}");
            foreach (var p in c.Points) Console.WriteLine($"   point ({p.Unk00},{p.Unk04},{p.Unk08},{p.Unk0C})");
            foreach (var s in mm.S) Console.WriteLine($"   main set {s.This:x}->{s.Opp:x}: {s.C.Count} connections, e.g. {string.Join(" ", s.C.Take(3))}");
        }
        // every connector point: is (mainFace, mainEdge, targetFace, targetEdge) a pair of coincident boundary edges?
        int pts = 0, ok = 0, edgeInFace = 0; var condStats = new List<string>();
        foreach (var c in nva.Connectors)
        {
            var mainNav = nva.Navmeshes.FirstOrDefault(x => x.NameID == c.MainNameID); var tgtNav = nva.Navmeshes.FirstOrDefault(x => x.NameID == c.TargetNameID);
            if (mainNav == null || tgtNav == null || !navs.ContainsKey(mainNav.ModelID) || !navs.ContainsKey(tgtNav.ModelID)) continue;
            var mm = navs[mainNav.ModelID]; var tm = navs[tgtNav.ModelID];
            int shared = 0;
            foreach (var me in mm.E.Where(e => e.Opp == uint.MaxValue))
                foreach (var te in tm.E.Where(e => e.Opp == uint.MaxValue))
                    if (Vector3.Distance(mm.V[me.A], tm.V[te.B]) < 0.05f && Vector3.Distance(mm.V[me.B], tm.V[te.A]) < 0.05f) shared++;
            if (condStats.Count < 25) condStats.Add($"pts {c.Points.Count} cond [{string.Join(" ", c.Conditions.Select(x => $"{x.Condition1},{x.Condition2}"))}] sharedEdges {shared}");
            foreach (var p in c.Points)
            {
                pts++;
                bool inFace = p.Unk04 >= mm.F[p.Unk00].Start && p.Unk04 < mm.F[p.Unk00].Start + mm.F[p.Unk00].Count && p.Unk0C >= tm.F[p.Unk08].Start && p.Unk0C < tm.F[p.Unk08].Start + tm.F[p.Unk08].Count;
                if (inFace) edgeInFace++;
                var me = mm.E[p.Unk04]; var te = tm.E[p.Unk0C];
                if (Vector3.Distance(mm.V[me.A], tm.V[te.B]) < 0.05f && Vector3.Distance(mm.V[me.B], tm.V[te.A]) < 0.05f) ok++;
            }
        }
        Console.WriteLine($"connector points {pts}: edge belongs to the face {edgeInFace}; edges coincide (reversed) {ok}");
        foreach (var s in condStats) Console.WriteLine("  " + s);
        // map nodes vs connector edges
        var allNodes = nva.Navmeshes.SelectMany(n => n.MapNodes.Select(mn => (Nav: n, Node: mn))).ToList();
        Console.WriteLine($"map nodes {allNodes.Count}; Section0Index range {allNodes.Min(x => x.Node.Section0Index)}..{allNodes.Max(x => x.Node.Section0Index)}, MainID range {allNodes.Min(x => x.Node.MainID)}..{allNodes.Max(x => x.Node.MainID)}");
        foreach (var name in new[] { 300000100, 300000101, 300000200 })
        {
            var n = nva.Navmeshes.First(x => x.NameID == name);
            for (int i = 0; i < n.MapNodes.Count; i++)
            {
                var mn = n.MapNodes[i];
                Console.WriteLine($"  {name} node {i}: pos {mn.Position} s0 {mn.Section0Index} main {mn.MainID} sib [{string.Join(",", mn.SiblingDistances.Select(d => d.ToString("F1")))}] unk14 {mn.Unk14}");
            }
            foreach (var con in nva.Connectors.Where(x => x.MainNameID == name))
            {
                var tn = nva.Navmeshes.First(x => x.NameID == con.TargetNameID);
                var mm = navs[n.ModelID];
                string mids = string.Join(" ", con.Points.Take(3).Select(p => { var e = mm.E[p.Unk04]; return ((mm.V[e.A] + mm.V[e.B]) / 2).ToString("F1"); }));
                Console.WriteLine($"    -> {con.TargetNameID} cond [{string.Join(" ", con.Conditions.Select(x => $"{x.Condition1},{x.Condition2}"))}] edge mids {mids}; target nodes {tn.MapNodes.Count}");
            }
        }
        foreach (var e in nva.Entries2.Take(3)) Console.WriteLine($"entry2 {e.Unk00}: {string.Join(" ", e.References.Select(r => $"{r.UnkIndex}:{r.NameID}"))} unk08 {e.Unk08}");
        foreach (var e in nva.Entries7) Console.WriteLine($"entry7 {e.Position} {e.NameID} {e.Unk18:x}");
        return 0;
    }
}
