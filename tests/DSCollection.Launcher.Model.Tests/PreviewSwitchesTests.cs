using DSCollection.Launcher.Model.Launch;

namespace DSCollection.Launcher.Model.Tests;

public class PreviewSwitchesTests
{
    static Func<string, string?> Env(params (string Name, string Value)[] vars) =>
        name => vars.FirstOrDefault(v => v.Name == name).Value;

    [Fact]
    public void Real_games_count_in_a_normal_run_even_with_the_switch_set()
    {
        Assert.False(PreviewSwitches.IgnoreRealGames(Env()));
        Assert.False(PreviewSwitches.IgnoreRealGames(Env(("DSC_PREVIEW_IGNORE_REAL_GAMES", "1"))));
    }

    [Fact]
    public void Only_the_simulation_with_the_switch_ignores_real_games()
    {
        Assert.False(PreviewSwitches.IgnoreRealGames(Env(("DSC_PREVIEW_GAMEACTIVE", "handoff"))));
        Assert.False(PreviewSwitches.IgnoreRealGames(Env(("DSC_PREVIEW_GAMEACTIVE", "handoff"), ("DSC_PREVIEW_IGNORE_REAL_GAMES", "0"))));
        Assert.False(PreviewSwitches.IgnoreRealGames(Env(("DSC_PREVIEW_GAMEACTIVE", ""), ("DSC_PREVIEW_IGNORE_REAL_GAMES", "1"))));
        Assert.True(PreviewSwitches.IgnoreRealGames(Env(("DSC_PREVIEW_GAMEACTIVE", "handoff"), ("DSC_PREVIEW_IGNORE_REAL_GAMES", "1"))));
        Assert.True(PreviewSwitches.IgnoreRealGames(Env(("DSC_PREVIEW_GAMEACTIVE", "1"), ("DSC_PREVIEW_IGNORE_REAL_GAMES", "1"))));
    }

    [Fact]
    public void A_screenshot_sheet_run_ignores_real_games()
    {
        Assert.True(PreviewSwitches.IgnoreRealGames(Env(("DSC_SCREENSHOT", "1"), ("DSC_CODEX_SHEET", @"C:\shots"))));
        Assert.True(PreviewSwitches.IgnoreRealGames(Env(("DSC_SCREENSHOT", "1"), ("DSC_NPC_SHEET", @"C:\shots"))));
        Assert.False(PreviewSwitches.IgnoreRealGames(Env(("DSC_SCREENSHOT", "1"))));
        Assert.False(PreviewSwitches.IgnoreRealGames(Env(("DSC_CODEX_SHEET", @"C:\shots"))));
    }
}
