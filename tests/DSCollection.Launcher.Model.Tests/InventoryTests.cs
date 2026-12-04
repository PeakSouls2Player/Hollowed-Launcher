using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Inventory;

namespace DSCollection.Launcher.Model.Tests;

public class InventoryTests
{
    static readonly EquipmentRules Rules = new();

    [Theory]
    [InlineData(Game.Dsr, 10000, SlotKind.Head)]       // Catarina Helm
    [InlineData(Game.Dsr, 13000, SlotKind.Legs)]       // Catarina Leggings
    [InlineData(Game.Dsr, 352000, SlotKind.Hands)]     // Elite Knight Gauntlets
    [InlineData(Game.Ds2, 11060100, SlotKind.Head)]    // Elite Knight Helm
    [InlineData(Game.Ds2, 11060102, SlotKind.Hands)]   // Elite Knight Gloves
    [InlineData(Game.Ds3, 72001000, SlotKind.Chest)]   // Elite Knight Armor
    [InlineData(Game.Ds3, 21003000, SlotKind.Legs)]    // Knight Leggings
    [InlineData(Game.Ds3, 120014000, SlotKind.Chest)]   // Bonfire Collection DS2 row (Wanderer Coat), slot from ds2-armor-rows.tsv
    [InlineData(Game.Ds3, 120015000, SlotKind.Hands)]   // Wanderer Manchettes (the old examples were DS2's naked-body rows, no longer ported)
    [InlineData(Game.Ds3, 110175000, SlotKind.Head)]    // DSR's Smough's Helm ported to DS3 (gear-ports.tsv): the piece is the source row's
    [InlineData(Game.Ds3, 110176000, SlotKind.Chest)]   // Smough's Armor: thousands digit 6, a chest by its DSR row 81000
    [InlineData(Game.Ds3, 110178000, SlotKind.Legs)]    // Smough's Leggings
    [InlineData(Game.Dsr, 8500000, SlotKind.Head)]      // DS2's Pate's Helm ported to DSR
    public void Armor_slot_follows_each_games_id_scheme(Game game, int id, SlotKind expected)
    {
        Assert.True(Rules.ModArmorLoaded, "data/ref/ds2-armor-rows.tsv should be found from the test folder");
        Assert.Equal(expected, Rules.ArmorSlot(game, id));
    }

    [Fact]
    public void Every_ported_armour_piece_goes_in_its_own_slot_only()
    {
        // Every armour row GearPort ported (data/items/gear-ports.tsv), in every game: one slot, the source piece's.
        var ports = DSCollection.Core.Migration.GearPorts.All.Where(p => p.IsArmor).ToList();
        Assert.True(ports.Count > 1000, $"{ports.Count} armour ports");
        var wrong = new List<string>();
        foreach (var p in ports)
        {
            var source = Rules.ArmorSlot(p.SourceGame, p.SourceId);
            var slot = Rules.ArmorSlot(p.Game, p.Id);
            if (slot == null || slot != source) wrong.Add($"{p.Game} {p.Id} {p.Name}: {slot?.ToString() ?? "none"}, source {source?.ToString() ?? "none"}");
            var item = new InventoryItem(ItemCategory.Armor, p.Id, 1);
            int fits = new[] { SlotKind.Head, SlotKind.Chest, SlotKind.Hands, SlotKind.Legs, SlotKind.RightHand, SlotKind.LeftHand, SlotKind.Ring, SlotKind.Spell }
                .Count(k => Rules.Fits(p.Game, new EquipSlot(k, 0), item));
            if (fits != 1) wrong.Add($"{p.Game} {p.Id} {p.Name}: fits {fits} slots");
        }
        Assert.True(wrong.Count == 0, string.Join("\n", wrong.Take(40)) + $"\n({wrong.Count})");
    }

    static GameCharacter Character(Game game = Game.Ds3) => new()
    {
        Game = game,
        Slot = 0,
        Name = "Test",
        SoulLevel = 10,
        Stats = [],
        Inventory =
        [
            new(ItemCategory.Weapon, 2000000, 1, Name: "Longsword"),
            new(ItemCategory.Weapon, 2000000, 1, Name: "Longsword"),
            new(ItemCategory.Weapon, 1000000, 1, Name: "Dagger"),
            new(ItemCategory.Armor, 21000000, 1, Name: "Knight Helm"),
            new(ItemCategory.Armor, 21001000, 1, Name: "Knight Armor"),
            new(ItemCategory.Ring, 20000, 1, Name: "Life Ring"),
            new(ItemCategory.Spell, 1300000, 1, Name: "Soul Arrow"),
            new(ItemCategory.Weapon, 9999999, 1, Name: "Stored Sword", InStorage: true),
        ],
        Equipped = new Loadout([2000000, null, null], [1000000, null, null], 21000000, null, null, null, [20000, null, null, null], [1300000]),
    };

    [Fact]
    public void Draft_starts_from_the_saves_loadout()
    {
        var d = new LoadoutDraft(Character(), Rules);
        Assert.Equal("Longsword", d[new EquipSlot(SlotKind.RightHand, 0)]?.Name);
        Assert.Equal("Dagger", d[new EquipSlot(SlotKind.LeftHand, 0)]?.Name);
        Assert.Equal("Knight Helm", d[new EquipSlot(SlotKind.Head, 0)]?.Name);
        Assert.Null(d[new EquipSlot(SlotKind.Chest, 0)]);
        Assert.Equal("Life Ring", d[new EquipSlot(SlotKind.Ring, 0)]?.Name);
        Assert.Empty(d.Notes);
        Assert.DoesNotContain(d.Held, i => i.InStorage);
        Assert.Equal(3 + 3 + 4 + 4 + 4, d.Slots.Count);
    }

    [Fact]
    public void Equipping_moves_an_item_and_refuses_what_does_not_fit()
    {
        var d = new LoadoutDraft(Character(), Rules);
        var changed = new List<EquipSlot>();
        d.Changed += changed.Add;
        var r1 = new EquipSlot(SlotKind.RightHand, 0);
        var r2 = new EquipSlot(SlotKind.RightHand, 1);
        var sword = d[r1]!;

        Assert.True(d.Equip(r2, sword));
        Assert.Null(d[r1]);
        Assert.Same(sword, d[r2]);
        Assert.Equal([r1, r2], changed);

        // The second Longsword is a different item and can go in slot 1.
        var other = d.Held.First(i => i.Name == "Longsword" && !ReferenceEquals(i, sword));
        Assert.True(d.Equip(r1, other));
        Assert.Same(sword, d[r2]);

        var helm = d.Held.First(i => i.Name == "Knight Helm");
        Assert.False(d.Equip(new EquipSlot(SlotKind.Chest, 0), helm));
        Assert.False(d.Equip(r1, helm));
        Assert.Equal(["Knight Armor"], d.Candidates(new EquipSlot(SlotKind.Chest, 0)).Select(i => i.Name));
    }

    [Fact]
    public void A_draft_is_edited_only_once_the_player_changes_a_slot()
    {
        // Travel takes only an edited draft along (InventoryScreen.RequestFor): an untouched one is the save as last read.
        var d = new LoadoutDraft(Character(), Rules);
        Assert.False(d.Edited);
        d.Unequip(new EquipSlot(SlotKind.Chest, 0));   // already empty: nothing changes
        Assert.False(d.Edited);
        d.Unequip(new EquipSlot(SlotKind.Head, 0));
        Assert.True(d.Edited);
        var other = new LoadoutDraft(Character(), Rules);
        Assert.True(other.Equip(new EquipSlot(SlotKind.Chest, 0), other.Held.First(i => i.Name == "Knight Armor")));
        Assert.True(other.Edited);
    }

    [Fact]
    public void ToLoadout_gives_ids_and_packs_spells()
    {
        var d = new LoadoutDraft(Character(), Rules);
        d.Unequip(new EquipSlot(SlotKind.Spell, 0));
        d.Equip(new EquipSlot(SlotKind.Spell, 2), d.Held.First(i => i.Category == ItemCategory.Spell));
        d.Equip(new EquipSlot(SlotKind.Chest, 0), d.Held.First(i => i.Name == "Knight Armor"));
        var lo = d.ToLoadout();
        Assert.Equal([2000000, null, null], lo.RightHand);
        Assert.Equal(21001000, lo.Chest);
        Assert.Equal([1300000], lo.Spells);
        Assert.Equal(4, lo.Rings.Length);
    }

    [Fact]
    public void Dsr_has_two_hand_slots_and_two_rings()
    {
        var c = Character(Game.Dsr) with { Equipped = null, Inventory = [] };
        var d = new LoadoutDraft(c, Rules);
        Assert.Equal(2, d.Slots.Count(s => s.Kind == SlotKind.RightHand));
        Assert.Equal(2, d.Slots.Count(s => s.Kind == SlotKind.Ring));
    }

    [Fact]
    public void An_equipped_id_missing_from_the_inventory_is_kept_and_noted()
    {
        var c = Character() with { Equipped = new Loadout([5000000, null, null], [null, null, null], null, null, null, null, [null, null, null, null], []) };
        var d = new LoadoutDraft(c, Rules);
        Assert.Equal(5000000, d[new EquipSlot(SlotKind.RightHand, 0)]?.Id);
        Assert.Single(d.Notes);
    }
}
