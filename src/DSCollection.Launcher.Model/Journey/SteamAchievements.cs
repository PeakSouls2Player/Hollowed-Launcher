using DSCollection.Core.Model;

namespace DSCollection.Launcher.Model.Journey;

/// <summary>One game's own Steam achievement, from data/journey/steam-achievements.tsv (see that file's header for rules).</summary>
public sealed record SteamAchievementDef(Game Game, string Api, string Title, string Description, double GlobalPercent, string Rule, string Note)
{
    /// <summary>The key it is stamped under in <see cref="JourneyJournal.Unlocked"/> once earned.</summary>
    public string Key => $"steam:{Achievements.Short(Game)}:{Api}";
    public bool Tracked => Rule.Length > 0;
    /// <summary>The save does not hold the exact event, so something just before or after it stands in.</summary>
    public bool StandIn => Note.StartsWith('~');
    public string NoteText => Note.TrimStart('~', ' ');
}

public enum SteamStatus
{
    /// <summary>Earned (in the save now, or stamped by an earlier read).</summary>
    Earned,
    /// <summary>An ending was reached, but the save does not say which.</summary>
    Possible,
    NotYet,
    /// <summary>The save does not show it.</summary>
    NotTracked,
}

public sealed record SteamAchievementState(SteamAchievementDef Def, SteamStatus Status, long Progress, long Goal, DateTimeOffset? EarnedAt)
{
    public double Fraction => Goal <= 0 ? 0 : Math.Clamp((double)Progress / Goal, 0, 1);
}

/// <summary>What a rule is measured against: the live character (may be null) and what the journal kept for the world.</summary>
public sealed record SteamFacts(GameCharacter? Character, IReadOnlyCollection<string> Bosses, IReadOnlyCollection<int> Bonfires, int Deaths, int NewGamePlus)
{
    public static SteamFacts Of(GameCharacter? c, WorldJourney? w) => new(
        c,
        (w?.BossesFelled ?? []).Concat(c?.BossesDefeated ?? []).ToHashSet(),
        (w?.BonfiresLit ?? []).Concat(c?.BonfiresLit ?? []).ToHashSet(),
        Math.Max(w?.Deaths ?? 0, c?.Deaths ?? 0),
        Math.Max(w?.HighestNewGamePlus ?? 0, c?.NewGamePlus ?? 0));
}

/// <summary>Loads the three games' Steam achievement lists and measures a world against them. Read from the saves only.</summary>
public sealed class SteamAchievements
{
    public const string RelativePath = "data/journey/steam-achievements.tsv";

    public IReadOnlyList<SteamAchievementDef> All { get; }

    public SteamAchievements(IEnumerable<SteamAchievementDef> defs) => All = defs.ToList();

    static SteamAchievements? _default;
    public static SteamAchievements Default => _default ??= Load();

    public static SteamAchievements Load(string? path = null)
    {
        path ??= DataFiles.FindUp(RelativePath.Replace('/', Path.DirectorySeparatorChar));
        return path == null || !File.Exists(path) ? new SteamAchievements([]) : new SteamAchievements(Parse(File.ReadAllLines(path)));
    }

    public static IEnumerable<SteamAchievementDef> Parse(IEnumerable<string> lines)
    {
        string[]? header = null;
        foreach (var line in lines)
        {
            if (line.StartsWith('#') || line.Length == 0) continue;
            var f = line.Split('\t');
            if (header == null) { header = f; continue; }
            string Get(string col) { int i = Array.IndexOf(header, col); return i >= 0 && i < f.Length ? f[i].Trim() : ""; }
            if (Achievements.GameOf(Get("game")) is not { } game || Get("api").Length == 0) continue;
            yield return new SteamAchievementDef(game, Get("api"), Get("title"), Get("description"),
                double.TryParse(Get("global_pct"), System.Globalization.CultureInfo.InvariantCulture, out var p) ? p : 0, Get("rule"), Get("note"));
        }
    }

    public IReadOnlyList<SteamAchievementDef> For(Game game) => All.Where(a => a.Game == game).ToList();

    /// <summary>Every achievement of a game, with the stamps already in <paramref name="unlocked"/> kept.</summary>
    public IReadOnlyList<SteamAchievementState> Evaluate(Game game, SteamFacts facts, JourneyAtlas atlas, IReadOnlyDictionary<string, DateTimeOffset> unlocked)
    {
        var defs = For(game);
        var states = defs.Where(d => d.Rule != "all").Select(d =>
        {
            var (status, p, g) = Measure(d, facts, atlas);
            if (unlocked.TryGetValue(d.Key, out var at)) return new SteamAchievementState(d, SteamStatus.Earned, g, g, at);
            return new SteamAchievementState(d, status, p, g, null);
        }).ToList();
        // "The Dark Soul": every other one.
        foreach (var d in defs.Where(d => d.Rule == "all"))
        {
            int earned = states.Count(s => s.Status == SteamStatus.Earned);
            bool done = earned == states.Count && states.Count > 0;
            DateTimeOffset? at = unlocked.TryGetValue(d.Key, out var t) ? t : null;
            states.Insert(0, new SteamAchievementState(d, done || at != null ? SteamStatus.Earned : SteamStatus.NotYet, earned, states.Count, at));
        }
        return states;
    }

    /// <summary>(status, progress, goal) of one rule. Alternatives ('|'): the best one counts.</summary>
    public static (SteamStatus Status, long Progress, long Goal) Measure(SteamAchievementDef d, SteamFacts f, JourneyAtlas atlas)
    {
        if (!d.Tracked) return (SteamStatus.NotTracked, 0, 0);
        (SteamStatus, long, long) best = (SteamStatus.NotYet, 0, 1);
        foreach (var alt in d.Rule.Split('|', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var r = MeasureAll(d.Game, alt, f, atlas);
            if (Rank(r) > Rank(best)) best = r;
        }
        return best;

        static double Rank((SteamStatus S, long P, long G) r) =>
            r.S == SteamStatus.Earned ? 3 : r.S == SteamStatus.Possible ? 2 : r.G <= 0 ? 0 : (double)r.P / r.G;
    }

    // Terms joined by '&' must all hold: progress adds up over the terms. (Not spaces: item names have them.)
    static (SteamStatus, long, long) MeasureAll(Game game, string alt, SteamFacts f, JourneyAtlas atlas)
    {
        long p = 0, g = 0;
        bool possible = false;
        foreach (var term in alt.Split('&', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var (s, tp, tg) = Term(game, term, f, atlas);
            if (s == SteamStatus.Possible) possible = true;
            p += Math.Min(tp, tg);
            g += tg;
        }
        if (g > 0 && p >= g) return (SteamStatus.Earned, p, g);
        return (possible ? SteamStatus.Possible : SteamStatus.NotYet, p, g);
    }

    static (SteamStatus, long, long) Term(Game game, string term, SteamFacts f, JourneyAtlas atlas)
    {
        int colon = term.IndexOf(':');
        string kind = colon < 0 ? term : term[..colon];
        string arg = colon < 0 ? "" : term[(colon + 1)..];
        var items = f.Character?.Inventory ?? [];
        static (SteamStatus, long, long) Bool(bool b) => (b ? SteamStatus.Earned : SteamStatus.NotYet, b ? 1 : 0, 1);
        static (SteamStatus, long, long) Count(long have, long need) => (have >= need ? SteamStatus.Earned : SteamStatus.NotYet, Math.Min(have, need), need);
        switch (kind)
        {
            case "always": return Bool(true);
            case "boss":
                var ids = arg.Split(',', StringSplitOptions.RemoveEmptyEntries);
                return Count(ids.Count(f.Bosses.Contains), ids.Length);
            case "bonfires": return Count(f.Bonfires.Count, long.TryParse(arg, out var n) ? n : 1);
            case "bonfire_area": return Bool(f.Bonfires.Any(b => string.Equals(atlas.AreaOfBonfire(game, b), arg, StringComparison.OrdinalIgnoreCase)));
            case "item": return Bool(items.Any(i => string.Equals(i.Name, arg, StringComparison.OrdinalIgnoreCase)));
            case "item~": return Bool(items.Any(i => i.Name?.StartsWith(arg, StringComparison.OrdinalIgnoreCase) == true));
            case "upgrade":
                int need = int.TryParse(arg, out var u) ? u : 10;
                return Count(items.Where(i => i.Category == ItemCategory.Weapon).Select(i => (long)i.Upgrade).DefaultIfEmpty(0).Max(), need);
            case "dsr_infusion":
                // DSR weapon ids keep the infusion path in the hundreds digit (0 normal, 1 crystal ... 9 chaos); the level is apart.
                var pa = arg.Split(':');
                if (pa.Length != 2 || !int.TryParse(pa[0], out var path) || !int.TryParse(pa[1], out var lvl)) return (SteamStatus.NotYet, 0, 1);
                return Count(items.Where(i => i.Category == ItemCategory.Weapon && i.Id % 1000 / 100 == path).Select(i => (long)i.Upgrade).DefaultIfEmpty(0).Max(), lvl);
            case "deaths": return Count(f.Deaths, long.TryParse(arg, out var dn) ? dn : 1);
            case "ngplus": return Count(f.NewGamePlus, long.TryParse(arg, out var ng) ? ng : 1);
            case "ending":
                bool reached = f.NewGamePlus > 0 || (arg.Length > 0 && f.Bosses.Contains(arg));
                return (reached ? SteamStatus.Possible : SteamStatus.NotYet, 0, 1);
            default: return (SteamStatus.NotYet, 0, 1);
        }
    }
}
