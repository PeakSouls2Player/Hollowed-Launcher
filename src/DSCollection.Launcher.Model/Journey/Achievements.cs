using DSCollection.Core.Model;

namespace DSCollection.Launcher.Model.Journey;

/// <summary>One achievement from data/journey/achievements.tsv. See that file's header for the kinds.</summary>
public sealed record AchievementDef(string Id, string Group, string Title, string Description, string Kind, long Target, string Param)
{
    /// <summary>The game:boss_id pairs of a "bosses" achievement.</summary>
    public IReadOnlyList<(Game Game, string Boss)> BossList =>
        Param.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Split(':', 2))
            .Where(p => p.Length == 2 && Achievements.GameOf(p[0]) != null)
            .Select(p => (Achievements.GameOf(p[0])!.Value, p[1]))
            .ToList();
}

/// <summary>An achievement with where the journey stands on it.</summary>
public sealed record AchievementState(AchievementDef Def, long Progress, long Goal, DateTimeOffset? UnlockedAt)
{
    public bool Unlocked => UnlockedAt != null;
    public double Fraction => Goal <= 0 ? 0 : Math.Clamp((double)Progress / Goal, 0, 1);
}

/// <summary>Loads the achievement list and measures the journal against it.</summary>
public sealed class Achievements
{
    public const string RelativePath = "data/journey/achievements.tsv";

    public IReadOnlyList<AchievementDef> All { get; }

    public Achievements(IEnumerable<AchievementDef> defs) => All = defs.ToList();

    static Achievements? _default;
    public static Achievements Default => _default ??= Load();

    public static Achievements Load(string? path = null)
    {
        path ??= DataFiles.FindUp(RelativePath.Replace('/', Path.DirectorySeparatorChar));
        return path == null || !File.Exists(path) ? new Achievements([]) : new Achievements(Parse(File.ReadAllLines(path)));
    }

    public static IEnumerable<AchievementDef> Parse(IEnumerable<string> lines)
    {
        string[]? header = null;
        foreach (var line in lines)
        {
            if (line.StartsWith('#') || line.Length == 0) continue;
            var f = line.Split('\t');
            if (header == null) { header = f; continue; }
            string Get(string col) { int i = Array.IndexOf(header, col); return i >= 0 && i < f.Length ? f[i].Trim() : ""; }
            if (Get("id").Length == 0) continue;
            yield return new AchievementDef(Get("id"), Get("group"), Get("title"), Get("description"), Get("kind"),
                long.TryParse(Get("target"), out var t) ? t : 1, Get("param"));
        }
    }

    public static Game? GameOf(string s) => s.ToLowerInvariant() switch
    {
        "dsr" or "ds1" => Game.Dsr,
        "ds2" => Game.Ds2,
        "ds3" => Game.Ds3,
        _ => null,
    };

    public static string Short(Game g) => g switch { Game.Dsr => "dsr", Game.Ds2 => "ds2", _ => "ds3" };

    public IReadOnlyList<AchievementState> Evaluate(JourneyJournal j, JourneyAtlas atlas) =>
        All.Select(d =>
        {
            var (progress, goal) = Measure(d, j, atlas);
            return new AchievementState(d, Math.Min(progress, goal), goal, j.Unlocked.TryGetValue(d.Id, out var at) ? at : null);
        }).ToList();

    /// <summary>(progress, goal) of one achievement. Done when progress &gt;= goal and goal &gt; 0.</summary>
    public static (long Progress, long Goal) Measure(AchievementDef d, JourneyJournal j, JourneyAtlas atlas)
    {
        IEnumerable<WorldJourney> worlds = j.Worlds.Values;
        bool Felled(Game g, string id) => j.Worlds.TryGetValue(g, out var w) && w.BossesFelled.Contains(id);
        IEnumerable<Game> Games() => d.Param is "all" or "" ? [Game.Dsr, Game.Ds2, Game.Ds3] : GameOf(d.Param) is { } g ? [g] : [];
        (long, long) WorldSet(Func<JourneyBoss, bool> which)
        {
            // Per world: every boss of the set felled. A trilogy-wide one ("all") counts worlds completed, out of three.
            var games = Games().ToList();
            int done = games.Count(g => atlas.Bosses(g).Where(which).ToList() is { Count: > 0 } set && set.All(b => Felled(g, b.Id)));
            if (games.Count == 1)
            {
                var set = atlas.Bosses(games[0]).Where(which).ToList();
                return (set.Count(b => Felled(games[0], b.Id)), set.Count);
            }
            return (done, games.Count);
        }
        return d.Kind switch
        {
            "bosses" => (d.BossList.Count(b => Felled(b.Game, b.Boss)), d.BossList.Count),
            "boss_count" => (worlds.Sum(w => w.BossesFelled.Count), d.Target),
            "world_main" => WorldSet(b => !b.Optional && !b.Dlc),
            "world_dlc" => WorldSet(b => b.Dlc),
            "world_all" => WorldSet(_ => true),
            "deaths" => (worlds.Sum(w => w.Deaths), d.Target),
            "playtime_hours" => (worlds.Sum(w => w.PlaySeconds) / 3600, d.Target),
            "soul_level" => (worlds.Select(w => (long)w.HighestSoulLevel).DefaultIfEmpty(0).Max(), d.Target),
            "souls" => (worlds.Sum(w => w.SoulsEarned), d.Target),
            "bonfires" => (worlds.Sum(w => w.BonfiresLit.Count), d.Target),
            "worlds" => (worlds.Count(w => w.Sessions > 0), d.Target),
            "ngplus" => (worlds.Select(w => (long)w.HighestNewGamePlus).DefaultIfEmpty(0).Max(), d.Target),
            "flawless" => (worlds.Sum(w => w.FlawlessKills.Count), d.Target),
            _ => (0, 0),
        };
    }
}
