using DSCollection.Core.Migration;
using DSCollection.Core.Model;
using static DSCollection.Core.Tests.Migration.TestData;

namespace DSCollection.Core.Tests.Migration;

/// <summary>The shared Bottomless Box (SharedBox): boxed entries ride on the master and stay out of every held inventory.</summary>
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
        Assert.DoesNotContain(ds3.Items!, p => p.CanonicalKey == "long-sword");
        Assert.DoesNotContain(r3.Vaulted, v => v.Uid == uid);
        Assert.Contains(r3.Notes, n => n.Contains("Bottomless Box"));
        Assert.DoesNotContain(r3.Committed!.Links[Game.Ds3].WrittenItems, w => w.Uid == uid);

        var (dsr, rr) = M.Plan(ch, Game.Dsr, 2, DsrWarrior(), new MigrationOptions { TargetClass = "Warrior" });
        Assert.True(rr.Ok, string.Join("; ", rr.Problems));
        Assert.DoesNotContain(dsr.Items!, p => p.CanonicalKey == "long-sword");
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
        // Then the write leaves it out of the slot, and the next read-back neither loses nor doubles it.
        var (plan, rep) = M.Plan(back, Game.Ds3, 0, slot);
        Assert.True(rep.Ok, string.Join("; ", rep.Problems));
        var after = AfterWrite(plan, slot);
        Assert.DoesNotContain(after.Inventory, i => i.Id == 2010003);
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
        Assert.Equal(100, plan.Items!.Single(p => p.CanonicalKey == "upgrade.t1").Quantity);
        // Using 10 in game takes them from the bag's stack, not the box.
        var after = AfterWrite(plan, slot);
        after = after with { Inventory = after.Inventory.Select(i => i.Id == 1000 && i.Category == ItemCategory.Goods ? i with { Quantity = 90 } : i).ToList() };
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
        Assert.DoesNotContain(after.Inventory, i => i.Id == 1000 && i.Category == ItemCategory.Goods);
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
