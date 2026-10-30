using DSCollection.Core.Migration;
using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Inventory;
using DSCollection.Launcher.Model.Items;

namespace DSCollection.Launcher.Model.Tests;

public class RequirementsTests
{
    static GameCharacter Character(Game game, IReadOnlyList<KeyValuePair<string, int>> stats, Loadout? equipped = null, params InventoryItem[] items) => new()
    {
        Game = game, Slot = 0, Name = "Test", SoulLevel = 10, Stats = stats, Inventory = items, Equipped = equipped,
    };

    static KeyValuePair<string, int> S(string k, int v) => new(k, v);

    static ItemDetails Weapon(params (string, int)[] reqs) => new(1, ItemCategory.Weapon, "Sword", 0, 3, [], reqs, [], null, null);

    [Fact]
    public void Short_strength_is_one_unmet_row_with_a_summary()
    {
        var ds3 = Character(Game.Ds3, [S("STR", 13), S("DEX", 20), S("INT", 9), S("FTH", 9), S("LCK", 7)]);
        var check = Requirements.Check(Game.Ds3, Weapon(("STR", 16), ("DEX", 10)), ds3);

        Assert.False(check.Met);
        Assert.Equal(new RequirementRow("STR", 16, 13), check.Row("STR"));
        Assert.True(check.Row("DEX")!.Met);
        Assert.Equal("Needs 3 more STR", check.Summary);
    }

    [Fact]
    public void Each_game_checks_against_its_own_stats_and_luck_only_where_the_save_has_it()
    {
        var item = Weapon(("STR", 10), ("LCK", 12));
        var dsr = Character(Game.Dsr, [S("STR", 12), S("DEX", 10)]);
        var ds3 = Character(Game.Ds3, [S("STR", 12), S("LCK", 7)]);

        Assert.True(Requirements.Check(Game.Dsr, item, dsr).Met); // DS1 has no luck: not guessed
        var three = Requirements.Check(Game.Ds3, item, ds3);
        Assert.False(three.Met);
        Assert.Equal("Needs 5 more LCK", three.Summary);
        Assert.Equal(["STR", "DEX", "INT", "FTH", "LCK"], Requirements.Columns(Game.Ds3));
        Assert.Equal(["STR", "DEX", "INT", "FTH"], Requirements.Columns(Game.Ds2));
    }

    [Fact]
    public void Rings_unknown_stats_and_missing_details_are_never_marked()
    {
        var ring = new ItemDetails(1, ItemCategory.Ring, "Ring", 0, 0.5, [], [], [], null, null);
        var ch = Character(Game.Ds3, [S("STR", 1)]);
        Assert.True(Requirements.Check(Game.Ds3, ring, ch).Met);
        Assert.True(Requirements.Check(Game.Ds3, null, ch).Met);
        Assert.True(Requirements.Check(Game.Ds3, Weapon(("STR", 40)), null).Met);
        Assert.Null(Requirements.Check(Game.Ds3, ring, ch).Summary);
    }

    [Fact]
    public void Several_shortfalls_and_a_spell_needing_more_slots_than_attuned()
    {
        var spell = new ItemDetails(1, ItemCategory.Spell, "Spell", 0, 0, [new("Spell", "Slots", 2)], [("INT", 20), ("FTH", 12)], [], null, null);
        // DSR: 10 attunement gives one slot.
        var dsr = Character(Game.Dsr, [S("ATN", 10), S("INT", 15), S("FTH", 10)]);
        var check = Requirements.Check(Game.Dsr, spell, dsr);
        Assert.False(check.Met);
        Assert.Equal("Needs 5 more INT, 2 more FTH, 2 attunement slots (you have 1)", check.Summary);
    }

    // ------------------------------------------------------------ equip from the Inventory

    static readonly EquipmentRules Rules = new();

    static Loadout Wearing(int? r1 = null, int? ring1 = null) =>
        new([r1, null, null], [null, null, null], null, null, null, null, [ring1, null, null, null], []);

    [Fact]
    public void The_draft_copy_is_the_entry_at_the_same_position_and_the_picker_starts_on_the_first_empty_slot()
    {
        InventoryItem dagger = new(ItemCategory.Weapon, 100000, 1, Name: "Dagger"), dagger2 = new(ItemCategory.Weapon, 100000, 1, Name: "Dagger");
        var ch = Character(Game.Ds3, [], Wearing(r1: 100000), dagger, dagger2);
        var draft = new LoadoutDraft(ch, Rules);
        var inv = OwnedItems.From(Game.Ds3, ch, null, null, Rules);

        // Two equal daggers: the second listed entry is the second held copy, not the equipped one.
        var copy = InventoryEquip.DraftCopy(draft, ch, inv.Items[1])!;
        Assert.Same(ch.Inventory[1], copy);
        var slots = InventoryEquip.SlotsFor(draft, copy, Rules);
        Assert.Equal(6, slots.Count); // R1-R3, L1-L3
        Assert.Equal(new EquipSlot(SlotKind.RightHand, 1), InventoryEquip.DefaultSlot(draft, copy, slots));
        // Already equipped: the picker starts where it is.
        Assert.Equal(new EquipSlot(SlotKind.RightHand, 0), InventoryEquip.DefaultSlot(draft, ch.Inventory[0], slots));

        Assert.True(draft.Equip(new EquipSlot(SlotKind.LeftHand, 0), copy));
        Assert.Equal([100000], draft.ToLoadout().LeftHand.Take(1).Select(i => i!.Value));
    }

    [Fact]
    public void A_ds1_copy_equips_through_the_same_item_held_in_ds3()
    {
        var catalog = new ItemCatalog(
        [
            new CatalogItem
            {
                Key = "w.longsword", Category = CatalogCategory.Weapon, Name = "Longsword",
                Dsr = new GameMapping(201000, MappingSource.Native, [], null, ""), Ds3 = new GameMapping(2000000, MappingSource.NameMatch, [], null, ""),
            },
        ]);
        var dsr = OwnedItems.From(Game.Dsr, Character(Game.Dsr, [], null, new InventoryItem(ItemCategory.Weapon, 201000, 1)), null, catalog, Rules);
        var ds3 = OwnedItems.From(Game.Ds3, Character(Game.Ds3, [], null,
            new InventoryItem(ItemCategory.Weapon, 2000000, 1), new InventoryItem(ItemCategory.Weapon, 2000003, 1, Upgrade: 3)), null, catalog, Rules);

        var match = InventoryEquip.Ds3Counterpart(dsr.Items[0], ds3.Items);
        Assert.NotNull(match);
        Assert.Equal(3, match!.Item.Upgrade);
        Assert.Null(InventoryEquip.Ds3Counterpart(ds3.Items[0], ds3.Items)); // a DS3 entry equips itself
    }
}
