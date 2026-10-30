using DSCollection.Core.Migration;
using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Launch;
using DSCollection.Launcher.Model.Launch.Classic;
using DSCollection.Launcher.Model.OneCharacter;
using Xunit.Abstractions;

namespace DSCollection.Launcher.Model.Tests.SaveSync;

/// <summary>
/// The saves audit's findings (2026-10-30), each as the safe behaviour: Classic never starts online with the launcher's copy,
/// the save write and read-back never act on Classic's save, a missed read-back is never trapped by a locked save, a damaged
/// sync record does not switch the souls guard off, a write cut short is finished or undone, and the save as it was before
/// the launcher first wrote it is kept. Real saves are only copied (their SHA-256 is checked at the end).
/// </summary>
public sealed class SaveAuditFixTests(ITestOutputHelper output) : IDisposable
{
    readonly SaveSyncFixture _f = new();
    public void Dispose() => _f.Dispose();

    OneCharacterService Service() => new(_f.Store, null, _f.M) { IsGameRunning = _ => false, UtcNow = _f.Now, FindSave = _ => null };

    ProfileSwitch Profiles() => new(Path.Combine(_f.AppData, "profiles"), _ => false, _f.Now);

    ClassicEntry DsrClassicSave() => new(ClassicFiles.SaveId(Game.Dsr), _f.Dsr, ClassicSeed.CopyOfLive);

    static string? NameIn(Game g, string path, int slot) => MigrationSaves.Read(g, path).SingleOrDefault(c => c.Slot == slot)?.Name;

    async Task<(OneCharacterService Svc, SaveWriteStep Write)> MasterWithDsrCopy()
    {
        var svc = Service();
        Assert.True(svc.Create(_f.Ds3, 1).Ok);
        Assert.True(svc.ConfirmTemplate(Game.Dsr, _f.Dsr).Ok);
        var w = svc.WriteStep();
        var r = await w.RunAsync(new LaunchRequest(Game.Dsr, _f.Dsr, null, null), default);
        Assert.True(r.Ok, r.Message);
        Assert.True(w.LastReport!.Provisioned);
        return (svc, w);
    }

    void PlaySouls(Game game, string save, int slot, long souls)
    {
        var master = _f.Store.Load()!;
        var (plan, rep) = _f.M.Plan(master, game, slot, _f.Slot(game, save, slot), new MigrationOptions());
        Assert.True(rep.Ok, string.Join("; ", rep.Problems));
        string tmp = Path.Combine(_f.Root, $"souls-{game}.sl2");
        Assert.True(SaveWriteStep.DefaultWriter(game, true).Write(save, tmp, plan with { Souls = souls }).Ok);
        File.Copy(tmp, save, overwrite: true);
        File.Delete(tmp);
    }

    // ------------------------------------------------------------------ finding 1: Classic and the launcher's copy

    // The fix is the online thread's (OfflineGuardStep runs in Classic, LauncherWrittenFrom reads Classic's save in place);
    // this checks it on the audit's exact sequence: a provisioned DSR copy, then Classic's first split.
    [SavesFact]
    public async Task A_classic_start_sees_the_launchers_copy_carried_into_classics_save()
    {
        await MasterWithDsrCopy();
        int slot = _f.Store.Load()!.Links[Game.Dsr].Slot;
        Assert.True(Profiles().ToClassic(Game.Dsr, [DsrClassicSave()]).Ok);
        Assert.Equal("MWP", NameIn(Game.Dsr, _f.Dsr, slot));
        Assert.True(new OfflineGuardStep(() => SteamOnlineState.Failed("test"), _ => null).RunsIn(PlayMode.Classic));
        string? why = OfflineGuardStep.LauncherWrittenFrom(_f.Store)(new LaunchRequest(Game.Dsr, null, null, null, PlayMode.Classic));
        output.WriteLine($"Classic: {why}");
        Assert.NotNull(why);
        _f.AssertRealSavesUnchanged();
    }

    // ------------------------------------------------------------------ finding 2: Classic's save in place

    [SavesFact]
    public async Task The_save_write_never_writes_into_classics_save_in_place()
    {
        var (svc, _) = await MasterWithDsrCopy();
        var ps = Profiles();
        Assert.True(ps.ToClassic(Game.Dsr, [DsrClassicSave()]).Ok);
        string classicBefore = SaveSyncFixture.Sha(_f.Dsr);
        var m = _f.Store.Load()!; m.Souls += 1234; m.Revision++; _f.Store.Save(m);
        string json = File.ReadAllText(_f.Store.Path);

        var (r, _) = await svc.SyncAsync(Game.Dsr, null);
        output.WriteLine($"sync with Classic in place: {r.Message}");
        Assert.False(r.Ok);
        Assert.Contains("Classic files are in place", r.Message);
        Assert.Equal(classicBefore, SaveSyncFixture.Sha(_f.Dsr));
        Assert.Equal(json, File.ReadAllText(_f.Store.Path));

        // The switch back keeps nothing of the launcher's as Classic progress, and the sync then works on the Collection's save.
        var back = ps.ToCollection(Game.Dsr);
        Assert.True(back.Ok);
        Assert.DoesNotContain(back.Log, l => l.Contains("Classic progress kept"));
        (r, _) = await svc.SyncAsync(Game.Dsr, null);
        Assert.True(r.Ok, r.Message);
        _f.AssertRealSavesUnchanged();
    }

    [SavesFact]
    public async Task A_state_that_cannot_be_read_counts_as_classic_in_place()
    {
        var (svc, _) = await MasterWithDsrCopy();
        string state = Path.Combine(_f.AppData, "profiles", "dsr", "state.json");
        Directory.CreateDirectory(Path.GetDirectoryName(state)!);
        File.WriteAllText(state, "not json");
        string sha = SaveSyncFixture.Sha(_f.Dsr);
        var (r, _) = await svc.SyncAsync(Game.Dsr, null);
        Assert.False(r.Ok);
        Assert.Contains("cannot be read", r.Message);
        Assert.Equal(sha, SaveSyncFixture.Sha(_f.Dsr));
        _f.AssertRealSavesUnchanged();
    }

    [SavesFact]
    public async Task A_read_back_with_classics_save_in_place_reads_nothing_and_stays_pending()
    {
        var (svc, _) = await MasterWithDsrCopy();
        int slot = _f.Store.Load()!.Links[Game.Dsr].Slot;
        var ps = Profiles();
        Assert.True(ps.ToClassic(Game.Dsr, [DsrClassicSave()]).Ok);   // Classic split while the copy held 100 souls
        Assert.True(ps.ToCollection(Game.Dsr).Ok);
        PlaySouls(Game.Dsr, _f.Dsr, slot, 40000);
        Assert.True((await svc.ReadStep().RunAsync(new LaunchRequest(Game.Dsr, null, null, null), default)).Ok);
        long s1 = _f.Store.Load()!.Souls;
        // Another Collection session ends; a Classic launch puts Classic's save in place before the read-back runs.
        PlaySouls(Game.Dsr, _f.Dsr, slot, 41000);
        Assert.True(ps.ToClassic(Game.Dsr, [DsrClassicSave()]).Ok);
        string json = File.ReadAllText(_f.Store.Path);
        var rb = await svc.ReadStep().RunAsync(new LaunchRequest(Game.Dsr, null, null, null), default);
        output.WriteLine($"read-back with Classic in place: {rb.Message}");
        Assert.False(rb.Ok);
        Assert.Equal(json, File.ReadAllText(_f.Store.Path));
        // Back in the Collection: the session's 41000 souls are read.
        Assert.True(ps.ToCollection(Game.Dsr).Ok);
        rb = await svc.ReadStep().RunAsync(new LaunchRequest(Game.Dsr, null, null, null), default);
        Assert.True(rb.Ok, rb.Message);
        output.WriteLine($"after the switch back: {rb.Message}");
        Assert.True(_f.Store.Load()!.Souls > s1);
        _f.AssertRealSavesUnchanged();
    }

    // ------------------------------------------------------------------ finding 3: a missed read-back and a locked save

    [SavesFact]
    public async Task A_missed_read_back_whose_save_is_locked_refuses_the_next_launch_instead_of_trapping_the_progress()
    {
        var svc = Service();
        Assert.True(svc.Create(_f.Ds3, 1).Ok);
        Assert.True(svc.ConfirmTemplate(Game.Dsr, _f.Dsr).Ok);
        Assert.True(svc.ConfirmTemplate(Game.Ds2, _f.Ds2).Ok);
        var w = new SaveWriteStep(_f.Store, _f.M)
        {
            OneCharacter = svc.Options, IsGameRunning = _ => false, UtcNow = _f.Now, CatchUpRetries = 1, CatchUpRetryDelay = TimeSpan.FromMilliseconds(10),
        };
        Assert.True((await w.RunAsync(new LaunchRequest(Game.Dsr, _f.Dsr, null, null), default)).Ok);
        int dsrSlot = _f.Store.Load()!.Links[Game.Dsr].Slot;
        PlaySouls(Game.Dsr, _f.Dsr, dsrSlot, 77777);   // the DSR session; its post-exit read-back did not run
        string ds2Before = SaveSyncFixture.Sha(_f.Ds2);
        string json = File.ReadAllText(_f.Store.Path);
        StepResult r;
        using (new FileStream(_f.Dsr, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            r = await w.RunAsync(new LaunchRequest(Game.Ds2, _f.Ds2, null, null), default);
        output.WriteLine($"DS2 launch, DSR save locked: {r.Message}");
        Assert.False(r.Ok);
        Assert.Contains("DSR's last session is not read back yet", r.Message);
        Assert.Equal(ds2Before, SaveSyncFixture.Sha(_f.Ds2));
        Assert.Equal(json, File.ReadAllText(_f.Store.Path));

        // Unlocked: the DSR session reaches the master first, then DS2 gets the master with it.
        r = await w.RunAsync(new LaunchRequest(Game.Ds2, _f.Ds2, null, null), default);
        output.WriteLine($"DS2 launch: {r.Message}");
        Assert.True(r.Ok, r.Message);
        Assert.Contains(w.LastReport!.Notes, n => n.StartsWith("read back DSR (missed after its last session)", StringComparison.Ordinal));
        Assert.True(_f.Store.Load()!.Souls >= 77000, $"master souls {_f.Store.Load()!.Souls}");
        Assert.False(SaveSyncRecord.Load(_f.AppData, Game.Dsr)!.ReadBackPending);

        // DS2 played, read back; the next DSR launch is not refused.
        int ds2Slot = _f.Store.Load()!.Links[Game.Ds2].Slot;
        PlaySouls(Game.Ds2, _f.Ds2, ds2Slot, 5555);
        Assert.True((await svc.ReadStep().RunAsync(new LaunchRequest(Game.Ds2, null, null, null), default)).Ok);
        r = await w.RunAsync(new LaunchRequest(Game.Dsr, _f.Dsr, null, null), default);
        output.WriteLine($"DSR launch: {r.Message}");
        Assert.True(r.Ok, r.Message);
        _f.AssertRealSavesUnchanged();
    }

    // ------------------------------------------------------------------ finding 4: a damaged sync record

    async Task<(OneCharacterService Svc, SaveWriteStep W, int DsrSlot)> StaleDsrWith88888Souls()
    {
        var svc = Service();
        Assert.True(svc.Create(_f.Ds3, 1).Ok);
        Assert.True(svc.ConfirmTemplate(Game.Dsr, _f.Dsr).Ok);
        Assert.True(svc.ConfirmTemplate(Game.Ds2, _f.Ds2).Ok);
        var w = svc.WriteStep();
        Assert.True((await w.RunAsync(new LaunchRequest(Game.Dsr, _f.Dsr, null, null), default)).Ok);
        Assert.True((await w.RunAsync(new LaunchRequest(Game.Ds2, _f.Ds2, null, null), default)).Ok);
        int dsrSlot = _f.Store.Load()!.Links[Game.Dsr].Slot, ds2Slot = _f.Store.Load()!.Links[Game.Ds2].Slot;
        PlaySouls(Game.Ds2, _f.Ds2, ds2Slot, 5555);
        Assert.True((await svc.ReadStep().RunAsync(new LaunchRequest(Game.Ds2, null, null, null), default)).Ok);   // DSR is stale now
        PlaySouls(Game.Dsr, _f.Dsr, dsrSlot, 88888);
        File.WriteAllText(SaveSyncRecord.PathFor(_f.AppData, Game.Dsr), "");
        return (svc, w, dsrSlot);
    }

    [SavesFact]
    public async Task A_damaged_record_does_not_let_a_stale_slots_souls_be_written_over()
    {
        var (_, w, dsrSlot) = await StaleDsrWith88888Souls();
        string sha = SaveSyncFixture.Sha(_f.Dsr);
        var r = await w.RunAsync(new LaunchRequest(Game.Dsr, _f.Dsr, null, null), default);
        output.WriteLine($"damaged record, a kept copy describes the link: {r.Message}");
        Assert.False(r.Ok);
        Assert.Contains("88888 souls", r.Message);
        Assert.Equal(sha, SaveSyncFixture.Sha(_f.Dsr));
        Assert.Equal(88888, _f.Slot(Game.Dsr, _f.Dsr, dsrSlot).Souls);
        _f.AssertRealSavesUnchanged();
    }

    [SavesFact]
    public async Task A_damaged_record_with_no_kept_copy_refuses_a_stale_slot()
    {
        var (_, w, dsrSlot) = await StaleDsrWith88888Souls();
        foreach (var d in Directory.GetDirectories(Path.Combine(_f.AppData, "backups")).SelectMany(d => Directory.GetDirectories(d, "*.state")))
            Directory.Delete(d, true);
        var r = await w.RunAsync(new LaunchRequest(Game.Dsr, _f.Dsr, null, null), default);
        output.WriteLine($"damaged record, nothing kept: {r.Message}");
        Assert.False(r.Ok);
        Assert.Contains("cannot be read", r.Message);
        Assert.Equal(88888, _f.Slot(Game.Dsr, _f.Dsr, dsrSlot).Souls);
        _f.AssertRealSavesUnchanged();
    }

    [SavesFact]
    public async Task A_damaged_record_keeps_the_launcher_copy_mark()
    {
        var svc = Service();
        Assert.True(svc.Create(_f.Ds3, 1).Ok);
        Assert.True(svc.ConfirmTemplate(Game.Dsr, _f.Dsr).Ok);
        Assert.True(svc.ConfirmTemplate(Game.Ds2, _f.Ds2).Ok);
        var w = svc.WriteStep();
        Assert.True((await w.RunAsync(new LaunchRequest(Game.Dsr, _f.Dsr, null, null), default)).Ok);
        Assert.True((await w.RunAsync(new LaunchRequest(Game.Ds2, _f.Ds2, null, null), default)).Ok);
        File.WriteAllText(SaveSyncRecord.PathFor(_f.AppData, Game.Dsr), "");
        var r = await w.RunAsync(new LaunchRequest(Game.Dsr, _f.Dsr, null, null), default);
        Assert.True(r.Ok, r.Message);
        Assert.True(SaveSyncRecord.Load(_f.AppData, Game.Dsr)!.Provisioned);
        Assert.Contains(svc.Status().Games, g => g.Game == Game.Dsr && g.Role == CopyRole.LauncherCopy);
        _f.AssertRealSavesUnchanged();
    }

    // ------------------------------------------------------------------ finding 5: a write cut short

    /// <summary>The disk state of a kill right after the save's replace: the journal is there, character.json is
    /// <paramref name="characterJson"/>, sync-dsr.json was never written (or is the old one).</summary>
    void CutShort(SaveWriteReport rep, string? characterJson, string? oldRecord)
    {
        var rec = rep.Record!;
        string committed = CharacterStore.FileSha(_f.Store.Path);
        new PendingSaveWrite
        {
            Game = rec.Game, SavePath = rec.SavePath, Slot = rec.Slot, CharacterName = rec.CharacterName, OriginalSha256 = rec.OriginalSha256,
            WrittenSha256 = rec.WrittenSha256, BackupPath = rec.BackupPath, CommittedSha256 = committed, StartedUtc = rec.WrittenUtc, Record = rec,
        }.Save(_f.AppData);
        if (characterJson != null) File.WriteAllText(_f.Store.Path, characterJson);
        string recPath = SaveSyncRecord.PathFor(_f.AppData, rec.Game);
        if (oldRecord != null) File.WriteAllText(recPath, oldRecord); else File.Delete(recPath);
    }

    [SavesFact]
    public async Task A_first_copy_cut_short_before_character_json_is_undone_and_made_once()
    {
        var svc = Service();
        Assert.True(svc.Create(_f.Ds3, 1).Ok);
        Assert.True(svc.ConfirmTemplate(Game.Dsr, _f.Dsr).Ok);
        string charJson = File.ReadAllText(_f.Store.Path);
        string pristine = SaveSyncFixture.Sha(_f.Dsr);
        var w = svc.WriteStep();
        Assert.True((await w.RunAsync(new LaunchRequest(Game.Dsr, _f.Dsr, null, null), default)).Ok);
        Assert.False(File.Exists(PendingSaveWrite.PathFor(_f.AppData, Game.Dsr)));   // a finished write leaves no journal
        int first = w.LastReport!.Slot;
        CutShort(w.LastReport, charJson, null);

        var r = await w.RunAsync(new LaunchRequest(Game.Dsr, _f.Dsr, null, null), default);
        output.WriteLine($"after the crash: {r.Message}");
        foreach (var n in w.LastReport!.Notes) output.WriteLine("   note: " + n);
        Assert.True(r.Ok, r.Message);
        Assert.Contains(w.LastReport.Notes, n => n.StartsWith("undid an earlier DSR write", StringComparison.Ordinal));
        var names = MigrationSaves.Read(Game.Dsr, _f.Dsr);
        output.WriteLine("DSR slots: " + string.Join(", ", names.Select(c => $"{c.Slot}:{c.Name}")));
        Assert.Single(names, c => c.Name == "MWP");
        Assert.Equal(first, _f.Store.Load()!.Links[Game.Dsr].Slot);
        Assert.False(File.Exists(PendingSaveWrite.PathFor(_f.AppData, Game.Dsr)));
        Assert.Contains(pristine, SaveBackups.List(SaveBackups.DirectoryFor(_f.AppData, Game.Dsr)).Select(SaveSyncFixture.Sha));
        _f.AssertRealSavesUnchanged();
    }

    [SavesFact]
    public async Task A_write_cut_short_after_character_json_gets_its_records_from_the_journal()
    {
        var (svc, w) = await MasterWithDsrCopy();
        CutShort(w.LastReport!, null, null);
        Assert.Null(SaveSyncRecord.Load(_f.AppData, Game.Dsr));
        var r = await w.RunAsync(new LaunchRequest(Game.Dsr, _f.Dsr, null, null), default);
        output.WriteLine($"after the crash: {r.Message}");
        Assert.True(r.Ok, r.Message);
        Assert.Contains(w.LastReport!.Notes, n => n.StartsWith("finished an earlier DSR write", StringComparison.Ordinal));
        Assert.Single(MigrationSaves.Read(Game.Dsr, _f.Dsr), c => c.Name == "MWP");
        Assert.True(SaveSyncRecord.Load(_f.AppData, Game.Dsr)!.Provisioned);
        _f.AssertRealSavesUnchanged();
    }

    [SavesFact]
    public async Task A_write_cut_short_whose_save_changed_since_is_refused_and_left_as_it_is()
    {
        var svc = Service();
        Assert.True(svc.Create(_f.Ds3, 1).Ok);
        Assert.True(svc.ConfirmTemplate(Game.Dsr, _f.Dsr).Ok);
        string charJson = File.ReadAllText(_f.Store.Path);
        var w = svc.WriteStep();
        Assert.True((await w.RunAsync(new LaunchRequest(Game.Dsr, _f.Dsr, null, null), default)).Ok);
        int slot = w.LastReport!.Slot;
        PlaySouls(Game.Dsr, _f.Dsr, slot, 4242);   // played (outside the launcher) after the crash
        CutShort(w.LastReport, charJson, null);
        string sha = SaveSyncFixture.Sha(_f.Dsr);
        var r = await w.RunAsync(new LaunchRequest(Game.Dsr, _f.Dsr, null, null), default);
        output.WriteLine(r.Message);
        Assert.False(r.Ok);
        Assert.Contains("cut short", r.Message);
        Assert.Equal(sha, SaveSyncFixture.Sha(_f.Dsr));
        Assert.True(File.Exists(PendingSaveWrite.PathFor(_f.AppData, Game.Dsr)));
        _f.AssertRealSavesUnchanged();
    }

    // ------------------------------------------------------------------ finding 7: the save before the launcher's first write

    [SavesFact]
    public async Task The_save_as_it_was_before_the_launchers_first_write_is_kept()
    {
        var svc = Service();
        Assert.True(svc.Create(_f.Ds3, 1).Ok);
        Assert.True(svc.ConfirmTemplate(Game.Dsr, _f.Dsr).Ok);
        string pristine = SaveSyncFixture.Sha(_f.Dsr);
        var w = svc.WriteStep();
        for (int i = 0; i < 23; i++) Assert.True((await w.RunAsync(new LaunchRequest(Game.Dsr, _f.Dsr, null, null), default)).Ok);
        var kept = SaveBackups.List(SaveBackups.DirectoryFor(_f.AppData, Game.Dsr));
        Assert.Equal(SaveWriteStep.DefaultKeepSaveBackups + 1, kept.Count);
        Assert.Equal(pristine, SaveSyncFixture.Sha(kept[0]));
        _f.AssertRealSavesUnchanged();
    }

    [Fact]
    public void The_first_character_json_backup_is_kept()
    {
        var store = new CharacterStore(_f.AppData, _f.Now) { KeepBackups = 3 };
        for (int i = 1; i <= 7; i++) store.Save(new LauncherCharacter { Name = $"V{i}", Revision = i });
        Assert.Equal(["V1", "V4", "V5", "V6"], store.Backups().Select(p => LauncherCharacter.Load(p).Name));
    }

    // ------------------------------------------------------------------ finding 6: flushed writes

    [Fact]
    public void Flushed_writes_write_their_bytes_and_leave_no_temp_file()
    {
        new SaveSyncRecord { Game = Game.Dsr, SavePath = "x" }.Save(_f.AppData);
        Assert.NotNull(SaveSyncRecord.Load(_f.AppData, Game.Dsr));
        string dir = SaveBackups.DirectoryFor(_f.AppData, Game.Dsr);
        string b = SaveBackups.Create(dir, "x/DRAKS0005.sl2", [1, 2, 3], _f.Now(), 2);
        Assert.Equal([1, 2, 3], File.ReadAllBytes(b));
        _f.Store.Save(new LauncherCharacter { Name = "V1", Revision = 1 });
        Assert.Equal("V1", _f.Store.Load()!.Name);
        Assert.Empty(Directory.GetFiles(_f.AppData, "*.tmp", SearchOption.AllDirectories));
    }
}
