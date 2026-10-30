using DSCollection.Core.Launch;
using DSCollection.Core.Model;

namespace DSCollection.Core.Tests.ModMount;

/// <summary>A crash (no catch, no rollback) after every single file-system change of a mount or an unmount, then recovery.</summary>
public sealed class CrashRecoveryTests
{
    public static TheoryData<Game, bool> Cases => new()
    {
        { Game.Dsr, false }, { Game.Dsr, true }, { Game.Ds2, false }, { Game.Ds2, true },
    };

    static int CountOps(Game game, bool crossVolume, bool unmount)
    {
        using var f = new MountFixture();
        var fs = new FaultyFs { CrossVolume = crossVolume };
        var m = f.NewMount(fs);
        Assert.Equal(MountOutcome.Mounted, m.Mount(game, f.FolderOf(game)).Outcome);
        if (!unmount) return fs.Ops;
        int mountOps = fs.Ops;
        Assert.True(m.Unmount(game, f.FolderOf(game)).Ok);
        return fs.Ops - mountOps;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_crash_at_any_step_of_a_mount_is_undone_by_recovery(Game game, bool crossVolume)
    {
        int total = CountOps(game, crossVolume, unmount: false);
        Assert.True(total > 4);
        for (int n = 0; n <= total; n++)
        {
            using var f = new MountFixture();
            string folder = f.FolderOf(game);
            var before = MountFixture.Snapshot(folder);
            var sources = MountFixture.Snapshot(f.P("modding"));
            var crashing = f.NewMount(new FaultyFs { CrashAfter = n, CrossVolume = crossVolume });
            try { crashing.Mount(game, folder); }
            catch (PowerLoss) { }

            var m = f.NewMount();
            Assert.All(m.Recover(f.AllFolders), r => Assert.True(r.Ok, $"crash after {n}: {r.Message}"));
            if (n == total) Assert.Equal(before, MountFixture.Snapshot(folder)); // completed mount, recovered
            Assert.True(before.SequenceEqual(MountFixture.Snapshot(folder)), $"crash after op {n} of {total}: game folder differs");
            Assert.True(sources.SequenceEqual(MountFixture.Snapshot(f.P("modding"))), $"crash after op {n}: a mod source changed");
            Assert.True(m.Status(game, folder).Clean, $"crash after op {n}: not clean: {string.Join("; ", m.Status(game, folder).Notes)}");
            Assert.False(File.Exists(m.JournalPath(game)));
        }
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_crash_at_any_step_of_an_unmount_is_finished_by_recovery(Game game, bool crossVolume)
    {
        int total = CountOps(game, crossVolume, unmount: true);
        for (int n = 0; n <= total; n++)
        {
            using var f = new MountFixture();
            string folder = f.FolderOf(game);
            var before = MountFixture.Snapshot(folder);
            Assert.True(f.NewMount(new FaultyFs { CrossVolume = crossVolume }).Mount(game, folder).Ok);
            try { f.NewMount(new FaultyFs { CrashAfter = n }).Unmount(game, folder); }
            catch (PowerLoss) { }

            var m = f.NewMount();
            Assert.All(m.Recover(f.AllFolders), r => Assert.True(r.Ok, $"crash after {n}: {r.Message}"));
            Assert.True(before.SequenceEqual(MountFixture.Snapshot(folder)), $"crash after op {n} of {total}: game folder differs");
            Assert.True(m.Status(game, folder).Clean, $"crash after op {n}: not clean");
        }
    }

    [Fact]
    public void A_crash_while_mounting_is_also_recovered_by_the_next_mount()
    {
        using var f = new MountFixture();
        try { f.NewMount(new FaultyFs { CrashAfter = 9 }).Mount(Game.Dsr, f.DsrInstall); }
        catch (PowerLoss) { }
        var m = f.NewMount();
        var r = m.Mount(Game.Dsr, f.DsrInstall);
        Assert.Equal(MountOutcome.Mounted, r.Outcome);
        Assert.Contains(r.Log, l => l.Contains("undone first"));
        Assert.True(m.Unmount(Game.Dsr, f.DsrInstall).Ok);
        Assert.Equal("STOCK GAMEPARAM", File.ReadAllText(Path.Combine(f.DsrInstall, "param", "GameParam", "GameParam.parambnd.dcx")));
    }
}
