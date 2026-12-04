using DSCollection.Core.Model;
using DSCollection.Core.Stats;

namespace DSCollection.Core.Migration;

/// <summary>One game's stats before and after a launcher respec, on that game's own baseline.</summary>
public sealed record RespecGame(Game Game, bool Linked, NativeBaseline Baseline, NativeBuild Before, NativeBuild After);

/// <summary>A launcher respec checked against the master: the same total spread over the ten stats differently.</summary>
public sealed record RespecPlan(LauncherPoints From, LauncherPoints To, IReadOnlyList<RespecGame> Games, IReadOnlyList<string> Problems)
{
    public bool Ok => Problems.Count == 0;
    public bool Changed => !From.Equals(To);
}

/// <summary>
/// Respec in the launcher (Character > Respec): the master's points move between launcher stats, the total (and so the
/// level and every game's soul level) stays the same. Nothing is written to a save here: each linked slot is written with
/// the new stats on its next launch, because the respec raises <see cref="LauncherCharacter.Revision"/> (every link goes
/// stale, so SaveWriteStep writes it over instead of reading it back, after Migrator.Plan has checked that the slot still
/// holds what the launcher last wrote). Linked games use their own class row; games not linked yet use Deprived, as their
/// first write will (docs/stat-equivalence.md 2.4).
/// </summary>
public static class Respec
{
    public static NativeBaseline BaselineFor(LauncherCharacter master, Game game) =>
        master.Links.TryGetValue(game, out var link) ? link.Baseline(game) : StatClassTables.Deprived(game);

    public static RespecPlan Preview(LauncherCharacter master, LauncherPoints to)
    {
        var from = master.LauncherPoints;
        var problems = new List<string>();
        if (to.Total != from.Total)
            problems.Add(to.Total < from.Total
                ? $"{from.Total - to.Total} point(s) are not placed yet: a respec keeps all {from.Total} points"
                : $"{to.Total - from.Total} point(s) too many: the character has {from.Total} points to spend");
        var games = new List<RespecGame>();
        foreach (var g in new[] { Game.Ds3, Game.Ds2, Game.Dsr })
        {
            var b = BaselineFor(master, g);
            var before = StatTranslator.ToNative(g, from, b);
            var after = StatTranslator.ToNative(g, to, b);
            // Points with no room (every stat on the overflow chain at 99) would lower that game's soul level.
            if (after.UnplacedPoints > before.UnplacedPoints)
                problems.Add($"{GameShort(g)} has no room for {after.UnplacedPoints - before.UnplacedPoints} of these points (the stats they reach are all 99 there)");
            games.Add(new RespecGame(g, master.Links.ContainsKey(g), b, before, after));
        }
        return new RespecPlan(from, to, games, problems);
    }

    /// <summary>The master with <paramref name="to"/> as its points, a new revision, and a note in each game's history.
    /// Throws <see cref="MigrationRefusedException"/> when <see cref="Preview"/> has problems. The instance given is not changed.</summary>
    public static LauncherCharacter Apply(LauncherCharacter master, LauncherPoints to)
    {
        var plan = Preview(master, to);
        if (!plan.Ok) throw new MigrationRefusedException(string.Join("; ", plan.Problems));
        var ch = master.Clone();
        if (!plan.Changed) return ch;
        ch.Points = to.Values.ToArray();
        ch.Revision++;
        string note = $"respec in the launcher: {Describe(plan.From, plan.To)}; written on the next launch";
        foreach (var g in ch.Links.Keys) ch.HistoryOf(g).LastSyncNotes = [note];
        ch.Validate();
        return ch;
    }

    /// <summary>"STR -5, DEX +5" for the stats that changed.</summary>
    public static string Describe(LauncherPoints from, LauncherPoints to) =>
        string.Join(", ", Enum.GetValues<LauncherStat>().Where(s => from[s] != to[s])
            .Select(s => $"{LauncherPoints.NameOf(s)} {(to[s] > from[s] ? "+" : "")}{to[s] - from[s]}"));

    static string GameShort(Game g) => g switch { Game.Ds3 => "DS3", Game.Ds2 => "DS2", _ => "DS1" };
}
