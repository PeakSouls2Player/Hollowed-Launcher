using DSCollection.Core.Model;

namespace DSCollection.Core.Migration;

/// <summary>
/// The master character as the running game has it right now: the game's live character (its save slot with the live
/// gear and items) folded in with <see cref="Migrator.ReadBackDetailed"/>, on a copy, in memory only. Never saved: the real
/// read-back after the game exits stays authoritative. Pages that show the master (the shared box, per-world views)
/// follow what happens in game at once.
/// </summary>
public static class LiveMaster
{
    /// <summary>
    /// The folded copy, or <paramref name="master"/> itself (unchanged) when the read-back refuses (not the linked slot,
    /// a stale slot, no link): <paramref name="problem"/> then says why.
    /// </summary>
    public static LauncherCharacter Fold(Migrator migrator, LauncherCharacter master, Game game, GameCharacter live, out string? problem)
    {
        problem = null;
        try
        {
            var rb = migrator.ReadBackDetailed(master, game, live);
            if (rb.Problems.Count > 0) { problem = string.Join("; ", rb.Problems); return master; }
            return rb.Character;
        }
        catch (ArgumentException ex) { problem = ex.Message; return master; }
    }
}
