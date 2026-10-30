using DSCollection.Core.Launch;
using DSCollection.Core.Model;

namespace DSCollection.Core.Tests.ModMount;

public sealed class DsrMountTests : IDisposable
{
    readonly MountFixture f = new();
    public void Dispose() => f.Dispose();

    string Live(string rel) => Path.Combine(f.DsrInstall, MountFixture.Native(rel));
    string Src(string rel) => Path.Combine(f.DsrSource, MountFixture.Native(rel));

    [Fact]
    public void Mount_links_the_allowlist_parks_stock_and_unmount_restores_the_folder_exactly()
    {
        var before = MountFixture.Snapshot(f.DsrInstall);
        var sourceBefore = MountFixture.Snapshot(f.DsrSource);
        var m = f.NewMount();

        var r = m.Mount(Game.Dsr, f.DsrInstall);
        Assert.Equal(MountOutcome.Mounted, r.Outcome);
        foreach (var rel in new[] { @"param\GameParam\GameParam.parambnd.dcx", @"msg\ENGLISH\item.msgbnd.dcx", @"chr\c0000.anibnd.dcx", @"chr\c0000_dlc.anibnd.dcx", @"parts\WP_A_3000.partsbnd.dcx", @"parts\HD_A_3000_M.partsbnd.dcx" })
            Assert.True(MountFixture.SameFile(Live(rel), Src(rel)), rel + " is a hard link to the source");
        Assert.False(File.Exists(Live("weapons.tsv")));
        Assert.False(Directory.Exists(Live("movesets")));
        Assert.Equal("STOCK PART", File.ReadAllText(Live(@"parts\HD_A_1000.partsbnd.dcx")));
        Assert.Equal("STOCK GAMEPARAM", File.ReadAllText(Path.Combine(f.DsrInstall, "_dsc-mount", "parked", "param", "GameParam", "GameParam.parambnd.dcx")));
        Assert.True(File.Exists(m.JournalPath(Game.Dsr)));
        Assert.True(File.Exists(DSCollection.Core.Launch.ModMount.MirrorPath(f.DsrInstall)));
        Assert.True(m.Status(Game.Dsr, f.DsrInstall).Mounted);

        var u = m.Unmount(Game.Dsr, f.DsrInstall);
        Assert.Equal(UnmountOutcome.Unmounted, u.Outcome);
        Assert.Equal(before, MountFixture.Snapshot(f.DsrInstall));
        Assert.Equal(sourceBefore, MountFixture.Snapshot(f.DsrSource));
        Assert.False(File.Exists(m.JournalPath(Game.Dsr)));
        Assert.True(m.Status(Game.Dsr, f.DsrInstall).Clean);
    }

    [Fact]
    public void Mount_twice_is_the_same_as_once()
    {
        var m = f.NewMount();
        Assert.Equal(MountOutcome.Mounted, m.Mount(Game.Dsr, f.DsrInstall).Outcome);
        string journal = File.ReadAllText(m.JournalPath(Game.Dsr));
        var mounted = MountFixture.Snapshot(f.DsrInstall);

        Assert.Equal(MountOutcome.AlreadyMounted, m.Mount(Game.Dsr, f.DsrInstall).Outcome);
        Assert.Equal(journal, File.ReadAllText(m.JournalPath(Game.Dsr)));
        Assert.Equal(mounted, MountFixture.Snapshot(f.DsrInstall));

        Assert.Equal(UnmountOutcome.Unmounted, m.Unmount(Game.Dsr, f.DsrInstall).Outcome);
        Assert.Equal(UnmountOutcome.NothingMounted, m.Unmount(Game.Dsr, f.DsrInstall).Outcome);
        Assert.Equal("STOCK GAMEPARAM", File.ReadAllText(Live(@"param\GameParam\GameParam.parambnd.dcx")));
    }

    [Fact]
    public void A_missing_source_refuses_and_touches_nothing()
    {
        Directory.Delete(f.DsrSource, recursive: true);
        var before = MountFixture.Snapshot(f.DsrInstall);
        var m = f.NewMount();
        var r = m.Mount(Game.Dsr, f.DsrInstall);
        Assert.Equal(MountOutcome.Refused, r.Outcome);
        Assert.Contains("does not exist", r.Message);
        Assert.Equal(before, MountFixture.Snapshot(f.DsrInstall));
        Assert.False(File.Exists(m.JournalPath(Game.Dsr)));
    }

    [Fact]
    public void A_source_without_GameParam_refuses()
    {
        File.Delete(Src(@"param\GameParam\GameParam.parambnd.dcx"));
        var r = f.NewMount().Mount(Game.Dsr, f.DsrInstall);
        Assert.Equal(MountOutcome.Refused, r.Outcome);
        Assert.Contains("GameParam", r.Message);
    }

    [Fact]
    public void A_build_in_progress_refuses()
    {
        File.WriteAllText(Path.Combine(f.DsrSource, ModSources.BuildingMarker), "");
        var r = f.NewMount().Mount(Game.Dsr, f.DsrInstall);
        Assert.Equal(MountOutcome.Refused, r.Outcome);
        Assert.Contains("building", r.Message);
    }

    [Fact]
    public void Mount_refuses_while_the_game_runs_and_unmount_waits_for_the_exit()
    {
        var m = f.NewMount();
        f.Running = true;
        Assert.Equal(MountOutcome.Refused, m.Mount(Game.Dsr, f.DsrInstall).Outcome);
        Assert.False(File.Exists(m.JournalPath(Game.Dsr)));

        f.Running = false;
        Assert.Equal(MountOutcome.Mounted, m.Mount(Game.Dsr, f.DsrInstall).Outcome);
        f.Running = true;
        var deferred = m.Recover(f.AllFolders);
        Assert.Contains(deferred, r => r.Outcome == UnmountOutcome.Deferred);
        Assert.True(MountFixture.SameFile(Live(@"chr\c0000.anibnd.dcx"), Src(@"chr\c0000.anibnd.dcx")));

        f.Running = false;
        Assert.All(m.Recover(f.AllFolders), r => Assert.True(r.Ok));
        Assert.Equal("STOCK C0000", File.ReadAllText(Live(@"chr\c0000.anibnd.dcx")));
    }

    [Fact]
    public void A_difficulty_edit_of_the_source_during_the_session_shows_in_the_game_and_survives_unmount()
    {
        var m = f.NewMount();
        m.Mount(Game.Dsr, f.DsrInstall);
        string src = f.Sources.SourceOf(Game.Dsr, @"param\GameParam\GameParam.parambnd.dcx")!;
        using (var s = new FileStream(src, FileMode.Open, FileAccess.Write)) { s.SetLength(0); s.Write("MOD GAMEPARAM HARD"u8); } // in place
        Assert.Equal("MOD GAMEPARAM HARD", File.ReadAllText(Live(@"param\GameParam\GameParam.parambnd.dcx")));

        var u = m.Unmount(Game.Dsr, f.DsrInstall);
        Assert.Equal(UnmountOutcome.Unmounted, u.Outcome);
        Assert.Empty(u.Kept); // identity, not content, decides
        Assert.Equal("STOCK GAMEPARAM", File.ReadAllText(Live(@"param\GameParam\GameParam.parambnd.dcx")));
        Assert.Equal("MOD GAMEPARAM HARD", File.ReadAllText(src));
    }

    [Fact]
    public void A_source_replaced_by_a_rebuild_leaves_the_old_link_ours()
    {
        var m = f.NewMount();
        m.Mount(Game.Dsr, f.DsrInstall);
        string src = Src(@"parts\WP_A_3000.partsbnd.dcx");
        File.Delete(src);
        File.WriteAllText(src, "MOD WP 3000 REBUILT"); // a new file: new identity
        var u = m.Unmount(Game.Dsr, f.DsrInstall);
        Assert.Equal(UnmountOutcome.Unmounted, u.Outcome);
        Assert.Empty(u.Kept);
        Assert.False(File.Exists(Live(@"parts\WP_A_3000.partsbnd.dcx")));
        Assert.Equal("MOD WP 3000 REBUILT", File.ReadAllText(src));
    }

    [Fact]
    public void A_mounted_file_replaced_during_the_session_is_kept_and_reported()
    {
        var m = f.NewMount();
        m.Mount(Game.Dsr, f.DsrInstall);
        string live = Live(@"parts\HD_A_3000.partsbnd.dcx");
        File.Delete(live);
        File.WriteAllText(live, "SOMEONE ELSE'S FILE");

        var u = m.Unmount(Game.Dsr, f.DsrInstall);
        Assert.Equal(UnmountOutcome.Unmounted, u.Outcome);
        Assert.Contains(live, u.Kept);
        Assert.Equal("SOMEONE ELSE'S FILE", File.ReadAllText(live));
        Assert.Equal("MOD HD 3000", File.ReadAllText(Src(@"parts\HD_A_3000.partsbnd.dcx")));
        var st = m.Status(Game.Dsr, f.DsrInstall);
        Assert.False(st.Clean);
        Assert.Contains(st.Notes, n => n.Contains("HD_A_3000.partsbnd.dcx"));
    }

    [Fact]
    public void A_parked_original_whose_place_is_taken_keeps_both_and_blocks_the_next_mount()
    {
        var m = f.NewMount();
        m.Mount(Game.Dsr, f.DsrInstall);
        string live = Live(@"chr\c0000.anibnd.dcx");
        File.Delete(live);
        File.WriteAllText(live, "STEAM VERIFY PUT THIS HERE");

        var u = m.Unmount(Game.Dsr, f.DsrInstall);
        Assert.Equal(UnmountOutcome.NeedsAttention, u.Outcome);
        Assert.Equal("STEAM VERIFY PUT THIS HERE", File.ReadAllText(live));
        string parked = Path.Combine(f.DsrInstall, "_dsc-mount", "parked", "chr", "c0000.anibnd.dcx");
        Assert.Equal("STOCK C0000", File.ReadAllText(parked));
        // Everything else is back.
        Assert.Equal("STOCK GAMEPARAM", File.ReadAllText(Live(@"param\GameParam\GameParam.parambnd.dcx")));
        Assert.False(File.Exists(Live(@"parts\WP_A_3000.partsbnd.dcx")));
        Assert.Equal(MountPhase.Unmounting, m.Status(Game.Dsr, f.DsrInstall).Phase);
        Assert.Equal(MountOutcome.Refused, m.Mount(Game.Dsr, f.DsrInstall).Outcome);
        Assert.Equal("STEAM VERIFY PUT THIS HERE", File.ReadAllText(live));

        // The user resolves it (keeps the stock one), and recovery finishes.
        File.Delete(live);
        Assert.All(m.Recover(f.AllFolders), r => Assert.True(r.Ok));
        Assert.Equal("STOCK C0000", File.ReadAllText(live));
        Assert.False(Directory.Exists(Path.Combine(f.DsrInstall, "_dsc-mount")));
    }

    [Fact]
    public void A_transiently_locked_file_is_retried()
    {
        int left = 2;
        var fs = new FaultyFs { Locked = (op, p) => op == "delete" && p.EndsWith("c0000.anibnd.dcx") && left-- > 0 };
        var m = f.NewMount(fs);
        m.Mount(Game.Dsr, f.DsrInstall);
        Assert.Equal(UnmountOutcome.Unmounted, m.Unmount(Game.Dsr, f.DsrInstall).Outcome);
        Assert.Equal("STOCK C0000", File.ReadAllText(Live(@"chr\c0000.anibnd.dcx")));
    }

    [Fact]
    public void A_file_that_stays_locked_defers_and_the_next_recovery_finishes()
    {
        bool locked = true;
        var fs = new FaultyFs { Locked = (op, p) => locked && op == "delete" && p.EndsWith("c0000_dlc.anibnd.dcx") };
        var m = f.NewMount(fs);
        m.Mount(Game.Dsr, f.DsrInstall);

        var u = m.Unmount(Game.Dsr, f.DsrInstall);
        Assert.Equal(UnmountOutcome.Deferred, u.Outcome);
        Assert.True(MountFixture.SameFile(Live(@"chr\c0000_dlc.anibnd.dcx"), Src(@"chr\c0000_dlc.anibnd.dcx")));
        Assert.Equal("STOCK C0000", File.ReadAllText(Live(@"chr\c0000.anibnd.dcx"))); // the rest is already back
        Assert.Equal(MountPhase.Unmounting, m.Status(Game.Dsr, f.DsrInstall).Phase);

        locked = false;
        Assert.All(m.Recover(f.AllFolders), r => Assert.True(r.Ok));
        Assert.Equal("STOCK C0000 DLC", File.ReadAllText(Live(@"chr\c0000_dlc.anibnd.dcx")));
        Assert.True(m.Status(Game.Dsr, f.DsrInstall).Clean);
    }

    [Fact]
    public void Another_volume_falls_back_to_copies_with_a_warning_and_unmounts_by_hash()
    {
        var before = MountFixture.Snapshot(f.DsrInstall);
        var m = f.NewMount(new FaultyFs { CrossVolume = true });
        var r = m.Mount(Game.Dsr, f.DsrInstall);
        Assert.Equal(MountOutcome.Mounted, r.Outcome);
        Assert.Contains(r.Log, l => l.Contains("another volume"));
        string live = Live(@"param\GameParam\GameParam.parambnd.dcx");
        Assert.Equal("MOD GAMEPARAM", File.ReadAllText(live));
        Assert.False(MountFixture.SameFile(live, Src(@"param\GameParam\GameParam.parambnd.dcx")));

        Assert.Equal(UnmountOutcome.Unmounted, m.Unmount(Game.Dsr, f.DsrInstall).Outcome);
        Assert.Equal(before, MountFixture.Snapshot(f.DsrInstall));
    }

    [Fact]
    public void A_failure_while_placing_undoes_what_was_placed()
    {
        var before = MountFixture.Snapshot(f.DsrInstall);
        var fs = new FaultyFs { Locked = (op, p) => op == "link" && p.EndsWith("HD_A_3000_M.partsbnd.dcx") };
        var m = f.NewMount(fs);
        var r = m.Mount(Game.Dsr, f.DsrInstall);
        Assert.Equal(MountOutcome.Failed, r.Outcome);
        Assert.Contains("back as it was", r.Message);
        Assert.Equal(before, MountFixture.Snapshot(f.DsrInstall));
        Assert.False(File.Exists(m.JournalPath(Game.Dsr)));
    }

    [Fact]
    public void Folders_the_mount_created_are_removed_again()
    {
        Directory.Delete(Path.Combine(f.DsrInstall, "parts"), recursive: true);
        var before = MountFixture.Snapshot(f.DsrInstall);
        var m = f.NewMount();
        m.Mount(Game.Dsr, f.DsrInstall);
        Assert.True(Directory.Exists(Path.Combine(f.DsrInstall, "parts")));
        m.Unmount(Game.Dsr, f.DsrInstall);
        Assert.Equal(before, MountFixture.Snapshot(f.DsrInstall));
    }

    [Fact]
    public void A_stray_link_to_the_source_is_adopted_and_removed()
    {
        string live = Live(@"parts\WP_A_3000.partsbnd.dcx");
        Assert.True(ModMountFileSystem.Default.TryCreateHardLink(live, Src(@"parts\WP_A_3000.partsbnd.dcx"), out _));
        var m = f.NewMount();
        var r = m.Mount(Game.Dsr, f.DsrInstall);
        Assert.Equal(MountOutcome.Mounted, r.Outcome);
        Assert.Contains(r.Log, l => l.Contains("adopted"));
        m.Unmount(Game.Dsr, f.DsrInstall);
        Assert.False(File.Exists(live));
        Assert.True(File.Exists(Src(@"parts\WP_A_3000.partsbnd.dcx")));
    }

    [Fact]
    public void An_unreadable_journal_is_refused_and_left_alone()
    {
        string j = f.NewMount().JournalPath(Game.Dsr);
        Directory.CreateDirectory(Path.GetDirectoryName(j)!);
        File.WriteAllText(j, "{ not json");
        var before = MountFixture.Snapshot(f.DsrInstall);
        var m = f.NewMount();
        Assert.Equal(MountOutcome.Refused, m.Mount(Game.Dsr, f.DsrInstall).Outcome);
        Assert.Contains(m.Recover(f.AllFolders), r => r.Outcome == UnmountOutcome.Unreadable);
        Assert.Equal("{ not json", File.ReadAllText(j));
        Assert.Equal(before, MountFixture.Snapshot(f.DsrInstall));
        Assert.False(m.Status(Game.Dsr, f.DsrInstall).Clean);
    }

    [Fact]
    public void The_mirror_journal_in_the_game_folder_recovers_a_mount_made_from_another_data_folder()
    {
        // A tool run from the packaged app writes to another %LocalAppData%: only the game folder's copy is shared.
        var before = MountFixture.Snapshot(f.DsrInstall);
        var other = f.NewMount(dataDir: f.P("packaged-localappdata", "DSCollection"));
        Assert.Equal(MountOutcome.Mounted, other.Mount(Game.Dsr, f.DsrInstall).Outcome);

        var mine = f.NewMount();
        Assert.True(mine.Status(Game.Dsr, f.DsrInstall).Mounted);
        var rs = mine.Recover(f.AllFolders);
        Assert.Single(rs);
        Assert.Equal(UnmountOutcome.Unmounted, rs[0].Outcome);
        Assert.Equal(before, MountFixture.Snapshot(f.DsrInstall));

        // The other context's own copy is now stale: it is dropped, not replayed against the stock files.
        Assert.Empty(other.Recover(f.AllFolders));
        Assert.False(File.Exists(other.JournalPath(Game.Dsr)));
        Assert.Equal(before, MountFixture.Snapshot(f.DsrInstall));
        Assert.True(other.Status(Game.Dsr, f.DsrInstall).Clean);
    }
}
