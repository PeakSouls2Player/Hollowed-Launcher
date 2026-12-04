using DSCollection.Core.Migration;
using DSCollection.Core.Model;
using DSCollection.Core.Stats;
using static DSCollection.Core.Tests.Migration.TestData;

namespace DSCollection.Core.Tests.Migration;

/// <summary>Migrator rules on synthetic characters (no saves needed). Ids are the readers' conventions.</summary>
public class MigratorTests
{
    // ---- a DS3 Knight: Long Sword +3 (R1), Lothric Knight Sword (DS3 only), Life Ring, Havel's Ring+2, Fallen Knight Helm
    //      (DS3 only; GearPort ported it to DSR and DS2: DS3 Knight Helm would wait in the stash, armour is each game's own),
    //      Titanite Shard x150, Feather Arrow x30, Darksign and the Way of Blue covenant (both shared items of the item
    //      standard), and game-bound items: Estus x3, Ashen Estus.
    static readonly InventoryItem LongSword = new(ItemCategory.Weapon, 2010003, 1, 3, null, "Long Sword");
    static readonly InventoryItem LothricSword = new(ItemCategory.Weapon, 2060000, 1, 0, null, "Lothric Knight Sword");
    static readonly InventoryItem LifeRing = new(ItemCategory.Ring, 20000, 1);
    static readonly InventoryItem HavelsPlus2 = new(ItemCategory.Ring, 20022, 1);
    static readonly InventoryItem KnightHelm = new(ItemCategory.Armor, 19000000, 1);
    static readonly InventoryItem Shards = new(ItemCategory.Goods, 1000, 150);
    static readonly InventoryItem Arrows = new(ItemCategory.Ammo, 400400, 30);
    static readonly InventoryItem Estus = new(ItemCategory.Goods, 151, 3);
    static readonly InventoryItem Ashen = new(ItemCategory.Goods, 191, 1);
    static readonly InventoryItem Darksign = new(ItemCategory.Goods, 117, 1);
    static readonly InventoryItem Covenant = new(ItemCategory.Other, 10060, 1);

    static GameCharacter Ds3Knight() => Character(Game.Ds3, 0, "Knight",
        [LongSword, LothricSword, LifeRing, HavelsPlus2, KnightHelm, Shards, Arrows, Estus, Ashen, Darksign, Covenant],
        new Loadout([2010003, null, null], [null, null, null], 19000000, null, null, null, [20000, 20022, 10060, null], []));

    // ---- a DSR Warrior slot to write into: its keys, Estus and Darksign must survive; its Shortsword is another character's.
    static readonly InventoryItem MasterKey = new(ItemCategory.Goods, 2100, 1);
    static readonly InventoryItem DsrEstus = new(ItemCategory.Goods, 201, 5);
    static readonly InventoryItem DsrDarksign = new(ItemCategory.Goods, 117, 1);
    static readonly InventoryItem DsrShortsword = new(ItemCategory.Weapon, 200000, 1);

    static GameCharacter DsrWarrior() => Character(Game.Dsr, 2, "Warrior", [MasterKey, DsrEstus, DsrDarksign, DsrShortsword],
        new Loadout([200000, null], [null, null], null, null, null, null, [null, null], []));

    static LauncherCharacter Imported() => M.Import(Ds3Knight(), Game.Ds3, "Knight");

    [Fact]
    public void ImportSplitsSharedItemsFromGameBoundOnes()
    {
        var ch = Imported();
        Assert.Equal(0, ch.LauncherPoints.Total);                     // the Knight class row itself
        Assert.Equal(1000, ch.Souls);
        // Goods, rings and ammo carry item-standard ids; Havel's Ring+2 is the +2 tier of ring.equip-load.
        Assert.Equal(["long-sword", "lothric-knight-sword", "ring.life", "ring.equip-load", "fallen-knight-helm", "upgrade.t1", "ammo.arrow.feather", "tool.darksign"],
            ch.Inventory.Select(i => i.Key).ToArray());
        var native = ch.Vault(Game.Ds3).NativeOnly.Select(n => n.Id).ToHashSet();
        // Estus and Ashen Estus (owned by the spells thread), and the Way of Blue covenant: covenants are each game's own.
        Assert.True(native.SetEquals([151, 191, 10060]));
        var sword = ch.Inventory[0];
        Assert.Equal((Game.Ds3, 2010003, 3), (sword.Native.Game, sword.Native.Id, sword.Native.Level));
        Assert.Equal(sword.Uid, ch.Loadout.RightHand[0]);
        Assert.Equal(20022, ch.Inventory.Single(i => i.Key == "ring.equip-load").Native.Id);
        Assert.Null(ch.Loadout.Rings[2]);                               // the worn covenant stays the DS3 slot's own
    }

    [Fact]
    public void PlanBackIntoTheSameSlotChangesNothing()
    {
        var ch = Imported();
        var existing = Ds3Knight();
        var (plan, report) = M.Plan(ch, Game.Ds3, 0, existing);
        Assert.True(report.Ok, string.Join("; ", report.Problems));
        Assert.Empty(report.Lossy);
        Assert.Equal(StatTranslator.StatsOf(existing), plan.Stats);
        Assert.Equal(existing.SoulLevel, plan.SoulLevel);
        static string Sig(IEnumerable<(ItemCategory C, int Id, int Q, int U, string? I)> xs) => string.Join(",", xs.OrderBy(x => (x.C, x.Id)).Select(x => $"{x.C}:{x.Id}x{x.Q}+{x.U}{x.I}"));
        Assert.Equal(Sig(existing.Inventory.Select(i => (i.Category, i.Id, i.Quantity, i.Upgrade, i.Infusion))),
            Sig(plan.Items!.Select(i => (i.Category, i.Id, i.Quantity, i.Upgrade, i.Infusion))));
        var after = AfterWrite(plan, existing);
        Assert.Equal(existing.Equipped!.RightHand, after.Equipped!.RightHand);
        Assert.Equal(existing.Equipped.Rings, after.Equipped.Rings);   // covenant re-equipped
        Assert.Equal(existing.Equipped.Head, after.Equipped.Head);
    }

    [Fact]
    public void PlanIntoAnotherGameKeepsItsKeysAndEstusAndReportsEveryLoss()
    {
        var ch = Imported();
        var existing = DsrWarrior();
        var (plan, report) = M.Plan(ch, Game.Dsr, 2, existing, new MigrationOptions { TargetClass = "Warrior" });
        Assert.True(report.Ok, string.Join("; ", report.Problems));
        var items = plan.Items!;
        // Kept exactly: Master Key and Estus x5. Darksign is one standard item: the master's own is written (same id 117).
        foreach (var k in new[] { MasterKey, DsrEstus, DsrDarksign })
            Assert.Contains(items, p => p.Category == k.Category && p.Id == k.Id && p.Quantity == k.Quantity);
        Assert.Equal(2, report.Kept.Count);
        Assert.Equal("tool.darksign", items.Single(p => p.Id == 117 && p.Category == ItemCategory.Goods).CanonicalKey);
        // The Warrior's own Shortsword leaves the slot but is kept on the master (Displaced), never lost.
        Assert.DoesNotContain(items, p => p.Id == 200000);
        Assert.Contains(report.Committed!.Vault(Game.Dsr).Displaced, d => d.Id == 200000);
        // DS3 Long Sword +3/10 -> DSR 201000 +5/15 (4.5 rounds up), id keeps the normal path.
        var sword = items.Single(p => p.CanonicalKey == "long-sword");
        Assert.Equal((201000, 5, (string?)null), (sword.Id, sword.Upgrade, sword.Infusion));
        Assert.Contains(report.Lossy, l => l.Kind == "upgrade" && l.Key == "long-sword");
        // DS3 gear with no DSR twin is written as its GearPort port (gear standard, data/items/gear-ports.tsv): Lothric Knight
        // Sword -> DSR 7006000, +0 (a port's levels are not carried yet), and named for an in-game check.
        Assert.Contains(items, p => p.CanonicalKey == "lothric-knight-sword" && p.Id == 7006000 && p.Upgrade == 0);
        Assert.Contains(report.NeedsInGameCheck, c => c.Contains("Lothric Knight Sword"));
        Assert.DoesNotContain(report.Vaulted, v => v.Key == "lothric-knight-sword");
        // The standard merges DS3 Life Ring with DSR Tiny Being's Ring: written as 111 (it was vaulted before the standard).
        Assert.Contains(items, p => p.Category == ItemCategory.Ring && p.Id == 111 && p.CanonicalKey == "ring.life");
        // The DS3 covenant never goes to DSR: covenants are each game's own (not even vaulted there).
        Assert.DoesNotContain(items, p => p.Category == ItemCategory.Other && p.Id == 10060);
        Assert.DoesNotContain(report.Vaulted, v => v.Key.StartsWith("covenant."));
        // Havel's Ring+2 has no DSR row: written as Havel's Ring (lossy), the master keeps the +2.
        Assert.Contains(items, p => p.Category == ItemCategory.Ring && p.Id == 100);
        Assert.Contains(report.Lossy, l => l.Kind == "ring tier");
        // Equipment: R1 Long Sword; ring 1 Tiny Being's Ring (Life Ring), ring 2 Havel's Ring; the DS3 covenant is vaulted.
        Assert.Equal(sword, items[plan.Equipped!.RightHand[0]!.Value]);
        Assert.Equal(111, items[plan.Equipped.Rings[0]!.Value].Id);
        Assert.Equal(100, items[plan.Equipped.Rings[1]!.Value].Id);
        Assert.Equal(2, plan.Equipped.RightHand.Length);
        // Every canonical entry is either written or vaulted.
        Assert.Equal(ch.Inventory.Count, report.Written.Count + report.Vaulted.Count);
        // Stats are built on the Warrior row of the target slot.
        Assert.Equal(StatClassTables.Baseline(Game.Dsr, "Warrior").Stats, plan.Stats);
    }

    [Fact]
    public void PlanRefusesAnUnlinkedSlotWithoutItsClassAndPlansNoItemsWithoutTheSlot()
    {
        var ch = Imported();
        var (_, r1) = M.Plan(ch, Game.Dsr, 2, DsrWarrior());
        Assert.False(r1.Ok);
        Assert.Contains(r1.Problems, p => p.Contains("TargetClass"));
        Assert.Null(r1.Committed);

        var (p2, r2) = M.Plan(ch, Game.Dsr, 2, null, new MigrationOptions { TargetClass = "Warrior" });
        Assert.True(r2.Ok);
        Assert.Null(p2.Items);
        Assert.Null(p2.Equipped);
        Assert.NotNull(p2.Stats);
        Assert.False(r2.Committed!.Links[Game.Dsr].ItemsTracked);
    }

    [Fact]
    public void ReadBackFoldsInGameChangesIntoTheMaster()
    {
        var ch = Imported();
        var existing = DsrWarrior();
        var (plan, report) = M.Plan(ch, Game.Dsr, 2, existing, new MigrationOptions { TargetClass = "Warrior" });
        var master = report.Committed!;
        var written = AfterWrite(plan, existing);

        // Play: Long Sword +5 -> +7, 10 shards used, a Claymore found, one STR level, Havel's Ring (stand-in) untouched.
        var inv = written.Inventory.ToList();
        int s = inv.FindIndex(i => i.Id == 201000);
        inv[s] = inv[s] with { Upgrade = 7 };
        int sh = inv.FindIndex(i => i.Id == 1000);
        inv[sh] = inv[sh] with { Quantity = inv[sh].Quantity - 10 };
        inv.Add(new InventoryItem(ItemCategory.Weapon, 301000, 1));
        var stats = StatTranslator.StatsOf(written);
        stats[StatTranslator.IndexOf(Game.Dsr, "STR")]++;
        var played = written with
        {
            Inventory = inv,
            Stats = StatTranslator.StatNames(Game.Dsr).Select((n, i) => new KeyValuePair<string, int>(n, stats[i])).ToArray(),
            SoulLevel = written.SoulLevel + 1,
        };

        var rb = M.ReadBackDetailed(master, Game.Dsr, played);
        Assert.Empty(rb.Problems);
        Assert.Equal(SyncKind.LevelUp, rb.Stats);
        var m = rb.Character;
        Assert.Equal(1, m.LauncherPoints[LauncherStat.Str]);
        var sword = m.Inventory.Single(i => i.Key == "long-sword");
        Assert.Equal((Game.Dsr, 201000, 7), (sword.Native.Game, sword.Native.Id, sword.Native.Level));
        Assert.Equal(140, m.Inventory.Single(i => i.Key == "upgrade.t1").Quantity);   // 99 written - 10 used + 51 held back
        Assert.Contains(m.Inventory, i => i.Key == "claymore" && i.Native.Game == Game.Dsr);
        // Untouched stand-in: the master still holds Havel's Ring+2 as DS3 stored it.
        var ring = m.Inventory.Single(i => i.Key == "ring.equip-load");
        Assert.Equal((Game.Ds3, 20022), (ring.Native.Game, ring.Native.Id));
        // Vaulted for DSR: still on the master.
        Assert.Contains(m.Inventory, i => i.Key == "lothric-knight-sword");
        Assert.True(m.Revision > master.Revision);

        // DS3 was written before the master changed: reading it back now is refused (it would resurrect used items).
        var stale = M.ReadBackDetailed(m, Game.Ds3, Ds3Knight());
        Assert.NotEmpty(stale.Problems);
        Assert.Same(m, stale.Character);

        // Back to DS3: Long Sword +7/15 (DSR) -> +5/10, Lothric Knight Sword comes back exactly, ring is +2 again.
        var (p3, r3) = M.Plan(m, Game.Ds3, 0, Ds3Knight(), new MigrationOptions { DiscardUnsyncedTargetChanges = true });
        Assert.True(r3.Ok, string.Join("; ", r3.Problems));
        Assert.Contains(p3.Items!, p => p.Id == 2010005 && p.Upgrade == 5);
        Assert.Contains(p3.Items!, p => p.Id == 2060000);
        Assert.Contains(p3.Items!, p => p.Id == 20022);
        Assert.Contains(p3.Items!, p => p.Id == 6020000);   // Claymore found in DSR
        Assert.Contains(p3.Items!, p => p.Id == 151 && p.Quantity == 3);   // DS3 Estus kept from the slot
    }

    [Fact]
    public void EquipmentChangedInGameMovesTheRevisionSoOtherSlotsAreWrittenOverNotReadBack()
    {
        // 2026-11-08 (Michael): armor put on in DS2, nothing else changed; the revision stayed put, so DSR's slot still
        // looked current and its read-back before the DSR launch put DSR's old loadout back over the new one.
        var ch = Imported();
        var dsr = DsrWarrior();
        var (p1, r1) = M.Plan(ch, Game.Dsr, 2, dsr, new MigrationOptions { TargetClass = "Warrior" });
        Assert.True(r1.Ok, string.Join("; ", r1.Problems));
        var master = r1.Committed!;
        var written = AfterWrite(p1, dsr);
        Assert.NotNull(master.Loadout.Head);
        Assert.NotNull(written.Equipped!.Head);

        // Only the helm comes off in DSR: no souls, stats or items change.
        var played = written with { Equipped = written.Equipped with { Head = null } };
        var rb = M.ReadBackDetailed(master, Game.Dsr, played);
        Assert.Empty(rb.Problems);
        Assert.True(rb.Changed, string.Join("; ", rb.Notes));
        Assert.Null(rb.Character.Loadout.Head);
        Assert.True(rb.Character.Revision > master.Revision);
        // DS3's slot was written at the old revision: a DS3 launch now writes the new loadout over it instead of reading
        // the old helm back from it, and a read-back of it is refused.
        Assert.NotEqual(rb.Character.Revision, rb.Character.Links[Game.Ds3].AtRevision);
        Assert.NotEmpty(M.ReadBackDetailed(rb.Character, Game.Ds3, Ds3Knight()).Problems);
        var (p3, r3) = M.Plan(rb.Character, Game.Ds3, 0, Ds3Knight(), new MigrationOptions { DiscardUnsyncedTargetChanges = true });
        Assert.True(r3.Ok, string.Join("; ", r3.Problems));
        Assert.Null(AfterWrite(p3, Ds3Knight()).Equipped!.Head);

        // Putting it back on is a change too.
        var again = M.ReadBackDetailed(rb.Character, Game.Dsr, written);
        Assert.True(again.Changed);
        Assert.Equal(master.Loadout.Head, again.Character.Loadout.Head);
    }

    [Fact]
    public void LoadoutsCompareByWhatIsEquippedNotByArrayShape()
    {
        var a = new LauncherLoadout { RightHand = [5, null, null], Head = 3, Spells = [] };
        var b = new LauncherLoadout { RightHand = [5, null], Head = 3, Spells = new int?[14] };
        Assert.True(a.SameAs(b));
        Assert.False(a.SameAs(new LauncherLoadout { RightHand = [5, null, null], Head = 3, Chest = 4 }));
        Assert.False(a.SameAs(new LauncherLoadout { RightHand = [null, 5, null], Head = 3 }));
        Assert.False(a.SameAs(new LauncherLoadout { RightHand = [5, null, null], Head = 3, Spells = [9] }));
    }

    [Fact]
    public void RoundTripThroughAnotherGameAndBackLosesNothing()
    {
        // A -> B -> A without DiscardUnsyncedTargetChanges: DS3 Knight -> DSR (Lothric Knight Sword as its GearPort port,
        // Havel's Ring+2 as Havel's Ring, 150 shards cut to 99), read back unchanged, then planned into the DS3 slot again.
        var ch = Imported();
        var dsr = DsrWarrior();
        var (p1, r1) = M.Plan(ch, Game.Dsr, 2, dsr, new MigrationOptions { TargetClass = "Warrior" });
        Assert.True(r1.Ok, string.Join("; ", r1.Problems));
        var rb = M.ReadBackDetailed(r1.Committed!, Game.Dsr, AfterWrite(p1, dsr));
        Assert.Empty(rb.Problems);
        Assert.False(rb.Changed, string.Join("; ", rb.Notes));
        Assert.Equal(150, rb.Character.Inventory.Single(i => i.Key == "upgrade.t1").Quantity);

        var original = Ds3Knight();
        var (p2, r2) = M.Plan(rb.Character, Game.Ds3, 0, original);
        Assert.True(r2.Ok, string.Join("; ", r2.Problems));
        Assert.Empty(r2.Vaulted);
        Assert.Empty(r2.Lossy);
        static string Sig(IEnumerable<(ItemCategory C, int Id, int Q, int U, string? I)> xs) => string.Join(",", xs.Select(x => $"{x.C}:{x.Id}x{x.Q}+{x.U}{x.I}").Order());
        Assert.Equal(Sig(original.Inventory.Select(i => (i.Category, i.Id, i.Quantity, i.Upgrade, i.Infusion))),
            Sig(p2.Items!.Select(i => (i.Category, i.Id, i.Quantity, i.Upgrade, i.Infusion))));
        var after = AfterWrite(p2, original);
        Assert.Equal(original.Equipped!.RightHand, after.Equipped!.RightHand);
        Assert.Equal(original.Equipped.Rings, after.Equipped.Rings);
        Assert.Equal(original.Equipped.Head, after.Equipped.Head);
        // The DSR slot's Shortsword (another character's) stays on the master in the DSR vault.
        Assert.Contains(r2.Committed!.Vault(Game.Dsr).Displaced, d => d.Id == 200000);
    }

    [Fact]
    public void ProgressionRingsStayInTheirSlot()
    {
        // DSR Covenant of Artorias (the Abyss) and DS2 King's Ring (King's Gates) are kept in the target slot, never displaced.
        var ch = Imported();
        var coa = new InventoryItem(ItemCategory.Ring, 138, 1);
        var dsr = Character(Game.Dsr, 2, "Warrior", [MasterKey, coa, DsrShortsword]);
        var (p, r) = M.Plan(ch, Game.Dsr, 2, dsr, new MigrationOptions { TargetClass = "Warrior" });
        Assert.True(r.Ok);
        Assert.Contains(p.Items!, i => i.Category == ItemCategory.Ring && i.Id == 138);
        Assert.DoesNotContain(r.Committed!.Vault(Game.Dsr).Displaced, d => d.Id == 138);
        var kings = new InventoryItem(ItemCategory.Ring, 40510000, 1);
        var (p2, r2) = M.Plan(ch, Game.Ds2, 1, Character(Game.Ds2, 1, "Warrior", [kings]), new MigrationOptions { TargetClass = "Warrior" });
        Assert.True(r2.Ok);
        Assert.Contains(p2.Items!, i => i.Id == 40510000);
    }

    [Fact]
    public void Ds1BossWeaponsAreCatalogItemsAndTheirVariantDigitIsNoInfusion()
    {
        // Smough's Hammer 856000 and its variant 856400 (DSRSave items.json; the reader names path 4 "Magic") are one item.
        var hammer = Catalog.Find(Game.Dsr, ItemCategory.Weapon, 856400);
        Assert.Equal("smoughs-great-hammer", hammer?.Item.Key);   // linked to DS3's Smough's Great Hammer (manual-links.tsv, 2026-11-09)
        Assert.Equal("smoughs-great-hammer", Catalog.Resolve("smoughs-hammer")?.Key);   // old launcher files (key-renames.tsv)
        // DS1 Dragonslayer Spear variant 1051300 ("Raw" by its digit) is DS3's Dragonslayer Spear 9220000 now (linked): written, not vaulted.
        var dsr = Character(Game.Dsr, 1, "Warrior", [new InventoryItem(ItemCategory.Weapon, 1051300, 1, 3, "Raw"), new InventoryItem(ItemCategory.Weapon, 856400, 1, 2, "Magic")]);
        var ch = M.Import(dsr, Game.Dsr, "Warrior");
        Assert.Equal(["dragonslayer-spear", "smoughs-great-hammer"], ch.Inventory.Select(i => i.Key).Order().ToArray());
        var (p, r) = M.Plan(ch, Game.Ds3, 0, Character(Game.Ds3, 0, "Knight", [Estus]), new MigrationOptions { TargetClass = "Knight" });
        Assert.True(r.Ok);
        Assert.Empty(r.Vaulted);
        Assert.Contains(p.Items!, i => i.Id / 10000 * 10000 == 9220000);
        Assert.Contains(p.Items!, i => i.Id / 10000 * 10000 == 8270000);
        // Back home they are written exactly as read (origin rule).
        var (p2, _) = M.Plan(ch, Game.Dsr, 1, dsr);
        Assert.Contains(p2.Items!, i => i.Id == 856400 && i.Upgrade == 2 && i.Infusion == "Magic");
    }

    [Fact]
    public void Ds1SpellsDs3OnlyHadAsCutRowsArePorted()
    {
        // DS3 has Magic rows for Dark Orb and Combustion but no goods rows (cut): GearPort ports both (2026-11-09,
        // 4021000/4022000), so the DSR spells carry over instead of going to the vault, and the cut rows are never written.
        Assert.Equal(4021000, Catalog["dark-orb"]!.Ds3Mod.Id);
        Assert.Equal(4022000, Catalog["combustion"]!.Ds3Mod.Id);
        var dsr = Character(Game.Dsr, 1, "Warrior", [new InventoryItem(ItemCategory.Spell, 3710, 1), new InventoryItem(ItemCategory.Spell, 4000, 1)]);
        var (p, r) = M.Plan(M.Import(dsr, Game.Dsr, "Warrior"), Game.Ds3, 0, Character(Game.Ds3, 0, "Knight", [Estus]), new MigrationOptions { TargetClass = "Knight" });
        Assert.DoesNotContain(r.Vaulted, v => v.Key == "dark-orb");
        Assert.Contains(p.Items!, i => i.Id == 4021000);
        Assert.Contains(p.Items!, i => i.Id == 2400000);   // Fireball exists in DS3
        Assert.DoesNotContain(p.Items!, i => i.Id == 2600000);
    }

    [Theory]
    [InlineData("torch-shield", "DS3 only")]
    [InlineData("binoculars-weapon", "DS2 only")]
    public void ItemsMarkedGameSpecificStayInTheirGame(string key, string label)
    {
        // manual-links.tsv "only": each game keeps its own version (Michael 2026-11-09: such items may be marked, not ported)
        var it = Catalog[key]!;
        Assert.Equal(ItemScope.GameBound, it.Scope);
        Assert.Contains(label + ": ", it.Notes);
    }

    [Fact]
    public void RingPortsCarryBetweenDsrAndDs3()
    {
        // GearPort port-rings (data/items/ring-ports.tsv): DS3's Young Dragon Ring is DSR ring 200, DS1's Rare Ring of
        // Sacrifice is DS3 ring 25000 (a Bonfire-build row, so a mod id there).
        var ds3 = Character(Game.Ds3, 0, "Knight", [Estus, new InventoryItem(ItemCategory.Ring, 20230, 1)]);
        var (p, r) = M.Plan(M.Import(ds3, Game.Ds3, "Knight"), Game.Dsr, 1, Character(Game.Dsr, 1, "Warrior", [DsrEstus, DsrDarksign]), new MigrationOptions { TargetClass = "Warrior" });
        Assert.DoesNotContain(r.Vaulted, v => v.Key == "ring.ds3.young-dragon-ring");
        Assert.Contains(p.Items!, i => i.Category == ItemCategory.Ring && i.Id == 200);
        Assert.Equal(25000, Catalog["ring.sacrifice-rare"]!.Ds3Mod.Id);
        Assert.Equal(200, Catalog["ring.ds3.young-dragon-ring"]!.Dsr.Id);
        // port-rings-ds2: DS3 rings in the Collection DS2 pack (44,000,000 + (DS3 id - 20000) x 1000)
        Assert.Equal(44230000, Catalog["ring.ds3.young-dragon-ring"]!.Ds2Mod.Id);
        Assert.Equal(43146000, Catalog["ring.wolf"]!.Ds2Mod.Id);   // a DS1 ring at its Echoes-scheme id, now Collection content
        Assert.Equal(44131000, Catalog["ring.res.all"]!.Ds2Mod.Id);
        // carried into DS2: a DS1 Wolf Ring and a DS3 Young Dragon Ring land in the DS2 slot, not the vault
        var dsrWolf = Character(Game.Dsr, 1, "Warrior", [DsrEstus, DsrDarksign, new InventoryItem(ItemCategory.Ring, 146, 1)]);
        var (p2, r2) = M.Plan(M.Import(dsrWolf, Game.Dsr, "Warrior"), Game.Ds2, 1, Character(Game.Ds2, 1, "Warrior", []), new MigrationOptions { TargetClass = "Warrior" });
        Assert.Contains(p2.Items!, i => i.Category == ItemCategory.Ring && i.Id == 43146000);
        var (p3, _) = M.Plan(M.Import(ds3, Game.Ds3, "Knight"), Game.Ds2, 1, Character(Game.Ds2, 1, "Warrior", []), new MigrationOptions { TargetClass = "Warrior" });
        Assert.Contains(p3.Items!, i => i.Category == ItemCategory.Ring && i.Id == 44230000);
        // DS2-only rings in DSR and DS3: a DS2 Second Dragon Ring is DSR ring 210 and DS3 ring 25010
        var ds2 = Character(Game.Ds2, 1, "Warrior", [new InventoryItem(ItemCategory.Ring, 40040001, 1)]);
        var ch2 = M.Import(ds2, Game.Ds2, "Warrior");
        var (p4, _) = M.Plan(ch2, Game.Dsr, 1, Character(Game.Dsr, 1, "Warrior", [DsrEstus, DsrDarksign]), new MigrationOptions { TargetClass = "Warrior" });
        Assert.Contains(p4.Items!, i => i.Category == ItemCategory.Ring && i.Id == 210);
        Assert.Equal(25010, Catalog["ring.ds2.second-dragon-ring"]!.Ds3Mod.Id);
    }

    [Fact]
    public void GoodsPortsCarryIntoDsrAndDs3()
    {
        // GearPort port-goods (data/items/goods-ports.tsv): a DS2 Lifegem is DSR goods 1200 and DS3 goods 1300 (a Bonfire-build row)
        var ds2 = Character(Game.Ds2, 1, "Warrior", [new InventoryItem(ItemCategory.Goods, 60010000, 3)]);
        var ch = M.Import(ds2, Game.Ds2, "Warrior");
        var (p, r) = M.Plan(ch, Game.Dsr, 1, Character(Game.Dsr, 1, "Warrior", [DsrEstus, DsrDarksign]), new MigrationOptions { TargetClass = "Warrior" });
        Assert.DoesNotContain(r.Vaulted, v => v.Key == "heal.lifegem");
        Assert.Contains(p.Items!, i => i.Category == ItemCategory.Goods && i.Id == 1200 && i.Quantity == 3);
        Assert.Equal(1300, Catalog["heal.lifegem"]!.Ds3Mod.Id);
        Assert.Equal(1209, Catalog["throw.rope-firebomb"]!.Dsr.Id);
    }

    [Fact]
    public void BossSoulsAndGoodsCarryIntoEveryGame()
    {
        // port-goods: boss souls are 'use for souls' goods elsewhere (DS2 Pursuer = DSR 1217, DS3 1314)
        Assert.Equal(1217, Catalog["boss-soul.ds2.soul-of-the-pursuer"]!.Dsr.Id);
        Assert.Equal(1314, Catalog["boss-soul.ds2.soul-of-the-pursuer"]!.Ds3Mod.Id);
        Assert.Equal(1261, Catalog["boss-soul.ds3.soul-of-champion-gundyr"]!.Dsr.Id);
        // port-goods-ds2: DS3 goods at 56,000,000 + id x 1000, DS1 goods at their Echoes-scheme ids, now Collection content
        Assert.Equal(56712000, Catalog["boss-soul.ds3.soul-of-champion-gundyr"]!.Ds2Mod.Id);
        Assert.Equal(52700000, Catalog["boss-soul.ds1.soul-of-quelaag"]!.Ds2Mod.Id);
        Assert.Equal(56340000, Catalog["buff.bundle.fire"]!.Ds2Mod.Id);
        var ds3 = Character(Game.Ds3, 0, "Knight", [new InventoryItem(ItemCategory.Goods, 712, 1), new InventoryItem(ItemCategory.Goods, 340, 5)]);
        var (p, r) = M.Plan(M.Import(ds3, Game.Ds3, "Knight"), Game.Ds2, 1, Character(Game.Ds2, 1, "Warrior", []), new MigrationOptions { TargetClass = "Warrior" });
        Assert.DoesNotContain(r.Vaulted, v => v.Key == "boss-soul.ds3.soul-of-champion-gundyr");
        Assert.Contains(p.Items!, i => i.Category == ItemCategory.Goods && i.Id == 56712000);
        Assert.Contains(p.Items!, i => i.Category == ItemCategory.Goods && i.Id == 56340000 && i.Quantity == 5);
        // kept as items where the effect can't work, and saying why
        Assert.Contains("No effect in DS2: ", Catalog["cure.egg"]!.Notes);
        Assert.Contains("Not in DS1: Loyce Soul", Catalog["boss-soul.ds2.loyce-soul"]!.Notes);
    }

    [Fact]
    public void ArrowsAndBoltsCarryIntoDsrAndDs3()
    {
        // GearPort port-ammo (ammo lines in goods-ports.tsv): DS2 Lightning Arrow = DSR 2020000, DS3 400800
        Assert.Equal(2020000, Catalog["ammo.arrow.lightning"]!.Dsr.Id);
        Assert.Equal(400800, Catalog["ammo.arrow.lightning"]!.Ds3Mod.Id);
        Assert.Equal(2122000, Catalog["ammo.bolt.splintering"]!.Dsr.Id);
        Assert.NotNull(DSCollection.Core.Games.Dsr.DsrItemTable.Find(0, 2020000));   // the template arrow's facts
        var ds2 = Character(Game.Ds2, 1, "Warrior", [new InventoryItem(ItemCategory.Ammo, 60790000, 30)]);
        var (p, r) = M.Plan(M.Import(ds2, Game.Ds2, "Warrior"), Game.Dsr, 1, Character(Game.Dsr, 1, "Warrior", [DsrEstus, DsrDarksign]), new MigrationOptions { TargetClass = "Warrior" });
        Assert.DoesNotContain(r.Vaulted, v => v.Key == "ammo.arrow.lightning");
        Assert.Contains(p.Items!, i => i.Id == 2020000 && i.Quantity == 30);
        Assert.Contains("Not in DS1: DS1 has no dark damage.", Catalog["ammo.bolt.dark"]!.Notes);
    }

    [Fact]
    public void PortedWeaponsKeepTheirInfusionAcrossGames()
    {
        // Michael 2026-11-10: infusions carry across games, closest match. DS3 Fire Lothric Knight Sword +3 -> DSR port 7006000
        // (template Long Sword 201000, infusable) on its Fire path 7006800, +3/10; -> DS2 port 9014000 (a +10 row) with Fire.
        var fire = new InventoryItem(ItemCategory.Weapon, 2060603, 1, 3, "Fire", "Fire Lothric Knight Sword");
        var ds3 = Character(Game.Ds3, 0, "Knight", [fire, Estus, Ashen, Darksign]);
        var ch = M.Import(ds3, Game.Ds3, "Knight");
        var (p, r) = M.Plan(ch, Game.Dsr, 1, Character(Game.Dsr, 1, "Warrior", [DsrEstus, DsrDarksign]), new MigrationOptions { TargetClass = "Warrior" });
        Assert.True(r.Ok, string.Join(" | ", r.Problems));
        var w = p.Items!.Single(i => i.CanonicalKey == "lothric-knight-sword");
        Assert.Equal((7006800, 3, (string?)"Fire"), (w.Id, w.Upgrade, w.Infusion));
        var (p2, r2) = M.Plan(ch, Game.Ds2, 1, Character(Game.Ds2, 1, "Warrior", []), new MigrationOptions { TargetClass = "Warrior" });
        Assert.True(r2.Ok, string.Join(" | ", r2.Problems));
        var w2 = p2.Items!.Single(i => i.CanonicalKey == "lothric-knight-sword");
        Assert.Equal((9014000, (string?)"Fire"), (w2.Id, w2.Infusion));
        // a DS3 infusion with no DSR twin (Sharp) arrives uninfused, said in the lossy list
        var sharp = Character(Game.Ds3, 0, "Knight", [new InventoryItem(ItemCategory.Weapon, 2060200, 1, 0, "Sharp"), Estus, Ashen, Darksign]);
        var (p3, r3) = M.Plan(M.Import(sharp, Game.Ds3, "Knight"), Game.Dsr, 1, Character(Game.Dsr, 1, "Warrior", [DsrEstus, DsrDarksign]), new MigrationOptions { TargetClass = "Warrior" });
        Assert.Contains(p3.Items!, i => i.Id == 7006000 && i.Infusion == null);
        Assert.Contains(r3.Lossy, l => l.Kind == "infusion" && l.Key == "lothric-knight-sword");
    }

    [Fact]
    public void EveryRingIsInEveryGame()
    {
        // 2026-11-15 (Michael: every ring exists in every game; special abilities carry over where possible, only truly
        // impossible effects get a tag): GearPort port-rings wrote the 92 rings standard-marks.tsv used to keep out of a game
        // (data/items/ring-ports.tsv), so no ring is "Not in" a game and each has a written id in all three.
        var rings = Catalog.Items.Where(i => i.Category == CatalogCategory.Ring && i.Key.StartsWith("ring.", StringComparison.Ordinal)).ToList();
        Assert.True(rings.Count > 90, $"{rings.Count} rings");
        Assert.All(rings, i => Assert.DoesNotContain("Not in DS", i.Notes));
        Assert.All(rings, i => Assert.True((i.Dsr.Present || i.DsrMod.Present) && (i.Ds2.Present || i.Ds2Mod.Present) && (i.Ds3.Present || i.Ds3Mod.Present), i.Key));
        // ids are the port lines': DS3 Farron Ring = DSR 232 (inert), DS2 Agape Ring = DSR 246 / DS3 25140 (soulRate 0),
        // DS3 Estus Ring = DS2 44,700,000 (inert), DS1 Ring of Fog = DS3 25130 (sight cut 70)
        Assert.Equal(232, Catalog["ring.ds3.farron-ring"]!.Dsr.Id);
        Assert.Equal((246, 25140), (Catalog["ring.ds2.agape-ring"]!.Dsr.Id, Catalog["ring.ds2.agape-ring"]!.Ds3Mod.Id));
        Assert.Equal(44700000, Catalog["ring.estus"]!.Ds2Mod.Id);
        Assert.Equal(25130, Catalog["ring.stealth"]!.Ds3Mod.Id);
        // every DS3 port id is a ring-ports.tsv row, which is what lets the DS3 writer take a row Ds3ItemNames does not list
        // (the 11-15 install: an older Core build refused 25090-25330 as "not a DS3 ring/covenant row")
        for (int id = 25090; id <= 25330; id += 10) Assert.NotNull(RingPorts.Get(Game.Ds3, id));
        // and a carried ring lands in the target save instead of the stash: DS3 Farron Ring and Aldrich's Ruby into DSR and DS2
        var ds3 = Character(Game.Ds3, 0, "Knight", [Estus, new InventoryItem(ItemCategory.Ring, 20610, 1), new InventoryItem(ItemCategory.Ring, 20620, 1)]);
        var ch = M.Import(ds3, Game.Ds3, "Knight");
        var (p, r) = M.Plan(ch, Game.Dsr, 1, Character(Game.Dsr, 1, "Warrior", [DsrEstus, DsrDarksign]), new MigrationOptions { TargetClass = "Warrior" });
        Assert.DoesNotContain(r.Vaulted, v => v.Key.StartsWith("ring.", StringComparison.Ordinal));
        Assert.Contains(p.Items!, i => i.Category == ItemCategory.Ring && i.Id == 232);
        Assert.Contains(p.Items!, i => i.Category == ItemCategory.Ring && i.Id == 233);
        var (p2, r2) = M.Plan(ch, Game.Ds2, 1, Character(Game.Ds2, 1, "Warrior", []), new MigrationOptions { TargetClass = "Warrior" });
        Assert.DoesNotContain(r2.Vaulted, v => v.Key.StartsWith("ring.", StringComparison.Ordinal));
        Assert.Contains(p2.Items!, i => i.Category == ItemCategory.Ring && i.Id == 44610000);
        Assert.Contains(p2.Items!, i => i.Category == ItemCategory.Ring && i.Id == 44620000);
        // the DSR reader names a ring port (its writer's verification refused a written port as "no name in the row names")
        var names = new DSCollection.Core.Games.Dsr.DsrItemNames();
        if (names.Loaded)
        {
            Assert.Equal("Agape Ring", names.Decode(DSCollection.Core.Games.Dsr.DsrSaveLayout.TypeRing, 246).Name);
            Assert.Equal("Young Dragon Ring", names.Decode(DSCollection.Core.Games.Dsr.DsrSaveLayout.TypeRing, 200).Name);
        }
    }

    [Fact]
    public void RingsAGameCannotHoldSayWhy()
    {
        // data/items/standard-marks.tsv: the reason shows in the item's notes (and its info panel). Since 2026-11-15 every ring is
        // in every game, so a ring whose effect a game can't do is there as an inert carry marked "no effect: why".
        Assert.Contains("No effect in DS1: DS1 has no FP.", Catalog["ring.ashen-estus"]!.Notes);
        Assert.DoesNotContain("in DS1", Catalog["ring.stat.int"]!.Notes);   // 11-16: INT +5 ported as sorceries x1.05
        Assert.Contains("No effect in DS3: ", Catalog["ring.dark-wood-grain"]!.Notes);
        Assert.DoesNotContain("Not in", Catalog["ring.life"]!.Notes);
        // a game the ring IS in (DS1 rings in the Collection DS2 pack, 2026-11-10) but whose engine can't do its effect
        Assert.Contains("No effect in DS2: ", Catalog["ring.hornet"]!.Notes);
        Assert.Contains("No effect in DS2: DS2 has no FP or weapon skills.", Catalog["ring.ds3.farron-ring"]!.Notes);
        Assert.DoesNotContain("No effect in DS2", Catalog["ring.wolf"]?.Notes ?? "");
        // a ring whose effect was ported for real carries no mark there (Agape Ring: soulRate 0 in DSR and DS3)
        Assert.DoesNotContain("in DS1", Catalog["ring.ds2.agape-ring"]!.Notes);
        // world items of one game say so (keys and story items)
        Assert.Contains(Catalog.Items, i => i.Notes.Contains("only: a key or story item of"));
    }

    /// <summary>A DS3 slot written at the master's revision, then the master moved on in another game (stale).</summary>
    static LauncherCharacter StaleImported(Action<LauncherCharacter>? elsewhere = null)
    {
        var ch = Imported();
        elsewhere?.Invoke(ch);
        ch.Revision++;
        return ch;
    }

    [Fact]
    public void StaleSlotItemChangesAreFoldedInAsChangesThenThePlanGoesThrough()
    {
        // 2026-12-03 (Michael): Travel to DS2 stopped because the stale slot had "changed". Elsewhere since the write: 10
        // shards used and 500 souls earned. In the slot meanwhile: the Long Sword gone, 2 shards used, a Claymore found.
        var ch = StaleImported(m => { m.Inventory.Single(i => i.Key == "upgrade.t1").Quantity -= 10; m.Souls += 500; });
        int shards = ch.Inventory.Single(i => i.Key == "upgrade.t1").Quantity;
        var slot = Ds3Knight() with
        {
            Inventory = [.. Ds3Knight().Inventory.Where(i => i != LongSword && i != Shards), Shards with { Quantity = 148 },
                new InventoryItem(ItemCategory.Weapon, 6020000, 1)],
        };
        var (_, refused) = M.Plan(ch, Game.Ds3, 0, slot);
        Assert.Contains(refused.Problems, p => p.Contains("changed since"));

        var rc = M.ReconcileStaleItems(ch, Game.Ds3, slot);
        Assert.Empty(rc.Problems);
        Assert.True(rc.Changed);
        var m = rc.Character;
        Assert.DoesNotContain(m.Inventory, i => i.Key == "long-sword");                        // gone in the slot
        Assert.Contains(m.Inventory, i => i.Key == "claymore" && i.Native.Game == Game.Ds3);     // found in the slot
        Assert.Equal(shards - 2, m.Inventory.Single(i => i.Key == "upgrade.t1").Quantity);      // the 10 used elsewhere stay used
        Assert.Equal(ch.Souls, m.Souls);                                                       // the master's newer souls stay
        Assert.Contains(m.Inventory, i => i.Key == "lothric-knight-sword");                     // untouched stays

        // The slot now matches what the master says was written: the plan goes through without discarding anything.
        var (plan, ok) = M.Plan(m, Game.Ds3, 0, slot);
        Assert.True(ok.Ok, string.Join("; ", ok.Problems));
        Assert.Contains(plan.Items!, p => p.Id == 6020000);
        Assert.DoesNotContain(plan.Items!, p => p.Id is >= 2010000 and < 2011000);
    }

    [Fact]
    public void StaleSlotUpgradedInGameTakesTheGamesLevel()
    {
        var ch = StaleImported();
        var slot = Ds3Knight() with { Inventory = [.. Ds3Knight().Inventory.Where(i => i != LongSword), LongSword with { Id = 2010006, Upgrade = 6 }] };
        var rc = M.ReconcileStaleItems(ch, Game.Ds3, slot);
        Assert.Empty(rc.Problems);
        var sword = rc.Character.Inventory.Single(i => i.Key == "long-sword");
        Assert.Equal((Game.Ds3, 2010006, 6), (sword.Native.Game, sword.Native.Id, sword.Native.Level));
        Assert.True(M.Plan(rc.Character, Game.Ds3, 0, slot).Report.Ok);
    }

    [Fact]
    public void StaleSlotInSyncIsLeftAlone()
    {
        var ch = StaleImported();
        var rc = M.ReconcileStaleItems(ch, Game.Ds3, Ds3Knight());
        Assert.False(rc.Changed);
        Assert.Empty(rc.Problems);
        Assert.Same(ch, rc.Character);
    }

    [Fact]
    public void StaleSlotWhoseStatsChangedIsRefusedNotGuessed()
    {
        var ch = StaleImported();
        var b = StatClassTables.Baseline(Game.Ds3, "Knight").Stats.ToArray();
        b[0]++;
        var slot = Character(Game.Ds3, 0, "Knight", [.. Ds3Knight().Inventory, new InventoryItem(ItemCategory.Weapon, 6020000, 1)], Ds3Knight().Equipped, b);
        var rc = M.ReconcileStaleItems(ch, Game.Ds3, slot);
        Assert.NotEmpty(rc.Problems);
        Assert.Same(ch, rc.Character);
    }

    [Fact]
    public void PlanRefusesASlotThatChangedSinceTheLastSync()
    {
        var ch = Imported();
        var changed = Ds3Knight() with { Inventory = [.. Ds3Knight().Inventory, new InventoryItem(ItemCategory.Weapon, 6020000, 1)] };
        var (_, r) = M.Plan(ch, Game.Ds3, 0, changed);
        Assert.False(r.Ok);
        Assert.Contains(r.Problems, p => p.Contains("changed since"));
        var (p2, r2) = M.Plan(ch, Game.Ds3, 0, changed, new MigrationOptions { DiscardUnsyncedTargetChanges = true });
        Assert.True(r2.Ok);
        // The Claymore picked up in the slot leaves it but is kept in the DS3 vault, never lost.
        Assert.DoesNotContain(p2.Items!, i => i.Id == 6020000);
        Assert.Single(r2.Committed!.Vault(Game.Ds3).Displaced, d => d.Id == 6020000);
    }

    [Fact]
    public void ModItemsFollowTheOptions()
    {
        // A DS2 Heide Knight Sword has no vanilla DS3 twin, only a Bonfire Collection row.
        var ds2 = Character(Game.Ds2, 1, "Warrior", [new InventoryItem(ItemCategory.Weapon, 1320000, 1, 4)]);
        var ch = M.Import(ds2, Game.Ds2, "Warrior");
        var target = Character(Game.Ds3, 0, "Knight", [Estus]);
        var (p, r) = M.Plan(ch, Game.Ds3, 0, target, new MigrationOptions { TargetClass = "Knight" });
        Assert.True(r.Ok);
        // +4 of DS2's +10 is +4 of the Bonfire row's +10 (data/ref/ds3-weapon-max.tsv); DS3 stores it as base + level.
        Assert.Contains(p.Items!, i => i.Id == 40220004 && i.Upgrade == 4);
        Assert.Contains(r.NeedsInGameCheck, c => c.Contains("Bonfire Collection"));
        Assert.DoesNotContain(r.Lossy, l => l.Key == "heide-knight-sword" && l.Kind == "upgrade");
        var (p2, r2) = M.Plan(ch, Game.Ds3, 0, target, new MigrationOptions { TargetClass = "Knight", AllowModItems = false });
        Assert.DoesNotContain(p2.Items!, i => i.Id - i.Id % 100 == 40220000);
        Assert.Contains(r2.Vaulted, v => v.Key == "heide-knight-sword");

        // A DSR Drake Sword: once only an inferred Echoes of Lordran id in DS2 (no Echoes content in the Collection's DS2,
        // 2026-11-03); since 2026-11-09 the Collection's own DS1 port 7211000, a mod item that follows AllowModItems.
        var dsr = Character(Game.Dsr, 1, "Warrior", [new InventoryItem(ItemCategory.Weapon, 211000, 1)]);
        var ch2 = M.Import(dsr, Game.Dsr, "Warrior");
        var t2 = Character(Game.Ds2, 1, "Warrior", []);
        var (p3, r3) = M.Plan(ch2, Game.Ds2, 1, t2, new MigrationOptions { TargetClass = "Warrior" });
        Assert.Contains(p3.Items!, i => i.Id == 7211000);
        var (p4, r4) = M.Plan(ch2, Game.Ds2, 1, t2, new MigrationOptions { TargetClass = "Warrior", AllowModItems = false });
        Assert.Contains(r4.Vaulted, v => v.Key == "drake-sword");
        Assert.DoesNotContain(p4.Items!, i => i.Id == 7211000);
    }

    [Fact]
    public void InfusionsMapThroughTheTable()
    {
        // DSR Lightning Battle Axe +3 (path max 5) -> DS3 Lightning (index 8) +6/10.
        var dsr = Character(Game.Dsr, 1, "Warrior", [new InventoryItem(ItemCategory.Weapon, 701200, 1, 3, "Lightning")]);
        var ch = M.Import(dsr, Game.Dsr, "Warrior");
        var (p, r) = M.Plan(ch, Game.Ds3, 0, Character(Game.Ds3, 0, "Knight", [Estus]), new MigrationOptions { TargetClass = "Knight" });
        var axe = p.Items!.Single(i => i.CanonicalKey == "battle-axe");
        Assert.Equal((7010806, 6, "Lightning"), (axe.Id, axe.Upgrade, axe.Infusion));
        // DSR Crystal is not DS3 Crystal (INT magic): its closest is Raw (index 13, Michael 2026-11-10), reported.
        var dsr2 = Character(Game.Dsr, 1, "Warrior", [new InventoryItem(ItemCategory.Weapon, 701100, 1, 2, "Crystal")]);
        var (p2, r2) = M.Plan(M.Import(dsr2, Game.Dsr, "Warrior"), Game.Ds3, 0, Character(Game.Ds3, 0, "Knight", [Estus]), new MigrationOptions { TargetClass = "Knight" });
        Assert.Equal(7011304, p2.Items!.Single(i => i.CanonicalKey == "battle-axe").Id);   // 2/5 of the path -> Raw +4/10
        Assert.Contains(r2.Lossy, l => l.Kind == "infusion");
        // DS3 Heavy has no DSR twin: no infusion, reported.
        var ds3 = Character(Game.Ds3, 0, "Knight", [new InventoryItem(ItemCategory.Weapon, 7010100, 1, 0, "Heavy"), Estus]);
        var (p3, r3) = M.Plan(M.Import(ds3, Game.Ds3, "Knight"), Game.Dsr, 1, Character(Game.Dsr, 1, "Warrior", [DsrEstus, DsrDarksign]), new MigrationOptions { TargetClass = "Warrior" });
        Assert.Equal(701000, p3.Items!.Single(i => i.CanonicalKey == "battle-axe").Id);
        Assert.Contains(r3.Lossy, l => l.Kind == "infusion");
    }

    [Fact]
    public void JsonRoundTripsAndIsVersioned()
    {
        var ch = Imported();
        string json = ch.ToJson();
        Assert.Contains("\"format\": \"dscollection-launcher-character\"", json);
        string version = $"\"formatVersion\": {LauncherCharacter.CurrentFormatVersion}";
        Assert.Contains(version, json);
        var back = LauncherCharacter.FromJson(json);
        Assert.Equal(json, back.ToJson());
        Assert.Equal(ch.Inventory.Count, back.Inventory.Count);
        Assert.True(back.Links.ContainsKey(Game.Ds3));

        Assert.Throws<InvalidDataException>(() => LauncherCharacter.FromJson(json.Replace(version, "\"formatVersion\": 99")));
        Assert.Throws<InvalidDataException>(() => LauncherCharacter.FromJson(json.Replace("dscollection-launcher-character", "something-else")));
        var broken = LauncherCharacter.FromJson(json);
        broken.Inventory.Add(new LauncherItem { Uid = broken.Inventory[0].Uid, Key = "x" });
        Assert.Throws<InvalidDataException>(() => LauncherCharacter.FromJson(broken.ToJson()));

        string path = Path.Combine(Path.GetTempPath(), $"dsc-launcher-{Guid.NewGuid():N}.json");
        try { ch.Save(path); Assert.Equal(json, LauncherCharacter.Load(path).ToJson()); }
        finally { File.Delete(path); }
    }

    [Fact]
    public void ImportRefusesStatsThatDoNotAddUp()
    {
        var bad = Ds3Knight() with { SoulLevel = 50 };
        Assert.Throws<MigrationRefusedException>(() => M.Import(bad, Game.Ds3, "Knight"));
    }

    [Fact]
    public void PlanNeverChangesTheMasterItWasGiven()
    {
        var ch = Imported();
        string before = ch.ToJson();
        M.Plan(ch, Game.Dsr, 2, DsrWarrior(), new MigrationOptions { TargetClass = "Warrior" });
        M.ReadBack(ch, Game.Ds3, Ds3Knight());
        Assert.Equal(before, ch.ToJson());
    }
}
