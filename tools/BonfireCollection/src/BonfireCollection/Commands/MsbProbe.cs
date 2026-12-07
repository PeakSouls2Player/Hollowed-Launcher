using SoulsFormats;

namespace BonfireCollection.Commands;

/// <summary>msb-probe MSBPATH [ENTITY...]: counts by part/region/event type, and every entry whose entity ID ends in
/// one of the given 4-digit local numbers (default 1950-1999 and 0950-0999: bonfires and their warp points).</summary>
public static class MsbProbe
{
    public static int Run(string[] args)
    {
        var msb = MSB3.Read(args[1]);
        if (args.Length > 3 && args[2] == "--model")   // --model NAME: every part of that model with entity ID and position
        {
            foreach (var p in msb.Parts.GetEntries().Where(p => p.ModelName == args[3]))
                Console.WriteLine($"{p.Name} entity {p.EntityID} pos {p.Position} rot {p.Rotation}" + (p is MSB3.Part.Object o ? $" collision {o.CollisionName}" : "") + (p is MSB3.Part.Enemy e ? $" npc {e.NPCParamID} think {e.ThinkParamID} talk {e.TalkID}" : ""));
            return 0;
        }
        if (args.Length > 2 && args[2] == "--treasures")   // what DS3 treasure events attach to (part type / model) and their fields
        {
            var parts = msb.Parts.GetEntries().ToDictionary(p => p.Name, p => p);
            foreach (var g in msb.Events.Treasures.GroupBy(t => parts.TryGetValue(t.TreasurePartName ?? "", out var p) ? $"{p.GetType().Name} {p.ModelName}" : "none"))
                Console.WriteLine($"{g.Key} x{g.Count()}");
            foreach (var t in msb.Events.Treasures.Take(4))
                Console.WriteLine("  " + string.Join(" ", t.GetType().GetProperties().Where(p => p.PropertyType.IsPrimitive || p.PropertyType == typeof(string)).Select(p => $"{p.Name}={p.GetValue(t)}")));
            return 0;
        }
        var locals = args.Length > 2 ? args.Skip(2).Select(int.Parse).ToHashSet() : Enumerable.Range(950, 50).Concat(Enumerable.Range(1950, 50)).ToHashSet();
        Console.WriteLine("parts: " + string.Join(", ", msb.Parts.GetEntries().GroupBy(p => p.GetType().Name).Select(g => $"{g.Key} x{g.Count()}")));
        Console.WriteLine("regions: " + string.Join(", ", msb.Regions.GetEntries().GroupBy(p => p.GetType().Name).Select(g => $"{g.Key} x{g.Count()}")));
        Console.WriteLine("events: " + string.Join(", ", msb.Events.GetEntries().GroupBy(p => p.GetType().Name).Select(g => $"{g.Key} x{g.Count()}")));
        Console.WriteLine("models: " + string.Join(", ", msb.Models.GetEntries().GroupBy(p => p.GetType().Name).Select(g => $"{g.Key} x{g.Count()}")));
        foreach (var p in msb.Parts.GetEntries().Where(p => p.EntityID > 0 && locals.Contains(p.EntityID % 10000)))
            Console.WriteLine($"part {p.GetType().Name} {p.Name} model {p.ModelName} entity {p.EntityID} pos {p.Position}");
        foreach (var r in msb.Regions.GetEntries().Where(r => r.EntityID > 0 && locals.Contains(r.EntityID % 10000)))
            Console.WriteLine($"region {r.GetType().Name} {r.Name} entity {r.EntityID} pos {r.Position}");
        Console.WriteLine("collision hit filters: " + string.Join(", ", msb.Parts.Collisions.GroupBy(c => c.HitFilterID).Select(g => $"{g.Key} x{g.Count()}")));
        var c0 = msb.Parts.Collisions.FirstOrDefault();
        if (c0 != null) Console.WriteLine($"first collision {c0.Name} model {c0.ModelName} pos {c0.Position} rot {c0.Rotation} draw {string.Join(",", c0.DrawGroups.Take(4))} disp {string.Join(",", c0.DispGroups.Take(4))} unk {c0.UnkHitName} playRegion {c0.PlayRegionID} disableStart {c0.DisableStart}");
        foreach (var e in msb.Parts.Enemies.Where(e => e.TalkID > 0).Take(20)) Console.WriteLine($"  npc {e.Name} model {e.ModelName} npcParam {e.NPCParamID} think {e.ThinkParamID} talk {e.TalkID} charaInit {e.CharaInitID} entity {e.EntityID}");
        foreach (var s in msb.Regions.Sounds.Take(25)) Console.WriteLine($"  sound {s.Name} type {s.SoundType} id {s.SoundID} shape {s.Shape.GetType().Name} pos {s.Position}");
        var player = msb.Parts.Players.FirstOrDefault();
        if (player != null) Console.WriteLine($"first player part {player.Name} entity {player.EntityID} pos {player.Position}");
        return 0;
    }
}
