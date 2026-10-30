using DSCollection.Launcher.Model.Launch;

namespace DSCollection.Launcher.Model.Tests.SaveSync;

/// <summary>One character sync per launcher folder at a time, across processes (a hidden launcher still finishing and a second one).</summary>
public sealed class CharacterLockTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("dsc-charlock-").FullName;

    public void Dispose() => TestTree.Delete(_dir);

    [Fact]
    public void Another_process_holding_the_folder_makes_exclusive_time_out_and_frees_the_gate()
    {
        var store = new CharacterStore(_dir) { OtherProcessWait = TimeSpan.FromMilliseconds(100) };
        var taken = new ManualResetEventSlim();
        var release = new ManualResetEventSlim();
        var other = new Thread(() =>
        {
            using var m = new Mutex(false, CharacterStore.LockName(_dir));
            m.WaitOne();
            taken.Set();
            release.Wait();
            m.ReleaseMutex();
        });
        other.Start();
        Assert.True(taken.Wait(TimeSpan.FromSeconds(10)));
        try
        {
            var ex = Assert.Throws<TimeoutException>(() => store.Exclusive());
            Assert.Contains("another DSCollection launcher or dsc", ex.Message);
            // The in-process gate was let go: another thread can take it at once.
            bool free = false;
            var t = new Thread(() => { free = Monitor.TryEnter(store.Gate); if (free) Monitor.Exit(store.Gate); });
            t.Start();
            t.Join();
            Assert.True(free);
        }
        finally { release.Set(); other.Join(); }
        using (store.Exclusive()) Assert.True(Monitor.IsEntered(store.Gate));
        Assert.False(Monitor.IsEntered(store.Gate));
    }

    [Fact]
    public void The_lock_name_is_per_folder()
    {
        Assert.Equal(CharacterStore.LockName(_dir), CharacterStore.LockName(_dir + Path.DirectorySeparatorChar));
        Assert.NotEqual(CharacterStore.LockName(_dir), CharacterStore.LockName(Path.Combine(_dir, "other")));
    }
}
