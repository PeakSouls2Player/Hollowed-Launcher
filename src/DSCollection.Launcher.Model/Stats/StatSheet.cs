using DSCollection.Core.Model;
using DSCollection.Core.Stats;
using DSCollection.Launcher.Model.Saves;

namespace DSCollection.Launcher.Model.Stats;

/// <summary>A game's view of the shared character: its own stat names and values and the soul level they give.</summary>
public sealed record NativeView(Game Game, int SoulLevel, IReadOnlyList<KeyValuePair<string, int>> Stats, int UnplacedPoints, bool FromSave);

/// <summary>
/// The stats panel: the ten launcher stats and how they come out in each game, through StatTranslator
/// (docs/stat-equivalence.md). The shown game's own view is what its save holds.
/// </summary>
public sealed record StatSheet(
    LauncherPoints? Points,
    string? Baseline,
    IReadOnlyDictionary<Game, NativeView> Games,
    IReadOnlyList<string> Notes)
{
    public int? Level => Points?.Level;

    public static StatSheet From(LoadedCharacter loaded)
    {
        var c = loaded.Character;
        var views = new Dictionary<Game, NativeView>
        {
            [c.Game] = new(c.Game, c.SoulLevel, c.Stats, 0, true),
        };
        var notes = new List<string>();
        if (loaded.StartingClass == null)
        {
            notes.Add("Starting class unknown, so launcher points can't be worked out; showing this game's stats only.");
            return new StatSheet(null, null, views, notes);
        }

        NativeBaseline baseline;
        int[] read;
        try
        {
            baseline = StatClassTables.Baseline(c.Game, loaded.StartingClass);
            read = StatTranslator.StatsOf(c);
        }
        catch (ArgumentException ex)
        {
            notes.Add(ex.Message);
            return new StatSheet(null, loaded.StartingClass, views, notes);
        }

        var r = StatTranslator.Import(c.Game, baseline, read, c.SoulLevel);
        notes.AddRange(r.Warnings);
        if (!r.Accepted) return new StatSheet(null, loaded.StartingClass, views, notes);

        foreach (var g in new[] { Game.Ds3, Game.Ds2, Game.Dsr })
        {
            if (g == c.Game) continue;
            var n = StatTranslator.ToNative(g, r.Points, StatClassTables.Deprived(g));
            views[g] = new NativeView(g, n.SoulLevel, n.Named, n.UnplacedPoints, false);
        }
        return new StatSheet(r.Points, loaded.StartingClass, views, notes);
    }
}
