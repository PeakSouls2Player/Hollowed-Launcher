using System.Diagnostics;
using DSCollection.Core.Graphics;
using DSCollection.Core.Model;
using DSCollection.Core.Online;
using DSCollection.Launcher.Model.Launch;
using DSCollection.Launcher.Model.Launch.Classic;
using DSCollection.Launcher.Model.OneCharacter;
using DSCollection.Launcher.Model.Tests.ModMount;

namespace DSCollection.Launcher.Model.Tests.Round6Wiring;

/// <summary>
/// Round 6: the frame-gen thread's <see cref="FrameGenStep"/> registered by <see cref="LauncherWiring.Install"/> right after
/// the mod mount, restored after the unmount, its start-up restore started next to the mount recovery, and never failing a
/// boot. Every test fakes the settings, the GPU check, the elevated task and the start-up restore, so nothing reads the real
/// %LocalAppData%\DSCollection (framegen.json, framegen-restore.json) or talks to a driver. The launcher folder is a temp one.
/// </summary>
public sealed class FrameGenWiringTests : IDisposable
{
    readonly WiringFixture _f = new();

    public void Dispose() => _f.Dispose();

    static readonly SteamOnlineState Offline = new(SteamMode.Offline, "Steam runs in offline mode for player", []);
    static LaunchRequest Collection(Game g) => new(g, null, null, null);
    static LaunchRequest Classic(Game g) => new(g, null, null, null, PlayMode.Classic);

    /// <summary>The fake task: every call (game, apply) in order; <see cref="Answer"/> decides the reply.</summary>
    sealed class FakeTask
    {
        public List<(Game Game, bool Apply)> Calls { get; } = [];
        public Func<Game, bool, FrameGenResult?> Answer { get; set; } = (_, apply) => new("n", true, apply ? "on (fake)" : "restored (fake)");
        public FrameGenResult? Request(Game g, bool apply) { lock (Calls) Calls.Add((g, apply)); return Answer(g, apply); }
    }

    static FrameGenSettings AllOn()
    {
        var s = new FrameGenSettings();
        foreach (var g in new[] { Game.Dsr, Game.Ds2, Game.Ds3 }) s.Set(g, true);
        return s;
    }

    sealed class Starter : IGameStarter
    {
        public List<Game> Started { get; } = [];
        public string Describe(Game game) => "fake start";
        public Process? Start(Game game) { Started.Add(game); return null; }
    }

    sealed record Rig(GameLauncher Launcher, LauncherWiring Wiring, FakeTask Task, Starter Retail, List<string> Recovered);

    /// <summary>The wiring without mods (DS3 with no character starts as it is, so a launch gets to the start).</summary>
    Rig Wire(Func<FrameGenSettings>? settings = null, Func<string>? recover = null, IEnumerable<IPreLaunchStep>? after = null)
    {
        var task = new FakeTask();
        var recovered = new List<string>();
        var launcher = new GameLauncher(_f.Settings) { Me3DataDirectory = _f.DataDir, ClassicStarter = new ClassicFake() };
        var retail = new Starter();
        var svc = new OneCharacterService(new CharacterStore(_f.P("store"))) { IsGameRunning = _ => false, FindSave = _ => null };
        var frameGen = new FrameGenStep(settings ?? AllOn, () => null, task.Request);
        var w = LauncherWiring.Install(launcher, svc, () => Offline, (_, _) => Task.FromResult<IGameStarter?>(retail),
            frameGen: frameGen, recoverFrameGen: recover ?? (() => { lock (recovered) recovered.Add("recover"); return "nothing to restore"; }));
        foreach (var s in after ?? []) launcher.AddStep(s);
        return new Rig(launcher, w, task, retail, recovered);
    }

    [Fact]
    public async Task With_mods_frame_gen_comes_right_after_the_mount_and_its_restore_right_after_the_unmount()
    {
        var mods = _f.Mods();
        var launcher = new GameLauncher(_f.Settings);
        var svc = new OneCharacterService(new CharacterStore(_f.P("store"))) { FindSave = _ => null };   // isolation: never scan the real save folders
        int recoveries = 0;
        var step = new FrameGenStep(AllOn, () => null, (_, _) => null);
        var w = LauncherWiring.Install(launcher, svc, () => SteamOnlineState.Failed("test"), mods: mods,
            frameGen: step, recoverFrameGen: () => { Interlocked.Increment(ref recoveries); return "nothing to restore"; });
        Assert.Collection(launcher.Steps,
            s => Assert.Same(mods.Step, s),
            s => Assert.Same(w.FrameGen, s),
            s => Assert.IsType<OfflineGuardStep>(s),
            s => Assert.IsType<OnlineGuardStep>(s),
            s => Assert.IsType<SaveWriteStep>(s));
        Assert.Same(step, w.FrameGen!.Inner);
        Assert.Equal([mods.UnmountStep, w.FrameGen, w.ReadBack], w.PostExitSteps(Collection(Game.Dsr)));
        Assert.Empty(w.PostExitSteps(Classic(Game.Dsr)));
        Assert.False(w.FrameGen.RunsIn(PlayMode.Classic));
        Assert.True(w.FrameGen.RunsIn(PlayMode.Collection));
        Assert.Equal("nothing to restore", await w.FrameGenRecovery!);
        Assert.Equal(1, recoveries);
    }

    [Fact]
    public void Without_frame_gen_the_wiring_is_as_before_and_no_restore_runs()
    {
        var launcher = new GameLauncher(_f.Settings);
        var w = LauncherWiring.Install(launcher, new OneCharacterService(new CharacterStore(_f.P("store"))) { FindSave = _ => null }, () => Offline);
        Assert.Null(w.FrameGen);
        Assert.Null(w.FrameGenRecovery);
        Assert.Equal(3, launcher.Steps.Count);
        Assert.Equal([w.ReadBack], w.PostExitSteps(Collection(Game.Ds3)));
    }

    [Fact]
    public async Task Without_mods_frame_gen_is_first_and_a_collection_launch_applies_it_after_the_start_up_restore()
    {
        var order = new List<string>();
        var gate = new ManualResetEventSlim(false);
        var rig = Wire(recover: () => { gate.Wait(TimeSpan.FromSeconds(3)); lock (order) order.Add("start-up restore"); return "DS3: restored (fake)"; });
        rig.Task.Answer = (g, apply) => { lock (order) order.Add(apply ? $"apply {g}" : $"restore {g}"); return new("n", true, apply ? "on (fake)" : "restored (fake)"); };
        Assert.Same(rig.Wiring.FrameGen, rig.Launcher.Steps[0]);
        Assert.Equal([rig.Wiring.FrameGen!, rig.Wiring.ReadBack], rig.Wiring.PostExitSteps(Collection(Game.Ds3)));

        var launch = rig.Launcher.LaunchAsync(Collection(Game.Ds3));
        await Task.Delay(100);
        gate.Set();                                                             // the start-up restore finishes after the launch began
        var o = await launch;
        Assert.True(o.Started, string.Join("\n", o.Log));
        Assert.Equal(["start-up restore", "apply Ds3"], order);                  // never at the same time
        Assert.Contains(o.Log, l => l == "Frame generation: Smooth Motion on (fake)");
        Assert.Equal("DS3: restored (fake)", await rig.Wiring.FrameGenRecovery!);

        // After the exit: the post-exit restore, once.
        foreach (var s in rig.Wiring.PostExitSteps(Collection(Game.Ds3)).OfType<FrameGenLaunchStep>())
            Assert.Equal("Smooth Motion: restored (fake)", (await ((IPostExitStep)s).RunAsync(Collection(Game.Ds3), default)).Message);
        Assert.Equal([(Game.Ds3, true), (Game.Ds3, false)], rig.Task.Calls);
    }

    [Fact]
    public async Task Frame_gen_never_fails_a_boot()
    {
        // The task throws, the task refuses, the settings cannot be read, the start-up restore throws: the game starts every time.
        var cases = new (string What, Func<FrameGenSettings>? Settings, Func<Game, bool, FrameGenResult?>? Answer, string Expect)[]
        {
            ("task throws", null, (_, _) => throw new InvalidOperationException("NVAPI -137"), "Smooth Motion not applied (InvalidOperationException: NVAPI -137); booting without it"),
            ("task refuses", null, (_, _) => new FrameGenResult("n", false, "the driver said no"), "Smooth Motion not applied: the driver said no; booting without it"),
            ("settings unreadable", () => throw new UnauthorizedAccessException("framegen.json is locked"), null, "Smooth Motion not applied (UnauthorizedAccessException: framegen.json is locked); booting without it"),
        };
        foreach (var (what, settings, answer, expect) in cases)
        {
            var rig = Wire(settings, recover: () => throw new IOException("restore file locked"));
            if (answer != null) rig.Task.Answer = answer;
            var o = await rig.Launcher.LaunchAsync(Collection(Game.Ds3));
            Assert.True(o.Started, $"{what}: {string.Join("\n", o.Log)}");
            Assert.Contains(o.Log, l => l == $"Frame generation: {expect}");
            Assert.Equal([Game.Ds3], rig.Retail.Started);
            Assert.StartsWith("the start-up restore failed (IOException: restore file locked)", await rig.Wiring.FrameGenRecovery!);
        }
    }

    [Fact]
    public async Task A_classic_launch_never_runs_frame_gen()
    {
        var rig = Wire();
        await rig.Wiring.FrameGenRecovery!;
        var o = await rig.Launcher.LaunchAsync(Classic(Game.Ds3));
        Assert.DoesNotContain(o.Log, l => l.StartsWith("Frame generation:", StringComparison.Ordinal));
        Assert.Empty(rig.Task.Calls);
        Assert.Empty(rig.Wiring.PostExitSteps(Classic(Game.Ds3)));
        // Called directly with a Classic request, the wrapper still does nothing.
        Assert.Equal("Classic: no frame generation", (await ((IPreLaunchStep)rig.Wiring.FrameGen!).RunAsync(Classic(Game.Ds3), default)).Message);
        Assert.Empty(rig.Task.Calls);
    }

    [Fact]
    public async Task A_launch_that_does_not_start_after_frame_gen_applied_puts_the_values_back()
    {
        var rig = Wire(after: [new ProbeStep("Refuser", _ => StepResult.Abort("refused (test)"))]);
        var o = await rig.Launcher.LaunchAsync(Collection(Game.Ds3));
        Assert.False(o.Started);
        Assert.Empty(rig.Retail.Started);
        Assert.Equal([(Game.Ds3, true), (Game.Ds3, false)], rig.Task.Calls);
        Assert.Contains(o.Log, l => l == "Frame generation: Smooth Motion: restored (fake)");
        // Nothing left: the post-exit recovery says nothing and asks nothing.
        var log = await rig.Wiring.RunAfterExitAsync(Collection(Game.Ds3), o, DateTime.UtcNow, findTimeout: TimeSpan.FromMilliseconds(50));
        Assert.DoesNotContain(log, l => l.StartsWith("Frame generation:", StringComparison.Ordinal));
        Assert.Equal(2, rig.Task.Calls.Count);
    }

    [Fact]
    public async Task A_game_never_seen_after_the_start_still_gets_its_values_back()
    {
        var rig = Wire();
        var o = await rig.Launcher.LaunchAsync(Collection(Game.Ds3));
        Assert.True(o.Started);
        // The fake start has no process and no DarkSoulsIII.exe ever appears: the post-exit steps do not run, the restore does.
        var log = await rig.Wiring.RunAfterExitAsync(Collection(Game.Ds3), o, DateTime.UtcNow, findTimeout: TimeSpan.FromMilliseconds(50));
        Assert.Contains(log, l => l.Contains("not seen running", StringComparison.Ordinal));
        Assert.Contains(log, l => l == "Frame generation: Smooth Motion: restored (fake)");
        Assert.Equal([(Game.Ds3, true), (Game.Ds3, false)], rig.Task.Calls);
    }

    [Fact]
    public async Task A_late_recovery_never_restores_a_newer_launchs_values()
    {
        var rig = Wire();
        var first = await rig.Launcher.LaunchAsync(Collection(Game.Ds3));
        Assert.True(first.Started);
        // The first launch's post-exit wait is still looking for the game when a newer launch applies its own values.
        var older = rig.Wiring.RunAfterExitAsync(Collection(Game.Ds3), first, DateTime.UtcNow, findTimeout: TimeSpan.FromMilliseconds(300));
        await Task.Delay(50);
        var newer = await rig.Launcher.LaunchAsync(Collection(Game.Ds3));
        Assert.True(newer.Started);
        var log = await older;
        Assert.DoesNotContain(log, l => l.StartsWith("Frame generation:", StringComparison.Ordinal));
        Assert.Equal([(Game.Ds3, true), (Game.Ds3, true)], rig.Task.Calls);    // the newer launch's values stay
    }
}
