using System.Diagnostics;
using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Launch;
using DSCollection.Launcher.Model.Launch.Classic;

namespace DSCollection.Launcher.Model.Tests.ModMount;

/// <summary>
/// Adversarial review of the launch wiring (2026-10-30): the races and error paths in which a Collection launch would start
/// the game unmounted (silent vanilla) or leave the mod mounted after a launch that never started.
/// </summary>
public sealed class WiringAdversarialTests : IDisposable
{
    readonly WiringFixture _f = new();

    public void Dispose() => _f.Dispose();

    static LaunchRequest Collection(Game g) => new(g, null, null, null);

    (GameLauncher Launcher, ModMountWiring Mods, FakeStarter Starter) Launcher(ModMountWiring? mods = null)
    {
        mods ??= _f.Mods();
        var launcher = new GameLauncher(_f.Settings) { Me3DataDirectory = _f.DataDir };
        var starter = new FakeStarter();
        launcher.StarterOverride = (_, _) => Task.FromResult<IGameStarter?>(starter);
        launcher.AddStep(new PlayModeStep(_f.Profiles(), g => ClassicFiles.For(g, _f.Settings, null), mods));
        launcher.AddStep(mods.Step);
        return (launcher, mods, starter);
    }

    bool Mounted(ModMountWiring mods, Game g) => mods.Status(g).Mounted;

    [Fact]
    public async Task A_focus_in_recovery_while_steam_is_still_starting_the_game_leaves_the_session_mounted()
    {
        // Steam's window takes the focus and gives it back between the start and the game process appearing: the launcher's
        // focus-in recovery (RecoverAll) runs then. The Godot lines add the game to _inSession only after LaunchAsync returned.
        var (launcher, mods, starter) = Launcher();
        bool mountedAfterFocusIn = false;
        starter.OnStart = g =>
        {
            mods.RecoverAll();
            mountedAfterFocusIn = Mounted(mods, g);
        };
        var outcome = await launcher.LaunchAsync(Collection(Game.Dsr));
        Assert.True(outcome.Started, string.Join("\n", outcome.Log));
        Assert.True(mountedAfterFocusIn, "a focus-in during the start unmounted the session: the game would boot vanilla");

        // Between LaunchAsync and the post-exit wait too.
        mods.RecoverAll();
        Assert.True(Mounted(mods, Game.Dsr));

        // Once the session is over, recovery works again.
        await mods.RunAfterExitAsync(Collection(Game.Dsr), outcome, [], DateTime.UtcNow, findTimeout: TimeSpan.FromMilliseconds(50));
        Assert.True(mods.Status(Game.Dsr).Clean, string.Join("; ", mods.Status(Game.Dsr).Notes));
        Assert.True(mods.MountFor(Game.Dsr, false).Ok);
        Assert.Contains(mods.RecoverAll(), l => l.StartsWith("DSR: Unmounted"));
    }

    [Fact]
    public async Task Another_process_recovering_never_unmounts_a_live_session_and_cannot_start_over_it()
    {
        // The launcher has DS2 mounted and Steam is starting it; dsc boot / dsc mods recover runs in another process.
        var (launcher, mods, starter) = Launcher();
        var dsc = _f.Mods(); // another ModMountWiring: the lock file is the only thing they share
        IReadOnlyList<string>? dscLines = null;
        StepResult? dscBefore = null;
        bool mountedAfter = false;
        starter.OnStart = g =>
        {
            dscLines = dsc.RecoverAll();
            dscBefore = dsc.BeforePlayMode(Game.Ds2, PlayMode.Classic);
            mountedAfter = Mounted(mods, g);
        };
        var outcome = await launcher.LaunchAsync(Collection(Game.Ds2));
        Assert.True(outcome.Started, string.Join("\n", outcome.Log));
        Assert.True(mountedAfter, "another process's recovery unmounted a live session");
        Assert.Contains(dscLines!, l => l.StartsWith("DS2:") && l.Contains("another DSCollection process"));
        Assert.False(dscBefore!.Ok);

        await mods.RunAfterExitAsync(Collection(Game.Ds2), outcome, [], DateTime.UtcNow, findTimeout: TimeSpan.FromMilliseconds(50));
        Assert.True(mods.Status(Game.Ds2).Clean);
        Assert.True(dsc.BeforePlayMode(Game.Ds2, PlayMode.Classic).Ok);
    }

    sealed class ThrowingStarter(Exception ex) : IGameStarter
    {
        public string Describe(Game game) => "throws";
        public Process? Start(Game game) => throw ex;
    }

    [Fact]
    public async Task A_start_that_throws_any_exception_unmounts_before_it_propagates()
    {
        var (launcher, mods, _) = Launcher();
        launcher.StarterOverride = (_, _) => Task.FromResult<IGameStarter?>(new ThrowingStarter(new UnauthorizedAccessException("denied")));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => launcher.LaunchAsync(Collection(Game.Dsr)));
        Assert.True(mods.Status(Game.Dsr).Clean, "the mount stayed after a start that never happened");

        // A boot function that fails before it starts the game (GameBooter stages its DLL first).
        launcher.StarterOverride = (_, _) => Task.FromResult<IGameStarter?>(new FakeStarter());
        launcher.Booter = (_, _, _) => throw new IOException("dscboot.dll is locked");
        await Assert.ThrowsAsync<IOException>(() => launcher.LaunchAsync(Collection(Game.Ds2)));
        Assert.True(mods.Status(Game.Ds2).Clean, "the mount stayed after a boot that never started the game");
    }

    [Fact]
    public async Task A_boot_that_fails_after_the_start_keeps_the_mount_for_the_game_that_is_coming_up()
    {
        var (launcher, mods, starter) = Launcher();
        launcher.Booter = (_, start, _) =>
        {
            using (start()) { }
            throw new IOException("the boot log could not be read");
        };
        await Assert.ThrowsAsync<IOException>(() => launcher.LaunchAsync(Collection(Game.Dsr)));
        Assert.Single(starter.Started);
        Assert.True(Mounted(mods, Game.Dsr), "Steam is starting the game: unmounting now would boot it vanilla");
        // The caller's catch hands it to the post-exit wait, which recovers it once the game is gone.
        await mods.RunAfterExitAsync(Collection(Game.Dsr), new LaunchOutcome(true, [], null), [], DateTime.UtcNow, findTimeout: TimeSpan.FromMilliseconds(50));
        Assert.True(mods.Status(Game.Dsr).Clean);
    }

    [Fact]
    public async Task The_unmount_waits_out_a_steam_relaunch_of_the_game()
    {
        // A game started outside Steam exits and Steam starts it again with a new pid (GameBooter retries for this): the
        // first exit must not unmount under the second process before it shows up.
        int running = 0;
        var mods = new ModMountWiring(_f.Settings, _f.DataDir, _ => Volatile.Read(ref running) == 1)
        {
            Retries = 2,
            RetryDelay = TimeSpan.Zero,
            ExitSettle = TimeSpan.FromMilliseconds(600),
        };
        mods.IsPackaged = () => false;
        Assert.True(mods.MountFor(Game.Dsr, false).Ok);
        bool mountedWhenRelaunched = false;
        var relaunch = Task.Run(async () =>
        {
            await Task.Delay(150);
            mountedWhenRelaunched = mods.Status(Game.Dsr).Mounted;
            Volatile.Write(ref running, 1);
            await Task.Delay(300);
            Volatile.Write(ref running, 0);
        });
        var r = await mods.UnmountStep.RunAsync(Collection(Game.Dsr), default);
        await relaunch;
        Assert.True(mountedWhenRelaunched, "the first exit unmounted before Steam's relaunch: the game boots vanilla");
        Assert.True(r.Ok, r.Message);
        Assert.True(mods.Status(Game.Dsr).Clean);
    }

    [Fact]
    public async Task A_new_launch_during_the_exit_settle_is_not_unmounted_by_the_old_session()
    {
        var (launcher, mods, _) = Launcher(new ModMountWiring(_f.Settings, _f.DataDir, _ => false)
        {
            Retries = 2,
            RetryDelay = TimeSpan.Zero,
            ExitSettle = TimeSpan.FromSeconds(2), // room for the second launch on a loaded machine (400 ms flaked under a parallel build)
            IsPackaged = () => false,
        });
        var first = await launcher.LaunchAsync(Collection(Game.Dsr));
        Assert.True(first.Started);
        // The game exited; its unmount waits for a relaunch, and the player starts DSR again at once.
        var oldUnmount = mods.UnmountStep.RunAsync(Collection(Game.Dsr), default);
        await Task.Delay(50);
        var second = await launcher.LaunchAsync(Collection(Game.Dsr));
        Assert.True(second.Started, string.Join("\n", second.Log));
        await oldUnmount;
        Assert.True(Mounted(mods, Game.Dsr), "the old session's unmount took the new session's mount");
        await mods.RunAfterExitAsync(Collection(Game.Dsr), second, [], DateTime.UtcNow, findTimeout: TimeSpan.FromMilliseconds(50));
        Assert.True(mods.Status(Game.Dsr).Clean);
    }
}
