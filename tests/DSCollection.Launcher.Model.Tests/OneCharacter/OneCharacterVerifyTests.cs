using DSCollection.Core.Migration;
using DSCollection.Core.Model;
using DSCollection.Core.Saves;
using DSCollection.Launcher.Model.Launch;
using DSCollection.Launcher.Model.OneCharacter;
using DSCollection.Launcher.Model.Tests.SaveSync;
using Xunit.Abstractions;

namespace DSCollection.Launcher.Model.Tests.OneCharacter;

/// <summary>
/// Adversarial checks of the one-character flow (verify pass, 2026-10-30), on copies of Michael's saves: provisioners that
/// misbehave in ways the first checks did not catch, a replace whose character.json cannot be saved, and the save lookup.
/// </summary>
public sealed class OneCharacterVerifyTests(ITestOutputHelper output) : IDisposable
{
    readonly SaveSyncFixture _f = new();

    public void Dispose() => _f.Dispose();

    OneCharacterService Service(ISlotProvisioner? p = null, Func<Game, string?>? findSave = null) => new(_f.Store, p ?? new CloneProvisioner(), _f.M)
    {
        IsGameRunning = _ => false,
        UtcNow = _f.Now,
        FindSave = findSave ?? (_ => null),
    };

    void Log(string what, StepResult r, SaveWriteReport? rep = null)
    {
        output.WriteLine($"{what}: {(r.Ok ? "OK" : "ABORT")} {r.Message}");
        if (rep == null) return;
        foreach (var n in rep.Notes) output.WriteLine($"   note: {n}");
        foreach (var n in rep.Problems) output.WriteLine($"   problem: {n}");
        foreach (var c in rep.Checks) output.WriteLine($"   check: {c}");
    }

    static Dictionary<int, string> Names(Game g, string path) => MigrationSaves.Read(g, path).ToDictionary(c => c.Slot, c => c.Name);

    // ================================================================== provisioners that touch another slot's menu data

    [SavesFact]
    public async Task A_provisioner_that_changes_another_slots_dsr_load_menu_record_is_rejected()
    {
        // Slot 1's 400-byte load-menu record, a face byte the reader does not read (+0x80): the DSRSave window bug
        // (provision-dsr.md E2.6) overwrote the previous record's tail exactly like this. USER_DATA010 is an allowed entry, and
        // every slot still reads the same, so only a byte-range check inside USER_DATA010 sees it.
        var p = new CloneProvisioner
        {
            Tamper = (g, raw, entries) =>
            {
                var key = Core.Games.Dsr.DsrSaveCrypto.GetKey();
                var plain = Bnd4.Get(raw, entries["USER_DATA010"], key);
                plain[0xC4 + 0x80] ^= 0x5A;
                Bnd4.Put(raw, entries["USER_DATA010"], key, plain);
            },
        };
        var svc = Service(p);
        Assert.True(svc.Create(_f.Ds3, 1).Ok);
        string sha = SaveSyncFixture.Sha(_f.Dsr), json = File.ReadAllText(_f.Store.Path);
        var w = svc.WriteStep();
        var r = await w.RunAsync(new LaunchRequest(Game.Dsr, _f.Dsr, null, null), default);
        Log("DSR", r, w.LastReport);
        Assert.False(r.Ok);
        Assert.Contains("failed a check", r.Message);
        Assert.Contains("USER_DATA010", r.Message);
        Assert.Equal(sha, SaveSyncFixture.Sha(_f.Dsr));
        Assert.Equal(json, File.ReadAllText(_f.Store.Path));
        Assert.Empty(SaveSyncFixture.Strays(_f.Dsr));
        _f.AssertRealSavesUnchanged();
    }

    [SavesFact]
    public async Task A_provisioner_that_changes_another_slots_ds2_title_record_is_rejected()
    {
        // Slot 1's (MIKE's) Data List record in USER_DATA000, a byte before the summary fields the reader uses.
        var p = new CloneProvisioner
        {
            Tamper = (g, raw, entries) =>
            {
                var key = SoulsFormats.Cryptography.SL2Decryptor.GetScholarSaveKey();
                var plain = Bnd4.Get(raw, entries["USER_DATA000"], key);
                plain[0x380 + 0x10] ^= 0x5A;
                Bnd4.Put(raw, entries["USER_DATA000"], key, plain);
            },
        };
        var svc = Service(p);
        Assert.True(svc.Create(_f.Ds3, 1).Ok);
        string sha = SaveSyncFixture.Sha(_f.Ds2);
        var w = svc.WriteStep();
        var r = await w.RunAsync(new LaunchRequest(Game.Ds2, _f.Ds2, null, null), default);
        Log("DS2", r, w.LastReport);
        Assert.False(r.Ok);
        Assert.Contains("USER_DATA000", r.Message);
        Assert.Equal(sha, SaveSyncFixture.Sha(_f.Ds2));
        Assert.Null(SaveSyncRecord.Load(_f.AppData, Game.Ds2));
        Assert.Empty(SaveSyncFixture.Strays(_f.Ds2));
        _f.AssertRealSavesUnchanged();
    }

    [SavesFact]
    public async Task The_clone_provisioner_still_passes_the_menu_range_check_on_both_games()
    {
        var svc = Service();
        Assert.True(svc.Create(_f.Ds3, 1).Ok);
        var w = svc.WriteStep();
        foreach (var (g, save) in new[] { (Game.Dsr, _f.Dsr), (Game.Ds2, _f.Ds2) })
        {
            var r = await w.RunAsync(new LaunchRequest(g, save, null, null), default);
            Log(g.ToString(), r, w.LastReport);
            Assert.True(r.Ok, r.Message);
            Assert.Contains(w.LastReport!.Checks, c => c.StartsWith("provision: PASS", StringComparison.Ordinal) && c.Contains("only in the new slot", StringComparison.Ordinal));
        }
        _f.AssertRealSavesUnchanged();
    }

    // ================================================================== provisioners that break the contract

    sealed class InputWriter : ISlotProvisioner
    {
        readonly CloneProvisioner _inner = new();
        public bool Supports(Game game) => _inner.Supports(game);
        public ProvisionResult Provision(ProvisionRequest request)
        {
            var r = _inner.Provision(request);
            File.Copy(request.OutputPath, request.InputPath, overwrite: true);   // breaks the contract: writes its input
            return r;
        }
    }

    [SavesFact]
    public async Task A_provisioner_that_writes_its_input_is_refused_and_the_save_as_it_was_is_kept()
    {
        var svc = Service(new InputWriter());
        Assert.True(svc.Create(_f.Ds3, 1).Ok);
        byte[] before = File.ReadAllBytes(_f.Dsr);
        var w = svc.WriteStep();
        var r = await w.RunAsync(new LaunchRequest(Game.Dsr, _f.Dsr, null, null), default);
        Log("DSR", r, w.LastReport);
        Assert.False(r.Ok);
        Assert.Contains("must never write its input", r.Message);
        // The save WAS changed (by the provisioner): the message must not say otherwise, and the bytes as they were must be kept.
        Assert.DoesNotContain("save was not changed", r.Message);
        var kept = Directory.GetFiles(SaveBackups.DirectoryFor(_f.AppData, Game.Dsr));
        Assert.Single(kept);
        Assert.Equal(before, File.ReadAllBytes(kept[0]));
        Assert.Contains(Path.GetFileName(kept[0]), r.Message);
        Assert.Empty(SaveSyncFixture.Strays(_f.Dsr));
        _f.AssertRealSavesUnchanged();
    }

    sealed class Thrower : ISlotProvisioner
    {
        public bool Supports(Game game) => true;
        public ProvisionResult Provision(ProvisionRequest request)
        {
            File.WriteAllText(request.OutputPath, "half");
            throw new InvalidOperationException("template exploded");
        }
    }

    [SavesFact]
    public async Task A_provisioner_that_throws_leaves_the_save_and_the_game_folder_as_they_were()
    {
        var svc = Service(new Thrower());
        Assert.True(svc.Create(_f.Ds3, 1).Ok);
        string sha = SaveSyncFixture.Sha(_f.Ds2), json = File.ReadAllText(_f.Store.Path);
        var w = svc.WriteStep();
        var r = await w.RunAsync(new LaunchRequest(Game.Ds2, _f.Ds2, null, null), default);
        Log("DS2", r, w.LastReport);
        Assert.False(r.Ok);
        Assert.Contains("template exploded", r.Message);
        Assert.Equal(sha, SaveSyncFixture.Sha(_f.Ds2));
        Assert.Equal(json, File.ReadAllText(_f.Store.Path));
        Assert.Empty(SaveSyncFixture.Strays(_f.Ds2));
        _f.AssertRealSavesUnchanged();
    }

    // ================================================================== the linked save, the old master's copies

    [SavesFact]
    public async Task A_ds3_launch_naming_another_ds3_save_is_refused_and_writes_nothing()
    {
        var svc = Service();
        Assert.True(svc.Create(_f.Ds3, 1).Ok);
        // Another Collection save (same name, another folder): refused by the link.
        string other = Path.Combine(_f.Root, "games", "ds3-other", "BonfireCollection.sl2");
        Directory.CreateDirectory(Path.GetDirectoryName(other)!);
        File.Copy(_f.Ds3, other);
        string sha = SaveSyncFixture.Sha(_f.Ds3), shaO = SaveSyncFixture.Sha(other), shaV = SaveSyncFixture.Sha(_f.Ds3Vanilla);
        var w = svc.WriteStep();
        var r = await w.RunAsync(new LaunchRequest(Game.Ds3, other, 1, null), default);
        Log("DS3 other file", r, w.LastReport);
        Assert.False(r.Ok);
        Assert.Contains("linked to", r.Message);
        // Classic's DS30000.sl2: refused by its name before it is opened.
        r = await w.RunAsync(new LaunchRequest(Game.Ds3, _f.Ds3Vanilla, 1, null), default);
        Log("DS3 Classic file", r, w.LastReport);
        Assert.False(r.Ok);
        Assert.Contains("Classic's DS3 save", r.Message);
        Assert.Equal(sha, SaveSyncFixture.Sha(_f.Ds3));
        Assert.Equal(shaO, SaveSyncFixture.Sha(other));
        Assert.Equal(shaV, SaveSyncFixture.Sha(_f.Ds3Vanilla));
        _f.AssertRealSavesUnchanged();
    }

    [SavesFact]
    public async Task After_a_replace_the_new_master_gets_its_own_slot_and_the_old_copy_is_left_alone()
    {
        var svc = Service();
        var w = svc.WriteStep();
        Assert.True(svc.Create(_f.Ds3, 1).Ok);
        Assert.True((await w.RunAsync(new LaunchRequest(Game.Dsr, _f.Dsr, null, null), default)).Ok);
        var withOld = MigrationSaves.Read(Game.Dsr, _f.Dsr);
        Assert.Equal("MWP", withOld.Single(c => c.Slot == 6).Name);

        var rep = svc.Create(_f.Ds3, 0, replace: true);
        Assert.True(rep.Ok, rep.Message);
        Assert.Null(SaveSyncRecord.Load(_f.AppData, Game.Dsr));            // archived with the old master
        var r = await w.RunAsync(new LaunchRequest(Game.Dsr, _f.Dsr, 6, null), default);   // the old copy selected: ignored
        Log("DSR after replace", r, w.LastReport);
        Assert.True(r.Ok, r.Message);
        Assert.Equal(7, w.LastReport!.Slot);
        var after = MigrationSaves.Read(Game.Dsr, _f.Dsr);
        Assert.Equal("MP", after.Single(c => c.Slot == 7).Name);
        static string J(GameCharacter c) => System.Text.Json.JsonSerializer.Serialize(c with { Warnings = [] });
        Assert.Equal(withOld.Select(J), after.Where(c => c.Slot != 7).Select(J));   // Michael's five and the old MWP copy as they were
        // The guard still holds for the orphan copy: a master exists.
        Assert.False((await new OnlineGuardStep(_f.Store, _ => LaunchRoute.Retail, _ => false).RunAsync(new LaunchRequest(Game.Dsr, null, null, null), default)).Ok);
        _f.AssertRealSavesUnchanged();
    }

    // ================================================================== replace: a failed character.json save

    [SavesFact]
    public void A_replace_whose_character_json_cannot_be_saved_puts_the_old_records_back()
    {
        var svc = Service();
        Assert.True(svc.Create(_f.Ds3, 1).Ok);
        string json = File.ReadAllText(_f.Store.Path);
        string origin = File.ReadAllText(_f.Store.OriginPath);
        string rec3 = File.ReadAllText(SaveSyncRecord.PathFor(_f.AppData, Game.Ds3));
        // CharacterStore.Save writes character.json.tmp first: a folder in its way makes the save fail after the archive.
        Directory.CreateDirectory(_f.Store.Path + ".tmp");

        var r = svc.Create(_f.Ds3, 0, replace: true);
        output.WriteLine(r.Message);
        Assert.False(r.Ok);
        Assert.Equal(json, File.ReadAllText(_f.Store.Path));
        // The old master still has its origin and sync record: nothing is half replaced.
        Assert.Equal(origin, File.ReadAllText(_f.Store.OriginPath));
        Assert.Equal(rec3, File.ReadAllText(SaveSyncRecord.PathFor(_f.AppData, Game.Ds3)));
        Assert.Equal(OneCharacterState.Ready, svc.Status().State);
        Directory.Delete(_f.Store.Path + ".tmp");
        _f.AssertRealSavesUnchanged();
    }

    // ================================================================== finding the save

    [SavesFact]
    public void The_save_lookup_does_not_fall_back_to_another_steam_account()
    {
        // Fake save roots: DS3 for account 1 (the origin), DSR only for account 2, DS2 for both.
        var roots = new SaveRoots(Path.Combine(_f.Root, "docs"), Path.Combine(_f.Root, "appdata"));
        string Put(Game g, uint account, string from)
        {
            string p = SaveLocations.ExpectedPath(g, account, roots);
            Directory.CreateDirectory(Path.GetDirectoryName(p)!);
            File.Copy(from, p);
            return p;
        }
        // DS3's Collection save is the me3 savefile, in the account folder next to DS30000.sl2.
        string ds3 = Path.Combine(Path.GetDirectoryName(SaveLocations.ExpectedPath(Game.Ds3, 1, roots))!, "BonfireCollection.sl2");
        Directory.CreateDirectory(Path.GetDirectoryName(ds3)!);
        File.Copy(_f.Ds3, ds3);
        Put(Game.Dsr, 2, _f.Dsr);
        string ds2Mine = Put(Game.Ds2, 1, _f.Ds2);
        File.SetLastWriteTimeUtc(ds2Mine, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        Put(Game.Ds2, 2, _f.Ds2);                                             // newer, another account

        var svc = new OneCharacterService(_f.Store, new CloneProvisioner(), _f.M) { IsGameRunning = _ => false, UtcNow = _f.Now, SaveRoots = roots };
        Assert.True(svc.Create(ds3, 1).Ok);
        Assert.Equal(Path.GetFullPath(ds2Mine), Path.GetFullPath(svc.FindSaveOnDisk(Game.Ds2)!));
        Assert.Null(svc.FindSaveOnDisk(Game.Dsr));                            // account 1 has no DSR save: none, not account 2's
        _f.AssertRealSavesUnchanged();
    }
}
