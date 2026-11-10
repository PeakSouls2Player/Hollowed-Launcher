using DSCollection.Core.Migration;
using DSCollection.Core.Model;
using static DSCollection.Core.Tests.Migration.TestData;

namespace DSCollection.Core.Tests.Migration;

/// <summary>
/// The item standard (data/items/standard/item-standard.tsv) as the source of truth for goods, rings, ammo and covenants:
/// loading, the rules (same/merge, native, value, world, owned), directions (both/in/tier/new-row), units, hold caps and
/// round trips. Synthetic characters (no saves needed); ids are the readers' conventions and the standard's rows.
/// </summary>
public class ItemStandardTests
{
    static ItemCatalog C => Catalog;
    static MigrationOptions To(string cls) => new() { TargetClass = cls };

    static string Sig(IEnumerable<InventoryItem> xs) => string.Join(",", xs.Where(i => !i.InStorage).Select(i => $"{i.Category}:{i.Id}x{i.Quantity}+{i.Upgrade}{i.Infusion}").Order());
    static string Sig(IEnumerable<PlannedItem> xs) => string.Join(",", xs.Select(i => $"{i.Category}:{i.Id}x{i.Quantity}+{i.Upgrade}{i.Infusion}").Order());

    /// <summary>A -> B (read back untouched) -> A: the home plan must hold exactly the original items.</summary>
    static (MigrationReport Forward, WritePlan ForwardPlan, LauncherCharacter Back, WritePlan Home, MigrationReport HomeReport) RoundTrip(
        GameCharacter home, string homeClass, Game target, GameCharacter targetSlot, string targetClass, MigrationOptions? opt = null)
    {
        var ch = M.Import(home, home.Game, homeClass);
        var (p1, r1) = M.Plan(ch, target, targetSlot.Slot, targetSlot, (opt ?? new()) with { TargetClass = targetClass });
        Assert.True(r1.Ok, string.Join("; ", r1.Problems));
        var rb = M.ReadBackDetailed(r1.Committed!, target, AfterWrite(p1, targetSlot));
        Assert.Empty(rb.Problems);
        Assert.False(rb.Changed, string.Join("; ", rb.Notes));
        var (p2, r2) = M.Plan(rb.Character, home.Game, home.Slot, home);
        Assert.True(r2.Ok, string.Join("; ", r2.Problems));
        Assert.Empty(r2.Vaulted);
        Assert.Empty(r2.Lossy);
        Assert.Equal(Sig(home.Inventory), Sig(p2.Items!));
        Assert.Equal(home.Souls, p2.Souls);
        return (r1, p1, rb.Character, p2, r2);
    }

    [Fact]
    public void TheStandardIsLoadedAndKeysNativeItemsOnGameKindAndId()
    {
        Assert.NotNull(C.Standard);
        Assert.True(C.Items.Count(i => i.Standard != null) > 500);
        // No goods, ring or ammo row is left in master-items.tsv except gestures (no standard row).
        Assert.All(C.Items.Where(i => i.Standard == null && i.Category is CatalogCategory.Goods or CatalogCategory.Ring or CatalogCategory.Ammo),
            i => Assert.Equal("gesture", i.Subtype));
        // DS1 and DS3 reuse small ids across goods and rings: goods 100 / ring 100 are two standard items in each game.
        Assert.Equal("mp.white-soapstone", C.Find(Game.Ds3, ItemCategory.Goods, 100)!.Item.Key);
        Assert.Equal("ring.equip-load", C.Find(Game.Dsr, ItemCategory.Ring, 100)!.Item.Key);
        // A duplicate (game, kind, id) is refused; the same id under another kind is not.
        string[] Lines(params string[] rows) => [string.Join('\t', ItemStandard.Columns), .. rows];
        string Row(string std, string kind, string id) => string.Join('\t', [std, "X", "tool", "same", "ds1", id, "X", kind, "both", "1", "", "", "high", ""]);
        Assert.Equal(2, ItemStandard.Parse(Lines(Row("a.x", "goods", "100"), Row("b.x", "ring", "100"))).Count);
        Assert.Throws<InvalidDataException>(() => ItemStandard.Parse(Lines(Row("a.x", "goods", "100"), Row("b.x", "goods", "100"))));
        Assert.Throws<InvalidDataException>(() => ItemStandard.Parse(Lines(Row("a.x", "weapon", "100"))));
        Assert.Throws<InvalidDataException>(() => ItemStandard.Parse(Lines(Row("a.x", "goods", ""))));   // empty id needs new-row
    }

    [Fact]
    public void SameAndMergeAreOneItemAndCovenantsStayHome()
    {
        // DSR Titanite Shard x30 (same) and Large Titanite Shard x5 (merge with DS3 Large Titanite Shard) into DS3.
        var dsr = Character(Game.Dsr, 1, "Warrior", [new(ItemCategory.Goods, 1000, 30), new(ItemCategory.Goods, 1010, 5), new(ItemCategory.Ring, 102, 1)]);
        var ds3 = Character(Game.Ds3, 0, "Knight", [new(ItemCategory.Goods, 151, 3)]);
        var (r, p, _, _, _) = RoundTrip(dsr, "Warrior", Game.Ds3, ds3, "Knight");
        Assert.Contains(p.Items!, i => i.Category == ItemCategory.Goods && i.Id == 1000 && i.Quantity == 30);
        Assert.Contains(p.Items!, i => i.Category == ItemCategory.Goods && i.Id == 1001 && i.Quantity == 5);
        // Covenant items are each game's own: the DSR Darkmoon Blade Covenant Ring 102 never becomes DS3 Blade of the Darkmoon.
        Assert.DoesNotContain(p.Items!, i => i.Category == ItemCategory.Other && i.Id == 10000);
        Assert.DoesNotContain(p.Items!, i => i.Category == ItemCategory.Ring && i.Id == 102);
        Assert.Empty(r.Vaulted);
    }

    [Fact]
    public void ACovenantIsNotWornInARingSlotOfAnotherGame()
    {
        // DS2 Blue Seal worn in ring 1 is DS2's own covenant item: nothing of it reaches DS3 (no Way of Blue, no ring).
        var ds2 = Character(Game.Ds2, 1, "Warrior", [new(ItemCategory.Ring, 40740000, 1)],
            new Loadout([null, null, null], [null, null, null], null, null, null, null, [40740000, null, null, null], []));
        var ch = M.Import(ds2, Game.Ds2, "Warrior");
        Assert.DoesNotContain(ch.Inventory, i => i.Key.StartsWith("covenant."));
        var (p, r) = M.Plan(ch, Game.Ds3, 0, Character(Game.Ds3, 0, "Knight", []), To("Knight"));
        Assert.True(r.Ok);
        Assert.DoesNotContain(p.Items!, i => i.Id == 10060 && i.Category == ItemCategory.Other);
        Assert.Null(p.Equipped!.Rings[0]);
    }

    [Fact]
    public void RingTiersAreWrittenForTheirTier()
    {
        // DS3 Life Ring+2 -> DS2 Life Ring+2 (40010002, a tier row); -> DSR Tiny Being's Ring (no tiers there: lossy, master keeps +2).
        var ds3 = Character(Game.Ds3, 0, "Knight", [new(ItemCategory.Ring, 20002, 1)]);
        var (r2, p2, _, _, _) = RoundTrip(ds3, "Knight", Game.Ds2, Character(Game.Ds2, 1, "Warrior", []), "Warrior");
        Assert.Contains(p2.Items!, i => i.Category == ItemCategory.Ring && i.Id == 40010002);
        Assert.DoesNotContain(r2.Lossy, l => l.Kind == "ring tier");
        var (r1, p1, _, _, _) = RoundTrip(ds3, "Knight", Game.Dsr, Character(Game.Dsr, 1, "Warrior", []), "Warrior");
        Assert.Contains(p1.Items!, i => i.Category == ItemCategory.Ring && i.Id == 111);
        Assert.Contains(r1.Lossy, l => l.Kind == "ring tier" && l.Key == "ring.life");
    }

    [Fact]
    public void UnitsKeepTwinHumanitiesWholeAndTheRoundTripExact()
    {
        // DSR Humanity x3 + Twin Humanities x1 (2 units, direction in) are restore.living: 5 units -> DS3 Ember x5.
        var dsr = Character(Game.Dsr, 1, "Warrior", [new(ItemCategory.Goods, 500, 3), new(ItemCategory.Goods, 501, 1)]);
        var ch = M.Import(dsr, Game.Dsr, "Warrior");
        Assert.Equal([3, 2], ch.Inventory.Where(i => i.Key == "restore.living").Select(i => i.Quantity).ToArray());
        var (r, p, back, home, _) = RoundTrip(dsr, "Warrior", Game.Ds3, Character(Game.Ds3, 0, "Knight", []), "Knight");
        Assert.Single(p.Items!, i => i.Category == ItemCategory.Goods && i.Id == 500 && i.Quantity == 5);   // one merged stack
        Assert.Equal(5, back.Inventory.Where(i => i.Key == "restore.living").Sum(i => i.Quantity));
        // Home: Humanity x3 and Twin Humanities x1 again (each entry keeps its native row).
        Assert.Contains(home.Items!, i => i.Id == 501 && i.Quantity == 1);
        Assert.Contains(home.Items!, i => i.Id == 500 && i.Quantity == 3);
    }

    [Fact]
    public void UsingPartOfAMergedStackReducesTheEntriesReadThereFirst()
    {
        var dsr = Character(Game.Dsr, 1, "Warrior", [new(ItemCategory.Goods, 500, 3), new(ItemCategory.Goods, 501, 1)]);
        var ch = M.Import(dsr, Game.Dsr, "Warrior");
        var ds3 = Character(Game.Ds3, 0, "Knight", []);
        var (p, r) = M.Plan(ch, Game.Ds3, 0, ds3, To("Knight"));
        var played = AfterWrite(p, ds3);
        played = played with { Inventory = played.Inventory.Select(i => i.Id == 500 ? i with { Quantity = 4 } : i).ToList() };   // one Ember used
        var rb = M.ReadBackDetailed(r.Committed!, Game.Ds3, played);
        Assert.Empty(rb.Problems);
        Assert.True(rb.Changed);
        var living = rb.Character.Inventory.Where(i => i.Key == "restore.living").ToList();
        Assert.Equal(4, living.Sum(i => i.Quantity));
        // Neither share was read in DS3, so the first one (Humanity x3) loses the Ember and becomes a DS3 stack.
        Assert.Contains(living, i => i.Native.Game == Game.Ds3 && i.Quantity == 2);
        Assert.Contains(living, i => i.Native.Game == Game.Dsr && i.Native.Id == 501 && i.Quantity == 2);
    }

    [Fact]
    public void SoulItemsWithoutASameValueItemAreConvertedByValueAndComeHomeAsThemselves()
    {
        // DS3 Soul of a Proud Paladin (500) x3 + Fading Soul (50) x1 -> DSR has neither value: 1550 souls ->
        // Large Soul of a Nameless Soldier (1000) x1 + Large Soul of a Lost Undead (400) x1 + 150 souls.
        var ds3 = Character(Game.Ds3, 0, "Knight", [new(ItemCategory.Goods, 411, 3), new(ItemCategory.Goods, 400, 1), new(ItemCategory.Goods, 401, 2)], souls: 1000);
        var (r, p, back, _, _) = RoundTrip(ds3, "Knight", Game.Dsr, Character(Game.Dsr, 1, "Warrior", []), "Warrior");
        Assert.Equal(150, r.SoulsAdded);
        Assert.Equal(1150, p.Souls);
        Assert.Contains(p.Items!, i => i.Id == 403 && i.Quantity == 1);
        // DS3 Soul of a Deserted Corpse (200) x2 has a same-value DSR item (Soul of a Lost Undead 400): 1:1. The converted
        // 400-soul item is another id (401).
        Assert.Contains(p.Items!, i => i.Id == 400 && i.Quantity == 2);
        Assert.Contains(p.Items!, i => i.Id == 401 && i.Quantity == 1);
        Assert.Equal(2, r.Converted.Count);
        Assert.Equal(1000, back.Souls);   // the 150 added souls are taken out again on read-back
    }

    [Fact]
    public void AUsedSoulConversionIsSettled()
    {
        var ds3 = Character(Game.Ds3, 0, "Knight", [new(ItemCategory.Goods, 411, 3), new(ItemCategory.Goods, 400, 1)], souls: 1000);
        var ch = M.Import(ds3, Game.Ds3, "Knight");
        var dsr = Character(Game.Dsr, 1, "Warrior", []);
        var (p, r) = M.Plan(ch, Game.Dsr, 1, dsr, To("Warrior"));
        Assert.Equal(1150, p.Souls);
        // Play: the 1000-soul item is used (+1000 souls).
        var played = AfterWrite(p, dsr);
        played = played with { Inventory = played.Inventory.Where(i => i.Id != 403).ToList(), Souls = 2150 };
        var rb = M.ReadBackDetailed(r.Committed!, Game.Dsr, played);
        Assert.Empty(rb.Problems);
        var m = rb.Character;
        // The originals were spent as DSR items: they leave the master; the 400-soul item left is the master's (DSR), souls as held.
        Assert.DoesNotContain(m.Inventory, i => i.Key is "soul.500" or "soul.50");
        Assert.Contains(m.Inventory, i => i.Key == "soul.400" && i.Native.Game == Game.Dsr && i.Quantity == 1);
        Assert.Equal(2150, m.Souls);
        Assert.Null(m.Links[Game.Dsr].Conversion);
        // Value is kept: 2150 + 400 = 1000 + 1550 + 1000 (the used item).
    }

    [Fact]
    public void WorldItemsNeverLeaveTheirGameAndOwnedEstusIsKeptAndCounted()
    {
        // DS3 slot: Estus x3, Estus Shard x2, Undead Bone Shard x1 (owned by the spells thread), Grand Archives Key (world).
        var ds3 = Character(Game.Ds3, 0, "Knight", [new(ItemCategory.Goods, 151, 3), new(ItemCategory.Goods, 2141, 2), new(ItemCategory.Goods, 2143, 1), new(ItemCategory.Goods, 2014, 1)]);
        var ch = M.Import(ds3, Game.Ds3, "Knight");
        Assert.Empty(ch.Inventory);
        Assert.Equal(new Dictionary<string, int> { ["estus.shard"] = 2, ["estus.bone"] = 1 }, ch.History[Game.Ds3].EstusItems);
        // Into DS2: DS2 keeps its own Estus Flask and Sublime Bone Dust exactly; nothing of DS3's is copied.
        var ds2 = Character(Game.Ds2, 1, "Warrior", [new(ItemCategory.Goods, 60155000, 1), new(ItemCategory.Goods, 60526000, 2)]);
        var (p, r) = M.Plan(ch, Game.Ds2, 1, ds2, To("Warrior"));
        Assert.True(r.Ok);
        Assert.Equal(Sig(ds2.Inventory), Sig(p.Items!));
        Assert.Equal(2, r.Kept.Count);
    }

    [Fact]
    public void NativeItemsWaitInTheStashAndProgressionRingsStayGameBound()
    {
        // DS2 Amber Herb (native to DS2: DS3 has no spell-use refill) -> DS3: vaulted with the standard's reason, back home
        // exactly. (The Lifegem used to be the example; since 2026-11-10 it is a GearPort goods port in DS3.)
        var ds2 = Character(Game.Ds2, 1, "Warrior", [new(ItemCategory.Goods, 60040000, 4)]);
        var (r, _, _, _, _) = RoundTrip(ds2, "Warrior", Game.Ds3, Character(Game.Ds3, 0, "Knight", []), "Knight");
        Assert.Contains(r.Vaulted, v => v.Key == "heal.amber-herb" && v.Reason.Contains("stash"));
        // King's Ring and Covenant of Artorias are rule world in the standard since 2026-10-30 (standard-overrides.tsv kept them
        // game-bound before; the overrides are gone, ItemStandardUpdateTests).
        Assert.Equal(ItemScope.GameBound, C["world.ds2.king-s-ring"]!.Scope);
        Assert.Equal(ItemScope.GameBound, C["world.ds1.covenant-of-artorias"]!.Scope);
        Assert.Null(C["world.ds2.king-s-ring"]!.Standard!.RuleOverride);
    }

    [Fact]
    public void EchoesOnlyArrowsStayInTheDs2Stash()
    {
        // DSR Large Arrow x150 -> DS2: only Echoes of Lordran had it (66010000). The Collection's DS2 ships no Echoes content
        // (2026-11-03), so the item standard's Echoes row is not a target: the arrows wait in the DS2 stash, whole.
        var dsr = Character(Game.Dsr, 1, "Warrior", [new(ItemCategory.Ammo, 2001000, 150)]);
        var ch = M.Import(dsr, Game.Dsr, "Warrior");
        var t = Character(Game.Ds2, 1, "Warrior", []);
        foreach (var opt in new[] { To("Warrior"), new MigrationOptions { TargetClass = "Warrior", WriteInferredModIds = true } })
        {
            var (p, r) = M.Plan(ch, Game.Ds2, 1, t, opt);
            Assert.DoesNotContain(p.Items!, i => i.CanonicalKey == "ammo.arrow.large" || i.Id == 66010000);
            Assert.Contains(r.Vaulted, v => v.Key == "ammo.arrow.large");
            Assert.DoesNotContain(r.NeedsInGameCheck, c => c.Contains("Echoes of Lordran"));
            var rb = M.ReadBackDetailed(r.Committed!, Game.Ds2, AfterWrite(p, t));
            Assert.False(rb.Changed, string.Join("; ", rb.Notes));
            Assert.Equal(150, rb.Character.Inventory.Single(i => i.Key == "ammo.arrow.large").Quantity);
        }
        Assert.Contains(C.ExcludedDs2Ids, id => id == 66010000);
    }

    [Fact]
    public void EchoesRecordsInADs2SlotLeaveItForTheVault()
    {
        // DS2 slot 4 after the 11-03 boot held Echoes ids next to a vanilla Estus Flask. Ids that are not items of the
        // Collection's DS2 (Eye of Death 52109000, Peculiar Doll 52384000, a DS1 ring 43100000) leave the slot for the DS2
        // vault (Displaced), the Estus stays. (Silver Pendant 52220000 and Binoculars 52371000 were this test's examples
        // until GearPort port-goods-ds2 put them in the Collection pack, 2026-11-10.)
        var dsr = Character(Game.Dsr, 1, "Warrior", [new(ItemCategory.Goods, 1000, 3)]);
        var ch = M.Import(dsr, Game.Dsr, "Warrior");
        var t = Character(Game.Ds2, 4, "Warrior", [new(ItemCategory.Goods, 52109000, 1), new(ItemCategory.Goods, 52384000, 1),
            new(ItemCategory.Ring, 43100000, 1), new(ItemCategory.Goods, 60155000, 1)]);
        var (p, r) = M.Plan(ch, Game.Ds2, 4, t, To("Warrior"));
        Assert.True(r.Ok, string.Join("; ", r.Problems));
        Assert.DoesNotContain(p.Items!, i => i.Id is 52109000 or 52384000 or 43100000);
        Assert.Contains(p.Items!, i => i.Id == 60155000);
        var displaced = r.Committed!.Vault(Game.Ds2).Displaced.Select(d => d.Id).ToList();
        Assert.Equal([43100000, 52109000, 52384000], displaced.Order());
    }

    [Fact]
    public void TheSlotsOwnMultiplayerItemsStayInTheSlotAndAreNotTheMasters()
    {
        // DS3 Way of White Circlet (standard: native, multiplayer) of the slot's previous character stays in the slot.
        var dsr = Character(Game.Dsr, 1, "Warrior", [new(ItemCategory.Goods, 1000, 3)]);
        var ds3 = Character(Game.Ds3, 0, "Knight", [new(ItemCategory.Goods, 119, 1), new(ItemCategory.Weapon, 2010000, 1)]);
        var (r, p, back, _, _) = RoundTrip(dsr, "Warrior", Game.Ds3, ds3, "Knight");
        Assert.Contains(p.Items!, i => i.Id == 119);
        Assert.Contains(r.Kept, k => k.Id == 119);
        Assert.Contains(r.Committed!.Vault(Game.Ds3).Displaced, d => d.Id == 2010000);   // its other shared gear is displaced
        Assert.DoesNotContain(back.Inventory, i => i.Key == "mp.way-of-white-circlet");
    }

    [Fact]
    public void AMasterWithItsOwnCircletTakesTheSlotsPlaceInAnotherDs3Slot()
    {
        // Verification fix: a DS3 character going to another DS3 slot (DS30000.sl2 -> BonfireCollection.sl2) holds its own
        // Way of White Circlet. Keeping the slot's one as well listed goods 119 twice, which the DS3 writer refuses.
        var home = Character(Game.Ds3, 1, "Knight", [new(ItemCategory.Goods, 119, 1), new(ItemCategory.Weapon, 2010000, 1)]);
        var ch = M.Import(home, Game.Ds3, "Knight");
        Assert.Contains(ch.Inventory, i => i.Key == "mp.way-of-white-circlet");
        var other = Character(Game.Ds3, 2, "Knight", [new(ItemCategory.Goods, 119, 1)]);
        var (p, r) = M.Plan(ch, Game.Ds3, 2, other, To("Knight"));
        Assert.True(r.Ok, string.Join("; ", r.Problems));
        Assert.Single(p.Items!, i => i.Category == ItemCategory.Goods && i.Id == 119);
        Assert.DoesNotContain(r.Kept, k => k.Id == 119);
        Assert.Contains(r.Committed!.Vault(Game.Ds3).Displaced, d => d.Id == 119);   // the slot's copy is kept in the vault
        var rb = M.ReadBackDetailed(r.Committed!, Game.Ds3, AfterWrite(p, other));
        Assert.False(rb.Changed, string.Join("; ", rb.Notes));
        Assert.Single(rb.Character.Inventory, i => i.Key == "mp.way-of-white-circlet");
    }

    [Fact]
    public void ItemsALinkedSlotKeptAsGameBoundBeforeTheStandardStayTheSlotsOwn()
    {
        // Verification fix: a launcher file from before the item standard. DSR Darksign (goods 117) was game-bound then: the
        // slot kept it (vault NativeOnly) and it was never the master's. Now it is shared ("tool.darksign"). Without the fix
        // the linked slot read as changed (plan refused) and a read-back made the slot's Darksign a new master entry.
        var dsr = Character(Game.Dsr, 1, "Warrior", [new(ItemCategory.Goods, 117, 1), new(ItemCategory.Goods, 1000, 3)]);
        var old = M.Import(dsr, Game.Dsr, "Warrior");
        var dark = old.Inventory.Single(i => i.Key == "tool.darksign");
        old.Inventory.Remove(dark);
        old.Links[Game.Dsr].WrittenItems.RemoveAll(w => w.Uid == dark.Uid);
        old.Vault(Game.Dsr).NativeOnly.Add(new NativeItem { Category = ItemCategory.Goods, Id = 117, Quantity = 1, Key = "darksign-goods", Reason = "game-bound (key)" });
        old = LauncherCharacter.FromJson(old.ToJson());

        var (p, r) = M.Plan(old, Game.Dsr, 1, dsr);
        Assert.True(r.Ok, string.Join("; ", r.Problems));
        Assert.Empty(r.Lossy);
        Assert.Equal(Sig(dsr.Inventory), Sig(p.Items!));
        Assert.Contains(r.Kept, k => k.Id == 117);
        Assert.DoesNotContain(r.Committed!.Inventory, i => i.Key == "tool.darksign");

        var rb = M.ReadBackDetailed(old, Game.Dsr, dsr);
        Assert.Empty(rb.Problems);
        Assert.False(rb.Changed, string.Join("; ", rb.Notes));
        Assert.DoesNotContain(rb.Character.Inventory, i => i.Key == "tool.darksign");
        Assert.Contains(rb.Character.Links[Game.Dsr].SlotOwn, x => x.Id == 117);
    }

    [Fact]
    public void LauncherFilesWithOldKeysAreRenamedToStandardIds()
    {
        var dsr = Character(Game.Dsr, 1, "Warrior", [new(ItemCategory.Goods, 500, 3), new(ItemCategory.Goods, 501, 1), new(ItemCategory.Ring, 100, 1), new(ItemCategory.Goods, 402, 2)]);
        var ch = M.Import(dsr, Game.Dsr, "Warrior");
        // Rewrite the file as the old catalog wrote it: old keys, Twin Humanities counted as 1.
        var old = LauncherCharacter.FromJson(ch.ToJson());
        foreach (var e in old.Inventory)
            (e.Key, e.Quantity) = e.Native.Id switch
            {
                500 => ("humanity", 3), 501 => ("twin-humanities", 1), 100 => ("havels-ring", 1), 402 => ("soul-of-a-nameless-soldier", 2), _ => (e.Key, e.Quantity),
            };
        foreach (var w in old.Links[Game.Dsr].WrittenItems) { w.Key = old.Item(w.Uid)!.Key; w.Units = 1; if (w.Id == 501) w.Quantity = 1; }
        var (p, r) = M.Plan(old, Game.Dsr, 1, dsr);
        Assert.True(r.Ok, string.Join("; ", r.Problems));
        Assert.Empty(r.Vaulted);
        Assert.Empty(r.Lossy);
        Assert.Equal(Sig(dsr.Inventory), Sig(p.Items!));
        Assert.Contains(r.Notes, n => n.Contains("renamed"));
        Assert.Equal(["restore.living", "restore.living", "ring.equip-load", "soul.800"], r.Committed!.Inventory.Select(i => i.Key).Order().ToArray());
    }
}
