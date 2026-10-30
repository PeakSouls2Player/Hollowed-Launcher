using DSCollection.Core.Launch;
using DSCollection.Core.Model;

namespace DSCollection.Core.Tests.ModMount;

/// <summary>
/// The mount audit of 2026-10-30 (mod-mount.md section 11). Each test failed before its fix (observed, Linux):
/// a crash inside the mirror journal's atomic write left journal.json.tmp in the game folder; the baseline put an old
/// *.before-spells over a Steam-updated GameParam on every launch; the copy fallback rewrote the whole journal once per
/// entry; a journal write that failed once (Windows: a reader holding the journal) undid the whole mount.
/// </summary>
public sealed class MountAuditFixTests
{
    /// <summary>Crashes inside the atomic journal write: the temp file exists, the rename never happens.</summary>
    sealed class TornJournalFs(int crashAtWrite) : ModMountFileSystem
    {
        int _writes;
        public override void WriteAllTextAtomic(string path, string text)
        {
            if (++_writes == crashAtWrite)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path + ".tmp", text); // the temp file is written and flushed...
                throw new PowerLoss();                  // ...and the power goes before File.Move(tmp, path)
            }
            base.WriteAllTextAtomic(path, text);
        }
    }

    [Theory]
    [InlineData(Game.Dsr, 1)] // first write, data-folder copy
    [InlineData(Game.Dsr, 2)] // first write, mirror copy: data-folder journal exists, the mirror only as .tmp
    [InlineData(Game.Dsr, 3)]
    [InlineData(Game.Dsr, 4)] // the Mounted write, mirror copy
    [InlineData(Game.Ds2, 2)]
    [InlineData(Game.Ds2, 4)]
    public void A_crash_inside_a_journal_write_leaves_the_game_folder_byte_identical_after_recovery(Game game, int crashAtWrite)
    {
        using var f = new MountFixture();
        string folder = f.FolderOf(game);
        var before = MountFixture.Snapshot(folder);
        try { f.NewMount(new TornJournalFs(crashAtWrite)).Mount(game, folder); }
        catch (PowerLoss) { }

        var m = f.NewMount();
        foreach (var r in m.Recover(f.AllFolders)) Assert.True(r.Ok, r.Message);
        var after = MountFixture.Snapshot(folder);
        Assert.True(before.SequenceEqual(after),
            $"left in the game folder after recovery: {string.Join(", ", after.Keys.Except(before.Keys))}; Status.Clean={m.Status(game, folder).Clean}");
        Assert.True(m.Status(game, folder).Clean);
    }

    [Fact]
    public void The_per_game_recovery_also_removes_a_torn_mirror_temp_file()
    {
        using var f = new MountFixture();
        var before = MountFixture.Snapshot(f.DsrInstall);
        try { f.NewMount(new TornJournalFs(2)).Mount(Game.Dsr, f.DsrInstall); }
        catch (PowerLoss) { }
        var r = f.NewMount().Unmount(Game.Dsr, f.DsrInstall); // the Model's per-game path (BeforePlayMode, RecoverGame)
        Assert.Equal(UnmountOutcome.NothingMounted, r.Outcome);
        Assert.Equal(before, MountFixture.Snapshot(f.DsrInstall));
    }

    // ---------------------------------------------------------------- baseline after a Steam update

    static string GameParam(MountFixture f) => Path.Combine(f.DsrInstall, "param", "GameParam", "GameParam.parambnd.dcx");

    [Fact]
    public void After_a_steam_update_the_baseline_never_puts_the_old_stock_file_over_the_new_official_one()
    {
        using var f = new MountFixture(dsrPatchedInPlace: true);
        var m = f.NewMount();
        Assert.True(m.EnsureBaseline(Game.Dsr, f.DsrInstall).Ok); // first run: stock from .before-spells
        string gp = GameParam(f);
        Assert.Equal("STOCK GAMEPARAM", File.ReadAllText(gp));

        File.WriteAllText(gp, "OFFICIAL GAMEPARAM 1.03.2 (Steam update)");
        var before = MountFixture.Snapshot(f.DsrInstall);
        var r = m.EnsureBaseline(Game.Dsr, f.DsrInstall); // the next Classic (or Collection) launch
        Assert.False(r.Ok, r.Message);
        Assert.Contains("Steam updated DSR", r.Message);
        Assert.Contains("GameParam.parambnd.dcx.before-spells", r.Message);
        Assert.Equal("OFFICIAL GAMEPARAM 1.03.2 (Steam update)", File.ReadAllText(gp));
        Assert.Equal(before, MountFixture.Snapshot(f.DsrInstall)); // nothing changed, no temp file
        Assert.False(m.Mount(Game.Dsr, f.DsrInstall).Ok);           // a Collection mount refuses the same way
        Assert.Equal(before, MountFixture.Snapshot(f.DsrInstall));

        // The way out the message names: the old version's stock copies go out of the folder; the new file is then stock.
        foreach (var ext in new[] { ".before-spells", ".before-items" })
            File.Move(gp + ext, Path.Combine(f.Root, "old" + ext));
        r = m.EnsureBaseline(Game.Dsr, f.DsrInstall);
        Assert.True(r.Ok, r.Message);
        Assert.Equal("OFFICIAL GAMEPARAM 1.03.2 (Steam update)", File.ReadAllText(gp));
    }

    [Fact]
    public void After_the_first_run_a_patch_tool_writing_the_same_or_a_known_build_again_is_still_brought_to_stock()
    {
        using var f = new MountFixture(dsrPatchedInPlace: true);
        var m = f.NewMount();
        Assert.True(m.EnsureBaseline(Game.Dsr, f.DsrInstall).Ok);
        string gp = GameParam(f);
        File.WriteAllText(gp, "PATCHED GAMEPARAM (spells+items)"); // the same patched build the first run backed up
        var r = m.EnsureBaseline(Game.Dsr, f.DsrInstall);
        Assert.True(r.Ok, r.Message);
        Assert.Equal("STOCK GAMEPARAM", File.ReadAllText(gp));
    }

    [Fact]
    public void Before_any_first_run_an_unknown_live_file_is_still_brought_to_stock()
    {
        using var f = new MountFixture(dsrPatchedInPlace: true);
        File.WriteAllText(GameParam(f), "SOME PATCH TOOL BUILD");
        var r = f.NewMount().EnsureBaseline(Game.Dsr, f.DsrInstall);
        Assert.True(r.Ok, r.Message);
        Assert.Equal("STOCK GAMEPARAM", File.ReadAllText(GameParam(f)));
    }

    // ---------------------------------------------------------------- copy fallback

    sealed class CountingFs(Func<string, bool> crossVolume) : ModMountFileSystem
    {
        public int JournalWrites;
        public long JournalBytes;
        public override bool TryCreateHardLink(string link, string source, out string? whyNot)
        {
            if (crossVolume(link)) { whyNot = "the source is on another volume"; return false; }
            return base.TryCreateHardLink(link, source, out whyNot);
        }
        public override void WriteAllTextAtomic(string path, string text)
        {
            JournalWrites++;
            JournalBytes += text.Length;
            base.WriteAllTextAtomic(path, text);
        }
    }

    [Fact]
    public void A_cross_volume_dsr_mount_writes_the_journal_a_bounded_number_of_times()
    {
        using var f = new MountFixture();
        for (int i = 0; i < 300; i++) MountFixture.Write(f.DsrSource, $@"parts\WP_A_{3100 + i}.partsbnd.dcx", "part " + i);
        var before = MountFixture.Snapshot(f.DsrInstall);
        var fs = new CountingFs(_ => true);
        var m = f.NewMount(fs);
        var r = m.Mount(Game.Dsr, f.DsrInstall);
        Assert.True(r.Ok, r.Message);
        // Mounting (2), the one fallback re-journal (2), Mounted (2).
        Assert.True(fs.JournalWrites <= 6, $"{fs.JournalWrites} journal writes, {fs.JournalBytes / 1024} KiB, for 307 entries");
        Assert.Equal("MOD GAMEPARAM", File.ReadAllText(GameParam(f)));
        Assert.True(m.Status(Game.Dsr, f.DsrInstall).Mounted);
        Assert.True(m.Unmount(Game.Dsr, f.DsrInstall).Ok);
        Assert.Equal(before, MountFixture.Snapshot(f.DsrInstall));
    }

    /// <summary>Hard links work for the first entries and fail from the parts on: links and copies in one journal.</summary>
    sealed class PartlyCrossVolumeFs : ModMountFileSystem
    {
        public int? CrashAfter;
        int _ops;
        void Op() { if (CrashAfter is int n && ++_ops > n) throw new PowerLoss(); }
        public override bool TryCreateHardLink(string link, string source, out string? whyNot)
        {
            Op();
            if (link.Contains($"{Path.DirectorySeparatorChar}parts{Path.DirectorySeparatorChar}")) { whyNot = "the source is on another volume"; return false; }
            return base.TryCreateHardLink(link, source, out whyNot);
        }
        public override void CopyFile(string from, string to) { Op(); base.CopyFile(from, to); }
        public override void Move(string from, string to) { Op(); base.Move(from, to); }
        public override void WriteAllTextAtomic(string path, string text) { Op(); base.WriteAllTextAtomic(path, text); }
    }

    [Fact]
    public void A_mount_whose_fallback_starts_half_way_is_recovered_byte_identical_after_a_crash_at_any_step()
    {
        using var f = new MountFixture();
        var before = MountFixture.Snapshot(f.DsrInstall);
        var full = new PartlyCrossVolumeFs();
        var ok = f.NewMount(full).Mount(Game.Dsr, f.DsrInstall);
        Assert.True(ok.Ok, ok.Message);
        Assert.Contains(ok.Log, l => l.Contains("copied instead of linked"));
        Assert.True(MountFixture.SameFile(GameParam(f), Path.Combine(f.DsrSource, "param", "GameParam", "GameParam.parambnd.dcx")));
        Assert.True(f.NewMount().Unmount(Game.Dsr, f.DsrInstall).Ok);
        Assert.Equal(before, MountFixture.Snapshot(f.DsrInstall));

        for (int n = 0; n < 60; n++)
        {
            bool crashed = false;
            try { f.NewMount(new PartlyCrossVolumeFs { CrashAfter = n }).Mount(Game.Dsr, f.DsrInstall); }
            catch (PowerLoss) { crashed = true; }
            foreach (var r in f.NewMount().Recover(f.AllFolders)) Assert.True(r.Ok, $"crash after {n}: {r.Message}");
            Assert.True(before.SequenceEqual(MountFixture.Snapshot(f.DsrInstall)), $"crash after {n}: the install is not back as it was");
            if (!crashed) break;
        }
    }

    // ---------------------------------------------------------------- a journal write that fails once

    /// <summary>The rename of a journal fails once, as on Windows while a reader holds the old journal without FILE_SHARE_DELETE.</summary>
    sealed class OnceBusyJournalFs(int busyAtWrite) : ModMountFileSystem
    {
        int _writes;
        public override void WriteAllTextAtomic(string path, string text)
        {
            if (++_writes == busyAtWrite) throw new IOException($"The process cannot access the file '{path}' because it is being used by another process.");
            base.WriteAllTextAtomic(path, text);
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)] // the Mounted write's mirror: before the fix the whole mount was undone ("the mod could not be mounted")
    public void A_journal_that_is_busy_for_a_moment_does_not_fail_the_mount(int busyAtWrite)
    {
        using var f = new MountFixture();
        var m = f.NewMount(new OnceBusyJournalFs(busyAtWrite));
        var r = m.Mount(Game.Dsr, f.DsrInstall);
        Assert.True(r.Ok && r.Outcome == MountOutcome.Mounted, r.Message);
        Assert.True(f.NewMount().Status(Game.Dsr, f.DsrInstall).Mounted);
    }

    [Fact]
    public void A_journal_held_open_by_a_reader_can_still_be_replaced()
    {
        string dir = Directory.CreateTempSubdirectory("dsc-journal-share-").FullName;
        try
        {
            string path = Path.Combine(dir, "dsr.json");
            File.WriteAllText(path, "{\"old\":1}");
            Assert.Equal("{\"old\":1}", ModMountFileSystem.ReadAllTextShared(path));
            // A reader that opens it the way ReadAllTextShared does (Read, Write and Delete shared) never blocks the rename.
            using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                ModMountFileSystem.Default.WriteAllTextAtomic(path, "{\"new\":2}");
            Assert.Equal("{\"new\":2}", ModMountFileSystem.ReadAllTextShared(path));
        }
        finally { Directory.Delete(dir, true); }
    }
}
