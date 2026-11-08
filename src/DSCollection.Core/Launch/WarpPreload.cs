using System.Globalization;
using DSCollection.Core.Common;
using DSCollection.Core.Model;

namespace DSCollection.Core.Launch;

/// <summary>
/// Where a bonfire warp lands, so the save can be written to stand there before the game loads it ("warp preload"): the
/// first area load is then already at the bonfire and the boot needs no warp, which costs DSR a second load (2.9-4.0 s on
/// 2026-11-07). docs/research/warp-preload.md.
/// </summary>
/// <param name="SaveId">The id the save keeps as the last bonfire (data/difficulty/bonfires.tsv; DSR: object entity + 1000).</param>
/// <param name="Area">Map area (m10_02: 10).</param>
/// <param name="Block">Map block (m10_02: 2).</param>
/// <param name="AngleRad">Facing, radians about Y, as the save keeps it.</param>
public sealed record BonfireSpawn(Game Game, int SaveId, int Area, int Block, float X, float Y, float Z, float AngleRad)
{
    /// <summary>The map as DSR's slot header keeps it: u32 [0][0][block][area].</summary>
    public uint DsrMapId => (uint)Area << 24 | (uint)Block << 16;

    public string MapName => $"m{Area:D2}_{Block:D2}";

    public override string ToString() =>
        $"{Game} {SaveId} at {MapName} ({X.ToString("0.##", CultureInfo.InvariantCulture)}, {Y.ToString("0.##", CultureInfo.InvariantCulture)}, " +
        $"{Z.ToString("0.##", CultureInfo.InvariantCulture)}) facing {AngleRad.ToString("0.###", CultureInfo.InvariantCulture)} rad";
}

/// <summary>The spawn table (data/travel/dsr-spawns.tsv). Only DSR has one so far.</summary>
public static class BonfireSpawns
{
    public const string DsrRelativePath = "data/travel/dsr-spawns.tsv";

    static readonly Lazy<IReadOnlyDictionary<int, BonfireSpawn>> Dsr = new(() =>
        RepoPaths.FindUp(DsrRelativePath, RepoPaths.Kind.File) is { } path
            ? Parse(Game.Dsr, File.ReadAllLines(path))
            : new Dictionary<int, BonfireSpawn>());

    /// <summary>The spawn of a bonfire by the id bonfires.tsv lists, or null when the game or the bonfire has none.</summary>
    public static BonfireSpawn? Of(Game game, int saveId) =>
        game == Game.Dsr && Dsr.Value.TryGetValue(saveId, out var s) ? s : null;

    /// <summary>Reads a spawn table: comment lines (#), a header, then bonfire, map (mAA_BB), x, y, z, angle_deg.</summary>
    public static IReadOnlyDictionary<int, BonfireSpawn> Parse(Game game, IEnumerable<string> lines)
    {
        var map = new Dictionary<int, BonfireSpawn>();
        bool header = false;
        foreach (var raw in lines)
        {
            string line = raw.TrimEnd('\r');
            if (line.Length == 0 || line.StartsWith('#')) continue;
            if (!header) { header = true; continue; }
            var f = line.Split('\t');
            if (f.Length < 6) throw new InvalidDataException($"spawn table row has {f.Length} fields, not 6: {line}");
            int id = int.Parse(f[0], CultureInfo.InvariantCulture);
            if (f[1].Length != 6 || f[1][0] != 'm' || f[1][3] != '_')
                throw new InvalidDataException($"spawn table map '{f[1]}' is not mAA_BB");
            int area = int.Parse(f[1].AsSpan(1, 2), CultureInfo.InvariantCulture), block = int.Parse(f[1].AsSpan(4, 2), CultureInfo.InvariantCulture);
            float F(int i) => float.Parse(f[i], NumberStyles.Float, CultureInfo.InvariantCulture);
            float x = F(2), y = F(3), z = F(4), deg = F(5);
            if (!float.IsFinite(x) || !float.IsFinite(y) || !float.IsFinite(z) || deg is < -360 or > 360)
                throw new InvalidDataException($"spawn table row for {id} has a bad position or angle: {line}");
            if (!map.TryAdd(id, new BonfireSpawn(game, id, area, block, x, y, z, (float)(deg * Math.PI / 180))))
                throw new InvalidDataException($"spawn table lists {id} twice");
        }
        return map;
    }
}
