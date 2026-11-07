using DSCollection.Core.Launch;
using DSCollection.Core.Model;
using DSCollection.Core.Saves;
using DSCollection.Launcher.Model.Launch;
using DSCollection.Launcher.Model.OneCharacter;
using DSCollection.Launcher.Model.Tests.OneCharacter;
using DSCollection.Launcher.Model.Tests.SaveSync;
using Xunit.Abstractions;

namespace DSCollection.Launcher.Model.Tests.Ds3SaveGuard;

/// <summary>
/// DS3 Cross Mode (a Collection launch) plays the me3 savefile (LauncherSettings.Ds3Savefile, default BonfireCollection.sl2)
/// and nothing else: DS30000.sl2 is Classic's alone. 2026-10-30 06:08 on Michael's PC a launcher start wrote the master
/// ACHILLES (imported from his DS2 save) into DS30000.sl2 slot 2 over his "MP". The save sync, the read-back and the
/// character's creation now refuse any DS3 file not named as the savefile, even on a step built bare as the Godot launcher
/// builds it. Every test works in its own temp folder (never %LocalAppData%\DSCollection) and on copies of the saves.
/// </summary>
public sealed class Ds3SaveGuardTests(ITestOutputHelper output) : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("dsc-ds3guard-").FullName;

    public void Dispose() => Directory.Delete(_root, true);

    string P(params string[] parts) => Path.Combine([_root, .. parts]);

    static string Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    /// <summary>A launcher.json naming <paramref name="save"/> and <paramref name="slot"/> for DS3 (what the incident's had),
    /// loaded back as the launcher loads it.</summary>
    LauncherSettings LauncherJson(string save, int slot, string? ds3Savefile = null)
    {
        var s = new LauncherSettings { Ds3Savefile = ds3Savefile };
        s.For(Game.Ds3).SavePath = save;
        s.For(Game.Ds3).Slot = slot;
        string path = P("LocalAppData", "DSCollection", "launcher.json");
        s.Save(path);
        return LauncherSettings.Load(path);
    }

    /// <summary>The request the Godot inventory screen builds from launcher.json (InventoryScreen.cs: SavePath and Slot of the game).</summary>
    static LaunchRequest RequestFrom(LauncherSettings s, Game g) => new(g, s.For(g).SavePath, s.For(g).Slot, null);

    void Log(string what, StepResult r, SaveWriteReport? rep = null)
    {
        output.WriteLine($"{what}: {(r.Ok ? "OK" : "ABORT")} {r.Message}");
        if (rep == null) return;
        foreach (var n in rep.Notes) output.WriteLine($"   note: {n}");
        foreach (var n in rep.Warnings) output.WriteLine($"   warning: {n}");
    }

    // ================================================================== the rule

    [Fact]
    public void Ds3_collection_saves_are_the_me3_savefile_only()
    {
        Func<Game, string?> d = SaveWriteStep.DefaultCollectionSaveName;
        Assert.Equal(Me3Options.DefaultSavefile, d(Game.Ds3));
        Assert.Equal("BonfireCollection.sl2", d(Game.Ds3));
        Assert.Null(d(Game.Dsr));
        Assert.Null(d(Game.Ds2));

        string dir = P("DarkSoulsIII", "0110000100bc614e");
        string classic = CollectionSave.Problem(Game.Ds3, Path.Combine(dir, "DS30000.sl2"), d)!;
        output.WriteLine(classic);
        Assert.Contains("Classic's DS3 save", classic);
        Assert.Contains("BonfireCollection.sl2", classic);
        Assert.Contains(Path.Combine(dir, "BonfireCollection.sl2"), classic);   // where to point the setting instead
        Assert.Null(CollectionSave.Problem(Game.Ds3, Path.Combine(dir, "BonfireCollection.sl2"), d));
        Assert.Null(CollectionSave.Problem(Game.Ds3, Path.Combine(dir, "bonfirecollection.SL2"), d));   // Windows names ignore case
        Assert.Contains("not the DS3 Collection save", CollectionSave.Problem(Game.Ds3, Path.Combine(dir, "DS30000-copy.sl2"), d));
        Assert.Contains("not the DS3 Collection save", CollectionSave.Problem(Game.Ds3, Path.Combine(dir, "x.sl2"), d));
        // DSR and DS2 keep any save name (their Collection plays the game's own file).
        Assert.Null(CollectionSave.Problem(Game.Dsr, P("DRAKS0005.sl2"), d));
        Assert.Null(CollectionSave.Problem(Game.Ds2, P("whatever.sl2"), d));
    }

    [Fact]
    public void The_name_comes_from_launcher_json_and_ds30000_cannot_be_configured_as_it()
    {
        var unset = LauncherJson(P("x", "BonfireCollection.sl2"), 1);
        Assert.Equal(unset.Me3Options().Savefile, SaveWriteStep.CollectionSaveNameFrom(unset)(Game.Ds3));
        Assert.Equal("BonfireCollection.sl2", SaveWriteStep.CollectionSaveNameFrom(unset)(Game.Ds3));
        Assert.Null(SaveWriteStep.CollectionSaveNameFrom(unset)(Game.Dsr));

        var mine = SaveWriteStep.CollectionSaveNameFrom(LauncherJson(P("x", "Mine.sl2"), 1, ds3Savefile: "Mine.sl2"));
        Assert.Equal("Mine.sl2", mine(Game.Ds3));
        Assert.Null(CollectionSave.Problem(Game.Ds3, P("x", "Mine.sl2"), mine));
        Assert.NotNull(CollectionSave.Problem(Game.Ds3, P("x", "BonfireCollection.sl2"), mine));

        // Ds3Savefile = DS30000.sl2 would make Classic's save the Collection's: refused for every file, that one too.
        var classic = SaveWriteStep.CollectionSaveNameFrom(LauncherJson(P("x", "DS30000.sl2"), 1, ds3Savefile: "DS30000.sl2"));
        string why = CollectionSave.Problem(Game.Ds3, P("x", "DS30000.sl2"), classic)!;
        output.WriteLine(why);
        Assert.Contains("Classic's save", why);
        Assert.NotNull(CollectionSave.Problem(Game.Ds3, P("x", "BonfireCollection.sl2"), classic));
    }

    [Fact]
    public void Steps_built_bare_have_the_rule_and_the_service_passes_its_name_on()
    {
        var store = new CharacterStore(P("LocalAppData", "DSCollection"));
        Assert.Equal("BonfireCollection.sl2", new SaveWriteStep(store).CollectionSaveName(Game.Ds3));
        Assert.Equal("BonfireCollection.sl2", new ReadBackStep(store).CollectionSaveName(Game.Ds3));
        var svc = new OneCharacterService(store, new CloneProvisioner()) { FindSave = _ => null };
        Assert.Equal("BonfireCollection.sl2", svc.WriteStep().CollectionSaveName(Game.Ds3));
        Assert.Equal("BonfireCollection.sl2", svc.ReadStep().CollectionSaveName(Game.Ds3));

        var named = new OneCharacterService(store, new CloneProvisioner())
        {
            FindSave = _ => null, CollectionSaveName = g => g == Game.Ds3 ? "Mine.sl2" : null,
        };
        Assert.Equal("Mine.sl2", named.WriteStep().CollectionSaveName(Game.Ds3));
        Assert.Equal("Mine.sl2", named.WriteStep(dryRun: true).CollectionSaveName(Game.Ds3));
        Assert.Equal("Mine.sl2", named.ReadStep().CollectionSaveName(Game.Ds3));
    }

    // ================================================================== the incident, without the real saves

    [Fact]
    public async Task A_bare_step_refuses_the_launcher_json_naming_ds30000_slot_2_before_opening_the_save()
    {
        string ds30000 = Write(P("Roaming", "DarkSoulsIII", "0110000100bc614e", "DS30000.sl2"), "CLASSIC SAVE");
        var store = new CharacterStore(P("LocalAppData", "DSCollection"));
        var settings = LauncherJson(ds30000, 2);
        var step = new SaveWriteStep(store);   // as LauncherRoot built it before LauncherWiring: no options at all

        var r = await step.RunAsync(RequestFrom(settings, Game.Ds3), default);
        Log("bare step, DS30000.sl2 slot 2", r, step.LastReport);
        Assert.False(r.Ok);
        Assert.Contains("Classic's DS3 save", r.Message);
        Assert.Contains("BonfireCollection.sl2", r.Message);
        Assert.Contains("was not changed", r.Message);
        Assert.False(step.LastReport!.Written);
        Assert.Equal("CLASSIC SAVE", File.ReadAllText(ds30000));
        Assert.Equal([ds30000], Directory.GetFiles(Path.GetDirectoryName(ds30000)!));            // no temp, no .rejected
        Assert.False(File.Exists(SaveSyncRecord.PathFor(store.Directory, Game.Ds3)));
        Assert.False(Directory.Exists(SaveBackups.DirectoryFor(store.Directory, Game.Ds3)));     // not even read for a backup
        Assert.False(store.Exists);

        // Any other DS3 name is refused the same way; the me3 savefile next to it gets past the rule (and then fails as the
        // junk it is, which shows the rule is the only thing that stopped the first two).
        string other = Write(P("Roaming", "DarkSoulsIII", "0110000100bc614e", "DS30000.sl2.bak.sl2"), "OTHER");
        r = await step.RunAsync(new LaunchRequest(Game.Ds3, other, 2, null), default);
        Assert.False(r.Ok);
        Assert.Contains("not the DS3 Collection save", r.Message);
        string bonfire = Write(P("Roaming", "DarkSoulsIII", "0110000100bc614e", "BonfireCollection.sl2"), "NOT A SAVE");
        // Past the rule the step checks for a running DS3 before reading: stubbed, so a DS3 another test run has open on
        // this PC does not answer "Dark Souls III is running" instead.
        r = await new SaveWriteStep(store) { IsGameRunning = _ => false }.RunAsync(new LaunchRequest(Game.Ds3, bonfire, 2, null), default);
        output.WriteLine(r.Message);
        Assert.False(r.Ok);
        Assert.DoesNotContain("Classic's", r.Message);
        Assert.Contains("cannot be read as a DS3 save", r.Message);
        Assert.Equal("CLASSIC SAVE", File.ReadAllText(ds30000));
        Assert.Equal("NOT A SAVE", File.ReadAllText(bonfire));
    }

    [Fact]
    public void The_save_lookup_picks_the_me3_savefile_never_ds30000()
    {
        var roots = new SaveRoots(P("Documents"), P("Roaming"));
        string acct = Path.Combine(SaveLocations.Root(Game.Ds3, roots), "0110000100bc614e");
        string bonfire = Write(Path.Combine(acct, "BonfireCollection.sl2"), "collection");
        string classic = Write(Path.Combine(acct, "DS30000.sl2"), "classic");
        File.SetLastWriteTimeUtc(bonfire, new DateTime(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc));
        File.SetLastWriteTimeUtc(classic, new DateTime(2026, 10, 30, 6, 8, 40, DateTimeKind.Utc));   // newer: still not taken
        string mine = Write(Path.Combine(acct, "Mine.sl2"), "mine");
        File.SetLastWriteTimeUtc(mine, new DateTime(2026, 9, 1, 0, 0, 0, DateTimeKind.Utc));
        string dsr = Write(Path.Combine(SaveLocations.Root(Game.Dsr, roots), "12345678", "DRAKS0005.sl2"), "dsr");

        var store = new CharacterStore(P("LocalAppData", "DSCollection"));
        var svc = new OneCharacterService(store, new CloneProvisioner()) { SaveRoots = roots };
        Assert.Equal(Path.GetFullPath(bonfire), Path.GetFullPath(svc.FindSaveOnDisk(Game.Ds3)!));
        Assert.Equal(Path.GetFullPath(bonfire), Path.GetFullPath(svc.Options.FindSave!(Game.Ds3)!));   // what the write step uses
        Assert.Equal(Path.GetFullPath(dsr), Path.GetFullPath(svc.FindSaveOnDisk(Game.Dsr)!));          // DSR: the game's own save

        var named = new OneCharacterService(store, new CloneProvisioner()) { SaveRoots = roots, CollectionSaveName = g => g == Game.Ds3 ? "Mine.sl2" : null };
        Assert.Equal(Path.GetFullPath(mine), Path.GetFullPath(named.FindSaveOnDisk(Game.Ds3)!));

        File.Delete(bonfire);
        Assert.Null(svc.FindSaveOnDisk(Game.Ds3));   // only DS30000.sl2 left: none, never Classic's
        Assert.Equal("classic", File.ReadAllText(classic));
    }

    // ================================================================== the incident, on copies of Michael's saves

    [SavesFact]
    public async Task The_incident_launcher_json_naming_ds30000_slot_2_never_gets_written()
    {
        using var f = new SaveSyncFixture();
        // As on 2026-10-30: the master ACHILLES came from the DS2 save (DS2 slot 2), through the bare step.
        var bare = new SaveWriteStep(f.Store, f.M);
        var r = await bare.RunAsync(new LaunchRequest(Game.Ds2, f.Ds2, 2, null), default);
        Log("DS2 import", r, bare.LastReport);
        Assert.True(r.Ok, r.Message);
        Assert.Equal("ACHILLES", f.Store.Load()!.Name);
        Assert.Equal("MP", f.Slot(Game.Ds3, f.Ds3Vanilla, 2).Name);   // Michael's character in DS30000.sl2 slot 2

        string sha = SaveSyncFixture.Sha(f.Ds3Vanilla);
        string json = File.ReadAllText(f.Store.Path);
        var settings = LauncherJson(f.Ds3Vanilla, 2);

        // 1. The bare step (the Godot launcher before LauncherWiring).
        r = await bare.RunAsync(RequestFrom(settings, Game.Ds3), default);
        Log("bare DS3", r, bare.LastReport);
        Assert.False(r.Ok);
        Assert.Contains("Classic's DS3 save", r.Message);

        // 2. The one-character step (LauncherWiring.Install's), legacy master, no DS3 link: refused before any slot is made.
        var svc = new OneCharacterService(f.Store, new CloneProvisioner(), f.M) { IsGameRunning = _ => false, UtcNow = f.Now, FindSave = _ => null };
        var w = svc.WriteStep();
        r = await w.RunAsync(RequestFrom(settings, Game.Ds3), default);
        Log("one-character DS3", r, w.LastReport);
        Assert.False(r.Ok);
        Assert.Contains("Classic's DS3 save", r.Message);
        Assert.False(w.LastReport!.Provisioned);

        // 3. The same as a "sync now" (dsc character sync --write) and as a dry run.
        var (sr, _) = await svc.SyncAsync(Game.Ds3, f.Ds3Vanilla);
        Assert.False(sr.Ok);
        (sr, _) = await svc.SyncAsync(Game.Ds3, f.Ds3Vanilla, dryRun: true);
        Assert.False(sr.Ok);
        Assert.Contains("Classic's DS3 save", sr.Message);

        // 4. Creating the character from DS30000.sl2 slot 2 (or any slot of it) is refused too.
        var c = svc.Create(f.Ds3Vanilla, 2, replace: true);
        output.WriteLine(c.Message);
        Assert.False(c.Ok);
        Assert.Contains("Classic's DS3 save", c.Message);

        Assert.Equal(sha, SaveSyncFixture.Sha(f.Ds3Vanilla));
        Assert.Equal("MP", f.Slot(Game.Ds3, f.Ds3Vanilla, 2).Name);
        Assert.Equal(json, File.ReadAllText(f.Store.Path));
        Assert.False(f.Store.Load()!.Links.ContainsKey(Game.Ds3));
        Assert.Null(SaveSyncRecord.Load(f.AppData, Game.Ds3));
        Assert.False(Directory.Exists(SaveBackups.DirectoryFor(f.AppData, Game.Ds3)));
        Assert.Empty(SaveSyncFixture.Strays(f.Ds3Vanilla));
        f.AssertRealSavesUnchanged();
    }

    [SavesFact]
    public async Task After_the_incident_a_record_naming_ds30000_is_never_written_or_read_back_again()
    {
        using var f = new SaveSyncFixture();
        // Reproduce the incident's state on the copies with the rules of before (no name rule, write over any character):
        // ACHILLES in DS30000.sl2 slot 2, linked there, sync-ds3.json naming DS30000.sl2 with a read-back pending.
        var old = new SaveWriteStep(f.Store, f.M) { CollectionSaveName = _ => null, WriteOverOtherCharactersForTests = true, IsGameRunning = _ => false, UtcNow = f.Now };
        Assert.True((await old.RunAsync(new LaunchRequest(Game.Ds2, f.Ds2, 2, null), default)).Ok);
        var r = await old.RunAsync(new LaunchRequest(Game.Ds3, f.Ds3Vanilla, 2, null), default);
        Log("the incident, on a copy", r, old.LastReport);
        Assert.True(r.Ok, r.Message);
        Assert.Equal("ACHILLES", f.Slot(Game.Ds3, f.Ds3Vanilla, 2).Name);
        Assert.Equal(2, f.Store.Load()!.Links[Game.Ds3].Slot);
        var rec = SaveSyncRecord.Load(f.AppData, Game.Ds3)!;
        Assert.Equal(Path.GetFullPath(f.Ds3Vanilla), rec.SavePath);
        Assert.True(rec.ReadBackPending);

        string sha = SaveSyncFixture.Sha(f.Ds3Vanilla);
        string json = File.ReadAllText(f.Store.Path);
        string recJson = File.ReadAllText(SaveSyncRecord.PathFor(f.AppData, Game.Ds3));

        // Without the name rule the next launch would write DS30000.sl2 again: the slot holds the master now, so the
        // "never over another character" rule of 291a12e does not stop it (a dry run, nothing is replaced).
        var noRule = new SaveWriteStep(f.Store, f.M) { CollectionSaveName = _ => null, DryRun = true, IsGameRunning = _ => false, UtcNow = f.Now };
        r = await noRule.RunAsync(new LaunchRequest(Game.Ds3, null, null, null), default);
        Log("no name rule, dry run", r, noRule.LastReport);
        Assert.True(r.Ok, r.Message);
        Assert.Contains("would write 'ACHILLES' into DS3 slot 3 of DS30000.sl2", r.Message);

        // The read-back after the game exits, bare: refused, character.json untouched.
        var read = new ReadBackStep(f.Store, f.M);
        var rb = await read.RunAsync(new LaunchRequest(Game.Ds3, null, null, null), default);
        output.WriteLine($"read-back: {rb.Message}");
        Assert.False(rb.Ok);
        Assert.Contains("Classic's DS3 save", rb.Message);
        Assert.Contains("Nothing was read back", rb.Message);

        // The next DS3 launch, bare, the save taken from the record: refused.
        var bare = new SaveWriteStep(f.Store, f.M);
        r = await bare.RunAsync(new LaunchRequest(Game.Ds3, null, null, null), default);
        Log("bare DS3 from the record", r, bare.LastReport);
        Assert.False(r.Ok);
        Assert.Contains("Classic's DS3 save", r.Message);

        // The launcher.json of the incident, naming DS30000.sl2 slot 2: refused, and the linked save is named.
        r = await bare.RunAsync(RequestFrom(LauncherJson(f.Ds3Vanilla, 2), Game.Ds3), default);
        Assert.False(r.Ok);
        Assert.Contains("Classic's DS3 save", r.Message);

        // A launch of another game does not catch the pending DS3 read-back up from DS30000.sl2 either.
        string ds2Before = SaveSyncFixture.Sha(f.Ds2);
        var ds2 = new SaveWriteStep(f.Store, f.M) { IsGameRunning = _ => false, UtcNow = f.Now, DryRun = true };
        r = await ds2.RunAsync(new LaunchRequest(Game.Ds2, f.Ds2, 2, null), default);
        Log("DS2 dry run", r, ds2.LastReport);
        Assert.Contains(ds2.LastReport!.Notes, n => n.StartsWith("WARNING: DS3 was not read back after play", StringComparison.Ordinal) && n.Contains("Classic's DS3 save"));
        Assert.DoesNotContain(ds2.LastReport.Notes, n => n.StartsWith("read back DS3", StringComparison.Ordinal));
        Assert.Equal(ds2Before, SaveSyncFixture.Sha(f.Ds2));

        Assert.Equal(sha, SaveSyncFixture.Sha(f.Ds3Vanilla));
        Assert.Equal(json, File.ReadAllText(f.Store.Path));
        Assert.Equal(recJson, File.ReadAllText(SaveSyncRecord.PathFor(f.AppData, Game.Ds3)));
        Assert.Empty(SaveSyncFixture.Strays(f.Ds3Vanilla));
        f.AssertRealSavesUnchanged();
    }

    [SavesFact]
    public async Task The_character_is_created_from_the_me3_savefile_and_synced_only_there()
    {
        using var f = new SaveSyncFixture();
        var svc = new OneCharacterService(f.Store, new CloneProvisioner(), f.M) { IsGameRunning = _ => false, UtcNow = f.Now, FindSave = _ => null };
        string shaV = SaveSyncFixture.Sha(f.Ds3Vanilla);

        var refused = svc.Create(f.Ds3Vanilla, 1);
        Assert.False(refused.Ok);
        Assert.Contains("Classic's DS3 save", refused.Message);
        Assert.False(f.Store.Exists);
        Assert.False(File.Exists(f.Store.OriginPath));

        var named = new OneCharacterService(f.Store, new CloneProvisioner(), f.M)
        {
            IsGameRunning = _ => false, UtcNow = f.Now, FindSave = _ => null, CollectionSaveName = g => g == Game.Ds3 ? "Mine.sl2" : null,
        };
        var notMine = named.Create(f.Ds3, 1);
        Assert.False(notMine.Ok);
        Assert.Contains("not the DS3 Collection save", notMine.Message);
        Assert.False(f.Store.Exists);

        var created = svc.Create(f.Ds3, 1);   // games/ds3/BonfireCollection.sl2, MWP
        Assert.True(created.Ok, created.Message);
        Assert.Equal(Path.GetFullPath(f.Ds3), SaveSyncRecord.Load(f.AppData, Game.Ds3)!.SavePath);
        var w = svc.WriteStep();
        var r = await w.RunAsync(new LaunchRequest(Game.Ds3, f.Ds3, 1, null), default);
        Log("DS3 on the savefile", r, w.LastReport);
        Assert.True(r.Ok, r.Message);
        Assert.True(w.LastReport!.Written);
        Assert.True((await svc.ReadStep().RunAsync(new LaunchRequest(Game.Ds3, null, null, null), default)).Ok);

        // The settings' DS3 save still naming DS30000.sl2 (an older launcher.json): refused, the linked save named.
        r = await w.RunAsync(RequestFrom(LauncherJson(f.Ds3Vanilla, 1), Game.Ds3), default);
        Log("DS3 on DS30000.sl2", r, w.LastReport);
        Assert.False(r.Ok);
        Assert.Contains("Classic's DS3 save", r.Message);
        Assert.Contains($"linked to {Path.GetFullPath(f.Ds3)}", r.Message);

        // A sync record edited to name DS30000.sl2 shows on the home page as not synced.
        var rec = SaveSyncRecord.Load(f.AppData, Game.Ds3)!;
        (rec with { SavePath = Path.GetFullPath(f.Ds3Vanilla) }).Save(f.AppData);
        var line = svc.Status().Games.Single(g => g.Game == Game.Ds3).Line;
        output.WriteLine(line);
        Assert.Contains("NOT SYNCED", line);
        Assert.Contains("Classic's DS3 save", line);

        Assert.Equal(shaV, SaveSyncFixture.Sha(f.Ds3Vanilla));
        f.AssertRealSavesUnchanged();
    }
}
