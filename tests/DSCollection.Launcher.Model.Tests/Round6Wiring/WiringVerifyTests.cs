using System.Diagnostics;
using DSCollection.Core.Graphics;
using DSCollection.Core.Model;
using DSCollection.Core.Online;
using DSCollection.Launcher.Model.Launch;
using DSCollection.Launcher.Model.OneCharacter;
using DSCollection.Launcher.Model.Tests.ModMount;

namespace DSCollection.Launcher.Model.Tests.Round6Wiring;

/// <summary>
/// Round 6 verification of <see cref="FrameGenLaunchStep"/>: travel (one game closes, the next one launches while the
/// first one's post-exit wait is still unmounting) must not hand one game's restore the other game's values, and the
/// elevated task (one request file, FrameGenTask.Request) is never asked two things at once. Fake task, fake start-up
/// restore, temp launcher folder: nothing reads the real %LocalAppData%\DSCollection or talks to a driver.
/// </summary>
public sealed class WiringVerifyTests : IDisposable
{
    readonly WiringFixture _f = new();

    public void Dispose() => _f.Dispose();

    static readonly SteamOnlineState Offline = new(SteamMode.Offline, "Steam runs in offline mode for player", []);
    static LaunchRequest Collection(Game g) => new(g, null, null, null);

    /// <summary>A fake elevated task that records its calls and how many ran at the same time.</summary>
    sealed class SlowTask
    {
        int _now;
        public int MaxAtOnce;
        public TimeSpan Delay { get; set; } = TimeSpan.Zero;
        public List<(Game Game, bool Apply)> Calls { get; } = [];
        public FrameGenResult? Request(Game g, bool apply)
        {
            int n = Interlocked.Increment(ref _now);
            lock (Calls) { Calls.Add((g, apply)); MaxAtOnce = Math.Max(MaxAtOnce, n); }
            if (Delay > TimeSpan.Zero) Thread.Sleep(Delay);
            Interlocked.Decrement(ref _now);
            return new("n", true, apply ? "on (fake)" : "restored (fake)");
        }
    }

    sealed class Starter : IGameStarter
    {
        public List<Game> Started { get; } = [];
        public string Describe(Game game) => "fake start";
        public Process? Start(Game game) { lock (Started) Started.Add(game); return null; }
    }

    static FrameGenSettings AllOn()
    {
        var s = new FrameGenSettings();
        foreach (var g in new[] { Game.Dsr, Game.Ds2, Game.Ds3 }) s.Set(g, true);
        return s;
    }

    (GameLauncher Launcher, LauncherWiring Wiring, SlowTask Task) Wire()
    {
        var task = new SlowTask();
        var launcher = new GameLauncher(_f.Settings) { Me3DataDirectory = _f.DataDir };
        var retail = new Starter();
        var svc = new OneCharacterService(new CharacterStore(_f.P("store"))) { IsGameRunning = _ => false, FindSave = _ => null };
        var w = LauncherWiring.Install(launcher, svc, () => Offline, (_, _) => Task.FromResult<IGameStarter?>(retail),
            frameGen: new FrameGenStep(AllOn, () => null, task.Request), recoverFrameGen: () => "nothing to restore");
        return (launcher, w, task);
    }

    [Fact]
    public async Task Travel_the_first_games_late_post_exit_never_restores_the_next_games_values()
    {
        var (launcher, w, task) = Wire();
        await w.FrameGenRecovery!;
        var ds3 = Collection(Game.Ds3);
        Assert.True((await launcher.LaunchAsync(ds3)).Started);
        // Travel: DS3 quits and closes, DSR launches; DS3's post-exit wait saw the exit but is still unmounting.
        // (DSR's frame-gen step run directly: this rig has no master, so DSR's save write would stop its launch.)
        var dsr = Collection(Game.Dsr);
        var applied = await ((IPreLaunchStep)w.FrameGen!).RunAsync(dsr, default);
        Assert.True(applied.Ok, applied.Message);
        var post = (IPostExitStep)w.FrameGen!;
        var late = await post.RunAsync(ds3, default);

        Assert.DoesNotContain((Game.Dsr, false), task.Calls);                  // DSR keeps Smooth Motion while it runs
        Assert.Contains((Game.Ds3, false), task.Calls);                        // and DS3's values were put back, not lost
        Assert.Equal("Smooth Motion: restored (fake)", late.Message);          // by DS3's own (late) post-exit

        // DSR's own post-exit restores DSR's values, once.
        Assert.Equal("Smooth Motion: restored (fake)", (await post.RunAsync(dsr, default)).Message);
        Assert.Equal([(Game.Ds3, true), (Game.Dsr, true), (Game.Ds3, false), (Game.Dsr, false)], task.Calls);
    }

    [Fact]
    public async Task The_elevated_task_is_never_asked_two_things_at_once()
    {
        var (launcher, w, task) = Wire();
        await w.FrameGenRecovery!;
        var ds3 = Collection(Game.Ds3);
        Assert.True((await launcher.LaunchAsync(ds3)).Started);
        task.Delay = TimeSpan.FromMilliseconds(400);
        // DS3's post-exit restore is talking to the task when DSR's launch wants to apply its values.
        var restore = ((IPostExitStep)w.FrameGen!).RunAsync(ds3, default);
        await Task.Delay(100);
        var o = await ((IPreLaunchStep)w.FrameGen!).RunAsync(Collection(Game.Dsr), default);
        await restore;
        Assert.True(o.Ok, o.Message);
        Assert.Equal(1, task.MaxAtOnce);
        Assert.Equal([(Game.Ds3, true), (Game.Ds3, false), (Game.Dsr, true)], task.Calls);
    }

    [Fact]
    public async Task A_relaunch_of_the_same_game_keeps_its_values_and_its_own_post_exit_restores_them()
    {
        var (launcher, w, task) = Wire();
        await w.FrameGenRecovery!;
        var first = Collection(Game.Ds3);
        Assert.True((await launcher.LaunchAsync(first)).Started);
        var second = Collection(Game.Ds3);
        Assert.True((await launcher.LaunchAsync(second)).Started);
        var post = (IPostExitStep)w.FrameGen!;
        // The first launch's post-exit, late (its request object, not the newer one): the newer launch's values stay.
        var late = await post.RunAsync(first, default);
        Assert.Equal([(Game.Ds3, true), (Game.Ds3, true)], task.Calls);
        Assert.EndsWith("nothing to restore", late.Message, StringComparison.Ordinal);
        Assert.Equal("Smooth Motion: restored (fake)", (await post.RunAsync(second, default)).Message);
        Assert.Equal([(Game.Ds3, true), (Game.Ds3, true), (Game.Ds3, false)], task.Calls);
    }

    [Fact]
    public void The_call_site_must_pass_the_settings_ds3_savefile_or_the_save_write_and_me3_disagree()
    {
        // launcher.json with another me3 savefile: me3 plays Mine.sl2 (Me3Options), so the save write must take Mine.sl2 too.
        var settings = new LauncherSettings { Ds3Savefile = "Mine.sl2" };
        Assert.Equal("Mine.sl2", settings.Me3Options().Savefile);
        var plain = LauncherWiring.Install(new GameLauncher(settings), new OneCharacterService(new CharacterStore(_f.P("a"))) { FindSave = _ => null }, () => Offline);
        Assert.Equal("BonfireCollection.sl2", plain.SaveWrite.CollectionSaveName(Game.Ds3));   // the default: not what me3 plays
        var named = LauncherWiring.Install(new GameLauncher(settings),
            new OneCharacterService(new CharacterStore(_f.P("b"))) { FindSave = _ => null, CollectionSaveName = SaveWriteStep.CollectionSaveNameFrom(settings) }, () => Offline);
        Assert.Equal("Mine.sl2", named.SaveWrite.CollectionSaveName(Game.Ds3));
        Assert.Equal("Mine.sl2", named.ReadBack.CollectionSaveName(Game.Ds3));
    }
}
