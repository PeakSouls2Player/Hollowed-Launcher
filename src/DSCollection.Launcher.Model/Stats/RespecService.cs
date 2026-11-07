using DSCollection.Core.Migration;
using DSCollection.Core.Model;
using DSCollection.Core.Stats;
using DSCollection.Launcher.Model.Launch;

namespace DSCollection.Launcher.Model.Stats;

/// <summary>What the respec page shows: the master, or why there is nothing to respec, and why applying is held back now.</summary>
public sealed record RespecState(LauncherCharacter? Master, string? Missing, string? Blocked);

/// <summary>
/// Character > Respec: reads the master and saves a respecced one (Core <see cref="Respec"/>) under the store's lock. The
/// saves are not touched here; each game gets the new stats on its next launch. Held back while a game runs, while a
/// game's session is not read back yet, or while a cut-short save write is waiting to be finished, so a respec never
/// lands on a master that is about to learn about play it has not seen.
/// </summary>
public sealed class RespecService(CharacterStore store, Func<Game, bool> isGameRunning)
{
    public RespecState Load()
    {
        LauncherCharacter? master;
        var diagSw = System.Diagnostics.Stopwatch.StartNew(); // DIAGNOSTIC
        try { master = store.Load(); DiagTimings = $"store.Load {diagSw.Elapsed.TotalMilliseconds:F1} ms"; }
        catch (Exception ex) when (ex is InvalidDataException or System.Text.Json.JsonException or IOException or UnauthorizedAccessException)
        { return new(null, $"The character file cannot be read ({ex.Message}). Restore it on the Saves page.", null); }
        if (master == null) return new(null, "No shared character yet. Travel to Lothric, create your character and choose them on Home; then their points can be moved here.", null);
        diagSw.Restart(); var blocked = Blocked(master); DiagTimings += $", Blocked {diagSw.Elapsed.TotalMilliseconds:F1} ms"; // DIAGNOSTIC
        return new(master, null, blocked);
    }

    public static string DiagTimings = ""; // DIAGNOSTIC

    string? Blocked(LauncherCharacter master)
    {
        foreach (var g in ItemCatalog.AllGames)
        {
            string name = GameInfo.Of(g).Name;
            if (isGameRunning(g)) return $"{name} is running. Quit it first, so the respec starts from what it saved.";
            if (File.Exists(PendingSaveWrite.PathFor(store.Directory, g)))
                return $"An earlier {name} save write was cut short. Travel there once so the launcher can finish it, then respec.";
            if (master.Links.ContainsKey(g) && SaveSyncRecord.Load(store.Directory, g) is { ReadBackPending: true })
                return $"Your last {name} session is not read back yet. Travel once (or reopen the launcher) so that progress reaches your character first.";
        }
        return null;
    }

    /// <summary>
    /// Saves the master with <paramref name="to"/> as its points. <paramref name="from"/> and <paramref name="revision"/> are
    /// what the page previewed: if the master moved on since (a read-back finished), nothing is saved and the page reloads.
    /// </summary>
    public (bool Ok, string Message) Apply(LauncherPoints from, int revision, LauncherPoints to)
    {
        try
        {
            using var held = store.Exclusive();
            var master = store.Load();
            if (master == null) return (false, "The shared character is gone. Nothing was changed.");
            if (master.Revision != revision || !master.LauncherPoints.Equals(from))
                return (false, "Your character changed since this page loaded (a game was read back). The page now shows the new stats; nothing was changed.");
            if (Blocked(master) is { } why) return (false, why);
            var plan = Respec.Preview(master, to);
            if (!plan.Changed) return (false, "Nothing to save: the points are where they were.");
            var next = Respec.Apply(master, to);
            store.Save(next);
            var linked = plan.Games.Where(g => g.Linked).Select(g => GameInfo.Of(g.Game).Short).ToList();
            string where = linked.Count switch
            {
                0 => "Every world gets",
                1 => $"{linked[0]} gets",
                _ => $"{string.Join(", ", linked.SkipLast(1))} and {linked[^1]} get",
            };
            return (true, $"Respec saved ({Respec.Describe(from, to)}). {where} the new stats the next time you travel there.");
        }
        catch (MigrationRefusedException ex) { return (false, $"Respec refused: {ex.Message}."); }
        catch (TimeoutException ex) { return (false, ex.Message); }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        { return (false, $"The respec could not be saved ({ex.Message}). Nothing was changed."); }
    }
}
