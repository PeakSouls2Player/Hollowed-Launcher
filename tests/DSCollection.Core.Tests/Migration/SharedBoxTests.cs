using DSCollection.Core.Migration;
using DSCollection.Core.Model;
using static DSCollection.Core.Tests.Migration.TestData;

namespace DSCollection.Core.Tests.Migration;

/// <summary>The shared Bottomless Box (SharedBox): boxed entries ride on the master, stay out of every held inventory and
/// are written into each game's own box.</summary>
public class SharedBoxTests
{
    static readonly InventoryItem LongSword = new(ItemCategory.Weapon, 2010003, 1, 3, null, "Long Sword");
    static readonly InventoryItem LifeRing = new(ItemCategory.Ring, 20000, 1);
    static readonly InventoryItem Shards = new(ItemCategory.Goods, 1000, 150);
    static readonly InventoryItem Estus = new(ItemCategory.Goods, 151, 3);

    static GameCharacter Ds3Knight() => Character(Game.Ds3, 0, "Knight", [LongSword, LifeRing, Shards, Estus],
        new Loadout([2010003, null, null], [null, null, null], null, null, null, null, [20000, null, null, null], []));

    static GameCharacter DsrWarrior() => Character(Game.Dsr, 2, "Warrior", [new InventoryItem(ItemCategory.Goods, 201, 5)],
        new Loadout([null, null], [null, null], null, null, null, null, [null, null], []));

    /// <summary>The master imported from the Knight and written back into its slot once (so the DS3 link has a snapshot).</summary>
    static (LauncherCharacter Master, GameCharacter Slot) Synced()
    {
        var ch = M.Import(Ds3Knight(), Game.Ds3, "Knight");
        var (plan, rep) = M.Plan(ch, Game.Ds3, 0, Ds3Knight());
        Assert.True(rep.Ok, string.Join("; ", rep.Problems));
        return (rep.Committed!, AfterWrite(plan, Ds3Knight()));
    }

    static LauncherItem Sword(LauncherCharacter ch) => ch.Inventory.Single(i => i.Key == "long-sword");
    static IEnumerable<LauncherItem> ShardEntries(LauncherCharacter ch) => ch.Inventory.Where(i => i.Key == "upgrade.t1");

    [Fact]
    public void A_boxed_item_comes_off_the_loadout_and_out_of_every_held_inventory()
    {
        var (ch, slot) = Synced();
        int uid = Sword(ch).Uid;
        Assert.Equal(uid, ch.Loadout.RightHand[0]);
        Assert.True(SharedBox.Deposit(ch, uid).Ok);
        Assert.True(Sword(ch).InBox);
        Assert.Null(ch.Loadout.RightHand[0]);
        Assert.Single(SharedBox.Contents(ch));

        var (ds3, r3) = M.Plan(ch, Game.Ds3, 0, slot);
        Assert.True(r3.Ok, string.Join("; ", r3.Problems));
        Assert.True(ds3.ReplaceStorage);
        Assert.Single(ds3.Items!, p => p.CanonicalKey == "long-sword" && p.InStorage);    // in DS3's own box, not the bag
        Assert.DoesNotContain(ds3.Items!, p => p.CanonicalKey == "long-sword" && !p.InStorage);
        Assert.DoesNotContain(r3.Vaulted, v => v.Uid == uid);
        Assert.Contains(r3.Committed!.Links[Game.Ds3].WrittenItems, w => w.Uid == uid && w.InBox);
        Assert.Null(ds3.Equipped!.RightHand[0]);

        var (dsr, rr) = M.Plan(ch, Game.Dsr, 2, DsrWarrior(), new MigrationOptions { TargetClass = "Warrior" });
        Assert.True(rr.Ok, string.Join("; ", rr.Problems));
        Assert.Single(dsr.Items!, p => p.CanonicalKey == "long-sword" && p.InStorage);
        Assert.True(rr.Committed!.Item(uid)!.InBox);
    }

    [Fact]
    public void The_read_back_before_the_next_write_keeps_a_boxed_item_that_the_slot_still_holds()
    {
        var (ch, slot) = Synced();
        int uid = Sword(ch).Uid;
        SharedBox.Deposit(ch, uid);
        // The launch reads the played slot back first: the sword is still in its bag and still equipped there.
        var rb = M.ReadBackDetailed(ch, Game.Ds3, slot);
        Assert.Empty(rb.Problems);
        var back = rb.Character;
        Assert.True(back.Item(uid)!.InBox);
        Assert.Null(back.Loadout.RightHand[0]);            // the box move is newer than the slot's loadout
        Assert.Equal(ch.Revision, back.Revision);           // nothing changed in the game
        // Then the write moves it into DS3's own box, and the next read-back neither loses nor doubles it.
        var (plan, rep) = M.Plan(back, Game.Ds3, 0, slot);
        Assert.True(rep.Ok, string.Join("; ", rep.Problems));
        var after = AfterWrite(plan, slot);
        Assert.DoesNotContain(after.Inventory, i => i.Id == 2010003 && !i.InStorage);
        Assert.Single(after.Inventory, i => i.Id == 2010003 && i.InStorage);
        var rb2 = M.ReadBackDetailed(rep.Committed!, Game.Ds3, after);
        Assert.Empty(rb2.Problems);
        Assert.False(rb2.Changed);
        Assert.Single(rb2.Character.Inventory, i => i.Key == "long-sword" && i.InBox);
    }

    [Fact]
    public void Taken_out_it_is_written_again_and_can_be_equipped()
    {
        var (ch, slot) = Synced();
        int uid = Sword(ch).Uid;
        SharedBox.Deposit(ch, uid);
        var (plan, rep) = M.Plan(ch, Game.Ds3, 0, slot);
        var after = AfterWrite(plan, slot);
        var m = rep.Committed!;
        Assert.True(SharedBox.Withdraw(m, uid).Ok);
        Assert.False(m.Item(uid)!.InBox);
        Assert.Null(m.Item(uid)!.BoxedUtc);
        var rb = M.ReadBackDetailed(m, Game.Ds3, after);
        Assert.False(rb.Character.Item(uid)!.InBox);
        var (plan2, rep2) = M.Plan(rb.Character, Game.Dsr, 2, DsrWarrior(), new MigrationOptions { TargetClass = "Warrior" });
        Assert.True(rep2.Ok, string.Join("; ", rep2.Problems));
        Assert.Contains(plan2.Items!, p => p.CanonicalKey == "long-sword");
    }

    [Fact]
    public void Part_of_a_stack_goes_in_and_the_read_back_sees_the_slot_unchanged()
    {
        var (ch, slot) = Synced();
        var shards = ShardEntries(ch).Single();
        Assert.Equal(150, shards.Quantity);
        var move = SharedBox.Deposit(ch, shards.Uid, 50);
        Assert.True(move.Ok, move.Message);
        Assert.NotEqual(shards.Uid, move.Uid);
        Assert.Equal([100, 50], ShardEntries(ch).Select(e => e.Quantity).ToArray());
        Assert.Equal([false, true], ShardEntries(ch).Select(e => e.InBox).ToArray());

        // The slot still holds 150: the read-back keeps 100 in the bag and 50 in the box, and calls it no change.
        var rb = M.ReadBackDetailed(ch, Game.Ds3, slot);
        Assert.Empty(rb.Problems);
        Assert.False(rb.Changed);
        Assert.Equal([100, 50], ShardEntries(rb.Character).Select(e => e.Quantity).ToArray());

        var (plan, rep) = M.Plan(rb.Character, Game.Ds3, 0, slot);
        Assert.Equal(100, plan.Items!.Single(p => p.CanonicalKey == "upgrade.t1" && !p.InStorage).Quantity);
        Assert.Equal(50, plan.Items!.Single(p => p.CanonicalKey == "upgrade.t1" && p.InStorage).Quantity);
        // Using 10 in game takes them from the bag's stack, not the box.
        var after = AfterWrite(plan, slot);
        after = after with { Inventory = after.Inventory.Select(i => i.Id == 1000 && i.Category == ItemCategory.Goods && !i.InStorage ? i with { Quantity = 90 } : i).ToList() };
        var rb2 = M.ReadBackDetailed(rep.Committed!, Game.Ds3, after);
        Assert.Equal([90, 50], ShardEntries(rb2.Character).Select(e => e.Quantity).ToArray());
    }

    [Fact]
    public void A_pickup_of_a_boxed_item_goes_to_the_bag_not_the_box()
    {
        var (ch, slot) = Synced();
        var shards = ShardEntries(ch).Single();
        SharedBox.Deposit(ch, shards.Uid);
        var (plan, rep) = M.Plan(ch, Game.Ds3, 0, slot);
        var after = AfterWrite(plan, slot);
        Assert.DoesNotContain(after.Inventory, i => i.Id == 1000 && i.Category == ItemCategory.Goods && !i.InStorage);
        after = after with { Inventory = [.. after.Inventory, new InventoryItem(ItemCategory.Goods, 1000, 2)] };
        var rb = M.ReadBackDetailed(rep.Committed!, Game.Ds3, after);
        Assert.Equal([(150, true), (2, false)], ShardEntries(rb.Character).Select(e => (e.Quantity, e.InBox)).ToArray());
    }

    [Fact]
    public void Worn_in_game_after_the_slot_was_written_from_the_box_the_game_wins()
    {
        // Native-box games only (the item was in the slot's own box and taken out there); simulated by an old box time.
        var (ch, slot) = Synced();
        int uid = Sword(ch).Uid;
        SharedBox.Deposit(ch, uid, now: DateTimeOffset.UtcNow.AddDays(-1));
        var rb = M.ReadBackDetailed(ch, Game.Ds3, slot);
        Assert.False(rb.Character.Item(uid)!.InBox);
        Assert.Equal(uid, rb.Character.Loadout.RightHand[0]);
    }

    [Fact]
    public void Moves_are_checked()
    {
        var (ch, _) = Synced();
        int uid = Sword(ch).Uid;
        Assert.False(SharedBox.Withdraw(ch, uid).Ok);
        Assert.False(SharedBox.Deposit(ch, 9999).Ok);
        Assert.False(SharedBox.Deposit(ch, ShardEntries(ch).Single().Uid, 151).Ok);
        Assert.True(SharedBox.Deposit(ch, uid).Ok);
        Assert.False(SharedBox.Deposit(ch, uid).Ok);
        ch.Loadout.RightHand[0] = uid;
        Assert.Throws<InvalidDataException>(ch.Validate);
    }

    [Fact]
    public void The_box_flag_survives_the_file_and_older_files_read_as_not_boxed()
    {
        var (ch, slot) = Synced();
        SharedBox.Deposit(ch, Sword(ch).Uid);
        string json = ch.ToJson();
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(json, "\"inBox\": true"));
        Assert.DoesNotContain("\"inBox\": false", json);
        var back = LauncherCharacter.FromJson(json);
        Assert.True(Sword(back).InBox);
        Assert.NotNull(Sword(back).BoxedUtc);
        var old = LauncherCharacter.FromJson(json.Replace("\"inBox\": true,", "").Replace("\"inBox\": true", ""));
        Assert.Empty(SharedBox.Contents(old));
    }

    [Fact]
    public void A_view_of_the_save_can_tell_which_records_went_in_the_box()
    {
        var (ch, slot) = Synced();
        var shards = ShardEntries(ch).Single();
        SharedBox.Deposit(ch, shards.Uid, 40);
        SharedBox.Deposit(ch, Sword(ch).Uid);
        var still = SharedBox.StillInSlot(ch, Game.Ds3);
        Assert.Contains(still, s => s.Category == ItemCategory.Goods && s.Id == 1000 && s.Count == 40);
        Assert.Contains(still, s => s.Category == ItemCategory.Weapon && s.Id == 2010003 && s.Upgrade == 3 && s.Count == 1);
        var taken = new HashSet<int>();
        Assert.Null(SharedBox.UidOf(ch, Game.Ds3, slot.Inventory.Single(i => i.Id == 2010003), taken));   // boxed: not a bag item any more
    }
}

/// <summary>Each game's own storage box is the shared box there: what the player moves in game moves the shared box.</summary>
public class NativeBoxMigrationTests
{
    static readonly InventoryItem LongSword = new(ItemCategory.Weapon, 2010003, 1, 3, null, "Long Sword");
    static readonly InventoryItem Shards = new(ItemCategory.Goods, 1000, 150);

    static GameCharacter Ds3Knight(params InventoryItem[] box) => Character(Game.Ds3, 0, "Knight", [LongSword, Shards, .. box],
        new Loadout([null, null, null], [null, null, null], null, null, null, null, [null, null, null, null], []));

    static (LauncherCharacter Master, GameCharacter Slot) Synced()
    {
        var ch = M.Import(Ds3Knight(), Game.Ds3, "Knight");
        var (plan, rep) = M.Plan(ch, Game.Ds3, 0, Ds3Knight());
        Assert.True(rep.Ok, string.Join("; ", rep.Problems));
        return (rep.Committed!, AfterWrite(plan, Ds3Knight()));
    }

    static GameCharacter Moved(GameCharacter slot, Func<InventoryItem, IEnumerable<InventoryItem>> f) =>
        slot with { Inventory = slot.Inventory.SelectMany(f).ToList() };

    [Fact]
    public void Put_in_the_games_own_box_in_game_it_is_in_the_shared_box()
    {
        var (ch, slot) = Synced();
        // In game: the sword and 30 shards go in DS3's storage box.
        var after = Moved(slot, i => i.Id == 2010003 ? [i with { InStorage = true }]
            : i.Id == 1000 ? [i with { Quantity = 120 }, i with { Quantity = 30, InStorage = true }] : [i]);
        var rb = M.ReadBackDetailed(ch, Game.Ds3, after);
        Assert.Empty(rb.Problems);
        var m = rb.Character;
        Assert.True(m.Inventory.Single(i => i.Key == "long-sword").InBox);
        Assert.Equal([(120, false), (30, true)], m.Inventory.Where(i => i.Key == "upgrade.t1").OrderBy(i => i.InBox).Select(i => (i.Quantity, i.InBox)).ToArray());
        Assert.Equal(2, SharedBox.Contents(m).Count);

        // DSR's box gets them; and DS3, written again, keeps them in its box (the next read-back changes nothing).
        var (dsr, rr) = M.Plan(m, Game.Dsr, 2, Character(Game.Dsr, 2, "Warrior", [], new Loadout([null, null], [null, null], null, null, null, null, [null, null], [])),
            new MigrationOptions { TargetClass = "Warrior" });
        Assert.True(rr.Ok, string.Join("; ", rr.Problems));
        Assert.Contains(dsr.Items!, p => p.CanonicalKey == "long-sword" && p.InStorage);
        var (ds3, r3) = M.Plan(m, Game.Ds3, 0, after);
        Assert.True(r3.Ok, string.Join("; ", r3.Problems));
        var again = AfterWrite(ds3, after);
        var rb2 = M.ReadBackDetailed(r3.Committed!, Game.Ds3, again);
        Assert.Empty(rb2.Problems);
        Assert.False(rb2.Changed);
        Assert.Equal(m.Inventory.Sum(i => i.Quantity), rb2.Character.Inventory.Sum(i => i.Quantity));
    }

    [Fact]
    public void Taken_out_of_the_games_own_box_in_game_it_leaves_the_shared_box()
    {
        var (ch, slot) = Synced();
        int uid = ch.Inventory.Single(i => i.Key == "long-sword").Uid;
        Assert.True(SharedBox.Deposit(ch, uid).Ok);
        var (plan, rep) = M.Plan(ch, Game.Ds3, 0, slot);
        var written = AfterWrite(plan, slot);
        Assert.Single(written.Inventory, i => i.Id == 2010003 && i.InStorage);
        var after = Moved(written, i => i.Id == 2010003 ? [i with { InStorage = false }] : [i]);
        var rb = M.ReadBackDetailed(rep.Committed!, Game.Ds3, after);
        Assert.Empty(rb.Problems);
        Assert.False(rb.Character.Item(uid)!.InBox);
        Assert.Null(rb.Character.Item(uid)!.BoxedUtc);
    }

    [Fact]
    public void The_slots_own_box_from_before_stays_there_and_is_not_the_masters()
    {
        var own = new InventoryItem(ItemCategory.Goods, 1000, 7, InStorage: true);
        var ch = M.Import(Character(Game.Dsr, 2, "Warrior", [new InventoryItem(ItemCategory.Goods, 201, 5)],
            new Loadout([null, null], [null, null], null, null, null, null, [null, null], [])), Game.Dsr, "Warrior");
        var slot = Ds3Knight(own);
        var (plan, rep) = M.Plan(ch, Game.Ds3, 0, slot, new MigrationOptions { TargetClass = "Knight" });
        Assert.True(rep.Ok, string.Join("; ", rep.Problems));
        Assert.Single(plan.Items!, p => p.Id == 1000 && p.Quantity == 7 && p.InStorage && p.CanonicalKey != null);
        var m = rep.Committed!;
        Assert.Single(m.Vault(Game.Ds3).Storage);
        Assert.DoesNotContain(m.Inventory, i => i.Key == "upgrade.t1");
        var after = AfterWrite(plan, slot);
        var rb = M.ReadBackDetailed(m, Game.Ds3, after);
        Assert.Empty(rb.Problems);
        Assert.False(rb.Changed);
        Assert.DoesNotContain(rb.Character.Inventory, i => i.Key == "upgrade.t1");
        Assert.Single(rb.Character.Vault(Game.Ds3).Storage);
        // The player adds 3 more of the same to the box: those 3 are the master's.
        var more = Moved(after, i => i.Id == 1000 && i.InStorage ? [i with { Quantity = 10 }] : [i]);
        var rb2 = M.ReadBackDetailed(rb.Character, Game.Ds3, more);
        Assert.Equal([(3, true)], rb2.Character.Inventory.Where(i => i.Key == "upgrade.t1").Select(i => (i.Quantity, i.InBox)).ToArray());
        Assert.Equal(7, rb2.Character.Vault(Game.Ds3).Storage.Single().Quantity);
    }

    [Fact]
    public void An_imported_characters_box_is_the_shared_box()
    {
        var ch = M.Import(Ds3Knight(new InventoryItem(ItemCategory.Weapon, 2010003, 1, 5, null, InStorage: true)), Game.Ds3, "Knight");
        Assert.Equal([(3, false), (5, true)], ch.Inventory.Where(i => i.Key == "long-sword").OrderBy(i => i.InBox).Select(i => (i.Native.Level, i.InBox)).ToArray());
    }
}

public class SharedBoxRecordTests
{
    [Fact]
    public void A_save_record_goes_in_through_the_entries_it_stands_for()
    {
        var knight = Character(Game.Ds3, 0, "Knight", [new InventoryItem(ItemCategory.Weapon, 2010003, 1, 3, null), new InventoryItem(ItemCategory.Goods, 1000, 150)],
            new Loadout([2010003, null, null], [null, null, null], null, null, null, null, [null, null, null, null], []));
        var ch = M.Import(knight, Game.Ds3, "Knight");
        var (plan, rep) = M.Plan(ch, Game.Ds3, 0, knight);
        ch = rep.Committed!;
        var slot = AfterWrite(plan, knight);
        var rec = slot.Inventory.Single(i => i.Id == 1000);
        Assert.True(SharedBox.DepositRecord(ch, Game.Ds3, rec, 30).Ok);
        Assert.Equal([(120, false), (30, true)], ch.Inventory.Where(i => i.Key == "upgrade.t1").Select(i => (i.Quantity, i.InBox)).ToArray());
        Assert.True(SharedBox.DepositRecord(ch, Game.Ds3, slot.Inventory.Single(i => i.Id == 2010003)).Ok);
        Assert.True(ch.Inventory.Single(i => i.Key == "long-sword").InBox);
        Assert.False(SharedBox.DepositRecord(ch, Game.Ds3, slot.Inventory.Single(i => i.Id == 2010003)).Ok);   // its one copy is in already
        Assert.False(SharedBox.DepositRecord(ch, Game.Dsr, rec).Ok);
    }
}
