using System.Globalization;
using System.Numerics;
using DSCollection.Core.Model;
using SoulsFormats;

namespace DSCollection.Core.Maps;

/// <summary>One placed enemy for the in-game death recap: where it spawns and what it is called.</summary>
public sealed record EnemyPlacement(string Map, Vector3 Position, string Name, int Kind)
{
    /// <summary>data/codex/enemy-names.tsv kinds.</summary>
    public const int Enemy = 0, Boss = 1, Friendly = 2;

    public bool IsBoss => Kind == Boss;
}

/// <summary>
/// Writes enemies.txt next to a world's minimap files (%LocalAppData%\DSCollection\maps\&lt;game&gt;\), read by dscboot's death
/// recap to name what most likely killed the player: the placed enemy (boss first) nearest to where they died. Built on the
/// player's PC from their own install, like the atlas; only enemies data/codex/enemy-names.tsv can name are written.
/// <list type="bullet">
/// <item>DSR / DS3: the MSB's enemy parts (model, or CharaInitParam row for c0000 humans), at their own position.</item>
/// <item>DS2: each map's generatorlocation rows (float3 at +0), relative to the map's navmesh part like its navmesh;
/// generatorparam (+8: generatorregistparam row) -> generatorregistparam (+0: EnemyParam row) names it.</item>
/// </list>
/// File: "# comment" lines, then one "e x y z kind name" line per enemy (game coordinates, invariant culture; kind 0 enemy,
/// 1 boss, 2 friendly NPC, which the recap never names). DS2 adds an "m &lt;map&gt;" line before each map's entries: its
/// Memories and DLC maps overlap Drangleic's frame near the origin (Aava's arena under Majula), so the recap only weighs
/// the map the minimap says the player is in.
/// </summary>
public static class EnemyPlacements
{
    public const string FileName = "enemies.txt";

    /// <summary>data/codex/enemy-names.tsv rows of one game: key -> (name, kind).</summary>
    public static Dictionary<string, (string Name, int Kind)> LoadNames(string namesTsv, Game game)
    {
        string g = GameKey(game);
        var names = new Dictionary<string, (string, int)>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in File.ReadLines(namesTsv))
        {
            if (line.StartsWith('#') || line.StartsWith("game\t")) continue;
            var p = line.Split('\t');
            if (p.Length >= 4 && p[0] == g && int.TryParse(p[3], out int kind)) names[p[1]] = (p[2], kind);
        }
        return names;
    }

    static string GameKey(Game game) => game switch { Game.Dsr => "dsr", Game.Ds2 => "ds2", _ => "ds3" };

    /// <summary>
    /// Reads every map of <paramref name="mapsTsv"/> found under <paramref name="dataDir"/> (the same folder the atlas is
    /// built from) and writes <see cref="FileName"/> into <paramref name="outDir"/>. Returns the enemies written.
    /// </summary>
    public static IReadOnlyList<EnemyPlacement> Write(Game game, string dataDir, string mapsTsv, string namesTsv, string outDir,
        Action<string>? progress = null)
    {
        var names = LoadNames(namesTsv, game);
        var all = new List<EnemyPlacement>();
        foreach (var e in MapAtlas.Entries(mapsTsv))
        {
            try
            {
                var found = game switch
                {
                    Game.Dsr => Dsr(dataDir, e.Id, names),
                    Game.Ds2 => Ds2(dataDir, e.Id, names),
                    _ => Ds3(dataDir, e.Id, names),
                };
                if (found == null) continue;
                // The atlas clips a few maps (clip_max_x) where another map's copy of the same ground sits beside them.
                all.AddRange(e.ClipMaxX is float cx ? found.Where(p => p.Position.X <= cx) : found);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or EndOfStreamException or ArgumentException)
            {
                progress?.Invoke($"{e.Name}: enemies not read ({ex.Message})");
            }
        }
        Directory.CreateDirectory(outDir);
        string tmp = Path.Combine(outDir, FileName + ".tmp");
        using (var w = new StreamWriter(tmp))
        {
            w.WriteLine($"# Placed enemies for the death recap ({GameKey(game)}), written by the launcher from this PC's install. e x y z kind name");
            string? map = null;
            foreach (var p in all)
            {
                // DS2: an "m <map>" line before each map's entries; its Memories and DLC maps overlap Drangleic's frame near
                // the origin, so the recap only weighs the entries of the map the minimap says the player is in.
                if (game == Game.Ds2 && p.Map != map) w.WriteLine($"m {map = p.Map}");
                w.WriteLine(string.Create(CultureInfo.InvariantCulture, $"e {p.Position.X:0.##} {p.Position.Y:0.##} {p.Position.Z:0.##} {p.Kind} {p.Name}"));
            }
        }
        File.Move(tmp, Path.Combine(outDir, FileName), overwrite: true);
        progress?.Invoke($"{all.Count} placed enemies for the death recap");
        return all;
    }

    static string? Key(string model, int charaInit) =>
        model.Equals("c0000", StringComparison.OrdinalIgnoreCase) ? charaInit > 0 ? $"human {charaInit}" : null : model;

    static IEnumerable<EnemyPlacement>? Named(string map, IEnumerable<(string? Key, Vector3 Pos)> parts, Dictionary<string, (string Name, int Kind)> names) =>
        parts.Where(p => p.Key != null && names.ContainsKey(p.Key) && p.Pos.Y > -900)
             .Select(p => new EnemyPlacement(map, p.Pos, names[p.Key!].Name, names[p.Key!].Kind)).ToList();

    static IEnumerable<EnemyPlacement>? Dsr(string mapDir, string map, Dictionary<string, (string, int)> names)
    {
        string path = Path.Combine(mapDir, "MapStudio", map + ".msb");
        if (!File.Exists(path)) return null;
        return Named(map, MSB1.Read(path).Parts.Enemies.Select(e => (Key(e.ModelName, e.CharaInitID), e.Position)), names);
    }

    static IEnumerable<EnemyPlacement>? Ds3(string mapDir, string map, Dictionary<string, (string, int)> names)
    {
        string path = Path.Combine(mapDir, "mapstudio", map + ".msb.dcx");
        if (!File.Exists(path)) return null;
        return Named(map, MSB3.Read(path).Parts.Enemies.Select(e => (Key(e.ModelName, e.CharaInitID), e.Position)), names);
    }

    static IEnumerable<EnemyPlacement>? Ds2(string dataDir, string map, Dictionary<string, (string, int)> names)
    {
        string msbPath = Path.Combine(dataDir, "map", map, map + ".msb");
        string param = Path.Combine(dataDir, "param");
        string loc = Path.Combine(param, $"generatorlocation_{map}.param"), gen = Path.Combine(param, $"generatorparam_{map}.param"),
            reg = Path.Combine(param, $"generatorregistparam_{map}.param");
        if (!File.Exists(msbPath) || !File.Exists(loc) || !File.Exists(gen) || !File.Exists(reg)) return null;
        var part = MSB2.Read(msbPath).Parts.GetEntries().OfType<MSB2.Part.Navmesh>().FirstOrDefault();
        var m = part == null ? Matrix4x4.Identity : MapPieces.Transform(part.Position, part.Rotation, part.Scale);
        var enemyOf = Rows(reg, 4).ToDictionary(r => r.Id, r => BitConverter.ToInt32(r.Data, 0));
        var registOf = Rows(gen, 12).ToDictionary(r => r.Id, r => BitConverter.ToInt32(r.Data, 8));
        var parts = new List<(string?, Vector3)>();
        foreach (var (id, data) in Rows(loc, 12))
        {
            if (!registOf.TryGetValue(id, out int regist) || !enemyOf.TryGetValue(regist, out int enemy)) continue;
            var local = new Vector3(BitConverter.ToSingle(data, 0), BitConverter.ToSingle(data, 4), BitConverter.ToSingle(data, 8));
            parts.Add((enemy.ToString(CultureInfo.InvariantCulture), Vector3.Transform(local, m)));
        }
        return Named(map, parts, names);
    }

    /// <summary>A DS2 loose .param's rows (header 0x40, row table of 24 bytes: s64 id, s64 data offset, s64 name), the
    /// first <paramref name="size"/> bytes of each.</summary>
    internal static IEnumerable<(int Id, byte[] Data)> Rows(string path, int size)
    {
        var d = File.ReadAllBytes(path);
        int n = BitConverter.ToUInt16(d, 0xA);
        for (int i = 0; i < n && 0x40 + 24 * i + 16 <= d.Length; i++)
        {
            int id = BitConverter.ToInt32(d, 0x40 + 24 * i);
            long off = BitConverter.ToInt64(d, 0x40 + 24 * i + 8);
            if (off < 0 || off + size > d.Length) continue;
            yield return (id, d.AsSpan((int)off, size).ToArray());
        }
    }
}
