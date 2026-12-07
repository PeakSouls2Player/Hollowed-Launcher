using SoulsFormats;
namespace BonfireCollection.Commands;
/// <summary>ds1-msb-info MAP: counts per DS1 MSB section and the navmesh / collision part transforms.</summary>
public static class Ds1MsbInfo
{
    public static int Run(string[] args)
    {
        var msb = MSB1.Read(Path.Combine(Ds1Collision.DsrMap, "MapStudio", args[1] + ".msb"));
        Console.WriteLine($"models {msb.Models.GetEntries().Count}; parts: mapPieces {msb.Parts.MapPieces.Count} objects {msb.Parts.Objects.Count} enemies {msb.Parts.Enemies.Count} players {msb.Parts.Players.Count} collisions {msb.Parts.Collisions.Count} navmeshes {msb.Parts.Navmeshes.Count} dummyObjects {msb.Parts.DummyObjects.Count} dummyEnemies {msb.Parts.DummyEnemies.Count} connectCollisions {msb.Parts.ConnectCollisions.Count}; regions {msb.Regions.GetEntries().Count}; events {msb.Events.GetEntries().Count}");
        foreach (var n in msb.Parts.Navmeshes.Take(5)) Console.WriteLine($"  nav {n.Name} model {n.ModelName} pos {n.Position} rot {n.Rotation} entity {n.EntityID}");
        foreach (var p in msb.Parts.Collisions.Cast<MSB1.Part>().Concat(msb.Parts.Navmeshes).Where(n => n.Position.Length() > 1e-3f || n.Rotation.Length() > 1e-3f))
            Console.WriteLine($"  placed {p.GetType().Name} {p.Name} model {p.ModelName} pos {p.Position} rot {p.Rotation}");
        Console.WriteLine($"  navmesh parts not at origin:{msb.Parts.Navmeshes.Count(n => n.Position != System.Numerics.Vector3.Zero || n.Rotation != System.Numerics.Vector3.Zero)}; collisions not at origin: {msb.Parts.Collisions.Count(n => n.Position != System.Numerics.Vector3.Zero || n.Rotation != System.Numerics.Vector3.Zero)}; map pieces not at origin: {msb.Parts.MapPieces.Count(n => n.Position != System.Numerics.Vector3.Zero || n.Rotation != System.Numerics.Vector3.Zero)}");
        foreach (var o in msb.Parts.Objects.Where(o => o.ModelName == "o0200")) Console.WriteLine($"  bonfire {o.Name} entity {o.EntityID} pos {o.Position}");
        foreach (var p in msb.Parts.Players) Console.WriteLine($"  player {p.Name} entity {p.EntityID} pos {p.Position}");
        Console.WriteLine("object models: " + string.Join(" ", msb.Parts.Objects.GroupBy(o => o.ModelName).OrderBy(g => g.Key).Select(g => $"{g.Key}x{g.Count()}")));
        Console.WriteLine("region kinds: " + string.Join(" ", msb.Regions.GetEntries().GroupBy(r => r.GetType().Name).Select(g => $"{g.Key}x{g.Count()}")));
        Console.WriteLine("event kinds: " + string.Join(" ", msb.Events.GetEntries().GroupBy(r => r.GetType().Name).Select(g => $"{g.Key}x{g.Count()}")));
        return 0;
    }
}
