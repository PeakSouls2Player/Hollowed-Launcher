using SoulsFormats;

namespace BonfireCollection.Commands;

/// <summary>msb-strip IN OUT KIND...: a launch-bisect copy of an MSB3 keeping only the listed part kinds (pieces,
/// collisions, players, enemies, objects) and, with "regions"/"events", those; models no kept part uses are dropped.</summary>
public static class MsbStrip
{
    public static int Run(string[] args)
    {
        var msb = MSB3.Read(args[1]);
        var keep = args.Skip(3).ToHashSet();
        if (!keep.Contains("pieces")) msb.Parts.MapPieces.Clear();
        if (!keep.Contains("collisions")) { msb.Parts.Collisions.Clear(); msb.Parts.ConnectCollisions.Clear(); }
        if (!keep.Contains("players")) msb.Parts.Players.RemoveAll(p => p.EntityID != -1);
        if (!keep.Contains("enemies")) { msb.Parts.Enemies.Clear(); msb.Parts.DummyEnemies.Clear(); }
        if (!keep.Contains("objects")) { msb.Parts.Objects.Clear(); msb.Parts.DummyObjects.Clear(); }
        if (!keep.Contains("regions")) msb.Regions = new MSB3.PointParam();
        if (!keep.Contains("events")) msb.Events = new MSB3.EventParam();
        var collisions = msb.Parts.Collisions.Select(c => c.Name).ToHashSet();
        foreach (var e in msb.Parts.Enemies) if (!collisions.Contains(e.CollisionName)) e.CollisionName = "";
        foreach (var o in msb.Parts.Objects) if (!collisions.Contains(o.CollisionName)) o.CollisionName = "";
        var used = msb.Parts.GetEntries().Select(p => p.ModelName).ToHashSet();
        msb.Models.MapPieces.RemoveAll(m => !used.Contains(m.Name)); msb.Models.Collisions.RemoveAll(m => !used.Contains(m.Name));
        msb.Models.Enemies.RemoveAll(m => !used.Contains(m.Name)); msb.Models.Objects.RemoveAll(m => !used.Contains(m.Name));
        msb.Write(args[2], new DCX.DcxDfltCompressionInfo(DCX.DfltCompressionPreset.DCX_DFLT_10000_44_9));
        Console.WriteLine($"{Path.GetFileName(args[2])}: {msb.Parts.GetEntries().Count} parts, {msb.Models.GetEntries().Count} models, {msb.Regions.GetEntries().Count} regions, {msb.Events.GetEntries().Count} events");
        return 0;
    }
}
