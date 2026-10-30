using DSCollection.Core.Migration;
using DSCollection.Core.Model;
using DSCollection.Core.Stats;
using DSCollection.Launcher.Model.Launch;
using DSCollection.Launcher.Model.OneCharacter;
using DSCollection.Launcher.Model.Tests.SaveSync;
using Xunit.Abstractions;

namespace DSCollection.Launcher.Model.Tests.OneCharacter;

/// <summary>
/// The one-character flow on copies of Michael's saves (data/saves; skipped when absent). The home save is the DS3 copy of
/// DS30000.sl2 (MWP, slot 1); DSR and DS2 slots are created by <see cref="CloneProvisioner"/>, the stand-in for Core's
/// provisioners. Every test ends by checking that the four real saves are unchanged.
/// </summary>
public sealed class OneCharacterTests(ITestOutputHelper output) : IDisposable
{
    readonly SaveSyncFixture _f = new();

    public void Dispose() => _f.Dispose();

    OneCharacterService Service(ISlotProvisioner? p = null, Func<Game, string?>? findSave = null) => new(_f.Store, p ?? new CloneProvisioner(), _f.M)
    {
        IsGameRunning = _ => false,
        UtcNow = _f.Now,
        FindSave = findSave ?? (_ => null),   // never the real save folders of the machine running the tests
    };

    void Log(string what, StepResult r, SaveWriteReport? rep = null)
    {
        output.WriteLine($"{what}: {(r.Ok ? "OK" : "ABORT")} {r.Message}");
        if (rep == null) return;
        foreach (var n in rep.Notes) output.WriteLine($"   note: {n}");
        foreach (var n in rep.Problems) output.WriteLine($"   problem: {n}");
        foreach (var c in rep.Checks.Where(c => c.Contains("FAIL", StringComparison.Ordinal))) output.WriteLine($"   check: {c}");
    }

    static Dictionary<int, string> Names(Game g, string path) => MigrationSaves.Read(g, path).ToDictionary(c => c.Slot, c => c.Name);

    /// <summary>"Plays" the master's slot: plans it as it is, then gains <paramref name="gain"/> souls and STR +1 / SL +1, and
    /// writes that into the save copy with the game's writer (as the game would leave it).</summary>
    void Play(Game game, string save, long gain)
    {
        var master = _f.Store.Load()!;
        int slot = master.Links[game].Slot;
        var now = _f.Slot(game, save, slot);
        var (plan, rep) = _f.M.Plan(master, game, slot, now, new MigrationOptions { MakeLastPlayed = false, AllowModItems = game != Game.Ds3 });
        Assert.True(rep.Ok, string.Join("; ", rep.Problems));
        int str = StatTranslator.StatNames(game).ToList().IndexOf("STR");
        var st = plan.Stats!.ToArray(); st[str]++;
        var played = plan with { Stats = st, SoulLevel = plan.SoulLevel + 1, Souls = now.Souls + gain };
        string tmp = Path.Combine(_f.Root, $"played-{game}.sl2");
        var wr = SaveWriteStep.DefaultWriter(game, game != Game.Ds3).Write(save, tmp, played);
        Assert.True(wr.Ok, string.Join("; ", wr.Problems));
        File.Copy(tmp, save, overwrite: true);
        File.Delete(tmp);
    }

    // ================================================================== create

    [SavesFact]
    public void Create_from_a_ds3_slot_makes_the_one_master_and_writes_no_save()
    {
        var svc = Service();
        string sha = SaveSyncFixture.Sha(_f.Ds3Vanilla);
        Assert.Equal(OneCharacterState.NoCharacter, svc.Status().State);
        Assert.Contains(svc.Candidates(_f.Ds3Vanilla), c => c.Slot == 1 && c.Name == "MWP");

        var r = svc.Create(_f.Ds3Vanilla, 1);
        output.WriteLine(r.Message);
        Assert.True(r.Ok, r.Message);
        Assert.Equal(sha, SaveSyncFixture.Sha(_f.Ds3Vanilla));            // read only
        var master = _f.Store.Load()!;
        Assert.Equal("MWP", master.Name);
        Assert.Equal([Game.Ds3], master.Links.Keys);
        Assert.Equal(1, master.Links[Game.Ds3].Slot);
        var origin = _f.Store.LoadOrigin()!;
        Assert.Equal(Game.Ds3, origin.HomeGame);
        Assert.Equal(1, origin.Slot);
        var rec = SaveSyncRecord.Load(_f.AppData, Game.Ds3)!;
        Assert.Equal(Path.GetFullPath(_f.Ds3Vanilla), rec.SavePath);
        Assert.False(rec.ReadBackPending);
        var st = svc.Status();
        Assert.Equal(OneCharacterState.Ready, st.State);
        Assert.Equal(CopyRole.Origin, st.Games.Single(g => g.Game == Game.Ds3).Role);
        Assert.All(st.Games.Where(g => g.Game != Game.Ds3), g => Assert.Equal(CopyRole.NotYet, g.Role));
        _f.AssertRealSavesUnchanged();
    }

    [SavesFact]
    public void Only_one_master_a_second_create_needs_replace_and_the_old_one_is_archived()
    {
        var svc = Service();
        Assert.True(svc.Create(_f.Ds3Vanilla, 1).Ok);
        string before = File.ReadAllText(_f.Store.Path);

        var again = svc.Create(_f.Ds3Vanilla, 0);
        output.WriteLine(again.Message);
        Assert.False(again.Ok);
        Assert.Contains("already 'MWP'", again.Message);
        Assert.Equal(before, File.ReadAllText(_f.Store.Path));

        var replaced = svc.Create(_f.Ds3Vanilla, 0, replace: true);
        output.WriteLine(replaced.Message);
        Assert.True(replaced.Ok, replaced.Message);
        Assert.Equal("MP", _f.Store.Load()!.Name);
        Assert.Equal(0, _f.Store.LoadOrigin()!.Slot);
        // The old one: in the archive (character.json, origin, sync record) and in backups\character\.
        Assert.NotNull(replaced.ReplacedArchive);
        Assert.Equal(before, File.ReadAllText(Path.Combine(replaced.ReplacedArchive!, "character.json")));
        Assert.True(File.Exists(Path.Combine(replaced.ReplacedArchive!, "one-character.json")));
        Assert.True(File.Exists(Path.Combine(replaced.ReplacedArchive!, "sync-ds3.json")));
        Assert.Equal(before, File.ReadAllText(replaced.CharacterBackup!));
        Assert.Equal(0, SaveSyncRecord.Load(_f.AppData, Game.Ds3)!.Slot);
        _f.AssertRealSavesUnchanged();
    }

    [SavesFact]
    public void The_character_is_created_in_ds3_only()
    {
        var svc = Service();
        var r = svc.Create(_f.Dsr, 4);
        output.WriteLine(r.Message);
        Assert.False(r.Ok);
        Assert.Contains("is a DSR save", r.Message);
        var empty = svc.Create(_f.Ds3Vanilla, 7);
        Assert.False(empty.Ok);
        Assert.Contains("holds no character", empty.Message);
        Assert.False(_f.Store.Exists);
        _f.AssertRealSavesUnchanged();
    }

    // ================================================================== launch

    [SavesFact]
    public async Task Without_a_master_ds3_starts_as_it_is_and_dsr_and_ds2_are_refused()
    {
        var svc = Service();
        var w = svc.WriteStep();
        string dsr = SaveSyncFixture.Sha(_f.Dsr), ds3 = SaveSyncFixture.Sha(_f.Ds3Vanilla);

        var r3 = await w.RunAsync(new LaunchRequest(Game.Ds3, _f.Ds3Vanilla, 1, null), default);
        Log("DS3", r3);
        Assert.True(r3.Ok);
        Assert.Contains("Create your character in DS3", r3.Message);

        var r1 = await w.RunAsync(new LaunchRequest(Game.Dsr, _f.Dsr, 4, _f.Slot(Game.Dsr, _f.Dsr, 4).Equipped), default);
        Log("DSR", r1);
        Assert.False(r1.Ok);
        Assert.Contains("create it in DS3 first", r1.Message);
        Assert.False(_f.Store.Exists);                                     // never imported from DSR
        Assert.Equal(dsr, SaveSyncFixture.Sha(_f.Dsr));
        Assert.Equal(ds3, SaveSyncFixture.Sha(_f.Ds3Vanilla));
        _f.AssertRealSavesUnchanged();
    }

    [SavesFact]
    public async Task A_dsr_launch_creates_the_slot_writes_the_master_into_it_and_marks_it()
    {
        var p = new CloneProvisioner();
        var svc = Service(p);
        Assert.True(svc.Create(_f.Ds3Vanilla, 1).Ok);
        var namesBefore = Names(Game.Dsr, _f.Dsr);
        var othersBefore = MigrationSaves.Read(Game.Dsr, _f.Dsr);
        Assert.Equal(5, namesBefore.Count);

        var w = svc.WriteStep();
        // The inventory has MIKEBTC (slot 4) selected: in this flow it is not used.
        var r = await w.RunAsync(new LaunchRequest(Game.Dsr, _f.Dsr, 4, _f.Slot(Game.Dsr, _f.Dsr, 4).Equipped), default);
        Log("DSR", r, w.LastReport);
        Assert.True(r.Ok, r.Message);
        var rep = w.LastReport!;
        Assert.True(rep.Provisioned);
        Assert.True(rep.Written);
        Assert.Equal(6, rep.Slot);
        Assert.All(rep.Checks, c => Assert.StartsWith(c.StartsWith("provision: ", StringComparison.Ordinal) ? "provision: PASS" : "PASS", c));
        Assert.Equal(1, p.Calls);

        var after = Names(Game.Dsr, _f.Dsr);
        Assert.Equal(6, after.Count);
        Assert.Equal("MWP", after[6]);
        // Michael's five DSR characters read exactly as before.
        foreach (var c in othersBefore)
            Assert.Equal(System.Text.Json.JsonSerializer.Serialize(c with { Warnings = [] }),
                System.Text.Json.JsonSerializer.Serialize(_f.Slot(Game.Dsr, _f.Dsr, c.Slot) with { Warnings = [] }));
        var master = _f.Store.Load()!;
        Assert.Equal(6, master.Links[Game.Dsr].Slot);
        Assert.Equal(1, master.Links[Game.Ds3].Slot);
        var rec = SaveSyncRecord.Load(_f.AppData, Game.Dsr)!;
        Assert.True(rec.Provisioned);
        Assert.True(rec.ReadBackPending);
        Assert.NotEqual(LastPlayedStatus.NotRequested, rec.LastPlayed);   // asked for; DSR may refuse it (then recorded)
        Assert.Contains("test clone of slot 5", rec.TemplateId);
        Assert.Empty(SaveSyncFixture.Strays(_f.Dsr));
        // The backup is the save as it was (5 characters).
        Assert.Equal(5, Names(Game.Dsr, rec.BackupPath).Count);
        Assert.Equal(CopyRole.LauncherCopy, svc.Status().Games.Single(g => g.Game == Game.Dsr).Role);

        // The next launch writes the same slot again: no second slot.
        var r2 = await w.RunAsync(new LaunchRequest(Game.Dsr, null, null, null), default);
        Log("DSR again", r2, w.LastReport);
        Assert.True(r2.Ok, r2.Message);
        Assert.False(w.LastReport!.Provisioned);
        Assert.Equal(1, p.Calls);
        Assert.Equal(6, Names(Game.Dsr, _f.Dsr).Count);
        Assert.True(SaveSyncRecord.Load(_f.AppData, Game.Dsr)!.Provisioned);
        _f.AssertRealSavesUnchanged();
    }

    [SavesFact]
    public async Task Whole_cycle_souls_and_levels_earned_in_every_game_flow_into_the_one_master()
    {
        var svc = Service();
        var w = svc.WriteStep();
        var rb = svc.ReadStep();
        Assert.True(svc.Create(_f.Ds3Vanilla, 1).Ok);
        int points0 = _f.Store.Load()!.Points.Sum();
        int sl0 = _f.Slot(Game.Ds3, _f.Ds3Vanilla, 1).SoulLevel;

        // DS3 (the origin): written like the others, Continue set.
        var r3 = await w.RunAsync(new LaunchRequest(Game.Ds3, _f.Ds3Vanilla, 1, null), default);
        Log("DS3", r3, w.LastReport);
        Assert.True(r3.Ok, r3.Message);
        Assert.False(w.LastReport!.Provisioned);
        Assert.Equal(LastPlayedStatus.Set, w.LastReport.LastPlayed);
        long souls0 = _f.Store.Load()!.Souls;
        Play(Game.Ds3, _f.Ds3Vanilla, 1000);
        var b3 = await rb.RunAsync(new LaunchRequest(Game.Ds3, null, null, null), default);
        output.WriteLine($"read back DS3: {b3.Message}");
        Assert.True(b3.Ok, b3.Message);
        Assert.Equal(souls0 + 1000, _f.Store.Load()!.Souls);

        // DSR: a slot is created, the DS3 souls arrive (plus any soul items converted by value, item standard rule
        // "value", which the read-back takes out again), play there.
        var r1 = await w.RunAsync(new LaunchRequest(Game.Dsr, _f.Dsr, null, null), default);
        Log("DSR", r1, w.LastReport);
        Assert.True(r1.Ok, r1.Message);
        int dsrSlot = w.LastReport!.Slot;
        Assert.True(_f.Slot(Game.Dsr, _f.Dsr, dsrSlot).Souls >= souls0 + 1000);
        Play(Game.Dsr, _f.Dsr, 2000);
        var b1 = await rb.RunAsync(new LaunchRequest(Game.Dsr, null, null, null), default);
        output.WriteLine($"read back DSR: {b1.Message}");
        Assert.True(b1.Ok, b1.Message);
        Assert.Equal(souls0 + 3000, _f.Store.Load()!.Souls);

        // DS2: created too, the souls so far arrive, play there.
        var r2 = await w.RunAsync(new LaunchRequest(Game.Ds2, _f.Ds2, null, null), default);
        Log("DS2", r2, w.LastReport);
        Assert.True(r2.Ok, r2.Message);
        int ds2Slot = w.LastReport!.Slot;
        Assert.Equal(5, ds2Slot);
        Assert.True(_f.Slot(Game.Ds2, _f.Ds2, ds2Slot).Souls >= souls0 + 3000);
        Play(Game.Ds2, _f.Ds2, 4000);
        var b2 = await rb.RunAsync(new LaunchRequest(Game.Ds2, null, null, null), default);
        output.WriteLine($"read back DS2: {b2.Message}");
        Assert.True(b2.Ok, b2.Message);

        var master = _f.Store.Load()!;
        Assert.Equal(souls0 + 7000, master.Souls);
        Assert.Equal(points0 + 3, master.Points.Sum());                      // one level from each game

        // Home again: DS3 is stale, written over with everything earned elsewhere.
        var back = await w.RunAsync(new LaunchRequest(Game.Ds3, _f.Ds3Vanilla, 1, null), default);
        Log("DS3 again", back, w.LastReport);
        Assert.True(back.Ok, back.Message);
        var home = _f.Slot(Game.Ds3, _f.Ds3Vanilla, 1);
        Assert.Equal("MWP", home.Name);
        Assert.Equal(master.Souls, home.Souls);
        Assert.Equal(sl0 + 3, home.SoulLevel);                               // the DSR and DS2 levels arrived in DS3

        var st = svc.Status();
        foreach (var g in st.Games) output.WriteLine(g.Line);
        Assert.Equal(OneCharacterState.Ready, st.State);
        Assert.Equal(CopyRole.Origin, st.Games.Single(g => g.Game == Game.Ds3).Role);
        Assert.Equal(CopyRole.LauncherCopy, st.Games.Single(g => g.Game == Game.Dsr).Role);
        Assert.Equal(CopyRole.LauncherCopy, st.Games.Single(g => g.Game == Game.Ds2).Role);
        foreach (var s in new[] { _f.Dsr, _f.Ds2, _f.Ds3Vanilla }) Assert.Empty(SaveSyncFixture.Strays(s));
        _f.AssertRealSavesUnchanged();
    }

    [SavesFact]
    public async Task A_launch_that_names_no_save_finds_the_games_save()
    {
        var svc = Service(findSave: g => g == Game.Ds2 ? _f.Ds2 : null);
        Assert.True(svc.Create(_f.Ds3Vanilla, 1).Ok);
        var w = svc.WriteStep();
        var r = await w.RunAsync(new LaunchRequest(Game.Ds2, null, null, null), default);
        Log("DS2", r, w.LastReport);
        Assert.True(r.Ok, r.Message);
        Assert.Contains(w.LastReport!.Notes, n => n.StartsWith("DS2 save found at", StringComparison.Ordinal));
        Assert.Equal(Path.GetFullPath(_f.Ds2), SaveSyncRecord.Load(_f.AppData, Game.Ds2)!.SavePath);
        var none = await w.RunAsync(new LaunchRequest(Game.Dsr, null, null, null), default);
        Assert.False(none.Ok);
        Assert.Contains("start DSR once to its title screen", none.Message);
        _f.AssertRealSavesUnchanged();
    }

    [SavesFact]
    public async Task With_no_provisioner_a_game_without_a_copy_is_refused_and_nothing_changes()
    {
        var svc = Service(NoSlotProvisioner.Instance);
        Assert.True(svc.Create(_f.Ds3Vanilla, 1).Ok);
        string sha = SaveSyncFixture.Sha(_f.Ds2), json = File.ReadAllText(_f.Store.Path);
        var w = svc.WriteStep();
        var r = await w.RunAsync(new LaunchRequest(Game.Ds2, _f.Ds2, 3, null), default);
        Log("DS2", r, w.LastReport);
        Assert.False(r.Ok);
        Assert.Contains("cannot create a DS2 character", r.Message);
        Assert.Equal(sha, SaveSyncFixture.Sha(_f.Ds2));
        Assert.Equal(json, File.ReadAllText(_f.Store.Path));
        Assert.Empty(SaveSyncFixture.Strays(_f.Ds2));
        _f.AssertRealSavesUnchanged();
    }

    [SavesFact]
    public async Task A_provisioned_file_that_touches_another_slot_is_rejected()
    {
        // The provisioner also rewrites slot 1 (MIKE) with one byte changed: the launcher's container check must refuse it.
        var p = new CloneProvisioner
        {
            Tamper = (g, raw, entries) =>
            {
                var key = SoulsFormats.Cryptography.SL2Decryptor.GetScholarSaveKey();
                var plain = Bnd4.Get(raw, entries["USER_DATA001"], key);
                plain[0x40] ^= 1;
                Bnd4.Put(raw, entries["USER_DATA001"], key, plain);
            },
        };
        var svc = Service(p);
        Assert.True(svc.Create(_f.Ds3Vanilla, 1).Ok);
        string sha = SaveSyncFixture.Sha(_f.Ds2), json = File.ReadAllText(_f.Store.Path);
        var w = svc.WriteStep();
        var r = await w.RunAsync(new LaunchRequest(Game.Ds2, _f.Ds2, null, null), default);
        Log("DS2", r, w.LastReport);
        Assert.False(r.Ok);
        Assert.Contains("failed a check", r.Message);
        Assert.Contains("USER_DATA001", r.Message);
        Assert.Equal(sha, SaveSyncFixture.Sha(_f.Ds2));
        Assert.Equal(json, File.ReadAllText(_f.Store.Path));
        Assert.Null(SaveSyncRecord.Load(_f.AppData, Game.Ds2));
        Assert.Empty(SaveSyncFixture.Strays(_f.Ds2));
        Assert.Single(Directory.GetFiles(Path.Combine(_f.AppData, "rejected", "ds2")));
        _f.AssertRealSavesUnchanged();
    }

    [SavesFact]
    public async Task A_provisioner_that_creates_nothing_is_rejected()
    {
        // Clears the occupied flag again after cloning: the slot still reads as empty.
        var p = new CloneProvisioner
        {
            Tamper = (g, raw, entries) =>
            {
                var key = Core.Games.Dsr.DsrSaveCrypto.GetKey();
                var plain = Bnd4.Get(raw, entries["USER_DATA010"], key);
                plain[0xB4 + 5] = 0;
                Bnd4.Put(raw, entries["USER_DATA010"], key, plain);
            },
        };
        var svc = Service(p);
        Assert.True(svc.Create(_f.Ds3Vanilla, 1).Ok);
        string sha = SaveSyncFixture.Sha(_f.Dsr);
        var w = svc.WriteStep();
        var r = await w.RunAsync(new LaunchRequest(Game.Dsr, _f.Dsr, null, null), default);
        Log("DSR", r, w.LastReport);
        Assert.False(r.Ok);
        Assert.Contains("the slot holds a character now", r.Message);
        Assert.Equal(sha, SaveSyncFixture.Sha(_f.Dsr));
        Assert.Empty(SaveSyncFixture.Strays(_f.Dsr));
        _f.AssertRealSavesUnchanged();
    }

    [SavesFact]
    public async Task A_launcher_copy_deleted_in_game_is_made_again()
    {
        var p = new CloneProvisioner();
        var svc = Service(p);
        var w = svc.WriteStep();
        var rb = svc.ReadStep();
        Assert.True(svc.Create(_f.Ds3Vanilla, 1).Ok);
        Assert.True((await w.RunAsync(new LaunchRequest(Game.Dsr, _f.Dsr, null, null), default)).Ok);
        Assert.True((await rb.RunAsync(new LaunchRequest(Game.Dsr, null, null, null), default)).Ok);
        Bnd4.DeleteDsrSlot(_f.Dsr, 6);
        Assert.Equal(5, Names(Game.Dsr, _f.Dsr).Count);

        var r = await w.RunAsync(new LaunchRequest(Game.Dsr, null, null, null), default);
        Log("DSR after delete", r, w.LastReport);
        Assert.True(r.Ok, r.Message);
        Assert.True(w.LastReport!.Provisioned);
        Assert.Contains(w.LastReport.Notes, n => n.Contains("is gone", StringComparison.Ordinal));
        Assert.Equal(2, p.Calls);
        Assert.Equal("MWP", Names(Game.Dsr, _f.Dsr)[6]);
        Assert.Equal(6, _f.Store.Load()!.Links[Game.Dsr].Slot);
        _f.AssertRealSavesUnchanged();
    }

    [SavesFact]
    public async Task Dry_run_provisions_writes_and_checks_temp_files_only()
    {
        var svc = Service();
        Assert.True(svc.Create(_f.Ds3Vanilla, 1).Ok);
        string sha = SaveSyncFixture.Sha(_f.Ds2), json = File.ReadAllText(_f.Store.Path);
        var (r, rep) = await svc.SyncAsync(Game.Ds2, _f.Ds2, dryRun: true);
        Log("DS2 dry run", r, rep);
        Assert.True(r.Ok, r.Message);
        Assert.True(rep!.DryRun);
        Assert.False(rep.Written);
        Assert.Contains("nothing was changed", r.Message);
        Assert.Equal(sha, SaveSyncFixture.Sha(_f.Ds2));
        Assert.Equal(json, File.ReadAllText(_f.Store.Path));
        Assert.Null(SaveSyncRecord.Load(_f.AppData, Game.Ds2));
        Assert.False(Directory.Exists(SaveBackups.DirectoryFor(_f.AppData, Game.Ds2)));
        Assert.Empty(SaveSyncFixture.Strays(_f.Ds2));
        _f.AssertRealSavesUnchanged();
    }
}
