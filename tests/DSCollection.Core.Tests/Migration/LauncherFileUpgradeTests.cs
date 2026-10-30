using DSCollection.Core.Migration;
using DSCollection.Core.Model;
using static DSCollection.Core.Tests.Migration.TestData;

namespace DSCollection.Core.Tests.Migration;

/// <summary>
/// The one-time launcher-file upgrade, formatVersion 1 -> 2 (<see cref="ItemCatalogUpgrade.UpgradeLauncherFile"/>). Version 1
/// files exist in two kinds: from before the item standard (old keys; Darksign, Black Separation Crystal and the covenants
/// game-bound, in the vault's NativeOnly) and from the first standard (round 3: master entries of quest items the standard
/// made rule world since, under std ids it renamed). Each is rebuilt here from a synthetic import, as the old build wrote it.
/// </summary>
public class LauncherFileUpgradeTests
{
    static ItemCatalog C => Catalog;

    static string Sig(IEnumerable<InventoryItem> xs) => string.Join(",", xs.Where(i => !i.InStorage).Select(i => $"{i.Category}:{i.Id}x{i.Quantity}+{i.Upgrade}{i.Infusion}").Order());
    static string Sig(IEnumerable<PlannedItem> xs) => string.Join(",", xs.Select(i => $"{i.Category}:{i.Id}x{i.Quantity}+{i.Upgrade}{i.Infusion}").Order());

    static LauncherCharacter AsVersion1(LauncherCharacter ch)
    {
        var json = ch.ToJson().Replace($"\"formatVersion\": {ch.FormatVersion}", "\"formatVersion\": 1");
        var old = LauncherCharacter.FromJson(json);
        Assert.Equal(1, old.FormatVersion);
        return old;
    }

    /// <summary>A file written before the item standard (milestone 2): DSR Darksign and Black Separation Crystal were
    /// game-bound, so the slot kept them (vault NativeOnly) and they were never the master's; goods had old keys and Twin
    /// Humanities counted as 1.</summary>
    static (LauncherCharacter Old, GameCharacter Slot) PreStandardDsrFile()
    {
        var dsr = Character(Game.Dsr, 1, "Warrior",
            [new(ItemCategory.Goods, 117, 1), new(ItemCategory.Goods, 103, 1), new(ItemCategory.Goods, 1000, 3), new(ItemCategory.Goods, 500, 3), new(ItemCategory.Goods, 501, 1)]);
        var ch = M.Import(dsr, Game.Dsr, "Warrior");
        var link = ch.Links[Game.Dsr];
        foreach (var (key, oldKey) in new[] { ("tool.darksign", "darksign-goods"), ("mp.black-separation", "black-separation-crystal-goods") })
        {
            var e = ch.Inventory.Single(i => i.Key == key);
            ch.Inventory.Remove(e);
            link.WrittenItems.RemoveAll(w => w.Uid == e.Uid);
            ch.Vault(Game.Dsr).NativeOnly.Add(new NativeItem { Category = ItemCategory.Goods, Id = e.Native.Id, Quantity = 1, Key = oldKey, Reason = "game-bound (key)" });
        }
        foreach (var e in ch.Inventory)
            (e.Key, e.Quantity) = e.Native.Id switch { 1000 => ("titanite-shard", 3), 500 => ("humanity", 3), 501 => ("twin-humanities", 1), _ => (e.Key, e.Quantity) };
        foreach (var w in link.WrittenItems) { w.Key = ch.Item(w.Uid)!.Key; w.Units = 1; }
        return (AsVersion1(ch), dsr);
    }

    [Fact]
    public void A_file_from_before_the_item_standard_is_upgraded_and_its_slot_reads_unchanged()
    {
        var (old, dsr) = PreStandardDsrFile();
        int revision = old.Revision;
        var up = old.Clone();
        var res = C.UpgradeLauncherFile(up);

        Assert.Equal(1, res.FromVersion);
        Assert.Equal(ItemCatalogUpgrade.LauncherFileVersion, up.FormatVersion);
        Assert.Equal(2, ItemCatalogUpgrade.LauncherFileVersion);
        Assert.True(res.Changed);
        Assert.Equal(3, res.Renamed);   // titanite-shard, humanity, twin-humanities
        Assert.Equal(2, res.AdoptedAsSlotOwn);   // Darksign and Black Separation Crystal: the slot's own, not the master's
        Assert.Equal(0, res.NowGameBound);
        Assert.Equal(revision, up.Revision);   // no link becomes stale
        Assert.Equal(["restore.living", "restore.living", "upgrade.t1"], up.Inventory.Select(i => i.Key).Order().ToArray());
        Assert.Equal(2, up.Inventory.Single(i => i.Native.Id == 501).Quantity);   // Twin Humanities = 2 units now
        Assert.Equal([103, 117], up.Links[Game.Dsr].SlotOwn.Select(x => x.Id).Order().ToArray());
        Assert.All(up.Vault(Game.Dsr).NativeOnly, n => Assert.True(n.Key is "tool.darksign" or "mp.black-separation"));

        // The upgraded file plans into its slot without a refusal and without a lossy step, and reads back unchanged.
        var (p, r) = M.Plan(up, Game.Dsr, 1, dsr);
        Assert.True(r.Ok, string.Join("; ", r.Problems));
        Assert.Empty(r.Lossy);
        Assert.Equal(Sig(dsr.Inventory), Sig(p.Items!));
        Assert.DoesNotContain(r.Committed!.Inventory, i => i.Key is "tool.darksign" or "mp.black-separation");
        var rb = M.ReadBackDetailed(up, Game.Dsr, dsr);
        Assert.Empty(rb.Problems);
        Assert.False(rb.Changed, string.Join("; ", rb.Notes));
        Assert.DoesNotContain(rb.Character.Inventory, i => i.Key == "tool.darksign");

        // One time: a second upgrade changes nothing.
        var again = up.Clone();
        var res2 = C.UpgradeLauncherFile(again);
        Assert.False(res2.Changed, string.Join("; ", res2.Notes));
        Assert.Equal(up.ToJson(), again.ToJson());
    }

    [Fact]
    public void A_pre_standard_ds3_covenant_kept_by_the_slot_stays_the_slots_own()
    {
        // DS3 Blade of the Darkmoon (covenant accessory 10000, read as Other) was game-bound before the standard; the standard
        // merges it with the DSR/DS2 Darkmoon covenant items (covenant.darkmoon, shared).
        var ds3 = Character(Game.Ds3, 1, "Knight", [new(ItemCategory.Other, 10000, 1), new(ItemCategory.Goods, 1000, 2)]);
        var ch = M.Import(ds3, Game.Ds3, "Knight");
        var cov = ch.Inventory.Single(i => i.Key == "covenant.darkmoon");
        ch.Inventory.Remove(cov);
        ch.Loadout.Remove(cov.Uid);
        ch.Links[Game.Ds3].WrittenItems.RemoveAll(w => w.Uid == cov.Uid);
        ch.Vault(Game.Ds3).NativeOnly.Add(new NativeItem { Category = ItemCategory.Other, Id = 10000, Quantity = 1, Key = "blade-of-the-darkmoon", Reason = "game-bound (covenant)" });
        var old = AsVersion1(ch);

        var up = old.Clone();
        var res = C.UpgradeLauncherFile(up);
        Assert.Equal(1, res.AdoptedAsSlotOwn);
        Assert.Contains(up.Links[Game.Ds3].SlotOwn, x => x.Category == ItemCategory.Other && x.Id == 10000 && x.Key == "covenant.darkmoon");
        var (p, r) = M.Plan(up, Game.Ds3, 1, ds3);
        Assert.True(r.Ok, string.Join("; ", r.Problems));
        Assert.Empty(r.Lossy);
        Assert.Single(p.Items!, i => i.Category == ItemCategory.Other && i.Id == 10000);
        Assert.False(M.ReadBackDetailed(up, Game.Ds3, ds3).Changed);
    }

    /// <summary>
    /// A file written with the first item standard (round 3): DS3 Loretta's Bone (std id goods.ds3.loretta-s-bone then) and
    /// Dark Sigil x3 were rule native, so they were master entries, written into the linked DS3 slot and waiting in the DSR
    /// stash; DS2 Soul Vessel was a master entry no tracked slot held (its DS2 link was not item-tracked).
    /// </summary>
    static (LauncherCharacter Old, GameCharacter Ds3Slot, int[] Uids) RoundThreeFile()
    {
        var ds3 = Character(Game.Ds3, 1, "Knight", [new(ItemCategory.Goods, 2118, 1), new(ItemCategory.Goods, 490, 3), new(ItemCategory.Goods, 1000, 4)]);
        var ch = M.Import(ds3, Game.Ds3, "Knight");
        var link = ch.Links[Game.Ds3];
        var uids = new List<int>();
        foreach (var (key, id, qty) in new[] { ("goods.ds3.loretta-s-bone", 2118, 1), ("tool.dark-sigil", 490, 3) })
        {
            ch.Vault(Game.Ds3).NativeOnly.RemoveAll(n => n.Id == id);
            int uid = ch.NextUid++;
            uids.Add(uid);
            ch.Inventory.Add(new LauncherItem { Uid = uid, Key = key, Quantity = qty, Native = new NativeState { Game = Game.Ds3, Id = id } });
            link.WrittenItems.Add(new WrittenItem { Uid = uid, Key = key, Category = ItemCategory.Goods, Id = id, Quantity = qty });
            ch.Vault(Game.Dsr).Held.Add(new VaultEntry { Uid = uid, Key = key, Reason = "exists only in Ds3: it waits in the Dsr stash (standard rule native)" });
        }
        int vessel = ch.NextUid++;
        uids.Add(vessel);
        ch.Inventory.Add(new LauncherItem { Uid = vessel, Key = "tool.soul-vessel", Quantity = 1, Native = new NativeState { Game = Game.Ds2, Id = 50960000 } });
        var warrior = DSCollection.Core.Stats.StatClassTables.Baseline(Game.Ds2, "Warrior");
        ch.Links[Game.Ds2] = new GameLink { Slot = 1, ClassName = "Warrior", BaselineStats = warrior.Stats.ToArray(), BaselineSoulLevel = warrior.SoulLevel, ItemsTracked = false, AtRevision = ch.Revision };
        return (AsVersion1(ch), ds3, uids.ToArray());
    }

    [Fact]
    public void Master_entries_of_items_the_standard_made_world_leave_the_master_and_the_slot_keeps_its_copy()
    {
        var (old, ds3, uids) = RoundThreeFile();
        var up = old.Clone();
        var res = C.UpgradeLauncherFile(up);

        Assert.Equal(1, res.Renamed);   // goods.ds3.loretta-s-bone -> world.ds3.loretta-s-bone
        Assert.Equal(3, res.NowGameBound);
        Assert.Equal(old.Revision, up.Revision);
        Assert.DoesNotContain(up.Inventory, i => uids.Contains(i.Uid));
        Assert.DoesNotContain(up.Links[Game.Ds3].WrittenItems, w => uids.Contains(w.Uid));
        Assert.DoesNotContain(up.Vault(Game.Dsr).Held, h => uids.Contains(h.Uid));
        // Nothing is lost: the DS3 copies are the slot's game-bound items (vault NativeOnly), the Soul Vessel no slot held is
        // recorded in the DS2 Displaced vault (NativeOnly is rebuilt from the slot by the next DS2 plan or read-back).
        var ds3Own = up.Vault(Game.Ds3).NativeOnly;
        Assert.Single(ds3Own, n => n.Id == 2118 && n.Quantity == 1 && n.Key == "world.ds3.loretta-s-bone");
        Assert.Single(ds3Own, n => n.Id == 490 && n.Quantity == 3 && n.Key == "tool.dark-sigil");
        Assert.Single(up.Vault(Game.Ds2).Displaced, n => n.Id == 50960000 && n.Key == "tool.soul-vessel");
        Assert.DoesNotContain(up.Vault(Game.Ds2).NativeOnly, n => n.Id == 50960000);

        // The linked DS3 slot is in sync: the plan keeps each quest item once (the slot's own) and reads back unchanged.
        var (p, r) = M.Plan(up, Game.Ds3, 1, ds3);
        Assert.True(r.Ok, string.Join("; ", r.Problems));
        Assert.Empty(r.Lossy);
        Assert.Equal(Sig(ds3.Inventory), Sig(p.Items!));
        Assert.Single(p.Items!, i => i.Id == 2118);
        Assert.Contains(r.Kept, k => k.Id == 490 && k.Quantity == 3);
        var rb = M.ReadBackDetailed(up, Game.Ds3, ds3);
        Assert.Empty(rb.Problems);
        Assert.False(rb.Changed, string.Join("; ", rb.Notes));

        var again = up.Clone();
        Assert.False(C.UpgradeLauncherFile(again).Changed);
        Assert.Equal(up.ToJson(), again.ToJson());

        // The record outlives the next write of its game: a DS2 slot without a Soul Vessel gets none written (game-bound),
        // and the committed master still records it (verification of round 4: in NativeOnly the first DS2 plan dropped it).
        var ds2 = Character(Game.Ds2, 1, "Warrior", []);
        var (p2, r2) = M.Plan(up, Game.Ds2, 1, ds2);
        Assert.True(r2.Ok, string.Join("; ", r2.Problems));
        Assert.DoesNotContain(p2.Items!, i => i.Id == 50960000);
        Assert.Single(r2.Committed!.Vault(Game.Ds2).Displaced, n => n.Id == 50960000 && n.Key == "tool.soul-vessel");
        var rb2 = M.ReadBackDetailed(r2.Committed, Game.Ds2, AfterWrite(p2, ds2));
        Assert.Single(rb2.Character.Vault(Game.Ds2).Displaced, n => n.Id == 50960000);
    }

    [Fact]
    public void A_current_file_is_left_as_it_is()
    {
        var dsr = Character(Game.Dsr, 1, "Warrior", [new(ItemCategory.Goods, 117, 1), new(ItemCategory.Goods, 1000, 3)]);
        var ch = M.Import(dsr, Game.Dsr, "Warrior");
        ch.FormatVersion = ItemCatalogUpgrade.LauncherFileVersion;
        var copy = ch.Clone();
        var res = C.UpgradeLauncherFile(copy);
        Assert.False(res.Changed, string.Join("; ", res.Notes));
        Assert.Empty(res.Notes);
        Assert.Equal(ch.ToJson(), copy.ToJson());
        // A newer file is not downgraded.
        copy.FormatVersion = 3;
        C.UpgradeLauncherFile(copy);
        Assert.Equal(3, copy.FormatVersion);
    }
}
