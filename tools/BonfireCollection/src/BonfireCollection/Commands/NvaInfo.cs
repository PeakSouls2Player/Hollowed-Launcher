using SoulsFormats;
namespace BonfireCollection.Commands;
/// <summary>nva-info MAP: summary of a vanilla DS3 map's NVA (navmesh list, connectors, other sections).</summary>
public static class NvaInfo
{
    public static int Run(string[] args)
    {
        string map = args[1];
        var nva = NVA.Read(Path.Combine(Program.DataDir, "map", map, $"{map}.nva.dcx"));
        Console.WriteLine($"{map}: version {nva.Version}; navmeshes {nva.Navmeshes.Count}, entries1 {nva.Entries1.Count}, entries2 {nva.Entries2.Count}, connectors {nva.Connectors.Count}, entries7 {nva.Entries7.Count}");
        foreach (var n in nva.Navmeshes.Take(4))
            Console.WriteLine($"  nav name {n.NameID} model {n.ModelID} pos {n.Position} rot {n.Rotation} verts {n.VertexCount} refs [{string.Join(",", n.NameReferenceIDs)}] mapnodes {n.MapNodes.Count} unk38 {n.Unk38} unk4C {n.Unk4C}");
        foreach (var c in nva.Connectors.Take(3))
            Console.WriteLine($"  connector {c.MainNameID} -> {c.TargetNameID}: points {c.Points.Count} [{string.Join(" ", c.Points.Take(3).Select(p => $"({p.Unk00},{p.Unk04},{p.Unk08},{p.Unk0C})"))}] conditions {c.Conditions.Count}");
        foreach (var e in nva.Entries2.Take(2)) Console.WriteLine($"  entry2 unk00 {e.Unk00} refs {e.References.Count} unk08 {e.Unk08}");
        foreach (var e in nva.Entries7.Take(2)) Console.WriteLine($"  entry7 pos {e.Position} name {e.NameID} unk18 {e.Unk18}");
        int nodes = nva.Navmeshes.Sum(n => n.MapNodes.Count);
        Console.WriteLine($"  map nodes total {nodes}; navmeshes with nodes {nva.Navmeshes.Count(n => n.MapNodes.Count > 0)}");
        return 0;
    }
}
