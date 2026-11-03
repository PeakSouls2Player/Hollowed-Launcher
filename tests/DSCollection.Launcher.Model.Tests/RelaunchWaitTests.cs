using DSCollection.Launcher.Model.Launch;

namespace DSCollection.Launcher.Model.Tests;

/// <summary>
/// PostExit.RelaunchWait: a short life with a clean exit may be Steam's hand-off (6bbb04f: the real game comes after the
/// sign-in), so it is waited for long; a process that died (crash status, or ended by force) is not started again, so its
/// mods are not kept mounted for minutes (real DSR run 2026-11-03: 10 minutes after a kill).
/// </summary>
public class RelaunchWaitTests
{
    static readonly TimeSpan Short = TimeSpan.FromSeconds(20), Long = TimeSpan.FromMinutes(5);

    [Fact]
    public void A_quick_clean_exit_is_waited_for_as_a_steam_hand_off()
    {
        Assert.Equal(PostExit.RelaunchAfterHandOff, PostExit.RelaunchWait(Short, 0, null));
        // An exit code that cannot be read is treated the same: the hand-off guard stays.
        Assert.Equal(PostExit.RelaunchAfterHandOff, PostExit.RelaunchWait(Short, null, null));
        // Another plain non-zero exit may still be a hand-off.
        Assert.Equal(PostExit.RelaunchAfterHandOff, PostExit.RelaunchWait(Short, 1, null));
    }

    [Fact]
    public void A_quick_crash_or_kill_only_settles()
    {
        Assert.Equal(PostExit.RelaunchSettle, PostExit.RelaunchWait(Short, unchecked((int)0xC00000FD), null));
        Assert.Equal(PostExit.RelaunchSettle, PostExit.RelaunchWait(Short, unchecked((int)0xC0000005), null));
        Assert.Equal(PostExit.RelaunchSettle, PostExit.RelaunchWait(Short, -1, null));
    }

    [Fact]
    public void A_long_life_only_settles_whatever_the_exit()
    {
        Assert.Equal(PostExit.RelaunchSettle, PostExit.RelaunchWait(Long, 0, null));
        Assert.Equal(PostExit.RelaunchSettle, PostExit.RelaunchWait(Long, -1, null));
    }

    [Fact]
    public void A_callers_find_timeout_bounds_both_waits()
    {
        var f = TimeSpan.FromSeconds(3);
        Assert.Equal(f, PostExit.RelaunchWait(Short, 0, f));
        Assert.Equal(f, PostExit.RelaunchWait(Short, -1, f));
        Assert.Equal(PostExit.RelaunchSettle, PostExit.RelaunchWait(Long, 0, TimeSpan.FromMinutes(1)));
    }
}
