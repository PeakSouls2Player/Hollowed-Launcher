using System.Text.Json;

namespace DSCollection.Launcher.Model.Pvp;

/// <summary>A spawn point in an arena: the MSB entity the boot DLL warps to, and where it stands.</summary>
public sealed record ArenaSpawn(int Entity, float X, float Y, float Z, float Yaw);

/// <summary>
/// One built PvP arena: a DS3 map trimmed by BonfireArena (data/pvp/arenas.json) plus the launcher's own text for it
/// (data/pvp/arena-info.tsv). Every arena runs in Dark Souls III's engine; <see cref="Origin"/> is the game its place
/// first came from.
/// </summary>
public sealed record Arena(
    string Id, string Title, string Place, string Origin, char Size, string Blurb,
    string Map, string Package, IReadOnlyList<ArenaSpawn> Spawns, string? PreviewPath)
{
    public string SizeName => Size switch { 'S' => "Small", 'L' => "Large", 'B' => "Boss", _ => "Medium" };

    /// <summary>Boss Mode's own arenas (size B): the biggest open places, only for boss modes, and only for boss modes.</summary>
    public bool ForBosses => Size == 'B';

    /// <summary>Whether a lobby in <paramref name="mode"/> may play here: boss modes in boss arenas, the rest everywhere else.</summary>
    public bool Suits(MatchMode mode) => ForBosses == mode.Bosses;

    /// <summary>Most players the arena suits; small rings are for duels.</summary>
    public int SuggestedMax => Size switch { 'S' => 2, 'M' => 6, _ => 8 };

    /// <summary>For a boss arena, the game whose bosses fight here ("boss-ds3-kiln" -> "ds3"); null otherwise.</summary>
    public string? BossGame => ForBosses && Id.Split('-') is { Length: > 2 } p ? p[1] : null;

    /// <summary>The spawn for team <paramref name="team"/> of <paramref name="teams"/>: teams take turns on the spawns the arena has.</summary>
    public ArenaSpawn SpawnFor(int team) => Spawns[team % Spawns.Count];
}

public static class ArenaCatalog
{
    /// <summary>The id of the "any arena" choice: the server picks one per round.</summary>
    public const string Random = "random";

    static IReadOnlyList<Arena>? _all;

    /// <summary>Every built arena, in the order of data/pvp/arena-info.tsv (empty when the data is missing).</summary>
    public static IReadOnlyList<Arena> All => _all ??= Load(DataFiles.FindUp(Path.Combine("data", "pvp", "arenas.json")), DataFiles.FindUp(Path.Combine("data", "pvp", "arena-info.tsv")));

    public static Arena? ById(string? id) => All.FirstOrDefault(a => a.Id == id);

    /// <summary>Reads the two files. Arenas missing from the info file keep their build name; info rows with no build are skipped.</summary>
    public static IReadOnlyList<Arena> Load(string? arenasJson, string? infoTsv)
    {
        if (arenasJson is null || !File.Exists(arenasJson)) return [];
        var info = new Dictionary<string, string[]>();
        var order = new List<string>();
        if (infoTsv is not null && File.Exists(infoTsv))
            foreach (var line in File.ReadLines(infoTsv))
            {
                if (line.Length == 0 || line[0] == '#') continue;
                var f = line.Split('\t');
                if (f.Length < 6) continue;
                info[f[0]] = f;
                order.Add(f[0]);
            }

        using var doc = JsonDocument.Parse(File.ReadAllText(arenasJson));
        var previews = Path.Combine(Path.GetDirectoryName(arenasJson)!, "previews");
        var built = new List<Arena>();
        foreach (var e in doc.RootElement.EnumerateArray())
        {
            string id = e.GetProperty("id").GetString()!;
            var spawns = new List<ArenaSpawn>();
            foreach (var key in new[] { "spawnA", "spawnB", "spawnC", "spawnD" })
                if (e.TryGetProperty(key, out var s))
                    spawns.Add(new ArenaSpawn(s.GetProperty("entity").GetInt32(), s.GetProperty("x").GetSingle(), s.GetProperty("y").GetSingle(),
                        s.GetProperty("z").GetSingle(), s.GetProperty("yaw").GetSingle()));
            if (spawns.Count == 0) continue;
            info.TryGetValue(id, out var f);
            string preview = Path.Combine(previews, id + ".jpg");
            built.Add(new Arena(id,
                f?[1] ?? e.GetProperty("name").GetString() ?? id,
                f?[2] ?? "",
                f?[3] ?? "Dark Souls III",
                f is { } ff && ff[4].Length > 0 ? ff[4][0] : 'M',
                f?[5] ?? "",
                e.GetProperty("map").GetString() ?? "",
                e.TryGetProperty("package", out var p) ? p.GetString() ?? id : id,
                spawns,
                File.Exists(preview) ? preview : null));
        }
        return built.OrderBy(a => order.IndexOf(a.Id) is var i && i < 0 ? int.MaxValue : i).ToList();
    }
}
