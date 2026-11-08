using System.Collections.Concurrent;
using System.Globalization;
using System.Numerics;
using DSCollection.Core.Difficulty;
using DSCollection.Core.Model;
using SoulsFormats;

namespace DSCollection.Core.Launch;

/// <summary>
/// Where a bonfire warp lands, so the save can be written to stand there before the game loads it ("warp preload"): the
/// first area load is then already at the bonfire and the boot needs no warp, which costs a second load (DSR 2.9-4.0 s,
/// DS2 6.6-6.8 s on 2026-11-07). docs/research/warp-preload.md.
/// </summary>
/// <param name="SaveId">The bonfire's id as data/difficulty/bonfires.tsv lists it (DSR: object entity + 1000; DS2:
/// MapObjectBonfireParam row).</param>
/// <param name="Area">Map area (m10_02: 10).</param>
/// <param name="Block">Map block (m10_02: 2).</param>
/// <param name="AngleRad">Facing, radians about Y.</param>
public sealed record BonfireSpawn(Game Game, int SaveId, int Area, int Block, float X, float Y, float Z, float AngleRad, int? LastBonfireId = null)
{
    /// <summary>What the save keeps as the last bonfire for this spawn: <see cref="SaveId"/> for DSR and DS2; DS3 keeps the bonfire's
    /// entity id (4002950), while bonfires.tsv lists its BonfireWarpParam row.</summary>
    public int LastBonfire => LastBonfireId ?? SaveId;

    /// <summary>The map as DSR's slot header and DS2's character entry keep it: u32 bytes [0][0][block][area] (m10_02 = 0x0A020000).</summary>
    public uint MapId => (uint)Area << 24 | (uint)Block << 16;

    /// <summary>DS2's Data List summary map: area * 1,000,000 + block * 10,000 (m10_02 = 10020000).</summary>
    public int Ds2SummaryMap => Area * 1_000_000 + Block * 10_000;

    public string MapName => $"m{Area:D2}_{Block:D2}";

    public override string ToString() =>
        $"{Game} {SaveId} at {MapName} ({X.ToString("0.##", CultureInfo.InvariantCulture)}, {Y.ToString("0.##", CultureInfo.InvariantCulture)}, " +
        $"{Z.ToString("0.##", CultureInfo.InvariantCulture)}) facing {AngleRad.ToString("0.###", CultureInfo.InvariantCulture)} rad";
}

/// <summary>
/// Finds a bonfire's spawn point in the player's own game files (nothing of the game's data ships with the launcher).
/// Every lookup either finds exactly one answer or returns null with the reason in <c>why</c>; a null means no preload,
/// and the boot warps in the game as before.
/// </summary>
public static class BonfireSpawns
{
    static readonly ConcurrentDictionary<string, (BonfireSpawn? Spawn, string Why)> Cache = new();
    // The DS2 regulation's bonfire param and the opened GameDataEbl index, kept per file (path + size + time): opening them
    // costs about 0.6 s, a lookup after that a few ms.
    static readonly ConcurrentDictionary<string, byte[]?> Ds2BonfireParams = new();
    static readonly ConcurrentDictionary<string, Ds2GameArchive?> Ds2Archives = new();

    static string Stamp(string path) { var f = new FileInfo(path); return f.Exists ? $"{f.FullName}|{f.Length}|{f.LastWriteTimeUtc.Ticks}" : path; }

    /// <summary>
    /// DSR: the bonfire's id (1022960, Firelink Shrine) is the EntityID of an MSB SpawnPoint event in its map
    /// (m{id/100000}_{id/10000%10}: m10_02), whose SpawnPointName names a region; the region's position and Y rotation are
    /// where the game's warp puts the player (real boot, 2026-11-07). Maps are read from each folder in
    /// <paramref name="roots"/> in order (a mod folder laid out like the install first, then the install folder):
    /// map\MapStudio\&lt;map&gt;_00_00.msb (or .msb.dcx).
    /// </summary>
    public static BonfireSpawn? Dsr(int saveId, IReadOnlyList<string> roots, out string why)
    {
        string key = $"dsr|{saveId}|{string.Join("|", roots)}";
        var hit = Cache.GetOrAdd(key, _ => { var s = DsrUncached(saveId, roots, out string w); return (s, w); });
        why = hit.Why;
        return hit.Spawn;
    }

    static BonfireSpawn? DsrUncached(int saveId, IReadOnlyList<string> roots, out string why)
    {
        if (saveId is < 1_000_000 or > 1_999_999) { why = $"{saveId} is not a DSR bonfire id"; return null; }
        int area = saveId / 100_000, block = saveId / 10_000 % 10;
        string file = $"m{area:D2}_{block:D2}_00_00.msb";
        string? path = roots.SelectMany(r => new[] { Path.Combine(r, "map", "MapStudio", file), Path.Combine(r, "map", "MapStudio", file + ".dcx") })
            .FirstOrDefault(File.Exists);
        if (path == null) { why = $"{file} not found under {string.Join(" or ", roots)}"; return null; }
        try
        {
            var msb = MSB1.Read(path);
            var points = msb.Events.SpawnPoints.Where(p => p.EntityID == saveId).ToList();
            if (points.Count != 1) { why = $"{Path.GetFileName(path)} has {points.Count} SpawnPoint events with entity {saveId}"; return null; }
            var regions = msb.Regions.GetEntries().Where(r => r.Name == points[0].SpawnPointName).Cast<MSB1.Region>().ToList();
            if (regions.Count != 1) { why = $"{Path.GetFileName(path)}: spawn region \"{points[0].SpawnPointName}\" found {regions.Count} times"; return null; }
            var r = regions[0];
            why = $"{Path.GetFileName(path)} SpawnPoint {saveId} -> region {r.Name}";
            return Checked(new BonfireSpawn(Game.Dsr, saveId, area, block, r.Position.X, r.Position.Y, r.Position.Z, Radians(r.Rotation.Y)), ref why);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or EndOfStreamException or NotSupportedException)
        { why = $"{Path.GetFileName(path)} could not be read ({ex.Message})"; return null; }
    }

    /// <summary>How far in front of the bonfire object the game puts the player after a DS2 bonfire warp, facing it. Two real
    /// samples, both exact: Fire Keeper's Dwelling (2650) landed at object - 1.1003 m along its facing (warp, 2026-11-07) and
    /// MP's save at the Far Fire (4650) stood at object - 1.1 m to 3 decimals.</summary>
    public const float Ds2SpawnDistance = 1.1f;

    /// <summary>MapObjectInstanceParam objType of a bonfire (every bonfire row of m10_02 and m10_04; objCtrlId = its id).</summary>
    public const uint Ds2BonfireObjType = 100;

    /// <summary>
    /// DS2 SotFS: MapObjectBonfireParam[id].mapId (10020000) names the map (m10_02_00_00); that map's MapObjectInstanceParam
    /// row with objCtrlId = id and objType 100 is the bonfire object; the MSB object part with that MapObjectInstanceParamID
    /// stands where the bonfire is; the player lands <see cref="Ds2SpawnDistance"/> in front of it, facing it.
    /// Files: the regulation from <paramref name="packDir"/>\title (the Collection's pack) or the Game folder; the param and
    /// the MSB from <paramref name="packDir"/>\gamedata loose files, else GameDataEbl in <paramref name="gameDir"/>.
    /// </summary>
    public static BonfireSpawn? Ds2(int bonfireId, string gameDir, string? packDir, out string why)
    {
        string key = $"ds2|{bonfireId}|{gameDir}|{packDir}";
        var hit = Cache.GetOrAdd(key, _ => { var s = Ds2Uncached(bonfireId, gameDir, packDir, out string w); return (s, w); });
        why = hit.Why;
        return hit.Spawn;
    }

    static BonfireSpawn? Ds2Uncached(int bonfireId, string gameDir, string? packDir, out string why)
    {
        if (bonfireId is <= 0 or > ushort.MaxValue) { why = $"{bonfireId} is not a DS2 bonfire id"; return null; }
        try
        {
            string? reg = new[] { packDir == null ? null : Path.Combine(packDir, "title", "enc_regulation.bnd.dcx"), Path.Combine(gameDir, "enc_regulation.bnd.dcx") }
                .FirstOrDefault(p => p != null && File.Exists(p));
            if (reg == null) { why = $"no enc_regulation.bnd.dcx in {gameDir}"; return null; }
            byte[]? bonfireParam = Ds2BonfireParams.GetOrAdd(Stamp(reg), k => Ds2Regulation.Read(File.ReadAllBytes(reg), out byte[] _).Files
                .FirstOrDefault(f => f.Name.EndsWith("MapObjectBonfireParam.param", StringComparison.OrdinalIgnoreCase))?.Bytes);
            if (bonfireParam == null) { why = "the regulation has no MapObjectBonfireParam"; return null; }
            if (RawParam.Row(bonfireParam, bonfireId) is not { } bonfireRow) { why = $"MapObjectBonfireParam has no row {bonfireId}"; return null; }
            int mapId = BitConverter.ToInt32(bonfireParam, (int)bonfireRow);
            int area = mapId / 1_000_000, block = mapId / 10_000 % 100;
            if (area is < 10 or > 99 || mapId % 10_000 != 0) { why = $"bonfire {bonfireId}'s mapId {mapId} is not a map"; return null; }
            string map = $"m{area:D2}_{block:D2}_00_00";

            Ds2GameArchive? archive = null;
            byte[]? ReadGameData(string path)
            {
                if (packDir != null && Path.Combine(packDir, "gamedata", path.TrimStart('/').Replace('/', Path.DirectorySeparatorChar)) is var loose && File.Exists(loose))
                    return File.ReadAllBytes(loose);
                archive ??= Ds2Archives.GetOrAdd(Stamp(Path.Combine(gameDir, "GameDataEbl.bhd")), _ => Ds2GameArchive.OpenGameData(gameDir));
                return archive?.Read(path);
            }

            byte[]? inst = ReadGameData($"/param/mapobjectinstanceparam_{map}.param");
            if (inst == null) { why = $"mapobjectinstanceparam_{map}.param not found"; return null; }
            var rows = RawParam.Rows(inst).Where(r => BitConverter.ToUInt32(inst, (int)r.Offset) == (uint)bonfireId
                                                      && BitConverter.ToUInt32(inst, (int)r.Offset + 0x14) == Ds2BonfireObjType).ToList();
            if (rows.Count != 1) { why = $"mapobjectinstanceparam_{map} has {rows.Count} bonfire rows for {bonfireId}"; return null; }

            byte[]? msbBytes = ReadGameData($"/map/{map}/{map}.msb");
            if (msbBytes == null) { why = $"{map}.msb not found"; return null; }
            var objects = MSB2.Read(msbBytes).Parts.Objects.Where(o => o.MapObjectInstanceParamID == rows[0].Id).ToList();
            if (objects.Count != 1) { why = $"{map}.msb has {objects.Count} objects with instance {rows[0].Id}"; return null; }
            var o = objects[0];
            float a = Radians(o.Rotation.Y);
            var at = o.Position - Ds2SpawnDistance * new Vector3(MathF.Sin(a), 0, MathF.Cos(a));
            why = $"{map}: bonfire object {o.Name} (instance {rows[0].Id}) at {o.Position} facing {o.Rotation.Y} deg";
            return Checked(new BonfireSpawn(Game.Ds2, bonfireId, area, block, at.X, at.Y, at.Z, a), ref why);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or EndOfStreamException
                                       or NotSupportedException or System.Security.Cryptography.CryptographicException or IndexOutOfRangeException)
        { why = $"DS2 files could not be read ({ex.Message})"; return null; }
    }

    /// <summary>
    /// DS3: the bonfire's entity id (the warp's, 4002950 for Firelink Shrine; <see cref="BonfireBoot.Ds3EntityFromLitFlag"/>)
    /// is the EntityID of an MSB3 SpawnPoint region in its map (m{id/100000}_{id/10000%10}: m40_00); its position and Y
    /// rotation are where the save stood after the game's own warp there (Michael's save: x and z exactly). The map is read
    /// from the me3 packages (<paramref name="packages"/> in load order, the later one wins, as me3 loads them), else from
    /// the Game folder's map archives (Data5, DLC1, DLC2). <paramref name="saveId"/> is the bonfire's bonfires.tsv row.
    /// </summary>
    public static BonfireSpawn? Ds3(int saveId, int entity, string gameDir, IReadOnlyList<string> packages, out string why)
    {
        string key = $"ds3|{saveId}|{entity}|{gameDir}|{string.Join("|", packages)}";
        var hit = Cache.GetOrAdd(key, _ => { var s = Ds3Uncached(saveId, entity, gameDir, packages, out string w); return (s, w); });
        why = hit.Why;
        return hit.Spawn;
    }

    static readonly ConcurrentDictionary<string, IReadOnlyList<Common.Ds3GameArchive>> Ds3MapArchives = new();

    static BonfireSpawn? Ds3Uncached(int saveId, int entity, string gameDir, IReadOnlyList<string> packages, out string why)
    {
        if (entity is < 3_000_000 or > 5_999_999) { why = $"{entity} is not a DS3 bonfire entity"; return null; }
        int area = entity / 100_000, block = entity / 10_000 % 10;
        string file = $"m{area:D2}_{block:D2}_00_00.msb.dcx";
        try
        {
            byte[]? bytes = null;
            string from = "";
            foreach (string p in packages.Reverse())
                if (Path.Combine(p, "map", "mapstudio", file) is var loose && File.Exists(loose)) { bytes = File.ReadAllBytes(loose); from = loose; break; }
            if (bytes == null)
            {
                var archives = Ds3MapArchives.GetOrAdd(Stamp(Path.Combine(gameDir, "Data5.bhd")), _ => Common.Ds3GameArchive.OpenMapArchives(gameDir));
                foreach (var a in archives)
                    if (a.Read($"/map/mapstudio/{file}") is { } b) { bytes = b; from = $"the game's archives (/map/mapstudio/{file})"; break; }
            }
            if (bytes == null) { why = $"{file} not found in the me3 packages or the game's map archives"; return null; }
            var msb = MSB3.Read(bytes);
            var points = msb.Regions.SpawnPoints.Where(r => r.EntityID == entity).ToList();
            if (points.Count != 1) { why = $"{file} ({from}) has {points.Count} SpawnPoint regions with entity {entity}"; return null; }
            var r = points[0];
            why = $"{file} ({from}) SpawnPoint {entity} {r.Name}";
            return Checked(new BonfireSpawn(Game.Ds3, saveId, area, block, r.Position.X, r.Position.Y, r.Position.Z, Radians(r.Rotation.Y), entity), ref why);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or EndOfStreamException or NotSupportedException)
        { why = $"{file} could not be read ({ex.Message})"; return null; }
    }

    static float Radians(float degrees)
    {
        double r = degrees * Math.PI / 180;
        // The game keeps the facing in (-pi, pi].
        while (r > Math.PI) r -= 2 * Math.PI;
        while (r <= -Math.PI) r += 2 * Math.PI;
        return (float)r;
    }

    static BonfireSpawn? Checked(BonfireSpawn s, ref string why)
    {
        if (float.IsFinite(s.X) && float.IsFinite(s.Y) && float.IsFinite(s.Z) && float.IsFinite(s.AngleRad) && MathF.Abs(s.X) < 1e5f && MathF.Abs(s.Y) < 1e5f && MathF.Abs(s.Z) < 1e5f)
            return s;
        why += "; the position is not plausible";
        return null;
    }
}

/// <summary>Row id to row data offset in a little-endian PARAM, without a paramdef (the same header rules SoulsFormats reads).</summary>
internal static class RawParam
{
    public static IEnumerable<(int Id, long Offset)> Rows(byte[] b)
    {
        if (b.Length < 0x40 || b[0x2C] != 0) throw new InvalidDataException("not a little-endian PARAM");
        byte f2d = b[0x2D];
        bool flag01 = (f2d & 0x01) != 0, intOffset = (f2d & 0x02) != 0, longOffset = (f2d & 0x04) != 0;
        int rowCount = BitConverter.ToUInt16(b, 0x0A);
        int start = flag01 && intOffset || longOffset ? 0x40 : 0x30;
        int stride = longOffset ? 24 : 12;
        for (int i = 0; i < rowCount; i++)
        {
            int at = start + i * stride;
            if (at + stride > b.Length) throw new InvalidDataException("PARAM row table runs past the file");
            long offset = longOffset ? BitConverter.ToInt64(b, at + 8) : BitConverter.ToUInt32(b, at + 4);
            if (offset < 0 || offset >= b.Length) throw new InvalidDataException("PARAM row data offset outside the file");
            yield return (BitConverter.ToInt32(b, at), offset);
        }
    }

    public static long? Row(byte[] b, int id) => Rows(b).Where(r => r.Id == id).Select(r => (long?)r.Offset).FirstOrDefault();
}
