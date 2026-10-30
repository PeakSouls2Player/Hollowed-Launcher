using System.Diagnostics;
using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Inventory;
using DSCollection.Launcher.Model.Launch;
using DSCollection.Launcher.Model.Saves;

namespace DSCollection.Launcher.Model.Tests;

public sealed class LaunchTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("dsc-launcher-").FullName;

    public void Dispose() => Directory.Delete(_dir, true);

    sealed class FakeStarter : IGameStarter
    {
        public List<Game> Started { get; } = [];
        public string Describe(Game game) => "fake";
        public Process? Start(Game game) { Started.Add(game); return null; }
    }

    sealed class Step(bool ok) : IPreLaunchStep
    {
        public string Name => ok ? "ok-step" : "failing-step";
        public Task<StepResult> RunAsync(LaunchRequest request, CancellationToken cancel) =>
            Task.FromResult(ok ? StepResult.Done("fine") : StepResult.Abort("save writer refused"));
    }

    [Fact]
    public async Task A_failing_step_stops_the_launch()
    {
        var starter = new FakeStarter();
        var launcher = new GameLauncher(new LauncherSettings()) { StarterOverride = (_, _) => Task.FromResult<IGameStarter?>(starter) };
        launcher.AddStep(new Step(true));
        launcher.AddStep(new Step(false));
        var outcome = await launcher.LaunchAsync(new LaunchRequest(Game.Ds3, null, null, null));
        Assert.False(outcome.Started);
        Assert.Empty(starter.Started);
        Assert.Contains(outcome.Log, l => l.Contains("save writer refused"));
    }

    [Fact]
    public async Task Steps_run_before_the_start_gate_opens_and_the_game_waits_for_it()
    {
        var starter = new FakeStarter();
        var launcher = new GameLauncher(new LauncherSettings()) { StarterOverride = (_, _) => Task.FromResult<IGameStarter?>(starter) };
        launcher.AddStep(new Step(true));
        var gate = new TaskCompletionSource();
        var launch = launcher.LaunchAsync(new LaunchRequest(Game.Ds3, null, null, null), default, gate.Task);
        await Task.Delay(100);
        Assert.False(launch.IsCompleted);
        Assert.Empty(starter.Started);
        gate.SetResult();
        var outcome = await launch;
        Assert.True(outcome.Started);
        Assert.Equal([Game.Ds3], starter.Started);
        Assert.Contains(outcome.Log, l => l.StartsWith("Step timing: ok-step ") && l.EndsWith(" ms in all"));
    }

    [Fact]
    public async Task A_failing_step_never_waits_for_the_gate()
    {
        var launcher = new GameLauncher(new LauncherSettings());
        launcher.AddStep(new Step(false));
        var outcome = await launcher.LaunchAsync(new LaunchRequest(Game.Ds3, null, null, null), default, new TaskCompletionSource().Task);
        Assert.False(outcome.Started);
    }

    [Fact]
    public async Task Pending_loadout_is_recorded_before_the_game_starts()
    {
        var starter = new FakeStarter();
        var launcher = new GameLauncher(new LauncherSettings()) { StarterOverride = (_, _) => Task.FromResult<IGameStarter?>(starter) };
        launcher.AddStep(new PendingLoadoutStep(_dir));
        var lo = new Loadout([2000000, null, null], [null, null, null], 21000000, null, null, null, [null, null, null, null], []);
        var outcome = await launcher.LaunchAsync(new LaunchRequest(Game.Ds3, @"C:\saves\DS30000.sl2", 0, lo));
        Assert.True(outcome.Started);
        Assert.Equal([Game.Ds3], starter.Started);
        var pending = PendingLoadout.Load(Game.Ds3, _dir);
        Assert.NotNull(pending);
        Assert.Equal(21000000, pending.Loadout.Head);
        Assert.Equal(2000000, pending.Loadout.RightHand[0]);
        Assert.Equal(0, pending.Slot);
    }

    [Fact]
    public async Task A_refused_online_launch_aborts_and_the_booter_gets_the_start_action()
    {
        var launcher = new GameLauncher(new LauncherSettings())
        {
            StarterOverride = (_, _) => throw new InvalidOperationException("server says the mod hash does not match"),
        };
        var refused = await launcher.LaunchAsync(new LaunchRequest(Game.Ds3, null, null, null));
        Assert.False(refused.Started);
        Assert.Contains(refused.Log, l => l.Contains("mod hash"));

        var starter = new FakeStarter();
        var booted = new List<Game>();
        launcher.StarterOverride = (_, _) => Task.FromResult<IGameStarter?>(starter);
        launcher.Booter = (game, start, _) => { booted.Add(game); start(); return Task.FromResult("Boot result: Ok"); };
        var ok = await launcher.LaunchAsync(new LaunchRequest(Game.Ds2, null, null, null));
        Assert.True(ok.Started);
        Assert.Equal([Game.Ds2], booted);
        Assert.Equal([Game.Ds2], starter.Started);
        Assert.Contains("Boot result: Ok", ok.Log);
    }

    [Fact]
    public void Default_starter_uses_steam_and_a_configured_program_wins()
    {
        var settings = new LauncherSettings();
        var starter = new SettingsStarter(settings);
        Assert.Equal("steam://rungameid/374320", starter.StartInfo(Game.Ds3).FileName);
        Assert.Equal("steam://rungameid/335300", starter.StartInfo(Game.Ds2).FileName);
        Assert.Equal("steam://rungameid/570940", starter.StartInfo(Game.Dsr).FileName);
        settings.For(Game.Ds3).LaunchProgram = @"C:\Modding\me2\launchmod_darksouls3.bat";
        Assert.Equal(@"C:\Modding\me2\launchmod_darksouls3.bat", starter.StartInfo(Game.Ds3).FileName);
    }

    [Fact]
    public void Settings_round_trip_and_survive_a_broken_file()
    {
        string path = Path.Combine(_dir, "launcher.json");
        var s = new LauncherSettings { ShownGame = Game.Ds2, Ds3DataDirs = [@"D:\ds3"] };
        s.For(Game.Ds2).Slot = 3;
        s.Save(path);
        var back = LauncherSettings.Load(path);
        Assert.Equal(Game.Ds2, back.ShownGame);
        Assert.Equal(3, back.For(Game.Ds2).Slot);
        Assert.Equal([@"D:\ds3"], back.Ds3DataDirs);
        File.WriteAllText(path, "{ not json");
        Assert.Equal(Game.Ds3, LauncherSettings.Load(path).ShownGame);
    }

    [Fact]
    public void Save_locator_finds_saves_newest_first()
    {
        string docs = Path.Combine(_dir, "docs"), appData = Path.Combine(_dir, "appdata");
        string dsr = Path.Combine(docs, "NBGI", "DARK SOULS REMASTERED", "12345678", "DRAKS0005.sl2");
        string ds3a = Path.Combine(appData, "DarkSoulsIII", "0110000100bc614e", "DS30000.sl2");
        string ds3b = Path.Combine(appData, "DarkSoulsIII", "0110000100bc614e", "BonfireCollection.sl2");
        foreach (var f in new[] { dsr, ds3a, ds3b }) { Directory.CreateDirectory(Path.GetDirectoryName(f)!); File.WriteAllText(f, ""); }
        File.SetLastWriteTimeUtc(ds3a, new DateTime(2026, 1, 1));
        File.SetLastWriteTimeUtc(ds3b, new DateTime(2026, 2, 1));

        Assert.Equal(dsr, Assert.Single(SaveLocator.Find(Game.Dsr, docs, appData)).Path);
        Assert.Empty(SaveLocator.Find(Game.Ds2, docs, appData));
        var ds3 = SaveLocator.Find(Game.Ds3, docs, appData);
        Assert.Equal([ds3b, ds3a], ds3.Select(f => f.Path));
        Assert.Equal(ds3a, SaveLocator.Pick(Game.Ds3, ds3a, ds3)!.Path);
        Assert.Equal(ds3b, SaveLocator.Pick(Game.Ds3, Path.Combine(_dir, "gone.sl2"), ds3)!.Path);
    }
}
