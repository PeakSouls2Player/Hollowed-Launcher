using DSCollection.Launcher.Model.Difficulty;
using static DSCollection.Launcher.Model.Difficulty.TravelGate;

namespace DSCollection.Launcher.Model.Tests;

/// <summary>
/// A bonfire picked in a game's own Travel menu while the launcher is busy: queued behind the arrival's curtain, else
/// refused with a toast; never dropped without a word (crossplay acceptance run, 2026-11-06 21:36).
/// </summary>
public class TravelGateTests
{
    [Fact]
    public void Free_launcher_starts_the_trip()
    {
        Assert.Equal(Verdict.Go, ForGamePick(launching: false, curtainVisible: false, bootStage: "world", fromRunningGame: true, pickQueued: false));
        Assert.Equal(Verdict.Go, ForGamePick(false, false, null, false, false));
    }

    [Fact]
    public void A_pick_while_the_arrival_curtain_lifts_is_queued()
    {
        // The acceptance run: DS3's warp landed, its curtain still up, the self-test picked DS2 5 s later.
        Assert.Equal(Verdict.Queue, ForGamePick(launching: true, curtainVisible: true, bootStage: "world", fromRunningGame: true, pickQueued: false));
        Assert.Equal(Verdict.Queue, ForGamePick(launching: true, curtainVisible: false, bootStage: "world", fromRunningGame: true, pickQueued: false));
        Assert.Equal(Verdict.Queue, ForGamePick(launching: false, curtainVisible: true, bootStage: "world", fromRunningGame: true, pickQueued: false));
    }

    [Fact]
    public void Other_blocked_states_are_busy_not_silent()
    {
        // A trip already leaving: the stage was reset when it began.
        Assert.Equal(Verdict.Busy, ForGamePick(true, true, null, true, false));
        Assert.Equal(Verdict.Busy, ForGamePick(true, true, "", true, false));
        // The boot is not in the world yet.
        Assert.Equal(Verdict.Busy, ForGamePick(true, true, "loading", true, false));
        // From a game that is not the one running and linked.
        Assert.Equal(Verdict.Busy, ForGamePick(true, true, "world", false, false));
        // A second pick while one already waits.
        Assert.Equal(Verdict.Busy, ForGamePick(true, true, "world", true, true));
        Assert.False(string.IsNullOrWhiteSpace(BusyToast));
    }
}
