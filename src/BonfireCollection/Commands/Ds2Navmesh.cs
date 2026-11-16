using System.Numerics;
using SoulsFormats;

namespace BonfireCollection.Commands;

/// <summary>
/// ds2-navmesh mAA_BB_00_00 [--data DIR]: DS2 navmesh (map\MAP\MAP.ngp, SoulsFormats NGP) -> the neutral model
/// (data\model\ds2-MAP\navmesh\nNNNN.nav, LNAV v1 as ds1-navmesh writes it), one file per NGP mesh. NGP vertices are
/// map-local: world = local + the MSB2 MapOffset event (EchoesOfLordran NavPath; Majula has none). Neighbours are
/// rebuilt from shared vertex pairs inside each mesh (DS2's Unk06/08/0A are only mostly neighbours); flags 0 (plain
/// floor: DS2's per-face Struct2 values are not decoded). No entity groups (DS2 gates are events, not navmesh data).
/// Check: every link mutual, no degenerate triangles kept.
/// </summary>
public static class Ds2Navmesh
{
    public static int Run(string[] args)
    {
        string map = args[1], data = Ds2Collision.DefaultData;
        for (int i = 2; i < args.Length; i++) if (args[i] == "--data") data = args[++i];
        var ngp = NGP.Read(Path.Combine(data, "map", map, map + ".ngp"));
        // group members (Ds2Group) go into the primary's model, in the primary's frame, as n(k*1000 + mesh); the primary
        // (run first) starts the folder afresh
        var (primary, gk) = Ds2Group.Of(map);
        Vector3 offset = Ds2Group.Delta(map, data);
        string outDir = Path.Combine(Ds1Collision.ModelDir, "ds2-" + primary, "navmesh");
        if (gk == 0 && Directory.Exists(outDir)) Directory.Delete(outDir, true);
        else foreach (string old in Directory.Exists(outDir) ? Directory.GetFiles(outDir, $"n{gk}???.nav") : Array.Empty<string>()) File.Delete(old);
        Directory.CreateDirectory(outDir);
        int total = 0, degenerate = 0, links = 0, bad = 0;
        for (int mi = 0; mi < ngp.Meshes.Count; mi++)
        {
            var m = ngp.Meshes[mi];
            var faces = m.Faces.Where(f => f.V1 != f.V2 && f.V2 != f.V3 && f.V1 != f.V3).ToList();
            degenerate += m.Faces.Count - faces.Count;
            var edge = new Dictionary<(int, int), List<int>>();
            for (int f = 0; f < faces.Count; f++)
                foreach (var (p, q) in Edges(faces[f]))
                {
                    var k = p < q ? (p, q) : (q, p);
                    if (!edge.TryGetValue(k, out var l)) edge[k] = l = new();
                    l.Add(f);
                }
            using var w = new BinaryWriter(File.Create(Path.Combine(outDir, $"n{gk * 1000 + mi:0000}.nav")));
            w.Write("LNAV".ToCharArray()); w.Write(1);
            w.Write(m.Vertices.Count);
            foreach (var v in m.Vertices) { var p = v + offset; w.Write(p.X); w.Write(p.Y); w.Write(p.Z); }
            w.Write(faces.Count);
            for (int f = 0; f < faces.Count; f++)
            {
                var fc = faces[f];
                w.Write((int)fc.V1); w.Write((int)fc.V2); w.Write((int)fc.V3);
                foreach (var (p, q) in Edges(fc))
                {
                    var l = edge[p < q ? (p, q) : (q, p)];
                    int other = l.Count == 2 ? l.First(x => x != f) : -1;   // a shared edge with exactly one neighbour
                    if (other >= 0) links++;
                    if (l.Count > 2) bad++;
                    w.Write(other);
                }
                w.Write(0u);
            }
            w.Write(0);
            total += faces.Count;
        }
        Console.WriteLine($"{map}: {ngp.Meshes.Count} DS2 navmeshes, {total} triangles ({degenerate} degenerate dropped), {links} neighbour links, {bad} non-manifold edges left open, map offset {offset} -> {outDir}");
        return 0;
    }

    static IEnumerable<(int, int)> Edges(NGP.Face f) { yield return (f.V1, f.V2); yield return (f.V2, f.V3); yield return (f.V3, f.V1); }
}
