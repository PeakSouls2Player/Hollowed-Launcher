using DSCollection.Core.Difficulty;
using DSCollection.Core.Model;

namespace DSCollection.Launcher.Model.Journey;

/// <summary>One boss row from data/bosses/&lt;game&gt;.tsv (Order = play order, the TSVs are in play order).</summary>
public sealed record JourneyBoss(Game Game, string Id, string Name, string Area, bool Dlc, bool Optional, int Order);

/// <summary>
/// Where things are: each boss's area (data/bosses) and each bonfire's area (data/difficulty/bonfires.tsv), in play
/// order, so a session's deaths can be put against the area the character was pushing into.
/// </summary>
public sealed class JourneyAtlas
{
    readonly Dictionary<Game, IReadOnlyList<JourneyBoss>> _bosses;
    readonly Dictionary<(Game, string), JourneyBoss> _bossById = new();
    readonly Dictionary<(Game, int), (string Name, string Area, int Order)> _bonfires = new();

    public JourneyAtlas(IEnumerable<JourneyBoss> bosses, IEnumerable<BonfireTier> bonfires)
    {
        _bosses = bosses.GroupBy(b => b.Game).ToDictionary(g => g.Key, g => (IReadOnlyList<JourneyBoss>)g.OrderBy(b => b.Order).ToList());
        foreach (var b in _bosses.Values.SelectMany(l => l)) _bossById[(b.Game, b.Id)] = b;
        int order = 0;
        foreach (var f in bonfires) _bonfires.TryAdd((f.Game, f.Id), (f.Name, f.Area, order++));
    }

    static JourneyAtlas? _default;

    /// <summary>From the repo's data files (found next to the launcher or above the working directory).</summary>
    public static JourneyAtlas Default => _default ??= Load();

    public static JourneyAtlas Load()
    {
        var bosses = new List<JourneyBoss>();
        foreach (var (game, file) in new[] { (Game.Dsr, "dsr.tsv"), (Game.Ds2, "ds2.tsv"), (Game.Ds3, "ds3.tsv") })
            if (DataFiles.FindUp(Path.Combine("data", "bosses", file)) is { } path) bosses.AddRange(ReadBosses(game, File.ReadAllLines(path)));
        IReadOnlyList<BonfireTier> bonfires;
        try { bonfires = TierTable.Load().Bonfires; }
        catch (Exception ex) when (ex is IOException or InvalidDataException or FormatException) { bonfires = []; }
        return new JourneyAtlas(bosses, bonfires);
    }

    public static IEnumerable<JourneyBoss> ReadBosses(Game game, IReadOnlyList<string> lines)
    {
        var header = lines.FirstOrDefault()?.Split('\t') ?? [];
        int Col(string name) => Array.IndexOf(header, name);
        int id = Col("boss_id"), name = Col("name"), area = Col("area"), dlc = Col("dlc"), opt = Col("optional");
        int order = 0;
        foreach (var line in lines.Skip(1))
        {
            var f = line.Split('\t');
            if (id < 0 || f.Length <= id || f[id].Length == 0) continue;
            string Get(int i) => i >= 0 && i < f.Length ? f[i] : "";
            yield return new JourneyBoss(game, f[id], Get(name), Get(area), Get(dlc) is "yes" or "true", Get(opt) is "yes" or "true", order++);
        }
    }

    public IReadOnlyList<JourneyBoss> Bosses(Game game) => _bosses.GetValueOrDefault(game) ?? [];

    public JourneyBoss? Boss(Game game, string id) => _bossById.GetValueOrDefault((game, id));

    public int TotalBosses => _bosses.Values.Sum(l => l.Count);

    public string BossName(Game game, string id) => Boss(game, id)?.Name ?? id;

    public string? BonfireName(Game game, int id) => _bonfires.TryGetValue((game, id), out var b) ? b.Name : null;

    /// <summary>A boss's area for the death tally ("Royal Wood (Oolacile)" and "Royal Wood" are one place).</summary>
    public string? AreaOfBoss(Game game, string id) => Boss(game, id) is { } b ? Area(b.Area) : null;

    public string? AreaOfBonfire(Game game, int id) => _bonfires.TryGetValue((game, id), out var b) ? Area(b.Area) : null;

    /// <summary>Play order of a boss or bonfire, for picking the furthest point reached in a session.</summary>
    public int OrderOfBoss(Game game, string id) => Boss(game, id)?.Order ?? -1;
    public int OrderOfBonfire(Game game, int id) => _bonfires.TryGetValue((game, id), out var b) ? b.Order : -1;

    public static string Area(string area)
    {
        int p = area.IndexOf(" (", StringComparison.Ordinal);
        return (p > 0 ? area[..p] : area).Trim();
    }
}
