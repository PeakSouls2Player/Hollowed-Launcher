using DSCollection.Core.Graphics;
using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Launch;
using DSCollection.Launcher.Model.Launch.Classic;
using Xunit;

namespace DSCollection.Launcher.Model.Tests;

public sealed class FrameGenStepTests
{
    private static readonly LaunchRequest Ds3 = new(Game.Ds3, null, null, null);

    private static FrameGenSettings On()
    {
        var s = new FrameGenSettings();
        s.Set(Game.Ds3, true);
        return s;
    }

    [Fact]
    public async Task Without_the_setup_the_game_boots_and_nothing_is_asked()
    {
        int asked = 0;
        var step = new FrameGenStep(On, () => "needs one-time setup", (_, _) => { asked++; return null; });
        var r = await ((IPreLaunchStep)step).RunAsync(Ds3, default);
        Assert.True(r.Ok);
        Assert.Contains("needs one-time setup", r.Message);
        Assert.True((await ((IPostExitStep)step).RunAsync(Ds3, default)).Ok);
        Assert.Equal(0, asked);
    }

    [Fact]
    public async Task A_task_that_does_not_answer_never_fails_the_boot_and_is_not_restored()
    {
        var calls = new List<bool>();
        var step = new FrameGenStep(On, () => null, (_, apply) => { calls.Add(apply); return null; });
        Assert.True((await ((IPreLaunchStep)step).RunAsync(Ds3, default)).Ok);
        await ((IPostExitStep)step).RunAsync(Ds3, default);
        Assert.Equal([true], calls);
    }

    [Fact]
    public async Task Applied_on_boot_restored_after_exit_and_off_by_default()
    {
        var calls = new List<(Game, bool)>();
        FrameGenResult? Answer(Game g, bool apply) { calls.Add((g, apply)); return new FrameGenResult("n", true, apply ? "on" : "restored"); }
        var step = new FrameGenStep(On, () => null, Answer);
        Assert.Equal("Smooth Motion on", (await ((IPreLaunchStep)step).RunAsync(Ds3, default)).Message);
        await ((IPostExitStep)step).RunAsync(Ds3, default);
        Assert.Equal([(Game.Ds3, true), (Game.Ds3, false)], calls);

        var off = new FrameGenStep(() => new FrameGenSettings(), () => null, Answer);
        Assert.Equal("Smooth Motion off", (await ((IPreLaunchStep)off).RunAsync(Ds3, default)).Message);
        Assert.False(((IPreLaunchStep)off).RunsIn(PlayMode.Classic));
        Assert.Equal(2, calls.Count);
    }

    [Fact]
    public async Task Already_on_in_nvidia_app_boots_without_asking_and_restores_nothing()
    {
        int asked = 0;
        var step = new FrameGenStep(On, () => null, (_, _) => { asked++; return null; },
            _ => new FrameGenState(SmoothMotionState.On, "Dark Souls III", FrameGen.SmoothMotion, 2, "0x5F543 = 2"));
        Assert.Equal("Smooth Motion already on in NVIDIA App (0x5F543 = 2)", (await ((IPreLaunchStep)step).RunAsync(Ds3, default)).Message);
        Assert.Equal("Smooth Motion: nothing to restore", (await ((IPostExitStep)step).RunAsync(Ds3, default)).Message);
        Assert.Equal(0, asked);
    }

    [Fact]
    public async Task A_driver_that_refuses_every_candidate_makes_the_toggle_read_only_until_one_works()
    {
        string path = Path.Combine(Path.GetTempPath(), $"framegen-unavailable-{Guid.NewGuid():N}.json");
        try
        {
            var answer = new FrameGenResult("n", false, $"{FrameGen.Unavailable} (the driver refused 0x5F543=2; legacy 0xB0D384C0=1)");
            var step = new FrameGenStep(On, () => null, (_, _) => answer, _ => null, path);
            var r = await ((IPreLaunchStep)step).RunAsync(Ds3, default);
            Assert.True(r.Ok);
            Assert.StartsWith("Smooth Motion not applied: unavailable: turn on Smooth Motion for this game in NVIDIA App", r.Message);

            static FrameGenState Off(Game _) => new(SmoothMotionState.Off, "Dark Souls III", FrameGen.SmoothMotion, null, "not set");
            Assert.Equal(new FrameGenToggle(false, "Off", "turn on Smooth Motion for this game in NVIDIA App"),
                FrameGenStep.ToggleFor(Game.Ds3, Off, () => null, path));
            Assert.Equal(new FrameGenToggle(true, "Off", null), FrameGenStep.ToggleFor(Game.Ds2, Off, () => null, path));
            Assert.Equal(new FrameGenToggle(false, "Off", "needs one-time setup"), FrameGenStep.ToggleFor(Game.Ds2, Off, () => "needs one-time setup", path));

            answer = new FrameGenResult("n", true, "on in profile \"Dark Souls III\" (0x5F543=2)");
            await ((IPreLaunchStep)step).RunAsync(Ds3, default);
            Assert.True(FrameGenStep.ToggleFor(Game.Ds3, Off, () => null, path).Editable);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Settings_round_trip_with_dsr_ds2_ds3_keys()
    {
        string path = Path.Combine(Path.GetTempPath(), $"framegen-{Guid.NewGuid():N}.json");
        try
        {
            On().Save(path);
            Assert.Contains("\"ds3\": true", File.ReadAllText(path));
            var s = FrameGenSettings.Load(path);
            Assert.True(s.IsOn(Game.Ds3));
            Assert.False(s.IsOn(Game.Dsr));
            Assert.False(FrameGenSettings.Load(path + ".missing").IsOn(Game.Ds3));
        }
        finally { File.Delete(path); }
    }
}
