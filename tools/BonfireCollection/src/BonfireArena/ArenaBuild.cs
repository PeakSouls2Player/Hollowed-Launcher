using System.Globalization;
using System.Numerics;
using System.Text.Json;
using SoulsFormats;

namespace BonfireArena;

/// <summary>
/// build DS3DATA OUT [--only ID]: one package per arena in Rules\arenas.tsv, for the arena session's me3 profile:
/// OUT\ID\map\mapstudio\MAP.msb.dcx and OUT\ID\event\MAP.emevd.dcx, plus OUT\arenas.json (the catalogue the launcher reads).
/// MSB: trim maps lose enemies, NPC invaders, treasure, generators and patrols; every arena gets Player parts A/B
/// (entity AAB1990/1991, facing each other), a SpawnPoint region at A + 1000 (bonfire convention, for a warp-in) and an
/// Event box region AAB1995 = bounds. Event script (replaces the map's): leaving the box warps the player to A.
/// Parts/regions added are DeepCopies of the map's own (or the donor map's), so layer/group fields stay vanilla.
/// </summary>
public static class ArenaBuild
{
    public sealed record Arena(string Id, string Name, string Map, string Kind, Vector3 A, Vector3 B, Vector3 Min, Vector3 Max, string Note);

    public static List<Arena> Load()
    {
        var list = new List<Arena>();
        foreach (var line in File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Rules", "arenas.tsv")))
        {
            if (line.Length == 0 || line.StartsWith('#')) continue;
            var c = line.Split('\t');
            float F(int i) => float.Parse(c[i], CultureInfo.InvariantCulture);
            list.Add(new(c[0], c[1], c[2], c[3], new(F(4), F(5), F(6)), new(F(7), F(8), F(9)), new(F(10), F(11), F(12)), new(F(13), F(14), F(15)), c.Length > 16 ? c[16] : ""));
        }
        return list;
    }

    public static int Run(string[] args)
    {
        string data = args[1], outDir = args[2];
        string? only = null;
        for (int i = 3; i < args.Length; i++) if (args[i] == "--only") only = args[++i];
        var donor = MSB3.Read(Path.Combine(data, "map", "mapstudio", "m30_00_00_00.msb.dcx"));
        var catalogue = new List<object>();
        foreach (var a in Load())
        {
            if (only != null && a.Id != only) continue;
            int area = int.Parse(a.Map[1..3]), block = int.Parse(a.Map[4..6]);
            int baseId = area * 100000 + block * 10000;
            int idA = baseId + 1990, idB = baseId + 1991, idBounds = baseId + 1995, idSpawn = baseId + 2990, eventId = 10000000 + baseId + 5990;
            var msb = MSB3.Read(Path.Combine(data, "map", "mapstudio", a.Map + ".msb.dcx"));
            var used = msb.Parts.GetEntries().Select(p => p.EntityID).Concat(msb.Regions.GetEntries().Select(r => r.EntityID)).ToHashSet();
            foreach (var id in new[] { idA, idB, idBounds, idSpawn })
                if (used.Contains(id)) throw new InvalidOperationException($"{a.Id}: entity {id} already used in {a.Map}");
            int removedEnemies = 0, removedEvents = 0;
            if (a.Kind == "trim")
            {
                removedEnemies = msb.Parts.Enemies.Count + msb.Parts.DummyEnemies.Count;
                msb.Parts.Enemies.Clear(); msb.Parts.DummyEnemies.Clear();
                removedEvents = msb.Events.Treasures.Count + msb.Events.Generators.Count + msb.Events.PseudoMultiplayers.Count + msb.Events.PatrolInfo.Count + msb.Events.PlatoonInfo.Count;
                msb.Events.Treasures.Clear(); msb.Events.Generators.Clear(); msb.Events.PseudoMultiplayers.Clear();
                msb.Events.PatrolInfo.Clear(); msb.Events.PlatoonInfo.Clear();
                var enemyModels = msb.Models.Enemies.Where(m => m.Name != "c0000").ToList();
                foreach (var m in enemyModels) msb.Models.Enemies.Remove(m);
            }
            // Player parts: copies of the map's first player (or the donor's), each facing the other.
            var playerTemplate = msb.Parts.Players.FirstOrDefault() ?? donor.Parts.Players[0];
            foreach (var (id, pos, look, tag) in new[] { (idA, a.A, a.B, "9990"), (idB, a.B, a.A, "9991") })
            {
                var p = (MSB3.Part.Player)playerTemplate.DeepCopy();
                p.Name = $"c0000_{tag}"; p.EntityID = id; p.Position = pos; p.Rotation = new(0, Yaw(pos, look), 0);
                msb.Parts.Players.Add(p);
            }
            if (!msb.Models.Players.Any(m => m.Name == "c0000")) msb.Models.Players.Add((MSB3.Model.Player)donor.Models.Players.First(m => m.Name == "c0000").DeepCopy());
            // Spawn point at A + 1000 (bonfire convention) and the bounds box.
            var sp = (MSB3.Region.SpawnPoint)(msb.Regions.SpawnPoints.FirstOrDefault() ?? donor.Regions.SpawnPoints[0]).DeepCopy();
            sp.Name = "arena spawn A"; sp.EntityID = idSpawn; sp.Position = a.A; sp.Rotation = new(0, Yaw(a.A, a.B), 0);
            msb.Regions.SpawnPoints.Add(sp);
            var boxTemplate = msb.Regions.Events.FirstOrDefault(r => r.Shape is MSB.Shape.Box) ?? donor.Regions.Events.First(r => r.Shape is MSB.Shape.Box);
            var bounds = (MSB3.Region.Event)boxTemplate.DeepCopy();
            var size = a.Max - a.Min;
            bounds.Name = "arena bounds"; bounds.EntityID = idBounds; bounds.Rotation = Vector3.Zero;
            // Box regions are anchored at the bottom centre (height grows up from Position.Y).
            bounds.Position = new((a.Min.X + a.Max.X) / 2, a.Min.Y, (a.Min.Z + a.Max.Z) / 2);
            bounds.Shape = new MSB.Shape.Box(size.X, size.Z, size.Y);
            msb.Regions.Events.Add(bounds);
            var mapOut = Path.Combine(outDir, a.Id, "map", "mapstudio");
            Directory.CreateDirectory(mapOut);
            msb.Write(Path.Combine(mapOut, a.Map + ".msb.dcx"), new DCX.DcxDfltCompressionInfo(DCX.DfltCompressionPreset.DCX_DFLT_10000_44_9));
            // Event script.
            var evOut = Path.Combine(outDir, a.Id, "event");
            Directory.CreateDirectory(evOut);
            WriteEvents(Path.Combine(evOut, a.Map + ".emevd.dcx"), Path.Combine(data, "event", a.Map + ".emevd.dcx"), (byte)area, (byte)block, eventId, idA, idBounds);
            // Read back.
            var check = MSB3.Read(Path.Combine(mapOut, a.Map + ".msb.dcx"));
            if (check.Parts.Players.Count(p => p.EntityID == idA || p.EntityID == idB) != 2 || !check.Regions.Events.Any(r => r.EntityID == idBounds))
                throw new InvalidOperationException($"{a.Id}: read-back check failed");
            Console.WriteLine($"{a.Id}: {a.Map} ({a.Kind}) players {idA}/{idB}, spawn {idSpawn}, bounds {idBounds} {size.X:F0}x{size.Z:F0}x{size.Y:F0} m, event {eventId}; removed {removedEnemies} enemies, {removedEvents} item/generator events; A-B {Vector3.Distance(a.A, a.B):F1} m");
            catalogue.Add(new
            {
                id = a.Id, name = a.Name, map = a.Map, kind = a.Kind, package = a.Id,
                spawnA = new { entity = idA, x = a.A.X, y = a.A.Y, z = a.A.Z, yaw = Yaw(a.A, a.B) },
                spawnB = new { entity = idB, x = a.B.X, y = a.B.Y, z = a.B.Z, yaw = Yaw(a.B, a.A) },
                spawnPoint = idSpawn, bounds = new { entity = idBounds, min = new[] { a.Min.X, a.Min.Y, a.Min.Z }, max = new[] { a.Max.X, a.Max.Y, a.Max.Z } },
                outOfBoundsEvent = eventId, note = a.Note,
            });
        }
        File.WriteAllText(Path.Combine(outDir, "arenas.json"), JsonSerializer.Serialize(catalogue, new JsonSerializerOptions { WriteIndented = true }));
        return 0;
    }

    /// <summary>DS3 yaw in degrees for a part at FROM facing TO: yaw 0 faces -Z, forward = (-sin, -cos) (checked on the
    /// Undead Match duel points, which face the arena centre).</summary>
    public static float Yaw(Vector3 from, Vector3 to)
    {
        float dx = to.X - from.X, dz = to.Z - from.Z;
        return MathF.Round(MathF.Atan2(-dx, -dz) * 180 / MathF.PI, 2);
    }

    static void WriteEvents(string path, string vanillaPath, byte area, byte block, int eventId, int spawnA, int bounds)
    {
        var vanilla = EMEVD.Read(vanillaPath);
        var e = new EMEVD(EMEVD.Game.DarkSouls3) { Format = vanilla.Format };
        var ctor = new EMEVD.Event(0, EMEVD.Event.RestBehaviorType.Default);
        ctor.Instructions.Add(new EMEVD.Instruction(2000, 0, Args(w => { w.WriteInt32(0); w.WriteUInt32((uint)eventId); w.WriteUInt32(0); })));
        e.Events.Add(ctor);
        var ev = new EMEVD.Event(eventId, EMEVD.Event.RestBehaviorType.Default);
        // IF In/Outside Area (MAIN, outside, player 10000, bounds, 1)
        ev.Instructions.Add(new EMEVD.Instruction(3, 2, Args(w => { w.WriteSByte(0); w.WriteByte(0); w.WritePattern(2, 0); w.WriteInt32(10000); w.WriteInt32(bounds); w.WriteInt32(1); })));
        // Warp Player (area, block, spawn A)
        ev.Instructions.Add(new EMEVD.Instruction(2003, 14, Args(w => { w.WriteByte(area); w.WriteByte(block); w.WritePattern(2, 0); w.WriteInt32(spawnA); })));
        // WAIT 3 s, then END (Restart) so the check runs again.
        ev.Instructions.Add(new EMEVD.Instruction(1001, 0, Args(w => w.WriteSingle(3f))));
        ev.Instructions.Add(new EMEVD.Instruction(1000, 4, Args(w => { w.WriteByte(1); w.WritePattern(3, 0); })));
        e.Events.Add(ev);
        e.Write(path, new DCX.DcxDfltCompressionInfo(DCX.DfltCompressionPreset.DCX_DFLT_10000_44_9));
        var back = EMEVD.Read(path);
        if (back.Events.Count != 2 || back.Events[1].Instructions.Count != 4) throw new InvalidOperationException("emevd read-back failed");
    }

    static byte[] Args(Action<BinaryWriterEx> write)
    {
        var w = new BinaryWriterEx(false);
        write(w);
        return w.FinishBytes();
    }
}
