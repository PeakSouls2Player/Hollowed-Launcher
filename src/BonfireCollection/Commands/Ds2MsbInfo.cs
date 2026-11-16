using SoulsFormats;

namespace BonfireCollection.Commands;

/// <summary>ds2-msb-info mAA_BB_00_00 [--data DIR]: counts per DS2 MSB (MSB2) section, part transforms off the origin,
/// the MapOffset event, start points and bonfire objects (o00_0100 models).</summary>
public static class Ds2MsbInfo
{
    public static int Run(string[] args)
    {
        string map = args[1], data = Ds2Collision.DefaultData;
        for (int i = 2; i < args.Length; i++) if (args[i] == "--data") data = args[++i];
        var msb = MSB2.Read(Path.Combine(data, "map", map, map + ".msb"));
        Console.WriteLine($"models {msb.Models.GetEntries().Count} ({string.Join(" ", msb.Models.GetEntries().GroupBy(m => m.GetType().Name).Select(g => $"{g.Key}x{g.Count()}"))})");
        Console.WriteLine($"parts {string.Join(" ", msb.Parts.GetEntries().GroupBy(m => m.GetType().Name).Select(g => $"{g.Key}x{g.Count()}"))}");
        Console.WriteLine($"regions {string.Join(" ", msb.Regions.GetEntries().GroupBy(m => m.GetType().Name).Select(g => $"{g.Key}x{g.Count()}"))}");
        Console.WriteLine($"events {string.Join(" ", msb.Events.GetEntries().GroupBy(m => m.GetType().Name).Select(g => $"{g.Key}x{g.Count()}"))}");
        foreach (var e in msb.Events.MapOffsets) Console.WriteLine($"  MapOffset {e.Name} translation {e.Translation}");
        // which maps DS2 loads next to this one, and from which collision (seamless travel)
        foreach (var g in msb.Parts.ConnectCollisions.GroupBy(c => $"m{c.MapID[0]:00}_{c.MapID[1]:00}_{c.MapID[2]:00}_{c.MapID[3]:00}"))
            Console.WriteLine($"  connects to {g.Key} from {string.Join(", ", g.Select(c => c.CollisionName).Distinct())}");
        foreach (var p in msb.Parts.Collisions.Cast<MSB2.Part>().Concat(msb.Parts.MapPieces).Where(p => p.Position.Length() > 1e-3f || p.Rotation.Length() > 1e-3f).Take(8))
            Console.WriteLine($"  placed {p.GetType().Name} {p.Name} model {p.ModelName} pos {p.Position} rot {p.Rotation} scale {p.Scale}");
        Console.WriteLine($"  collisions placed: {msb.Parts.Collisions.Count(p => p.Position.Length() > 1e-3f || p.Rotation.Length() > 1e-3f)} of {msb.Parts.Collisions.Count}; pieces placed: {msb.Parts.MapPieces.Count(p => p.Position.Length() > 1e-3f || p.Rotation.Length() > 1e-3f)} of {msb.Parts.MapPieces.Count}");
        foreach (var o in msb.Parts.Objects.Where(o => o.ModelName == "o00_0100")) Console.WriteLine($"  bonfire {o.Name} pos {o.Position} rot {o.Rotation} instanceParam {o.MapObjectInstanceParamID}");
        foreach (var r in msb.Regions.StartPoints) Console.WriteLine($"  start {r.Name} pos {r.Position} rot {r.Rotation}");
        // which map pieces can ever be seen: a piece draws when its DrawGroups meet the DispGroups of the collision under
        // the player; pieces outside every collision's display groups never show in DS2
        var shown = new uint[4];
        foreach (var c in msb.Parts.Collisions) for (int i = 0; i < 4; i++) shown[i] |= c.DispGroups[i];
        var hidden = msb.Parts.MapPieces.Where(p => !Enumerable.Range(0, 4).Any(i => (p.DrawGroups[i] & shown[i]) != 0)).ToList();
        Console.WriteLine($"  collisions display groups {string.Join(",", shown.Select(x => x.ToString("X8")))}; map pieces never displayed: {hidden.Count} of {msb.Parts.MapPieces.Count}: {string.Join(" ", hidden.Select(p => p.ModelName).Distinct().Take(40))}");
        foreach (string m in args.Skip(2).Where(a => a.StartsWith("m0") || a.StartsWith("m1") || a.StartsWith("m9")))
            Console.WriteLine($"  model {m}: {msb.Parts.MapPieces.Count(p => p.ModelName == m)} parts; first at {msb.Parts.MapPieces.FirstOrDefault(p => p.ModelName == m)?.Position}");
        var c0 = msb.Parts.Collisions.FirstOrDefault();
        if (c0 != null) Console.WriteLine($"  first collision {c0.Name} model {c0.ModelName} draw {string.Join(",", c0.DrawGroups)} disp {string.Join(",", c0.DispGroups)}");
        return 0;
    }
}
