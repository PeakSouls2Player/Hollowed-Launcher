using DSCollection.Core.Launch;
using DSCollection.Core.Model;

namespace DSCollection.Core.Tests.ModMount;

/// <summary>One mount operation per game folder at a time, across processes (a hidden launcher waiting for its game and a second one).</summary>
public sealed class MountLockTests : IDisposable
{
    readonly MountFixture f = new();
    public void Dispose() => f.Dispose();

    /// <summary>Holds the folder's mutex on another thread, as another process would, until the returned action runs.</summary>
    static Action HoldLock(string gameFolder)
    {
        var taken = new ManualResetEventSlim();
        var release = new ManualResetEventSlim();
        var t = new Thread(() =>
        {
            using var m = new Mutex(false, DSCollection.Core.Launch.ModMount.LockName(gameFolder));
            m.WaitOne();
            taken.Set();
            release.Wait();
            m.ReleaseMutex();
        });
        t.Start();
        Assert.True(taken.Wait(TimeSpan.FromSeconds(10)));
        return () => { release.Set(); t.Join(); };
    }

    [Fact]
    public void A_mount_while_another_process_works_on_the_folder_refuses_with_nothing_changed()
    {
        var before = MountFixture.Snapshot(f.Ds2Game);
        var release = HoldLock(f.Ds2Game);
        try
        {
            var r = new DSCollection.Core.Launch.ModMount(f.Sources, f.DataDir, isRunning: _ => false) { OtherProcessWait = TimeSpan.FromMilliseconds(100) }.Mount(Game.Ds2, f.Ds2Game);
            Assert.Equal(MountOutcome.Refused, r.Outcome);
            Assert.Contains("another DSCollection launcher or dsc", r.Message);
            Assert.Equal(before, MountFixture.Snapshot(f.Ds2Game));
        }
        finally { release(); }
        Assert.Equal(MountOutcome.Mounted, f.NewMount().Mount(Game.Ds2, f.Ds2Game).Outcome);
    }

    [Fact]
    public void An_unmount_or_recovery_meanwhile_is_deferred_and_finishes_once_the_other_is_done()
    {
        Assert.Equal(MountOutcome.Mounted, f.NewMount().Mount(Game.Ds2, f.Ds2Game).Outcome);
        var release = HoldLock(f.Ds2Game);
        try
        {
            var m = new DSCollection.Core.Launch.ModMount(f.Sources, f.DataDir, isRunning: _ => false) { OtherProcessWait = TimeSpan.FromMilliseconds(100) };
            Assert.Equal(UnmountOutcome.Deferred, m.Unmount(Game.Ds2, f.Ds2Game).Outcome);
            Assert.Contains(m.Recover(Game.Ds2, f.Ds2Game), r => r.Outcome == UnmountOutcome.Deferred);
            Assert.False(f.NewMount().Status(Game.Ds2, f.Ds2Game).Clean);
        }
        finally { release(); }
        Assert.All(f.NewMount().Recover(Game.Ds2, f.Ds2Game), r => Assert.True(r.Ok, r.Message));
        Assert.True(f.NewMount().Status(Game.Ds2, f.Ds2Game).Clean);
    }

    [Fact]
    public void The_lock_is_per_folder_and_case_insensitive_only_on_windows()
    {
        Assert.Equal(DSCollection.Core.Launch.ModMount.LockName(f.Ds2Game), DSCollection.Core.Launch.ModMount.LockName(f.Ds2Game + Path.DirectorySeparatorChar));
        Assert.NotEqual(DSCollection.Core.Launch.ModMount.LockName(f.Ds2Game), DSCollection.Core.Launch.ModMount.LockName(f.DsrInstall));
        Assert.Equal(OperatingSystem.IsWindows(), DSCollection.Core.Launch.ModMount.LockName(f.Ds2Game) == DSCollection.Core.Launch.ModMount.LockName(f.Ds2Game.ToUpperInvariant()));
    }
}
