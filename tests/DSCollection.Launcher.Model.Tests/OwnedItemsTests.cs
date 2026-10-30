using DSCollection.Core.Migration;
using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Inventory;

namespace DSCollection.Launcher.Model.Tests;

public class OwnedItemsTests
{
    static GameMapping Native(int id) => new(id, MappingSource.Native, [], null, "");

    // A DS3 shield, and a DS2 chest piece that DS3 has only as a Bonfire Collection row.
    static readonly ItemCatalog Catalog = new(
    [
        new CatalogItem { Key = "w.grass-crest", Category = CatalogCategory.Shield, Name = "Grass Crest Shield", Ds3 = Native(1450000) },
        new CatalogItem
        {
            Key = "a.elite-knight-armor-ds2", Category = CatalogCategory.Armor, Subtype = "chest", Name = "Elite Knight Armor",
            Ds2 = Native(11060101), Ds3Mod = new GameMapping(120002000, MappingSource.ModBonfire, [], null, ""),
        },
    ]);

    static GameCharacter Character(Game game, Loadout? equipped = null, params InventoryItem[] items) => new()
    {
        Game = game, Slot = 0, Name = "Test", SoulLevel = 10, Stats = [], Inventory = items, Equipped = equipped,
    };

    static Loadout Wearing(int? rightHand = null, int? chest = null) =>
        new([rightHand, null, null], [null, null, null], null, chest, null, null, [null, null, null, null], []);

    [Fact]
    public void A_mod_row_comes_from_the_game_the_item_is_native_to()
    {
        var inv = OwnedItems.From(Game.Ds3, Character(Game.Ds3, null,
            new(ItemCategory.Armor, 120002000, 1),
            new(ItemCategory.Weapon, 1450000, 1, Upgrade: 3, Name: "Grass Crest Shield")), null, Catalog);

        var armor = inv.Items[0];
        Assert.Equal(Game.Ds2, armor.Origin);
        Assert.True(armor.Ported);
        Assert.Equal(OwnedCategory.Chest, armor.Category);
        Assert.Equal("Elite Knight Armor", armor.Name);  // the reader gave no name: the catalog's

        var shield = inv.Items[1];
        Assert.Equal(Game.Ds3, shield.Origin);
        Assert.False(shield.Ported);
        Assert.Equal(OwnedCategory.Shields, shield.Category);
        Assert.Equal("Grass Crest Shield +3", OwnedItems.DisplayName(shield));
        Assert.Equal("+3", OwnedItems.Corner(shield));
    }

    [Fact]
    public void Each_equipped_id_marks_one_held_copy_and_never_a_stored_one()
    {
        var inv = OwnedItems.From(Game.Ds3, Character(Game.Ds3, Wearing(rightHand: 2000000),
            new(ItemCategory.Weapon, 2000000, 1, InStorage: true, Name: "Longsword"),
            new(ItemCategory.Weapon, 2000000, 1, Name: "Longsword"),
            new(ItemCategory.Weapon, 2000000, 1, Name: "Longsword")), null, null);

        Assert.Equal([false, true, false], inv.Items.Select(i => i.Equipped));
    }

    [Fact]
    public void Gestures_are_left_out_in_every_game_and_every_count()
    {
        var catalog = new ItemCatalog(
        [
            new CatalogItem { Key = "point-gesture", Category = CatalogCategory.Goods, Subtype = "gesture", Name = "\"Point\" Gesture", Ds2 = Native(63000000) },
            new CatalogItem { Key = "estus", Category = CatalogCategory.Goods, Subtype = "estus", Name = "Estus Flask", Ds2 = Native(60010000) },
        ]);
        var ds2 = OwnedItems.From(Game.Ds2, Character(Game.Ds2, null,
            new(ItemCategory.Other, 63000000, 1),               // in the catalog
            new(ItemCategory.Other, 63013000, 1),               // not in it: DS2's gesture range
            new(ItemCategory.Goods, 60010000, 1)), null, catalog);
        var dsr = OwnedItems.From(Game.Dsr, Character(Game.Dsr, null,
            new(ItemCategory.Goods, 9003, 1), new(ItemCategory.Goods, 201, 1, Name: "Estus Flask")), null, null);
        var ds3 = OwnedItems.From(Game.Ds3, Character(Game.Ds3, null,
            new(ItemCategory.Goods, 9035, 1), new(ItemCategory.Weapon, 9000, 1, Name: "A weapon row, not a gesture")), null, null);

        Assert.Equal([60010000], ds2.Items.Select(i => i.Item.Id));
        Assert.Equal([201], dsr.Items.Select(i => i.Item.Id));
        Assert.Equal([9000], ds3.Items.Select(i => i.Item.Id));
        var counts = OwnedItems.Counts(ds2.Items.Concat(dsr.Items).Concat(ds3.Items));
        Assert.False(counts.ContainsKey(OwnedCategory.Other));
        Assert.Equal(2, counts[OwnedCategory.Consumables]);
    }

    [Fact]
    public void A_game_without_a_character_says_why()
    {
        var inv = OwnedItems.From(Game.Ds2, null, "No DS2 save found", Catalog);
        Assert.Empty(inv.Items);
        Assert.Equal("No DS2 save found", inv.Unavailable);
        Assert.NotNull(OwnedItems.From(Game.Dsr, null, null, null).Unavailable);
    }

    [Fact]
    public void Unknown_items_fall_back_to_the_readers_category()
    {
        var rules = new EquipmentRules();
        var items = new[]
        {
            OwnedItems.Classify(Game.Dsr, new(ItemCategory.Armor, 13000, 1), 0, false, null, rules),     // Catarina Leggings
            OwnedItems.Classify(Game.Ds2, new(ItemCategory.Armor, 11060100, 1), 1, false, null, rules),  // Elite Knight Helm
            OwnedItems.Classify(Game.Ds3, new(ItemCategory.Goods, 380, 5), 2, false, null, rules),
            OwnedItems.Classify(Game.Ds3, new(ItemCategory.Spell, 1000, 1), 3, false, null, rules),
        };
        Assert.Equal([OwnedCategory.Legs, OwnedCategory.Head, OwnedCategory.Consumables, OwnedCategory.Spells], items.Select(i => i.Category));
        Assert.Equal("#380", items[2].Name);
        Assert.Equal("5", OwnedItems.Corner(items[2]));
    }

    [Fact]
    public void Standard_categories_map_to_the_rail()
    {
        StandardInfo Std(string category) => new(category, StandardRule.Same, null, "", "", "", "", []);
        CatalogItem Goods(string category) => new() { Key = category, Category = CatalogCategory.Goods, Name = category, Standard = Std(category) };
        Assert.Equal(OwnedCategory.Upgrades, OwnedItems.CategoryOf(Goods("upgrade")));
        Assert.Equal(OwnedCategory.KeyItems, OwnedItems.CategoryOf(Goods("key")));
        Assert.Equal(OwnedCategory.Rings, OwnedItems.CategoryOf(Goods("ring")));
        Assert.Equal(OwnedCategory.Ammo, OwnedItems.CategoryOf(Goods("ammo")));
        Assert.Equal(OwnedCategory.Consumables, OwnedItems.CategoryOf(Goods("heal")));
    }

    [Fact]
    public void Filter_sort_and_count_across_games()
    {
        var all = new[]
        {
            OwnedItems.Classify(Game.Ds3, new(ItemCategory.Weapon, 1, 1, Name: "Zweihander"), 0, true, null),
            OwnedItems.Classify(Game.Ds3, new(ItemCategory.Goods, 2, 7, Name: "Ember"), 1, false, null),
            OwnedItems.Classify(Game.Ds2, new(ItemCategory.Weapon, 3, 1, Name: "Broadsword"), 0, false, null),
            OwnedItems.Classify(Game.Dsr, new(ItemCategory.Weapon, 4, 1, Name: "Balder Side Sword"), 5, false, null),
        };

        Assert.Equal(["Balder Side Sword", "Broadsword", "Zweihander"],
            OwnedItems.Sort(OwnedItems.Filter(all, OwnedCategory.Weapons, null, null), OwnedSort.Name).Select(i => i.Name));
        Assert.Equal(["Zweihander"], OwnedItems.Filter(all, null, new HashSet<Game> { Game.Ds3 }, "zwei").Select(i => i.Name));
        Assert.Equal("Ember", OwnedItems.Sort(all, OwnedSort.Quantity).First().Name);
        Assert.Equal("Balder Side Sword", OwnedItems.Sort(all, OwnedSort.Acquired).First().Name);
        Assert.Equal(["Balder Side Sword", "Broadsword"], OwnedItems.Sort(all, OwnedSort.Game).Take(2).Select(i => i.Name));

        var counts = OwnedItems.Counts(all);
        Assert.Equal(3, counts[OwnedCategory.Weapons]);
        Assert.Equal(1, counts[OwnedCategory.Consumables]);

        Assert.True(OwnedItems.Equippable(all[0]));
        Assert.False(OwnedItems.Equippable(all[1]));  // goods
        Assert.False(OwnedItems.Equippable(all[2]));  // held in DS2: the one character is DS3's
    }
}
