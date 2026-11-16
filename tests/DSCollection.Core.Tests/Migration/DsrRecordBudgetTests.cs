using DSCollection.Core.Migration;
using DSCollection.Core.Model;
using static DSCollection.Core.Tests.Migration.TestData;

namespace DSCollection.Core.Tests.Migration;

/// <summary>
/// DSR's inventory array has 2048 records (Michael's MASTER, 2026-11-16: ~1900 items with GearPort ports, and the DSR
/// writer refused "the inventory array (2048 records) is full"). A plan that does not fit keeps its most needed items and
/// leaves the rest in the DSR vault, which read-back keeps on the master. Synthetic characters only.
/// </summary>
public class DsrRecordBudgetTests
{
    const int LongSword = 2010000, KnightHelmDs3 = 19500000, Firebomb = 292;

    static (LauncherCharacter Ch, GameCharacter Ds3) Hoarder(int swords, int helms)
    {
        var inv = new List<InventoryItem>();
        for (int i = 0; i < swords; i++) inv.Add(new(ItemCategory.Weapon, LongSword, 1));
        for (int i = 0; i < helms; i++) inv.Add(new(ItemCategory.Armor, KnightHelmDs3, 1));
        inv.Add(new(ItemCategory.Goods, Firebomb, 10));
        var ds3 = Character(Game.Ds3, 0, "Knight", inv);
        return (M.Import(ds3, Game.Ds3, "Knight"), ds3);
    }

    [Fact]
    public void A_character_that_fits_is_written_whole()
    {
        var (ch, _) = Hoarder(20, 20);
        var (p, r) = M.Plan(ch, Game.Dsr, 1, Character(Game.Dsr, 1, "Warrior", []), new MigrationOptions { TargetClass = "Warrior" });
        Assert.True(r.Ok, string.Join("; ", r.Problems));
        Assert.DoesNotContain(r.Lossy, l => l.Kind == "room");
        Assert.Equal(20, p.Items!.Count(i => i.Category == ItemCategory.Weapon));
        Assert.Equal(20, p.Items!.Count(i => i.Category == ItemCategory.Armor));
    }

    [Fact]
    public void Overflow_keeps_equipped_and_consumables_first_then_shares_the_rest_by_category()
    {
        var (ch, _) = Hoarder(1200, 1200);
        // The very last sword is equipped: it would be the first to go by plan order.
        int lastSword = ch.Inventory.Last(e => e.Native.Id == LongSword).Uid;
        ch.Loadout.RightHand[0] = lastSword;
        var dsr = Character(Game.Dsr, 1, "Warrior", []);
        var (p, r) = M.Plan(ch, Game.Dsr, 1, dsr, new MigrationOptions { TargetClass = "Warrior" });
        Assert.True(r.Ok, string.Join("; ", r.Problems));
        Assert.True(p.Items!.Count <= Migrator.DsrRecordBudget, $"{p.Items.Count} records planned");
        Assert.Contains(r.Lossy, l => l.Kind == "room" && l.Detail.Contains("kept in the vault"));
        // consumables (rank 4) before cross-game gear (rank 5)
        Assert.Contains(p.Items!, i => i.Category == ItemCategory.Goods && i.Quantity == 10);
        // round-robin: weapons and armour each keep about half of the room
        int w = p.Items!.Count(i => i.Category == ItemCategory.Weapon), a = p.Items!.Count(i => i.Category == ItemCategory.Armor);
        Assert.True(Math.Abs(w - a) <= 2, $"weapons {w}, armour {a}");
        // the equipped sword is written (and equipped), not vaulted
        var held = r.Committed!.Vault(Game.Dsr).Held;
        Assert.DoesNotContain(held, v => v.Uid == lastSword);
        Assert.Contains(r.Committed.Links[Game.Dsr].WrittenItems, x => x.Uid == lastSword);
        Assert.NotNull(p.Equipped!.RightHand[0]);
        // every entry is either written or held: nothing lost
        var writtenUids = r.Committed.Links[Game.Dsr].WrittenItems.Select(x => x.Uid).ToHashSet();
        Assert.All(ch.Inventory, e => Assert.True(writtenUids.Contains(e.Uid) || held.Any(v => v.Uid == e.Uid), $"uid {e.Uid} neither written nor held"));
        Assert.Equal(ch.Inventory.Count - writtenUids.Count, held.Count(v => v.Reason.Contains("inventory holds")));
    }

    [Fact]
    public void Read_back_of_a_trimmed_write_keeps_the_vaulted_items_on_the_master()
    {
        var (ch, _) = Hoarder(1100, 1100);
        int before = ch.Inventory.Count;
        var dsr = Character(Game.Dsr, 1, "Warrior", []);
        var (p, r) = M.Plan(ch, Game.Dsr, 1, dsr, new MigrationOptions { TargetClass = "Warrior" });
        Assert.True(r.Ok, string.Join("; ", r.Problems));
        var rb = M.ReadBackDetailed(r.Committed!, Game.Dsr, AfterWrite(p, dsr));
        Assert.False(rb.Changed, string.Join("; ", rb.Notes));
        Assert.Equal(before, rb.Character.Inventory.Count);
        Assert.NotEmpty(rb.Character.Vault(Game.Dsr).Held);
    }
}
