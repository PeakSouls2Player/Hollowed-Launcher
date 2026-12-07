using SoulsFormats;

namespace BonfireArena;

/// <summary>survey MSB [--enemies]: players, bonfires, invasion points and (optionally) enemies with positions, to pick arena spots.</summary>
public static class Survey
{
    public static int Run(string[] args)
    {
        var msb = MSB3.Read(args[1]);
        bool enemies = args.Contains("--enemies");
        foreach (var p in msb.Parts.Players) Console.WriteLine($"player\t{p.Name}\t{p.EntityID}\t{V(p.Position)}\t{p.Rotation.Y:F0}");
        foreach (var o in msb.Parts.Objects.Where(o => o.ModelName == "o000400")) Console.WriteLine($"bonfire\t{o.Name}\t{o.EntityID}\t{V(o.Position)}");
        foreach (var r in msb.Regions.InvasionPoints) Console.WriteLine($"invasion\t{r.Name}\t{r.EntityID}\t{V(r.Position)}\t{r.Rotation.Y:F0}");
        if (enemies) foreach (var e in msb.Parts.Enemies) Console.WriteLine($"enemy\t{e.Name}\t{e.ModelName}\t{e.EntityID}\tnpc={e.NPCParamID}\t{V(e.Position)}");
        return 0;
    }
    static string V(System.Numerics.Vector3 v) => $"{v.X:F1},{v.Y:F1},{v.Z:F1}";
}
