using System.Buffers.Binary;
using System.Security.Cryptography;
using DSCollection.Core.Games.Ds3;
using DSCollection.Core.Migration;
using DSCollection.Core.Model;
using DSCollection.Core.Stats;
using DSCollection.Launcher.Model.Launch;
using Xunit.Abstractions;

namespace DSCollection.Launcher.Model.Tests.SaveSync;

/// <summary>A fact that runs only when Michael's saves are in data/saves (gitignored).</summary>
public sealed class SavesFactAttribute : FactAttribute
{
    public SavesFactAttribute()
    {
        if (SaveSyncFixture.SavesDir == null) Skip = "data/saves (Michael's real saves) is not present";
    }
}

/// <summary>
/// Copies of the real saves in their own "game folders" under a temp dir, plus a launcher folder (the stand-in for
/// %LocalAppData%\DSCollection). The real saves are only read, and their SHA-256 is checked at the end of each test.
/// </summary>
public sealed class SaveSyncFixture : IDisposable
{
    public static string? SavesDir { get; } = ItemCatalog.FindUp("data/saves") is { } d && File.Exists(Path.Combine(d, "DRAKS0005.sl2")) ? d : null;

    static readonly string[] Files = ["DRAKS0005.sl2", "DS2SOFS0000.sl2", "DS30000.sl2", "BonfireCollection.sl2"];
    readonly Dictionary<string, string> _realSha = new();
    DateTime _clock = new(2026, 10, 30, 12, 0, 0, DateTimeKind.Utc);

    public string Root { get; } = Directory.CreateTempSubdirectory("dsc-savesync-").FullName;
    public string AppData => Path.Combine(Root, "LocalAppData", "DSCollection");
    public string Dsr => Path.Combine(Root, "games", "dsr", "DRAKS0005.sl2");
    public string Ds2 => Path.Combine(Root, "games", "ds2", "DS2SOFS0000.sl2");
    public string Ds3 => Path.Combine(Root, "games", "ds3", "BonfireCollection.sl2");
    public string Ds3Vanilla => Path.Combine(Root, "games", "ds3v", "DS30000.sl2");
    public CharacterStore Store { get; }
    public Migrator M { get; } = new();

    public SaveSyncFixture()
    {
        Store = new CharacterStore(AppData, Now);
        if (SavesDir == null) return;
        foreach (var f in Files) _realSha[f] = Sha(Path.Combine(SavesDir, f));
        foreach (var (f, to) in new[] { ("DRAKS0005.sl2", Dsr), ("DS2SOFS0000.sl2", Ds2), ("BonfireCollection.sl2", Ds3), ("DS30000.sl2", Ds3Vanilla) })
        {
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(Path.Combine(SavesDir, f), to);
        }
    }

    /// <summary>A clock that moves one second per call, so backups sort in the order they were made.</summary>
    public DateTime Now() => _clock = _clock.AddSeconds(1);

    public SaveWriteStep WriteStep(Func<Game, bool, ISaveWriter>? writer = null) =>
        new(Store, M) { IsGameRunning = _ => false, UtcNow = Now, WriterFactory = writer ?? SaveWriteStep.DefaultWriter, WriteOverOtherCharactersForTests = true };

    /// <summary>The step as the launcher builds it: no test-only switches.</summary>
    public SaveWriteStep LauncherWriteStep() => new(Store, M) { IsGameRunning = _ => false, UtcNow = Now };

    public ReadBackStep ReadStep() => new(Store, M) { UtcNow = Now, Retries = 0 };

    public GameCharacter Slot(Game g, string path, int slot) => MigrationSaves.Read(g, path).Single(c => c.Slot == slot);

    public static string Sha(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    /// <summary>Files the sync left next to a save (temp or rejected files must never stay in a game folder).</summary>
    public static string[] Strays(string savePath) =>
        Directory.GetFiles(Path.GetDirectoryName(savePath)!).Where(f => f != savePath).ToArray();

    public void AssertRealSavesUnchanged()
    {
        foreach (var (f, sha) in _realSha) Assert.Equal(sha, Sha(Path.Combine(SavesDir!, f)));
    }

    public void Dispose() => Directory.Delete(Root, true);
}

public sealed class SaveSyncTests(ITestOutputHelper output) : IDisposable
{
    readonly SaveSyncFixture _f = new();

    public void Dispose() => _f.Dispose();

    void Log(string what, StepResult r, SaveWriteReport? rep = null)
    {
        output.WriteLine($"{what}: {(r.Ok ? "OK" : "ABORT")} {r.Message}");
        if (rep == null) return;
        foreach (var n in rep.Notes) output.WriteLine($"   note: {n}");
        foreach (var n in rep.Problems) output.WriteLine($"   problem: {n}");
        foreach (var c in rep.Checks.Where(c => !c.StartsWith("PASS", StringComparison.Ordinal))) output.WriteLine($"   check: {c}");
    }

    static string Held(GameCharacter c, Func<InventoryItem, bool>? skip = null) =>
        string.Join("|", c.Inventory.Where(i => !i.InStorage && (skip == null || !skip(i)))
            .Select(i => $"{i.Category}:{i.Id}x{i.Quantity}+{i.Upgrade}/{i.Infusion}").Order(StringComparer.Ordinal));

    static string Eq(Loadout? l) => l == null ? "null" :
        $"R[{string.Join(",", l.RightHand)}] L[{string.Join(",", l.LeftHand)}] H{l.Head} C{l.Chest} A{l.Hands} G{l.Legs} Rings[{string.Join(",", l.Rings)}]";

    /// <summary>
    /// "Plays" a slot: the master is planned into the slot as it is (in sync, so the plan reproduces it), then STR +1 /
    /// SL +1, the souls, one weapon +1 and one new item are changed, and the game's writer writes that into the save copy
    /// (to a temp file first, then over the copy, as the game would leave it).
    /// </summary>
    void Play(Game game, string save, int slot, long souls, string upgradeKey, CatalogItem newItem)
    {
        var master = _f.Store.Load()!;
        var now = _f.Slot(game, save, slot);
        var (plan, rep) = _f.M.Plan(master, game, slot, now, new MigrationOptions { MakeLastPlayed = false });
        Assert.True(rep.Ok, string.Join("; ", rep.Problems));
        int str = StatTranslator.StatNames(game).ToList().IndexOf("STR");
        var st = plan.Stats!.ToArray(); st[str]++;
        var items = plan.Items!.ToList();
        int w = items.FindIndex(i => i.CanonicalKey == upgradeKey);
        Assert.True(w >= 0, $"{upgradeKey} is not in the {game} plan");
        items[w] = items[w] with { Id = items[w].Id + 1, Upgrade = items[w].Upgrade + 1 };
        items.Add(new PlannedItem(ItemCategory.Weapon, newItem.For(game).Id!.Value, 1, 0, null, newItem.Key));
        var played = plan with { Stats = st, SoulLevel = plan.SoulLevel + 1, Souls = souls, Items = items };
        string tmp = Path.Combine(_f.Root, $"played-{game}.sl2");
        var wr = SaveWriteStep.DefaultWriter(game, true).Write(save, tmp, played);
        Assert.True(wr.Ok, string.Join("; ", wr.Problems));
        File.Copy(tmp, save, overwrite: true);
        File.Delete(tmp);
    }

    // ================================================================== the whole cycle

    [SavesFact]
    public async Task The_master_is_never_written_over_a_character_it_did_not_come_from()
    {
        // 2026-10-30 on Michael's PC: a master imported from DS2 (ACHILLES) was written over his DS3 "MP" because DS3 slot 2
        // was selected. The launcher's step must refuse that and leave the save byte-identical.
        var write = _f.LauncherWriteStep();
        var mike = _f.Slot(Game.Dsr, _f.Dsr, 4);
        var r1 = await write.RunAsync(new LaunchRequest(Game.Dsr, _f.Dsr, 4, mike.Equipped), default);
        Assert.True(r1.Ok, r1.Message);
        Assert.True(write.LastReport!.Imported);

        string sha = SaveSyncFixture.Sha(_f.Ds3);
        var mp = _f.Slot(Game.Ds3, _f.Ds3, 2);
        var r2 = await write.RunAsync(new LaunchRequest(Game.Ds3, _f.Ds3, 2, mp.Equipped), default);
        Assert.False(r2.Ok);
        Assert.Contains("never writes the master over another character", r2.Message);
        Assert.Equal(sha, SaveSyncFixture.Sha(_f.Ds3));
        Assert.Null(SaveSyncRecord.Load(_f.AppData, Game.Ds3));
        Assert.False(_f.Store.Load()!.Links.ContainsKey(Game.Ds3));
    }

    [SavesFact]
    public async Task The_master_is_never_written_into_another_save_file()
    {
        var write = _f.LauncherWriteStep();
        var mike = _f.Slot(Game.Dsr, _f.Dsr, 4);
        Assert.True((await write.RunAsync(new LaunchRequest(Game.Dsr, _f.Dsr, 4, mike.Equipped), default)).Ok);
        string copy = Path.Combine(_f.Root, "games", "dsr-copy", "DRAKS0005.sl2");
        Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
        File.Copy(_f.Dsr, copy);
        string sha = SaveSyncFixture.Sha(copy);
        var r = await write.RunAsync(new LaunchRequest(Game.Dsr, copy, 4, null), default);
        Assert.False(r.Ok);
        Assert.Contains("linked to", r.Message);   // the existing linked-save check refuses it first
        Assert.Equal(sha, SaveSyncFixture.Sha(copy));
    }

    [SavesFact]
    public async Task With_the_auto_boot_a_slot_Continue_would_not_load_stops_the_trip_and_leaves_the_save()
    {
        // DSR refuses MakeLastPlayed for slot 4 (write-dsr.md). The auto-boot presses Continue, which would then load
        // another character of the save, so the launcher (RequireLastPlayed while the auto-boot is on) stops the trip.
        var write = _f.WriteStep();
        write.RequireLastPlayed = true;
        var mike = _f.Slot(Game.Dsr, _f.Dsr, 4);
        string sha0 = SaveSyncFixture.Sha(_f.Dsr);

        var r = await write.RunAsync(new LaunchRequest(Game.Dsr, _f.Dsr, 4, mike.Equipped), default);
        Log("launch DSR, Continue required", r, write.LastReport);

        Assert.False(r.Ok);
        Assert.Contains("could not be set to continue the shared character", r.Message);
        Assert.Contains("Skip logos and title screen", r.Message);
        Assert.Equal(LastPlayedStatus.Refused, write.LastReport!.LastPlayed);
        Assert.Equal(sha0, SaveSyncFixture.Sha(_f.Dsr));
        Assert.Empty(SaveSyncFixture.Strays(_f.Dsr));
    }

    [SavesFact]
    public async Task Whole_cycle_dsr_to_ds3_play_read_back_to_ds2_and_home_loses_nothing()
    {
        var write = _f.WriteStep();
        var read = _f.ReadStep();
        var mike = _f.Slot(Game.Dsr, _f.Dsr, 4);
        Assert.Equal("MIKEBTC", mike.Name);
        string dsrSha0 = SaveSyncFixture.Sha(_f.Dsr);

        // 1. First launch (DSR, MIKEBTC in slot 4): no master yet, the slot becomes it. Writing him over himself changes
        //    nothing; DSR refuses MakeLastPlayed for slot 4 (write-dsr.md), which is recorded.
        var r1 = await write.RunAsync(new LaunchRequest(Game.Dsr, _f.Dsr, 4, mike.Equipped), default);
        Log("launch DSR", r1, write.LastReport);
        Assert.True(r1.Ok, r1.Message);
        Assert.True(write.LastReport!.Imported);
        Assert.Equal(LastPlayedStatus.Refused, write.LastReport.LastPlayed);
        Assert.Equal(LastPlayedStatus.Refused, SaveSyncRecord.Load(_f.AppData, Game.Dsr)!.LastPlayed);
        Assert.Equal(dsrSha0, SaveSyncFixture.Sha(_f.Dsr));   // observed: the same character written over itself is byte-identical
        var backups = SaveBackups.List(SaveBackups.DirectoryFor(_f.AppData, Game.Dsr));
        Assert.Single(backups);
        Assert.Equal(dsrSha0, SaveSyncFixture.Sha(backups[0]));
        Assert.Empty(SaveSyncFixture.Strays(_f.Dsr));

        // 2. DSR exits without play: the read-back finds nothing.
        var rb1 = await read.RunAsync(new LaunchRequest(Game.Dsr, _f.Dsr, 4, null), default);
        Log("read back DSR", rb1);
        Assert.True(rb1.Ok, rb1.Message);
        Assert.False(read.LastReport!.Changed);
        Assert.False(SaveSyncRecord.Load(_f.AppData, Game.Dsr)!.ReadBackPending);

        // 3. Travel to DS3 (BonfireCollection.sl2 slot 2, a throwaway MP): the master is written over it. The loadout the
        //    inventory showed is MP's, so it is not applied.
        var mp = _f.Slot(Game.Ds3, _f.Ds3, 2);
        var r2 = await write.RunAsync(new LaunchRequest(Game.Ds3, _f.Ds3, 2, mp.Equipped), default);
        Log("launch DS3", r2, write.LastReport);
        Assert.True(r2.Ok, r2.Message);
        Assert.Equal(LastPlayedStatus.Set, write.LastReport!.LastPlayed);
        Assert.Contains(write.LastReport.Notes, n => n.Contains("not to the master"));
        Assert.Equal("MIKEBTC", _f.Slot(Game.Ds3, _f.Ds3, 2).Name);
        Assert.Empty(SaveSyncFixture.Strays(_f.Ds3));

        // 4. "Play" DS3: souls, STR and SL, the Battle Axe +1, a Dagger (or Club) picked up.
        var before = _f.Store.Load()!;
        var newItem = new[] { "dagger", "club" }.Select(k => _f.M.Catalog[k]!).First(i => before.Inventory.All(e => e.Key != i.Key));
        int count0 = before.Inventory.Count;
        Play(Game.Ds3, _f.Ds3, 2, 12345, "battle-axe", newItem);

        // 5. DS3 exits: read back, with a backup of character.json.
        int charBackups = _f.Store.Backups().Count;
        var rb2 = await read.RunAsync(new LaunchRequest(Game.Ds3, _f.Ds3, 2, null), default);
        Log("read back DS3", rb2);
        Assert.True(rb2.Ok, rb2.Message);
        Assert.True(read.LastReport!.Changed);
        Assert.Equal(charBackups + 1, _f.Store.Backups().Count);
        var afterDs3 = _f.Store.Load()!;
        Assert.Equal(12345, afterDs3.Souls);
        Assert.Equal(count0 + 1, afterDs3.Inventory.Count);
        Assert.Contains(afterDs3.Inventory, e => e.Key == newItem.Key);
        var axe = afterDs3.Inventory.Single(e => e.Key == "battle-axe");
        Assert.Equal(Game.Ds3, axe.Native.Game);
        Assert.Equal(3, axe.Native.Level);   // DSR +3 -> DS3 +2, played to +3
        Assert.Equal(before.Points.Sum() + 1, afterDs3.Points.Sum());

        // 6. Into a third game: DS2 slot 3 ("test", a throwaway). Every master item is written there or kept in the DS2 vault.
        var r3 = await write.RunAsync(new LaunchRequest(Game.Ds2, _f.Ds2, 3, null), default);
        Log("launch DS2", r3, write.LastReport);
        Assert.True(r3.Ok, r3.Message);
        var inDs2 = _f.Slot(Game.Ds2, _f.Ds2, 3);
        Assert.Equal("MIKEBTC", inDs2.Name);
        Assert.Equal(12345, inDs2.Souls);
        var afterDs2 = _f.Store.Load()!;
        Assert.Equal(afterDs3.Inventory.Select(e => e.Uid).Order(), afterDs2.Inventory.Select(e => e.Uid).Order());
        var link2 = afterDs2.Links[Game.Ds2];
        var vault2 = afterDs2.Vault(Game.Ds2).Held.Select(v => v.Uid).ToHashSet();
        foreach (var e in afterDs2.Inventory)
            Assert.True(link2.WrittenItems.Any(w => w.Uid == e.Uid) || vault2.Contains(e.Uid), $"{e.Key} is neither in DS2 nor in the DS2 vault");
        var rb3 = await read.RunAsync(new LaunchRequest(Game.Ds2, _f.Ds2, 3, null), default);
        Log("read back DS2", rb3);
        Assert.True(rb3.Ok, rb3.Message);
        Assert.False(read.LastReport!.Changed);

        // 7. Home to DSR slot 4. The slot is stale (the master changed in DS3), so it is written over, not read back. The
        //    loadout the inventory shows is the save's own (as the UI would show it).
        var r4 = await write.RunAsync(new LaunchRequest(Game.Dsr, _f.Dsr, 4, _f.Slot(Game.Dsr, _f.Dsr, 4).Equipped), default);
        Log("launch DSR home", r4, write.LastReport);
        Assert.True(r4.Ok, r4.Message);
        Assert.Contains(write.LastReport!.Notes, n => n.Contains("written over, not read back"));
        var home = _f.Slot(Game.Dsr, _f.Dsr, 4);
        int strR = StatTranslator.StatNames(Game.Dsr).ToList().IndexOf("STR");
        var want = StatTranslator.StatsOf(mike); want[strR]++;
        Assert.Equal(want, StatTranslator.StatsOf(home));
        Assert.Equal(mike.SoulLevel + 1, home.SoulLevel);
        Assert.Equal(12345, home.Souls);
        Assert.Equal(5, home.Inventory.Single(i => !i.InStorage && i.Id - i.Id % 1000 == 701000).Upgrade);   // round(3 * 15 / 10)
        int dsrNew = newItem.Dsr.Id!.Value;
        Assert.Contains(home.Inventory, i => !i.InStorage && i.Category == ItemCategory.Weapon && i.Id - i.Id % 1000 == dsrNew);
        bool Changed(InventoryItem i) => i.Category == ItemCategory.Weapon && (i.Id - i.Id % 1000 == 701000 || i.Id - i.Id % 1000 == dsrNew);
        Assert.Equal(Held(mike, Changed), Held(home, Changed));
        int axeBefore = mike.Inventory.Single(i => !i.InStorage && i.Id - i.Id % 1000 == 701000).Id;
        int axeHome = home.Inventory.Single(i => !i.InStorage && i.Id - i.Id % 1000 == 701000).Id;
        Assert.Equal(Eq(mike.Equipped).Replace(axeBefore.ToString(), "AXE"), Eq(home.Equipped).Replace(axeHome.ToString(), "AXE"));
        Assert.Equal(4, SaveBackups.List(SaveBackups.DirectoryFor(_f.AppData, Game.Dsr)).Count + SaveBackups.List(SaveBackups.DirectoryFor(_f.AppData, Game.Ds3)).Count + SaveBackups.List(SaveBackups.DirectoryFor(_f.AppData, Game.Ds2)).Count);
        foreach (var p in new[] { _f.Dsr, _f.Ds2, _f.Ds3 }) Assert.Empty(SaveSyncFixture.Strays(p));
        _f.AssertRealSavesUnchanged();
    }

    [SavesFact]
    public async Task Edited_loadout_is_applied_to_the_master_and_written_and_progress_is_read_back_first()
    {
        var write = _f.WriteStep();
        var mwp = _f.Slot(Game.Ds3, _f.Ds3, 1);
        Assert.NotNull(mwp.Equipped?.Head);
        // Take the helmet off in the inventory screen.
        var edited = mwp.Equipped! with { Head = null };
        var r1 = await write.RunAsync(new LaunchRequest(Game.Ds3, _f.Ds3, 1, edited), default);
        Log("launch DS3 bare-headed", r1, write.LastReport);
        Assert.True(r1.Ok, r1.Message);
        Assert.Null(_f.Store.Load()!.Loadout.Head);
        var written = _f.Slot(Game.Ds3, _f.Ds3, 1);
        Assert.NotEqual(mwp.Equipped.Head, written.Equipped?.Head);
        Assert.Equal(Held(mwp), Held(written));

        // Souls gained in game are read back before the next write, even without the read-back step after exit.
        var master = _f.Store.Load()!;
        var (plan, rep) = _f.M.Plan(master, Game.Ds3, 1, written, new MigrationOptions());
        Assert.True(rep.Ok, string.Join("; ", rep.Problems));
        string tmp = Path.Combine(_f.Root, "souls.sl2");
        Assert.True(SaveWriteStep.DefaultWriter(Game.Ds3, true).Write(_f.Ds3, tmp, plan with { Souls = 777 }).Ok);
        File.Copy(tmp, _f.Ds3, overwrite: true);

        // Helmet back on.
        var r2 = await write.RunAsync(new LaunchRequest(Game.Ds3, _f.Ds3, 1, mwp.Equipped), default);
        Log("launch DS3 helmet on", r2, write.LastReport);
        Assert.True(r2.Ok, r2.Message);
        Assert.True(write.LastReport!.ReadBackChanged);
        var again = _f.Slot(Game.Ds3, _f.Ds3, 1);
        Assert.Equal(mwp.Equipped.Head, again.Equipped?.Head);
        Assert.Equal(777, again.Souls);
        Assert.Equal(777, _f.Store.Load()!.Souls);
        Assert.NotNull(_f.Store.Load()!.Loadout.Head);
        _f.AssertRealSavesUnchanged();
    }

    // ================================================================== failures: the save stays byte-identical

    static long EntryOffset(string path, string name)
    {
        byte[] b = File.ReadAllBytes(path);
        int n = BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(0x0C));
        for (int i = 0; i < n; i++)
        {
            int h = 0x40 + 0x20 * i;
            int off = BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(h + 0x10));
            int nameOff = BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(h + 0x14));
            int e = nameOff;
            while (b[e] != 0 || b[e + 1] != 0) e += 2;
            if (System.Text.Encoding.Unicode.GetString(b, nameOff, e - nameOff) == name) return off;
        }
        throw new InvalidOperationException($"{name} not found");
    }

    void AssertAbortedAndUntouched(StepResult r, string save, string sha, string? characterJson)
    {
        Assert.False(r.Ok, r.Message);
        Assert.Equal(sha, SaveSyncFixture.Sha(save));
        Assert.Empty(SaveSyncFixture.Strays(save));
        if (characterJson == null) Assert.False(_f.Store.Exists);
        else Assert.Equal(characterJson, File.ReadAllText(_f.Store.Path));
        _f.AssertRealSavesUnchanged();
    }

    [SavesFact]
    public async Task Corrupt_save_aborts_and_is_left_untouched()
    {
        // A broken slot entry (bytes after its MD5 overwritten) ...
        byte[] b = File.ReadAllBytes(_f.Ds3);
        long at = EntryOffset(_f.Ds3, "USER_DATA001") + 0x40;
        for (int i = 0; i < 4096; i++) b[at + i] ^= 0x5A;
        File.WriteAllBytes(_f.Ds3, b);
        string sha = SaveSyncFixture.Sha(_f.Ds3);
        var write = _f.WriteStep();
        var r = await write.RunAsync(new LaunchRequest(Game.Ds3, _f.Ds3, 1, null), default);
        Log("corrupt slot", r, write.LastReport);
        AssertAbortedAndUntouched(r, _f.Ds3, sha, null);

        // ... and a truncated file.
        File.WriteAllBytes(_f.Dsr, File.ReadAllBytes(_f.Dsr)[..(4326608 / 2)]);
        sha = SaveSyncFixture.Sha(_f.Dsr);
        r = await write.RunAsync(new LaunchRequest(Game.Dsr, _f.Dsr, 4, null), default);
        Log("truncated", r, write.LastReport);
        AssertAbortedAndUntouched(r, _f.Dsr, sha, null);
    }

    [SavesFact]
    public async Task Locked_save_aborts_and_is_left_untouched()
    {
        var write = _f.WriteStep();
        Assert.True((await write.RunAsync(new LaunchRequest(Game.Ds2, _f.Ds2, 1, null), default)).Ok);
        string json = File.ReadAllText(_f.Store.Path);
        string sha = SaveSyncFixture.Sha(_f.Ds2);
        StepResult r;
        using (new FileStream(_f.Ds2, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            r = await write.RunAsync(new LaunchRequest(Game.Ds2, _f.Ds2, 1, null), default);
        Log("locked", r, write.LastReport);
        Assert.Contains("in use", r.Message);
        AssertAbortedAndUntouched(r, _f.Ds2, sha, json);
    }

    [SavesFact]
    public async Task A_running_game_aborts_before_anything_is_read()
    {
        var write = new SaveWriteStep(_f.Store, _f.M) { IsGameRunning = g => g == Game.Ds3, UtcNow = _f.Now };
        string sha = SaveSyncFixture.Sha(_f.Ds3);
        var r = await write.RunAsync(new LaunchRequest(Game.Ds3, _f.Ds3, 1, null), default);
        Assert.Contains("running", r.Message);
        AssertAbortedAndUntouched(r, _f.Ds3, sha, null);
    }

    sealed class RefusingWriter(Game game) : ISaveWriter
    {
        public Game Game => game;
        public WriteResult Write(string inputPath, string outputPath, WritePlan plan) =>
            new(false, outputPath, [], [], ["refused for the test"], []);
    }

    /// <summary>Claims success but writes a file with one entry damaged and reports no changed entry.</summary>
    sealed class LyingWriter(Game game) : ISaveWriter
    {
        public Game Game => game;
        public WriteResult Write(string inputPath, string outputPath, WritePlan plan)
        {
            byte[] b = File.ReadAllBytes(inputPath);
            long at = EntryOffset(inputPath, "USER_DATA002") + 0x100;
            b[at] ^= 0xFF;
            File.WriteAllBytes(outputPath, b);
            return new(true, outputPath, [], ["all fine"], [], []);
        }
    }

    [SavesFact]
    public async Task Writer_refusal_aborts_and_the_save_and_master_are_untouched()
    {
        var ok = _f.WriteStep();
        Assert.True((await ok.RunAsync(new LaunchRequest(Game.Ds3, _f.Ds3, 2, null), default)).Ok);
        string json = File.ReadAllText(_f.Store.Path);
        string sha = SaveSyncFixture.Sha(_f.Ds3);
        int backups = SaveBackups.List(SaveBackups.DirectoryFor(_f.AppData, Game.Ds3)).Count;

        var refusing = _f.WriteStep((g, _) => new RefusingWriter(g));
        var r = await refusing.RunAsync(new LaunchRequest(Game.Ds3, _f.Ds3, 2, null), default);
        Log("refusing writer", r, refusing.LastReport);
        Assert.Contains("refused for the test", r.Message);
        AssertAbortedAndUntouched(r, _f.Ds3, sha, json);
        // The backup made before the write is a copy of the untouched save.
        var list = SaveBackups.List(SaveBackups.DirectoryFor(_f.AppData, Game.Ds3));
        Assert.Equal(backups + 1, list.Count);
        Assert.Equal(sha, SaveSyncFixture.Sha(list[^1]));
    }

    [SavesFact]
    public async Task A_written_file_that_fails_the_launchers_own_checks_is_never_moved_over_the_save()
    {
        var lying = _f.WriteStep((g, _) => new LyingWriter(g));
        string sha = SaveSyncFixture.Sha(_f.Ds3);
        var r = await lying.RunAsync(new LaunchRequest(Game.Ds3, _f.Ds3, 1, null), default);
        Log("lying writer", r, lying.LastReport);
        Assert.Contains("failed a check", r.Message);
        AssertAbortedAndUntouched(r, _f.Ds3, sha, null);
        Assert.Contains(lying.LastReport!.Checks, c => c.StartsWith("FAIL container", StringComparison.Ordinal) && c.Contains("MD5 invalid"));
        Assert.Single(Directory.GetFiles(Path.Combine(_f.AppData, "rejected", "ds3")));
    }

    [SavesFact]
    public async Task Another_slot_than_the_linked_one_or_another_save_is_refused()
    {
        var write = _f.WriteStep();
        Assert.True((await write.RunAsync(new LaunchRequest(Game.Ds3, _f.Ds3, 1, null), default)).Ok);
        string json = File.ReadAllText(_f.Store.Path);
        string sha = SaveSyncFixture.Sha(_f.Ds3);
        var r = await write.RunAsync(new LaunchRequest(Game.Ds3, _f.Ds3, 2, null), default);
        Assert.Contains("linked to DS3 slot 2", r.Message);   // menu position of reader slot 1
        AssertAbortedAndUntouched(r, _f.Ds3, sha, json);
        string shaV = SaveSyncFixture.Sha(_f.Ds3Vanilla);
        r = await write.RunAsync(new LaunchRequest(Game.Ds3, _f.Ds3Vanilla, 1, null), default);
        Assert.Contains("linked to", r.Message);
        AssertAbortedAndUntouched(r, _f.Ds3Vanilla, shaV, json);
    }

    [SavesFact]
    public async Task Slot_played_outside_the_launcher_while_stale_is_refused_not_overwritten()
    {
        var write = _f.WriteStep();
        var read = _f.ReadStep();
        Assert.True((await write.RunAsync(new LaunchRequest(Game.Ds2, _f.Ds2, 1, null), default)).Ok);   // MIKE becomes the master
        Assert.True((await write.RunAsync(new LaunchRequest(Game.Ds3, _f.Ds3, 2, null), default)).Ok);
        // DS3 is played and read back: the master moves on, the DS2 slot is now stale.
        var master = _f.Store.Load()!;
        var (plan, _) = _f.M.Plan(master, Game.Ds3, 2, _f.Slot(Game.Ds3, _f.Ds3, 2), new MigrationOptions());
        string tmp = Path.Combine(_f.Root, "p.sl2");
        Assert.True(SaveWriteStep.DefaultWriter(Game.Ds3, true).Write(_f.Ds3, tmp, plan with { Souls = 4242 }).Ok);
        File.Copy(tmp, _f.Ds3, overwrite: true);
        Assert.True((await read.RunAsync(new LaunchRequest(Game.Ds3, _f.Ds3, 2, null), default)).Ok);
        // Meanwhile DS2 was played outside the launcher (a stat changed in the slot).
        master = _f.Store.Load()!;
        var ds2 = _f.Slot(Game.Ds2, _f.Ds2, 1);
        var cur = DSCollection.Core.Games.Ds2.Ds2SaveWriter.CurrentPlan(_f.Ds2, 1);
        var st = cur.Stats!.ToArray(); st[0]++;
        Assert.True(new DSCollection.Core.Games.Ds2.Ds2SaveWriter().Write(_f.Ds2, tmp + "2", cur with { Stats = st, SoulLevel = cur.SoulLevel + 1 }).Ok);
        File.Copy(tmp + "2", _f.Ds2, overwrite: true);
        string json = File.ReadAllText(_f.Store.Path);
        string sha = SaveSyncFixture.Sha(_f.Ds2);
        var r = await write.RunAsync(new LaunchRequest(Game.Ds2, _f.Ds2, 1, null), default);
        Log("stale and played", r, write.LastReport);
        Assert.Contains("changed since the launcher last wrote", r.Message);
        AssertAbortedAndUntouched(r, _f.Ds2, sha, json);
        Assert.NotNull(ds2);
    }

    [SavesFact]
    public async Task Read_back_of_a_broken_save_leaves_character_json_untouched()
    {
        var write = _f.WriteStep();
        Assert.True((await write.RunAsync(new LaunchRequest(Game.Dsr, _f.Dsr, 4, null), default)).Ok);
        string json = File.ReadAllText(_f.Store.Path);
        int backups = _f.Store.Backups().Count;
        File.WriteAllBytes(_f.Dsr, File.ReadAllBytes(_f.Dsr)[..1000]);
        var read = _f.ReadStep();
        var r = await read.RunAsync(new LaunchRequest(Game.Dsr, _f.Dsr, 4, null), default);
        Log("read back broken", r);
        Assert.False(r.Ok);
        Assert.Equal(json, File.ReadAllText(_f.Store.Path));
        Assert.Equal(backups, _f.Store.Backups().Count);
        Assert.True(SaveSyncRecord.Load(_f.AppData, Game.Dsr)!.ReadBackPending);
    }

    [SavesFact]
    public async Task A_missed_read_back_is_caught_up_before_another_game_is_written()
    {
        var write = _f.WriteStep();
        Assert.True((await write.RunAsync(new LaunchRequest(Game.Ds3, _f.Ds3, 1, null), default)).Ok);   // MWP becomes the master
        Assert.True(SaveSyncRecord.Load(_f.AppData, Game.Ds3)!.ReadBackPending);
        // DS3 is played (souls), and the launcher was closed before its read-back ran.
        var master = _f.Store.Load()!;
        var (plan, rep) = _f.M.Plan(master, Game.Ds3, 1, _f.Slot(Game.Ds3, _f.Ds3, 1), new MigrationOptions());
        Assert.True(rep.Ok, string.Join("; ", rep.Problems));
        string tmp = Path.Combine(_f.Root, "c.sl2");
        Assert.True(SaveWriteStep.DefaultWriter(Game.Ds3, true).Write(_f.Ds3, tmp, plan with { Souls = 3131 }).Ok);
        File.Copy(tmp, _f.Ds3, overwrite: true);

        var r = await write.RunAsync(new LaunchRequest(Game.Ds2, _f.Ds2, 3, null), default);
        Log("launch DS2 after a missed DS3 read-back", r, write.LastReport);
        Assert.True(r.Ok, r.Message);
        Assert.Contains(write.LastReport!.Notes, n => n.Contains("missed after its last session") && n.Contains("3131"));
        Assert.Equal(3131, _f.Slot(Game.Ds2, _f.Ds2, 3).Souls);
        Assert.Equal(3131, _f.Store.Load()!.Souls);
        Assert.False(SaveSyncRecord.Load(_f.AppData, Game.Ds3)!.ReadBackPending);
        Assert.True(SaveSyncRecord.Load(_f.AppData, Game.Ds2)!.ReadBackPending);
        // DS3 is current again: its next launch reads back nothing new and writes.
        var r2 = await write.RunAsync(new LaunchRequest(Game.Ds3, _f.Ds3, 1, null), default);
        Assert.True(r2.Ok, r2.Message);
        Assert.False(write.LastReport!.ReadBackChanged);
        _f.AssertRealSavesUnchanged();
    }

    [SavesFact]
    public async Task A_linked_slot_that_holds_another_character_is_refused()
    {
        var write = _f.WriteStep();
        Assert.True((await write.RunAsync(new LaunchRequest(Game.Ds2, _f.Ds2, 1, null), default)).Ok);   // MIKE
        // Another DS2 save whose slot 1 holds someone else, and no sync record to say which save was written.
        string other = Path.Combine(_f.Root, "games", "ds2b", "DS2SOFS0000.sl2");
        Directory.CreateDirectory(Path.GetDirectoryName(other)!);
        var cur = DSCollection.Core.Games.Ds2.Ds2SaveWriter.CurrentPlan(_f.Ds2, 1);
        Assert.True(SaveWriteStep.DefaultWriter(Game.Ds2, true).Write(_f.Ds2, other, cur with { Name = "SOMEONE" }).Ok);
        File.Delete(SaveSyncRecord.PathFor(_f.AppData, Game.Ds2));
        string json = File.ReadAllText(_f.Store.Path);
        string sha = SaveSyncFixture.Sha(other);
        var r = await write.RunAsync(new LaunchRequest(Game.Ds2, other, 1, null), default);
        Log("other character", r, write.LastReport);
        Assert.Contains("not the master character", r.Message);
        AssertAbortedAndUntouched(r, other, sha, json);
        var rb = await _f.ReadStep().RunAsync(new LaunchRequest(Game.Ds2, other, 1, null), default);
        Assert.False(rb.Ok);
        Assert.Equal(json, File.ReadAllText(_f.Store.Path));
    }

    [SavesFact]
    public async Task When_character_json_cannot_be_saved_the_replaced_save_is_put_back()
    {
        string sha = SaveSyncFixture.Sha(_f.Ds3);
        Directory.CreateDirectory(_f.Store.Path + ".tmp");   // character.json's temp file cannot be written
        var write = _f.WriteStep();
        var r = await write.RunAsync(new LaunchRequest(Game.Ds3, _f.Ds3, 2, null), default);
        Log("commit fails", r, write.LastReport);
        Assert.False(r.Ok);
        Assert.Contains("put back from the backup", r.Message);
        Assert.Equal(sha, SaveSyncFixture.Sha(_f.Ds3));
        Assert.Empty(SaveSyncFixture.Strays(_f.Ds3));
        Assert.False(_f.Store.Exists);
        Assert.Null(SaveSyncRecord.Load(_f.AppData, Game.Ds3));
        _f.AssertRealSavesUnchanged();
    }

    // ================================================================== no saves needed

    [Fact]
    public async Task Nothing_loaded_and_no_master_is_a_no_op()
    {
        var step = new SaveWriteStep(_f.Store) { IsGameRunning = _ => false };
        var r = await step.RunAsync(new LaunchRequest(Game.Ds3, null, null, null), default);
        Assert.True(r.Ok);
        Assert.False(_f.Store.Exists);
        var rb = await new ReadBackStep(_f.Store).RunAsync(new LaunchRequest(Game.Ds3, null, null, null), default);
        Assert.True(rb.Ok);
    }

    [Fact]
    public void Character_store_keeps_versioned_backups_and_prunes_the_oldest()
    {
        var store = new CharacterStore(_f.AppData, _f.Now) { KeepBackups = 5 };
        Assert.Null(store.Load());
        for (int i = 1; i <= 8; i++)
        {
            var c = new LauncherCharacter { Name = $"V{i}", Revision = i };
            string? b = store.Save(c);
            Assert.Equal(i == 1, b == null);
        }
        Assert.Equal("V8", store.Load()!.Name);
        var backups = store.Backups();
        // The newest five, and the first one ever replaced (the master as first created), which is never pruned.
        Assert.Equal(6, backups.Count);
        Assert.Equal(["V1", "V3", "V4", "V5", "V6", "V7"], backups.Select(p => LauncherCharacter.Load(p).Name));
        Assert.EndsWith("-r7.json", backups[^1]);
        store.Restore(backups[1]);
        Assert.Equal("V3", store.Load()!.Name);
        Assert.Equal("V8", LauncherCharacter.Load(store.Backups()[^1]).Name);
        Assert.False(File.Exists(store.Path + ".tmp"));
    }

    [Fact]
    public async Task Broken_character_json_aborts_the_launch_and_is_kept()
    {
        Directory.CreateDirectory(_f.AppData);
        File.WriteAllText(_f.Store.Path, "{ \"format\": \"something else\" }");
        var step = new SaveWriteStep(_f.Store) { IsGameRunning = _ => false };
        var r = await step.RunAsync(new LaunchRequest(Game.Ds3, Path.Combine(_f.Root, "x.sl2"), 0, null), default);
        Assert.False(r.Ok);
        Assert.Contains("cannot be read", r.Message);
        Assert.Equal("{ \"format\": \"something else\" }", File.ReadAllText(_f.Store.Path));
    }

    [Fact]
    public void Save_backups_keep_the_last_twenty_per_game_and_the_first()
    {
        string dir = SaveBackups.DirectoryFor(_f.AppData, Game.Ds3);
        byte[] data = [1, 2, 3];
        var made = new List<string>();
        for (int i = 0; i < 25; i++) made.Add(SaveBackups.Create(dir, @"C:\saves\DS30000.sl2".Replace('\\', Path.DirectorySeparatorChar), [.. data, (byte)i], _f.Now(), SaveWriteStep.DefaultKeepSaveBackups));
        var list = SaveBackups.List(dir);
        // The newest twenty, and the oldest (the save before the launcher's first write), which is never deleted.
        Assert.Equal(21, list.Count);
        Assert.Equal(made.Take(1).Concat(made.Skip(5)), list);
        Assert.Equal((byte)24, File.ReadAllBytes(list[^1])[^1]);
        Assert.All(list, p => Assert.EndsWith("DS30000.sl2", p));
    }
}
