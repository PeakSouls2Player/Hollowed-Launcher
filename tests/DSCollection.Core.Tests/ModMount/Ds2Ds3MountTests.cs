using DSCollection.Core.Launch;
using DSCollection.Core.Model;

namespace DSCollection.Core.Tests.ModMount;

public sealed class Ds2MountTests : IDisposable
{
    readonly MountFixture f = new();
    public void Dispose() => f.Dispose();

    string Dll => Path.Combine(f.Ds2Game, "dinput8.dll");
    string Lordran => Path.Combine(f.Ds2Game, "lordran");

    [Fact]
    public void Mount_copies_the_loader_and_junctions_lordran_to_a_launcher_folder_with_the_pack_path()
    {
        var before = MountFixture.Snapshot(f.Ds2Game);
        var m = f.NewMount();
        var r = m.Mount(Game.Ds2, f.Ds2Game);
        Assert.Equal(MountOutcome.Mounted, r.Outcome);
        Assert.Equal(MountFixture.LordranDll, File.ReadAllText(Dll));
        Assert.False(MountFixture.SameFile(Dll, Path.Combine(f.Ds2Loader, "dinput8.dll"))); // a copy, not a link
        Assert.Equal(Path.GetFullPath(f.Sources.Ds2LordranDir), new DirectoryInfo(Lordran).LinkTarget);
        string ini = File.ReadAllText(Path.Combine(Lordran, "lordran.ini"));
        Assert.Contains("[lordran]\r\npack=" + f.Ds2Pack + "\r\n", ini);

        // The loader writes its log and mapcap\ inside lordran\ at every start: they land in the junction's target.
        File.WriteAllText(Path.Combine(Lordran, "lordran.log"), "content pack: ... (found)");
        Directory.CreateDirectory(Path.Combine(Lordran, "mapcap"));

        var u = m.Unmount(Game.Ds2, f.Ds2Game);
        Assert.Equal(UnmountOutcome.Unmounted, u.Outcome);
        Assert.Equal(before, MountFixture.Snapshot(f.Ds2Game));
        // Removing the junction never touched its target.
        Assert.Equal("content pack: ... (found)", File.ReadAllText(Path.Combine(f.Sources.Ds2LordranDir, "lordran.log")));
        Assert.True(File.Exists(Path.Combine(f.Sources.Ds2LordranDir, "lordran.ini")));
        Assert.True(File.Exists(Path.Combine(f.Ds2Loader, "dinput8.dll")));
        Assert.Equal("App.Window.X=0", File.ReadAllText(Path.Combine(f.Ds2Game, "userconfig.properties")));
    }

    [Fact]
    public void A_foreign_dinput8_refuses_and_is_never_touched()
    {
        File.WriteAllText(Dll, "SOME OTHER MOD'S DINPUT8");
        var before = MountFixture.Snapshot(f.Ds2Game);
        var m = f.NewMount();
        var r = m.Mount(Game.Ds2, f.Ds2Game);
        Assert.Equal(MountOutcome.Refused, r.Outcome);
        Assert.Contains("not a known build", r.Message);
        Assert.Equal(before, MountFixture.Snapshot(f.Ds2Game));
        Assert.False(File.Exists(m.JournalPath(Game.Ds2)));
        Assert.Contains(m.Status(Game.Ds2, f.Ds2Game).Notes, n => n.Contains("dinput8.dll"));
    }

    [Fact]
    public void A_known_lordran_build_left_by_the_manual_install_is_parked_and_put_back()
    {
        File.WriteAllText(Dll, "OLD LORDRAN BUILD");
        var sources = new ModSources(f.Sources.Roots with { Ds2ExtraKnownLoaders = [MountFixture.ShaOf("OLD LORDRAN BUILD")[..16]] }, f.DataDir);
        var m = new DSCollection.Core.Launch.ModMount(sources, f.DataDir, null, _ => false) { RetryDelay = TimeSpan.Zero };
        var before = MountFixture.Snapshot(f.Ds2Game);

        Assert.Equal(MountOutcome.Mounted, m.Mount(Game.Ds2, f.Ds2Game).Outcome);
        Assert.Equal(MountFixture.LordranDll, File.ReadAllText(Dll));
        Assert.Equal(UnmountOutcome.Unmounted, m.Unmount(Game.Ds2, f.Ds2Game).Outcome);
        Assert.Equal(before, MountFixture.Snapshot(f.Ds2Game));
    }

    [Fact]
    public void A_leftover_real_lordran_folder_is_parked_whole_and_put_back()
    {
        MountFixture.Write(Lordran, "lordran.ini", "[lordran]\r\npack=C:\\Users\\player\\Documents\\bonfire-bridge\\pack\r\n");
        MountFixture.Write(Lordran, @"mapcap\slot2.bin", "MAP");
        var before = MountFixture.Snapshot(f.Ds2Game);
        var m = f.NewMount();
        Assert.Equal(MountOutcome.Mounted, m.Mount(Game.Ds2, f.Ds2Game).Outcome);
        Assert.NotNull(new DirectoryInfo(Lordran).LinkTarget);
        Assert.Equal(UnmountOutcome.Unmounted, m.Unmount(Game.Ds2, f.Ds2Game).Outcome);
        Assert.Equal(before, MountFixture.Snapshot(f.Ds2Game));
    }

    [SymlinkFact]
    public void An_unknown_junction_at_lordran_refuses()
    {
        string elsewhere = f.P("elsewhere");
        Directory.CreateDirectory(elsewhere);
        Directory.CreateSymbolicLink(Lordran, elsewhere);
        var r = f.NewMount().Mount(Game.Ds2, f.Ds2Game);
        Assert.Equal(MountOutcome.Refused, r.Outcome);
        Assert.Contains("did not make", r.Message);
        Assert.Equal(elsewhere, new DirectoryInfo(Lordran).LinkTarget);
    }

    [Fact]
    public void A_junction_replaced_by_a_real_folder_is_kept_never_deleted()
    {
        var m = f.NewMount();
        m.Mount(Game.Ds2, f.Ds2Game);
        ModMountFileSystem.Default.RemoveLink(Lordran);
        MountFixture.Write(Lordran, "precious.txt", "keep me");
        var u = m.Unmount(Game.Ds2, f.Ds2Game);
        Assert.Contains(Lordran, u.Kept);
        Assert.Equal("keep me", File.ReadAllText(Path.Combine(Lordran, "precious.txt")));
    }

    [Fact]
    public void A_loader_changed_during_the_session_is_kept_and_reported()
    {
        var m = f.NewMount();
        m.Mount(Game.Ds2, f.Ds2Game);
        File.WriteAllText(Dll, "MICHAEL'S NEWER BUILD");
        var u = m.Unmount(Game.Ds2, f.Ds2Game);
        Assert.Equal(UnmountOutcome.Unmounted, u.Outcome);
        Assert.Contains(Dll, u.Kept);
        Assert.Equal("MICHAEL'S NEWER BUILD", File.ReadAllText(Dll));
        Assert.False(m.Status(Game.Ds2, f.Ds2Game).Clean);
        Assert.False(Directory.Exists(Lordran));
    }

    [Fact]
    public void The_loader_locked_by_the_running_game_defers_until_recovery()
    {
        bool locked = true;
        var m = f.NewMount(new FaultyFs { Locked = (op, p) => locked && op == "delete" && p.EndsWith("dinput8.dll") });
        m.Mount(Game.Ds2, f.Ds2Game);
        Assert.Equal(UnmountOutcome.Deferred, m.Unmount(Game.Ds2, f.Ds2Game).Outcome);
        Assert.True(File.Exists(Dll));
        Assert.False(Directory.Exists(Lordran)); // the junction is already gone
        locked = false;
        Assert.All(m.Recover(f.AllFolders), r => Assert.True(r.Ok));
        Assert.False(File.Exists(Dll));
        Assert.True(m.Status(Game.Ds2, f.Ds2Game).Clean);
    }

    [Fact]
    public void A_missing_pack_or_loader_refuses()
    {
        File.Delete(Path.Combine(f.Ds2Pack, "loader.ini"));
        Assert.Contains("loader.ini", f.NewMount().Mount(Game.Ds2, f.Ds2Game).Message);
        File.WriteAllText(Path.Combine(f.Ds2Pack, "loader.ini"), "");
        File.Delete(Path.Combine(f.Ds2Loader, "dinput8.dll"));
        var r = f.NewMount().Mount(Game.Ds2, f.Ds2Game);
        Assert.Equal(MountOutcome.Refused, r.Outcome);
        Assert.Contains("loader", r.Message);
        Assert.False(File.Exists(Dll));
    }
}

public sealed class Ds3MountTests : IDisposable
{
    readonly MountFixture f = new();
    public void Dispose() => f.Dispose();

    [Fact]
    public void Ds3_mounts_nothing_and_never_writes_the_game_folder()
    {
        var before = MountFixture.Snapshot(f.Ds3Game);
        var m = f.NewMount();
        var r = m.Mount(Game.Ds3, f.Ds3Game);
        Assert.Equal(MountOutcome.NothingToMount, r.Outcome);
        Assert.True(r.Ok);
        Assert.Equal(before, MountFixture.Snapshot(f.Ds3Game));
        Assert.False(File.Exists(m.JournalPath(Game.Ds3)));
        Assert.True(m.Status(Game.Ds3, f.Ds3Game).Clean);
    }

    [Theory]
    [InlineData("dinput8.dll")]
    [InlineData("modengine.ini")]
    public void A_stray_mod_engine_file_refuses_and_is_left_alone(string name)
    {
        File.WriteAllText(Path.Combine(f.Ds3Game, name), "MOD ENGINE 0.1.13");
        var before = MountFixture.Snapshot(f.Ds3Game);
        var m = f.NewMount();
        var r = m.Mount(Game.Ds3, f.Ds3Game);
        Assert.Equal(MountOutcome.Refused, r.Outcome);
        Assert.Contains(name, r.Message);
        Assert.Equal(before, MountFixture.Snapshot(f.Ds3Game));
        Assert.Contains(m.Status(Game.Ds3, f.Ds3Game).Notes, n => n.Contains(name));
    }

    [Fact]
    public void SourceOf_takes_the_last_package_that_has_the_file()
    {
        Assert.Equal(Path.Combine(f.Ds3Build, "Data0.bdt"), f.Sources.SourceOf(Game.Ds3, "Data0.bdt"));
        Assert.Equal(Path.Combine(f.Ds3Build, "msg", "engus", "item_dlc2.msgbnd.dcx"), f.Sources.SourceOf(Game.Ds3, @"msg\engus\item_dlc2.msgbnd.dcx"));
        Assert.Equal(Path.Combine(f.Ds3Bonfire, "chr", "c1000.chrbnd.dcx"), f.Sources.SourceOf(Game.Ds3, "chr/c1000.chrbnd.dcx"));
        Assert.Null(f.Sources.SourceOf(Game.Ds3, "nothing.bin"));
    }

    [Fact]
    public void A_missing_package_is_a_problem()
    {
        Assert.Null(f.Sources.Problem(Game.Ds3));
        var s = new ModSources(f.Sources.Roots with { Ds3Packages = [f.P("missing"), f.Ds3Build] }, f.DataDir);
        Assert.Contains("does not exist", s.Problem(Game.Ds3));
    }
}
