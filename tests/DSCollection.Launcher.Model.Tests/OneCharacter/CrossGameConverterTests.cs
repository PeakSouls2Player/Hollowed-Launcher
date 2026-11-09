using DSCollection.Core.Games.Ds3;
using DSCollection.Core.Migration;
using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Launch;
using DSCollection.Launcher.Model.OneCharacter;
using DSCollection.Launcher.Model.Tests.SaveSync;
using Xunit.Abstractions;

namespace DSCollection.Launcher.Model.Tests.OneCharacter;

/// <summary>
/// Bringing a character that was never the shared one into Cross Mode (<see cref="CrossGameConverter"/>), on copies of the
/// saves in data/saves (skipped when absent): DS3 Classic's DS30000.sl2 copied into the Collection save, a DSR character
/// linked as it is with a new DS3 body, and a merge into the current shared character. Every test ends by checking the
/// real saves are unchanged.
/// </summary>
public sealed class CrossGameConverterTests(ITestOutputHelper output) : IDisposable
{
    readonly SaveSyncFixture _f = new();

    public void Dispose() => _f.Dispose();

    OneCharacterService One() => new(_f.Store, new CloneProvisioner(), _f.M)
    {
        IsGameRunning = _ => false,
        UtcNow = _f.Now,
        FindSave = g => g switch { Game.Dsr => _f.Dsr, Game.Ds2 => _f.Ds2, _ => _f.Ds3 },
    };

    CrossGameConverter Converter(OneCharacterService one)
    {
        // The DS3 starting slot the creator uses: slot 2 of the Collection save stands in for a just-created character.
        string root = Path.Combine(_f.Root, "templates");
        var start = new Ds3SlotProvisioner().Capture(_f.Ds3, 2) with { Kind = Ds3SlotProvisioner.KindFresh };
        var starts = new NewCharacterService(one, root) { Ds3Saves = () => [], IsGameRunning = _ => false, UtcNow = _f.Now };
        Directory.CreateDirectory(Path.GetDirectoryName(starts.TemplatePath)!);
        start.Save(starts.TemplatePath, overwrite: true);
        return new CrossGameConverter(one, starts)
        {
            ClassicSaveOf = _ => _f.Ds3Vanilla, ClassicInPlace = _ => false, IsGameRunning = _ => false, UtcNow = _f.Now,
        };
    }

    void Log(ConvertList list)
    {
        foreach (var c in list.Characters) output.WriteLine($"  {c.Where}: {c.Name} SL {c.SoulLevel} {c.ClassName} {c.Problem}");
    }

    [SavesFact]
    public void Lists_every_character_but_the_shared_one()
    {
        var one = One();
        var conv = Converter(one);
        var before = conv.Candidates();
        Log(before);
        Assert.Null(before.SharedName);
        Assert.Contains(before.Characters, c => c.Game == Game.Ds3 && c.Kind == ConvertSaveKind.Classic);
        Assert.Contains(before.Characters, c => c.Game == Game.Dsr && c.Name == "Plato");
        Assert.Contains(before.Characters, c => c.Game == Game.Ds3 && c.Kind == ConvertSaveKind.Collection && c.Slot == 1);

        Assert.True(one.Create(_f.Ds3, 1).Ok);
        var after = conv.Candidates();
        Assert.Equal("MWP", after.SharedName);
        Assert.DoesNotContain(after.Characters, c => c.Game == Game.Ds3 && c.Kind == ConvertSaveKind.Collection && c.Slot == 1);
        Assert.Contains(after.Characters, c => c.Game == Game.Ds3 && c.Kind == ConvertSaveKind.Classic && c.Slot == 1);
        Assert.Null(after.Blocked);
        _f.AssertRealSavesUnchanged();
    }

    [SavesFact]
    public async Task A_dsr_character_keeps_its_slot_and_gets_a_ds3_body()
    {
        var one = One();
        var conv = Converter(one);
        var plato = conv.Candidates().Characters.Single(c => c.Game == Game.Dsr && c.Slot == 1);
        string dsrSha = SaveSyncFixture.Sha(_f.Dsr), classicSha = SaveSyncFixture.Sha(_f.Ds3Vanilla);
        var ds3Before = MigrationSaves.Read(Game.Ds3, _f.Ds3);

        var r = conv.MakeShared(plato);
        output.WriteLine(r.Message);
        Assert.True(r.Ok, r.Message);
        Assert.Equal(dsrSha, SaveSyncFixture.Sha(_f.Dsr));               // the DSR slot is linked, not written
        Assert.Equal(classicSha, SaveSyncFixture.Sha(_f.Ds3Vanilla));
        Assert.NotNull(r.Backup);
        int slot = r.NewDs3Slot!.Value;
        var ds3After = MigrationSaves.Read(Game.Ds3, _f.Ds3);
        Assert.Equal(ds3Before.Count + 1, ds3After.Count);
        var body = ds3After.Single(c => c.Slot == slot);
        Assert.Equal("Plato", body.Name);
        Assert.Equal("Knight", MigrationSaves.StartingClass(Game.Ds3, _f.Ds3, slot));
        Assert.Equal(1657, body.Souls);
        Assert.Contains(body.Inventory, i => i.Category == ItemCategory.Weapon);   // Plato's gear came along
        output.WriteLine($"DS3 body: SL {body.SoulLevel}, {body.Inventory.Count} items, stats {string.Join(" ", body.Stats.Select(s => $"{s.Key} {s.Value}"))}");

        var st = one.Status();
        output.WriteLine(st.Summary);
        foreach (var g in st.Games) output.WriteLine("  " + g.Line);
        Assert.Equal(OneCharacterState.Ready, st.State);
        Assert.Equal(CopyRole.Origin, st.Games.Single(g => g.Game == Game.Dsr).Role);
        Assert.Equal(CopyRole.LauncherCopy, st.Games.Single(g => g.Game == Game.Ds3).Role);
        Assert.Equal(CopyRole.NotYet, st.Games.Single(g => g.Game == Game.Ds2).Role);
        Assert.All(st.Games.Where(g => g.Role != CopyRole.NotYet), g => Assert.True(g.UpToDate));

        // Every world then travels as usual: DSR writes into Plato's own slot, DS3 into the new one, DS2 gets a copy.
        foreach (var g in new[] { Game.Dsr, Game.Ds3, Game.Ds2 })
        {
            var (res, rep) = await one.SyncAsync(g, null, dryRun: true);
            output.WriteLine($"{g}: {res.Message}");
            foreach (var n in rep?.Notes ?? []) output.WriteLine("   " + n);
            Assert.True(res.Ok, res.Message);
        }
        var (dsr, dsrRep) = await one.SyncAsync(Game.Dsr, null);
        Assert.True(dsr.Ok, dsr.Message);
        Assert.Equal(1, dsrRep!.Slot);
        Assert.Equal("Plato", MigrationSaves.Read(Game.Dsr, _f.Dsr).Single(c => c.Slot == 1).Name);
        _f.AssertRealSavesUnchanged();
    }

    [SavesFact]
    public async Task A_ds3_classic_character_is_copied_with_its_world_and_the_classic_one_stays()
    {
        var one = One();
        var conv = Converter(one);
        var classic = conv.Candidates().Characters.First(c => c.Game == Game.Ds3 && c.Kind == ConvertSaveKind.Classic && c.Problem == null);
        string classicSha = SaveSyncFixture.Sha(_f.Ds3Vanilla);
        var src = MigrationSaves.Read(Game.Ds3, _f.Ds3Vanilla).Single(c => c.Slot == classic.Slot);

        var r = conv.MakeShared(classic);
        output.WriteLine(r.Message);
        Assert.True(r.Ok, r.Message);
        Assert.Equal(classicSha, SaveSyncFixture.Sha(_f.Ds3Vanilla));
        var copy = MigrationSaves.Read(Game.Ds3, _f.Ds3).Single(c => c.Slot == r.NewDs3Slot);
        Assert.Equal(src.Name, copy.Name);
        Assert.Equal(src.SoulLevel, copy.SoulLevel);
        Assert.Equal(src.Souls, copy.Souls);
        Assert.Equal(src.BossesDefeated, copy.BossesDefeated);
        var st = one.Status();
        Assert.Equal(OneCharacterState.Ready, st.State);
        Assert.Equal(r.NewDs3Slot, st.Games.Single(g => g.Game == Game.Ds3).Slot);
        Assert.Equal(CopyRole.Origin, st.Games.Single(g => g.Game == Game.Ds3).Role);
        var (res, _) = await one.SyncAsync(Game.Ds3, null, dryRun: true);
        Assert.True(res.Ok, res.Message);
        _f.AssertRealSavesUnchanged();
    }

    [SavesFact]
    public void A_shared_character_is_only_replaced_when_asked_and_is_archived()
    {
        var one = One();
        var conv = Converter(one);
        Assert.True(one.Create(_f.Ds3, 1).Ok);
        string before = File.ReadAllText(_f.Store.Path), ds3Sha = SaveSyncFixture.Sha(_f.Ds3);
        var plato = conv.Candidates().Characters.Single(c => c.Game == Game.Dsr && c.Slot == 1);

        var no = conv.MakeShared(plato);
        output.WriteLine(no.Message);
        Assert.False(no.Ok);
        Assert.Contains("replaces MWP", no.Message);
        Assert.Equal(before, File.ReadAllText(_f.Store.Path));
        Assert.False(Directory.Exists(new SavedCharacters(_f.Store).Directory));
        Assert.Equal(ds3Sha, SaveSyncFixture.Sha(_f.Ds3));

        var yes = conv.MakeShared(plato, replace: true);
        output.WriteLine(yes.Message);
        Assert.True(yes.Ok, yes.Message);
        Assert.Equal("Plato", _f.Store.Load()!.Name);
        Assert.Contains("MWP waits in Settings > Characters", yes.Message);
        Assert.Contains(MigrationSaves.Read(Game.Ds3, _f.Ds3), c => c.Name == "MWP");   // the old one's slot stays

        // MWP is set aside with its own links, and switching back puts it in play as it was.
        var saved = new SavedCharacters(_f.Store);
        var mwp = Assert.Single(saved.List(), c => !c.Active);
        Assert.Equal("MWP", mwp.Name);
        Assert.Equal(1, mwp.Ds3Slot);
        var back = saved.SwitchTo(mwp.Id);
        Assert.True(back.Ok, back.Message);
        Assert.Equal(before, File.ReadAllText(_f.Store.Path));
        Assert.Contains(saved.List(), c => !c.Active && c.Name == "Plato");
        _f.AssertRealSavesUnchanged();
    }

    [SavesFact]
    public async Task Merge_adds_the_other_characters_items_and_souls_and_keeps_the_shared_stats()
    {
        var one = One();
        var conv = Converter(one);
        Assert.True(one.Create(_f.Ds3, 1).Ok);
        var master0 = _f.Store.Load()!;
        string dsrSha = SaveSyncFixture.Sha(_f.Dsr), ds3Sha = SaveSyncFixture.Sha(_f.Ds3);
        var plato = conv.Candidates().Characters.Single(c => c.Game == Game.Dsr && c.Slot == 1);

        var r = conv.Merge(plato);
        output.WriteLine(r.Message);
        Assert.True(r.Ok, r.Message);
        Assert.Equal(dsrSha, SaveSyncFixture.Sha(_f.Dsr));
        Assert.Equal(ds3Sha, SaveSyncFixture.Sha(_f.Ds3));
        var m = _f.Store.Load()!;
        Assert.Equal("MWP", m.Name);
        Assert.Equal(master0.Points, m.Points);
        Assert.Equal(master0.Revision + 1, m.Revision);
        Assert.Equal(Math.Min(CharacterMerge.SoulCap, master0.Souls + 1657), m.Souls);
        Assert.True(m.Inventory.Count > master0.Inventory.Count);
        Assert.Contains(m.Inventory, i => i.Native.Game == Game.Dsr);

        // The next DS3 Travel writes the merged character over the linked slot (stale link: written over, not read back).
        var (res, rep) = await one.SyncAsync(Game.Ds3, null);
        output.WriteLine(res.Message);
        foreach (var n in rep?.Notes ?? []) output.WriteLine("   " + n);
        Assert.True(res.Ok, res.Message);
        var mwp = MigrationSaves.Read(Game.Ds3, _f.Ds3).Single(c => c.Slot == 1);
        Assert.True(mwp.Souls >= 1657);
        _f.AssertRealSavesUnchanged();
    }

    [SavesFact]
    public void Nothing_changes_while_a_game_runs()
    {
        var one = One();
        var conv = Converter(one) is var c0 ? new CrossGameConverter(one) { ClassicSaveOf = _ => _f.Ds3Vanilla, IsGameRunning = g => g == Game.Ds2, UtcNow = _f.Now } : null!;
        var list = conv.Candidates();
        Assert.NotNull(list.Blocked);
        var plato = list.Characters.Single(c => c.Game == Game.Dsr && c.Slot == 1);
        var r = conv.MakeShared(plato);
        Assert.False(r.Ok);
        Assert.Contains("running", r.Message);
        Assert.False(_f.Store.Exists);
        _f.AssertRealSavesUnchanged();
    }

    [Fact]
    public void Ds3_class_follows_the_source_class_name()
    {
        var classes = Ds3ClassStarts.FromTables();
        Assert.Equal("Knight", CrossGameConverter.Ds3ClassFor("Knight", classes).Name);
        Assert.Equal("Mercenary", CrossGameConverter.Ds3ClassFor("Swordsman", classes).Name);
        Assert.Equal("Mercenary", CrossGameConverter.Ds3ClassFor("Wanderer", classes).Name);
        Assert.Equal("Deprived", CrossGameConverter.Ds3ClassFor("Explorer", classes).Name);
        Assert.Equal("Deprived", CrossGameConverter.Ds3ClassFor(null, classes).Name);
    }

    [Fact]
    public void Merge_tops_up_stacks_adds_copies_caps_souls_and_raises_the_revision()
    {
        var cat = ItemCatalog.Default!;
        var goods = cat.Items.First(i => i.Stackable && i.Scope == ItemScope.Shared);
        var weapon = cat.Items.First(i => i.Category == CatalogCategory.Weapon && i.Scope == ItemScope.Shared);
        var master = new LauncherCharacter { Name = "A", Souls = CharacterMerge.SoulCap - 5, NextUid = 3 };
        master.Inventory.Add(new LauncherItem { Uid = 1, Key = goods.Key, Quantity = 2, Native = new() { Game = Game.Ds3, Id = 7 } });
        master.Inventory.Add(new LauncherItem { Uid = 2, Key = weapon.Key, Native = new() { Game = Game.Ds3, Id = 8 } });
        master.Links[Game.Ds3] = new GameLink { Slot = 1, AtRevision = 1 };
        var other = new LauncherCharacter { Name = "B", Souls = 100, NextUid = 3 };
        other.Inventory.Add(new LauncherItem { Uid = 1, Key = goods.Key, Quantity = 3, Native = new() { Game = Game.Ds3, Id = 7 } });
        other.Inventory.Add(new LauncherItem { Uid = 2, Key = weapon.Key, Native = new() { Game = Game.Dsr, Id = 9 } });

        var (m, sum) = CharacterMerge.Apply(master, other, cat);
        Assert.Equal(5, m.Inventory.Single(i => i.Uid == 1).Quantity);
        Assert.Equal(2, m.Inventory.Count(i => i.Key == weapon.Key));
        Assert.Equal(CharacterMerge.SoulCap, m.Souls);
        Assert.Equal(2, m.Revision);
        Assert.Equal((1, 1, 5L), (sum.Items, sum.Stacks, sum.Souls));
        Assert.Equal(2, master.Inventory.Single(i => i.Uid == 1).Quantity);   // the given instance is not changed
        Assert.Contains("merged", m.HistoryOf(Game.Ds3).LastSyncNotes.Single());
    }
}

public sealed class GearPortArmorPieceTests
{
    /// <summary>DS1 armour ported into DS3 is numbered in sequence, so its piece comes from the DS1 source id (head 0 .. legs 3).</summary>
    [Fact]
    public void Every_ds3_armour_port_has_a_piece()
    {
        var ports = GearPorts.All.Where(g => g.Game == Game.Ds3 && g.IsArmor).ToList();
        if (ports.Count == 0) return;
        Assert.All(ports, p => Assert.InRange(DSCollection.Core.Games.Ds3.Ds3ItemNames.ArmorPortPiece(p), 0, 3));
        var names = new DSCollection.Core.Games.Ds3.Ds3ItemNames();
        Assert.Equal(1, names.ModArmorSlot(110005000));   // Shadow Garb: body, though its id's thousands digit is 5
        Assert.Equal(3, names.ModArmorSlot(110007000));   // Shadow Leggings
    }
}
