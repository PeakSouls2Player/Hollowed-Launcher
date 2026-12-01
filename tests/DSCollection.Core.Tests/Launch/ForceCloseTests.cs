using DSCollection.Core.Launch;
using Xunit;

namespace DSCollection.Core.Tests.Launch;

public sealed class ForceCloseTests
{
    const int Launcher = 500;

    [Fact]
    public void Plan_ends_the_games_and_what_the_launcher_started_but_not_Steam_or_other_programs()
    {
        var ps = new List<(int, int, string)>
        {
            (10, 1, "steam.exe"),
            (11, 10, "steamwebhelper.exe"),
            (20, 10, "DarkSoulsRemastered.exe"),       // started by Steam: still ended (it is a game)
            (21, 20, "WerFault.exe"),                   // the game's own child
            (Launcher, 30, "godot.exe"),
            (501, Launcher, "me3.exe"),
            (502, 501, "me3-launcher.exe"),             // grandchild
            (503, Launcher, "DSCollection.FrameGenHelper.exe"),
            (40, 1, "chrome.exe"),
            (41, 40, "DarkSoulsIII-notes.exe"),
        };
        var plan = ForceClose.Plan(Launcher, ps);
        var ids = plan.Select(t => t.Id).ToHashSet();
        Assert.Equal(new HashSet<int> { 20, 21, 501, 502, 503 }, ids);
        Assert.DoesNotContain(Launcher, ids);
        Assert.Equal("DSR is running", plan.Single(t => t.Id == 20).Why);
    }

    [Fact]
    public void Plan_names_each_process_once_when_the_launcher_started_the_game()
    {
        var ps = new List<(int, int, string)>
        {
            (Launcher, 30, "godot.exe"),
            (601, Launcher, "DarkSoulsII.exe"),
            (602, 601, "crashpad.exe"),
        };
        var plan = ForceClose.Plan(Launcher, ps);
        Assert.Equal(2, plan.Count);
        Assert.Equal(2, plan.Select(t => t.Id).Distinct().Count());
    }

    [Fact]
    public void Plan_with_nothing_running_is_empty()
    {
        Assert.Empty(ForceClose.Plan(Launcher, [(Launcher, 30, "godot.exe"), (10, 1, "steam.exe")]));
    }
}
