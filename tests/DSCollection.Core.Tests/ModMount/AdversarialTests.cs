using DSCollection.Core.Launch;
using DSCollection.Core.Model;

namespace DSCollection.Core.Tests.ModMount;

/// <summary>Defects found by the adversarial review of the mount engine (docs/research/mod-mount.md section 8). Each failed before its fix.</summary>
public sealed class AdversarialTests : IDisposable
{
    readonly MountFixture f = new();
    public void Dispose() => f.Dispose();

    string Live(string rel) => Path.Combine(f.DsrInstall, MountFixture.Native(rel));
    string Src(string rel) => Path.Combine(f.DsrSource, MountFixture.Native(rel));

    // ---- 1. Windows makes a junction in two steps (an empty folder, then the reparse point). A crash between them left a
    //         real empty lordran\ that unmount kept as "changed", so DS2 never came back to rest and Classic stayed blocked.

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_crash_inside_the_junction_call_is_recovered(bool leftoverRealLordran)
    {
        if (leftoverRealLordran) MountFixture.Write(f.Ds2Game, @"lordran\lordran.ini", "pack=C:\\old");
        var before = MountFixture.Snapshot(f.Ds2Game);
        try { f.NewMount(new FaultyFs { CrashInsideJunction = true }).Mount(Game.Ds2, f.Ds2Game); }
        catch (PowerLoss) { }

        var m = f.NewMount();
        Assert.All(m.Recover(f.AllFolders), r => Assert.True(r.Ok, r.Message));
        Assert.Equal(before, MountFixture.Snapshot(f.Ds2Game));
        Assert.True(m.Status(Game.Ds2, f.Ds2Game).Clean == !leftoverRealLordran, string.Join("; ", m.Status(Game.Ds2, f.Ds2Game).Notes));
    }

    [Fact]
    public void A_non_empty_real_folder_where_the_junction_was_is_still_kept()
    {
        var m = f.NewMount();
        Assert.True(m.Mount(Game.Ds2, f.Ds2Game).Ok);
        string lordran = Path.Combine(f.Ds2Game, "lordran");
        Directory.Delete(lordran); // the link only
        MountFixture.Write(f.Ds2Game, @"lordran\mine.txt", "user data");
        m.Unmount(Game.Ds2, f.Ds2Game);
        Assert.Equal("user data", File.ReadAllText(Path.Combine(lordran, "mine.txt")));
    }

    // ---- 2. An access-denied or locked file (Steam's common folder without admin, the antivirus) threw out of Mount and
    //         EnsureBaseline instead of refusing; the launcher's pre-launch step would have crashed.

    [Fact]
    public void A_locked_install_file_during_the_first_run_refuses_instead_of_throwing()
    {
        using var p = new MountFixture(dsrPatchedInPlace: true);
        string gp = Path.Combine(p.DsrInstall, "param", "GameParam", "GameParam.parambnd.dcx");
        var fs = new FaultyFs { Locked = (op, path) => op == "copy" && path.EndsWith(".dsc-mount-tmp") };
        var m = p.NewMount(fs);
        MountResult r = null!;
        var ex = Record.Exception(() => r = m.Mount(Game.Dsr, p.DsrInstall));
        Assert.Null(ex);
        Assert.False(r.Ok);
        Assert.Equal("PATCHED GAMEPARAM (spells+items)", File.ReadAllText(gp));
        Assert.Empty(Directory.GetFiles(p.DsrInstall, "*.dsc-mount-tmp", SearchOption.AllDirectories));
        Assert.False(Directory.Exists(Path.Combine(p.DsrInstall, "_dsc-mount")));
        var eb = Record.Exception(() => m.EnsureBaseline(Game.Dsr, p.DsrInstall));
        Assert.Null(eb);
    }

    [Fact]
    public void An_unreadable_file_in_the_way_refuses_before_anything_changes()
    {
        var before = MountFixture.Snapshot(f.DsrInstall);
        var fs = new FaultyFs { Unreadable = path => path.EndsWith("c0000.anibnd.dcx") && path.StartsWith(f.DsrInstall) };
        var m = f.NewMount(fs);
        MountResult r = null!;
        Assert.Null(Record.Exception(() => r = m.Mount(Game.Dsr, f.DsrInstall)));
        Assert.Equal(MountOutcome.Refused, r.Outcome);
        Assert.Equal(before, MountFixture.Snapshot(f.DsrInstall));
        Assert.False(File.Exists(m.JournalPath(Game.Dsr)));
    }

    // ---- 3. Status(Dsr).Clean, the check Classic relies on, did not look at DSR at all: an install patched in place, or
    //         links to the mod left after the journal was lost, reported Clean, and Classic would boot the mod online.

    [Fact]
    public void Status_is_not_clean_while_DSR_is_patched_in_place()
    {
        using var p = new MountFixture(dsrPatchedInPlace: true);
        var m = p.NewMount();
        var s = m.Status(Game.Dsr, p.DsrInstall);
        Assert.False(s.Clean);
        Assert.Contains(s.Notes, n => n.Contains("GameParam.parambnd.dcx"));
        Assert.True(m.EnsureBaseline(Game.Dsr, p.DsrInstall).Ok);
        Assert.True(m.Status(Game.Dsr, p.DsrInstall).Clean, string.Join("; ", m.Status(Game.Dsr, p.DsrInstall).Notes));
    }

    [Fact]
    public void Status_is_not_clean_when_mod_links_are_left_without_a_journal()
    {
        var m = f.NewMount();
        Assert.True(m.Mount(Game.Dsr, f.DsrInstall).Ok);
        // The journal is lost (both copies), the links stay.
        File.Delete(m.JournalPath(Game.Dsr));
        File.Delete(DSCollection.Core.Launch.ModMount.MirrorPath(f.DsrInstall));
        Directory.Move(Path.Combine(f.DsrInstall, "_dsc-mount"), f.P("elsewhere"));
        var s = m.Status(Game.Dsr, f.DsrInstall);
        Assert.False(s.Clean);
        Assert.Contains(s.Notes, n => n.Contains("WP_A_3000"));
    }

    // ---- 4. Parked originals without a journal: the mount adopted the links and went on, and its unmount then removed
    //         them without putting the stock files back (a hole in the install, the stock files orphaned in _dsc-mount).

    [Fact]
    public void Parked_files_without_a_journal_refuse_the_mount()
    {
        var m = f.NewMount();
        Assert.True(m.Mount(Game.Dsr, f.DsrInstall).Ok);
        File.Delete(m.JournalPath(Game.Dsr));
        File.Delete(DSCollection.Core.Launch.ModMount.MirrorPath(f.DsrInstall));
        File.Delete(Live(@"chr\c0000.anibnd.dcx")); // and one link removed by hand

        var r = m.Mount(Game.Dsr, f.DsrInstall);
        Assert.Equal(MountOutcome.Refused, r.Outcome);
        Assert.Equal("STOCK GAMEPARAM", File.ReadAllText(Path.Combine(f.DsrInstall, "_dsc-mount", "parked", "param", "GameParam", "GameParam.parambnd.dcx")));
    }

    // ---- 5. A mount of another folder of the same game (e.g. the scratch copy under C:\Modding\scratch\modmount\ the doc
    //         recommends for the first Windows try) overwrote the data-folder journal of a live mount.

    [Fact]
    public void Mounting_a_second_folder_first_undoes_the_first_folders_mount()
    {
        string copy = f.P("scratch", "modmount", "DS2", "Game");
        MountFixture.Write(copy, "DarkSoulsII.exe", "EXE");
        var before = MountFixture.Snapshot(f.Ds2Game);
        var m = f.NewMount();
        Assert.True(m.Mount(Game.Ds2, f.Ds2Game).Ok);

        Assert.True(m.Mount(Game.Ds2, copy).Ok);
        Assert.True(m.Unmount(Game.Ds2, copy).Ok);
        m.Recover(); // start-up recovery without folder hints
        Assert.Equal(before, MountFixture.Snapshot(f.Ds2Game));
    }

    // ---- 6. An intact earlier mount was reused although the plan changed (a new GearPort part, a new DS2 pack setting).

    [Fact]
    public void An_intact_mount_with_an_outdated_plan_is_redone()
    {
        var m = f.NewMount();
        Assert.True(m.Mount(Game.Dsr, f.DsrInstall).Ok);
        MountFixture.Write(f.DsrSource, @"parts\LG_M_3001.partsbnd.dcx", "MOD LG 3001");
        Assert.True(m.Mount(Game.Dsr, f.DsrInstall).Ok);
        Assert.True(File.Exists(Live(@"parts\LG_M_3001.partsbnd.dcx")));
        Assert.True(m.Unmount(Game.Dsr, f.DsrInstall).Ok);
        Assert.False(File.Exists(Live(@"parts\LG_M_3001.partsbnd.dcx")));
    }

    [Fact]
    public void An_intact_DS2_mount_gets_the_current_pack_path()
    {
        Assert.True(f.NewMount().Mount(Game.Ds2, f.Ds2Game).Ok);
        string pack2 = f.P("modding", "EchoesOfLordran", "pack2");
        MountFixture.Write(pack2, "loader.ini", "[loader]");
        MountFixture.Write(pack2, @"title\enc_regulation.bnd.dcx", "PACK2");
        var s2 = new ModSources(f.Sources.Roots with { Ds2Pack = pack2 }, f.DataDir);
        var m2 = new DSCollection.Core.Launch.ModMount(s2, f.DataDir, null, _ => false);
        Assert.True(m2.Mount(Game.Ds2, f.Ds2Game).Ok);
        Assert.Contains("pack=" + pack2 + "\r\n", File.ReadAllText(Path.Combine(f.Ds2Game, "lordran", "lordran.ini")));
    }

    // ---- 7. The loader's pack= buffer is MAX_PATH with a '\' appended: a longer path is cut and DS2 boots vanilla.

    [Fact]
    public void A_pack_path_longer_than_the_loader_buffer_is_a_problem()
    {
        string pack = f.Ds2Pack;
        while (pack.Length < 270) pack = Path.Combine(pack, new string('p', 60));
        MountFixture.Write(pack, "loader.ini", "[loader]");
        MountFixture.Write(pack, @"title\enc_regulation.bnd.dcx", "R");
        var s = new ModSources(f.Sources.Roots with { Ds2Pack = pack }, f.DataDir);
        Assert.Contains("260", s.Problem(Game.Ds2));
    }

    // ---- 8. Clean-up after the entries are back must not throw (a folder held open by Explorer, access denied).

    [Fact]
    public void A_locked_state_folder_does_not_throw_out_of_unmount()
    {
        var before = MountFixture.Snapshot(f.DsrInstall);
        Assert.True(f.NewMount().Mount(Game.Dsr, f.DsrInstall).Ok);
        var m = f.NewMount(new FaultyFs { Locked = (op, _) => op == "rmdir" });
        UnmountResult u = null!;
        Assert.Null(Record.Exception(() => u = m.Unmount(Game.Dsr, f.DsrInstall)));
        Assert.True(u.Ok, u.Message);
        Assert.True(f.NewMount().Status(Game.Dsr, f.DsrInstall).Clean);
        Assert.All(f.NewMount().Recover(f.AllFolders), r => Assert.True(r.Ok, r.Message));
        Assert.Equal(before, MountFixture.Snapshot(f.DsrInstall));
    }

    // ---- 9. Clearing empty folders of _dsc-mount must never walk through a link into someone else's folders.

    [SymlinkFact]
    public void Cleaning_the_state_folder_never_follows_a_link()
    {
        string pack = f.P("modding", "EchoesOfLordran", "pack");
        Directory.CreateDirectory(Path.Combine(pack, "empty-but-mine"));
        // A real lordran\ folder of a manual install, holding a link to the pack, was parked and then left without a journal.
        string parkedLordran = Path.Combine(f.Ds2Game, "_dsc-mount", "parked", "lordran");
        Directory.CreateDirectory(parkedLordran);
        Directory.CreateSymbolicLink(Path.Combine(parkedLordran, "pack"), pack);
        f.NewMount().Recover(f.AllFolders);
        Assert.True(Directory.Exists(Path.Combine(pack, "empty-but-mine")));
    }
}

public sealed class SourceOfEscapeTests : IDisposable
{
    readonly MountFixture f = new();
    public void Dispose() => f.Dispose();

    // ---- 10. SourceOf hands the difficulty writer a path to edit: it must stay inside the mod's own source folders.
    [Fact]
    public void SourceOf_never_leaves_the_source_folders()
    {
        MountFixture.Write(f.P("modding"), "outside.txt", "not a mod file");
        Assert.Null(f.Sources.SourceOf(Game.Ds3, @"..\..\..\outside.txt"));
        Assert.Null(f.Sources.SourceOf(Game.Ds3, @"chr\..\..\..\..\outside.txt"));
        Assert.Null(f.Sources.SourceOf(Game.Ds2, @"lordran\..\..\..\..\..\modding\outside.txt"));
        Assert.Null(f.Sources.SourceOf(Game.Ds3, Path.Combine(f.P("modding"), "outside.txt")));
        Assert.NotNull(f.Sources.SourceOf(Game.Ds3, "Data0.bdt"));
    }
}
