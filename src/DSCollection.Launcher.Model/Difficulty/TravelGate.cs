namespace DSCollection.Launcher.Model.Difficulty;

/// <summary>
/// What becomes of a bonfire picked in a game's own Travel menu (the overlay pipe's "travel" line) when the launcher is
/// not free to start a trip. The pick only ever comes from a game in the world, so a launch still under way whose boot
/// last reported "world" for the game that sent it is that game's own arrival: its curtain is still lifting. That pick
/// waits and runs as soon as the curtain has lifted. Anything else (a trip already leaving, a second pick waiting, a
/// boot not yet in the world) is refused out loud. Before 2026-11-07 every one of these was dropped without a word: the
/// crossplay acceptance run picked 5 s after DS3's warp landed and nothing happened.
/// </summary>
public static class TravelGate
{
    public enum Verdict
    {
        /// <summary>Free: the trip starts now.</summary>
        Go,
        /// <summary>The arrival's curtain is still lifting: run the pick right after it lifts.</summary>
        Queue,
        /// <summary>Busy: no trip; the game shows <see cref="BusyToast"/>.</summary>
        Busy,
    }

    public const string BusyToast = "Travel is busy, try again in a moment";

    /// <param name="launching">A launch or trip is under way (the launcher's _launching).</param>
    /// <param name="curtainVisible">The travel curtain is up.</param>
    /// <param name="bootStage">The last stage the running boot reported ("menus", "loading", "world"); null or empty
    /// when none since the trip began.</param>
    /// <param name="fromRunningGame">The pick came from the game the launcher is running and linked to.</param>
    /// <param name="pickQueued">A pick is already waiting for the curtain.</param>
    public static Verdict ForGamePick(bool launching, bool curtainVisible, string? bootStage, bool fromRunningGame, bool pickQueued)
    {
        if (!launching && !curtainVisible) return Verdict.Go;
        if (bootStage == "world" && fromRunningGame && !pickQueued) return Verdict.Queue;
        return Verdict.Busy;
    }
}
