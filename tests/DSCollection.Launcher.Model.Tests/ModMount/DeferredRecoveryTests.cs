using DSCollection.Core.Launch;
using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Launch;

namespace DSCollection.Launcher.Model.Tests.ModMount;

/// <summary>
/// Mount audit (2026-10-30): a Collection mount must not outlive its session. Before the fix a recovery that came back
/// Deferred (the game still running after the launcher was closed and started again, or a hard-linked file still locked
/// after the exit) was only printed, and nothing tried again until the next start-up or focus-in (observed: these tests
/// failed). Now the wiring watches the game and recovers it once it can, and says whether it still has work, so the
/// launcher's close handler can stay alive (hidden) until the folder is back at rest.
/// </summary>
public sealed class DeferredRecoveryTests : IDisposable
{
    readonly WiringFixture _f = new();
    int _running; // 1: DSR runs (read from the watcher's thread)

    public void Dispose() => _f.Dispose();

    bool Running => Volatile.Read(ref _running) == 1;
    void SetRunning(bool on) => Volatile.Write(ref _running, on ? 1 : 0);

    ModMountWiring Mods(ModMountFileSystem? fs = null) => new ModMountWiring(_f.Settings, _f.DataDir, g => g == Game.Dsr && Running, fs)
    {
        Retries = 2,
        RetryDelay = TimeSpan.Zero,
        ExitSettle = TimeSpan.Zero,
        DeferredPoll = TimeSpan.FromMilliseconds(20),
        DeferredMaxBackoff = TimeSpan.FromMilliseconds(80),
        Ds3SaveRoot = _f.Ds3SaveRoot,
        IsSteamRunning = () => true,
    };

    static async Task Within(Task? t, string what)
    {
        Assert.True(t is not null, $"no deferred recovery was started: {what}");
        var done = await Task.WhenAny(t!, Task.Delay(TimeSpan.FromSeconds(20)));
        Assert.True(done == t, $"the deferred recovery did not finish: {what}");
        await t!;
    }

    [Fact]
    public async Task A_launcher_started_again_while_the_game_still_runs_unmounts_it_once_the_game_exits()
    {
        var before = WiringFixture.Snapshot(_f.Folder(Game.Dsr));
        // The first launcher mounted DSR, then was closed (or crashed) while DSR ran: its post-exit wait died with it.
        Assert.True(Mods().MountFor(Game.Dsr, false).Ok);
        SetRunning(true);

        // The launcher is started again while DSR still runs: the start-up recovery defers.
        var mods = Mods();
        var lines = new List<string>();
        mods.DeferredRecovered += l => { lock (lines) lines.Add(l); };
        Assert.Contains(mods.RecoverAll(), l => l.StartsWith("DS1: Deferred"));
        Assert.True(mods.Status(Game.Dsr).Mounted);
        Assert.True(mods.HasPendingWork); // the close handler must keep the launcher alive now
        await Task.Delay(100);
        Assert.True(mods.Status(Game.Dsr).Mounted, "unmounted under the running game");

        // DSR exits. No focus-in, no restart: the folder goes back to rest by itself.
        SetRunning(false);
        await Within(mods.DeferredRecovery(Game.Dsr), "after the game exited");
        Assert.True(mods.Status(Game.Dsr).Clean, string.Join("; ", mods.Status(Game.Dsr).Notes));
        Assert.Equal(before, WiringFixture.Snapshot(_f.Folder(Game.Dsr)));
        lock (lines) Assert.Contains(lines, l => l.StartsWith("DS1: Unmounted"));
        Assert.False(mods.HasPendingWork);
        await mods.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(5));
    }

    /// <summary>Deletes of one file stay locked for a while after the exit (antivirus scanning it, Steam).</summary>
    sealed class LockedForAWhileFs(string fileName, int attempts) : ModMountFileSystem
    {
        int _left = attempts;
        public override void DeleteFile(string path)
        {
            if (Path.GetFileName(path) == fileName && Interlocked.Decrement(ref _left) >= 0)
                throw new IOException($"The process cannot access the file '{path}' because it is being used by another process.");
            base.DeleteFile(path);
        }
    }

    [Fact]
    public async Task A_file_still_locked_after_the_exit_is_unmounted_once_it_is_free()
    {
        var before = WiringFixture.Snapshot(_f.Folder(Game.Dsr));
        // Locked for the post-exit unmount (2 tries) and the recovery after it (2 tries), and a few watcher tries more.
        var mods = Mods(new LockedForAWhileFs("c0000.anibnd.dcx", 7));
        mods.BeginSession(Game.Dsr);
        Assert.True(mods.MountFor(Game.Dsr, false).Ok);

        var request = new LaunchRequest(Game.Dsr, null, null, null);
        var log = await mods.RunAfterExitAsync(request, new LaunchOutcome(true, [], null), [], DateTime.UtcNow,
            findTimeout: TimeSpan.FromMilliseconds(50));
        Assert.Contains(log, l => l.Contains("Deferred"));
        Assert.True(mods.HasPendingWork);

        await Within(mods.DeferredRecovery(Game.Dsr), "after the file was free again");
        Assert.True(mods.Status(Game.Dsr).Clean, string.Join("; ", mods.Status(Game.Dsr).Notes));
        Assert.Equal(before, WiringFixture.Snapshot(_f.Folder(Game.Dsr)));
    }

    [Fact]
    public async Task A_new_session_of_the_game_stops_the_watch_and_keeps_its_mount()
    {
        Assert.True(Mods().MountFor(Game.Dsr, false).Ok);
        SetRunning(true);
        var mods = Mods();
        mods.RecoverAll();
        var watch = mods.DeferredRecovery(Game.Dsr);
        Assert.NotNull(watch);

        // The player starts DSR again from this launcher before the old game is gone: that session owns the mount now.
        mods.BeginSession(Game.Dsr);
        SetRunning(false);
        await Within(watch, "after a new session began");
        Assert.True(mods.Status(Game.Dsr).Mounted, "the watch unmounted a new session's mount");
        mods.EndSession(Game.Dsr);
    }

    [Fact]
    public void A_session_is_pending_work_until_its_post_exit_ends_it()
    {
        var mods = Mods();
        Assert.False(mods.HasPendingWork);
        mods.BeginSession(Game.Dsr);
        Assert.True(mods.HasPendingWork);
        mods.EndSession(Game.Dsr);
        Assert.False(mods.HasPendingWork);
        Assert.Null(mods.DeferredRecovery(Game.Dsr));
    }
}
