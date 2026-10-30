using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Inventory;

namespace DSCollection.Launcher.Model.Tests;

public class SavedLoadoutsTests : IDisposable
{
    static readonly EquipmentRules Rules = new();
    static readonly EquipSlot R1 = new(SlotKind.RightHand, 0), R2 = new(SlotKind.RightHand, 1), L1 = new(SlotKind.LeftHand, 0);
    static readonly EquipSlot Head = new(SlotKind.Head, 0), Chest = new(SlotKind.Chest, 0), Ring1 = new(SlotKind.Ring, 0);

    readonly string _dir = Path.Combine(TestDataIsolation.RunFolder, "loadouts-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    static GameCharacter Character(params InventoryItem[] extra) => new()
    {
        Game = Game.Ds3,
        Slot = 0,
        Name = "Test",
        SoulLevel = 10,
        Stats = [],
        Inventory =
        [
            new(ItemCategory.Weapon, 2000000, 1, Name: "Longsword"),
            new(ItemCategory.Weapon, 2000000, 1, Upgrade: 5, Name: "Longsword"),
            new(ItemCategory.Weapon, 1000000, 1, Name: "Dagger"),
            new(ItemCategory.Armor, 21000000, 1, Name: "Knight Helm"),
            new(ItemCategory.Armor, 21001000, 1, Name: "Knight Armor"),
            new(ItemCategory.Ring, 20000, 1, Name: "Life Ring"),
            new(ItemCategory.Spell, 1300000, 1, Name: "Soul Arrow"),
            .. extra,
        ],
        Equipped = new Loadout([2000000, null, null], [1000000, null, null], 21000000, null, null, null, [20000, null, null, null], [1300000]),
    };

    [Fact]
    public void Save_takes_what_the_draft_has_on_and_survives_a_reload()
    {
        var d = new LoadoutDraft(Character(), Rules);
        d.Equip(Chest, d.Held.First(i => i.Name == "Knight Armor"));
        var store = SavedLoadouts.Load(_dir);
        var lo = store.Save("  Knight  ", d);

        Assert.Equal("Knight", lo.Name);
        Assert.Equal(Game.Ds3, lo.Game);
        Assert.Contains(lo.Slots, s => s.Slot == Chest && s.Id == 21001000);
        Assert.DoesNotContain(lo.Slots, s => s.Slot == R2);
        Assert.True(File.Exists(Path.Combine(_dir, SavedLoadouts.FileName)));

        var again = SavedLoadouts.Load(_dir);
        Assert.Null(again.Problem);
        var read = Assert.Single(again.Items);
        Assert.Equal("Knight", read.Name);
        Assert.Equal(lo.Slots, read.Slots);
    }

    [Fact]
    public void Saving_under_a_used_name_replaces_it_and_a_blank_name_gets_a_free_one()
    {
        var d = new LoadoutDraft(Character(), Rules);
        var store = SavedLoadouts.Load(_dir);
        store.Save("Knight", d);
        d.Unequip(Head);
        store.Save("knight", d);
        Assert.Single(store.Items);
        Assert.DoesNotContain(store.Items[0].Slots, s => s.Slot == Head);

        Assert.Equal("Loadout 2", store.Save("   ", d).Name);
        Assert.Equal("Loadout 3", store.NextName());
    }

    [Fact]
    public void Apply_puts_the_loadout_back_on_and_empties_the_slots_it_leaves_empty()
    {
        var d = new LoadoutDraft(Character(), Rules);
        var store = SavedLoadouts.Load(_dir);
        // Saved: +5 Longsword in R1, plain Longsword in R2, Knight Armor, no helm, no dagger.
        var plain = d[R1]!;
        var plus5 = d.Held.First(i => i.Upgrade == 5);
        d.Equip(R2, plain);
        d.Equip(R1, plus5);
        d.Unequip(L1);
        d.Unequip(Head);
        d.Equip(Chest, d.Held.First(i => i.Name == "Knight Armor"));
        var lo = store.Save("Twin swords", d);

        var fresh = new LoadoutDraft(Character(), Rules);
        var r = SavedLoadouts.Apply(lo, fresh, Rules);

        Assert.Empty(r.Missing);
        Assert.Equal(5, fresh[R1]!.Upgrade);
        Assert.Equal(0, fresh[R2]!.Upgrade);
        Assert.NotSame(fresh[R1], fresh[R2]);
        Assert.Null(fresh[L1]);
        Assert.Null(fresh[Head]);
        Assert.Equal("Knight Armor", fresh[Chest]?.Name);
        Assert.Equal("Life Ring", fresh[Ring1]?.Name);
        Assert.Equal(d.ToLoadout().RightHand, fresh.ToLoadout().RightHand);
        Assert.Equal(d.ToLoadout().Chest, fresh.ToLoadout().Chest);
    }

    [Fact]
    public void Apply_skips_items_no_longer_held_and_keeps_those_slots()
    {
        var withExtra = Character(new InventoryItem(ItemCategory.Ring, 20010, 1, Name: "Havel's Ring"),
                                  new InventoryItem(ItemCategory.Weapon, 3000000, 1, Name: "Claymore"));
        var d = new LoadoutDraft(withExtra, Rules);
        d.Equip(Ring1, d.Held.First(i => i.Name == "Havel's Ring"));
        d.Equip(R1, d.Held.First(i => i.Name == "Claymore"));
        var store = SavedLoadouts.Load(_dir);
        var lo = store.Save("Havel", d);

        // The character sold both since.
        var now = new LoadoutDraft(Character(), Rules);
        var r = SavedLoadouts.Apply(lo, now, Rules);

        Assert.Equal(2, r.Missing.Count);
        Assert.Contains(r.Missing, m => m.Name == "Havel's Ring");
        Assert.Contains(r.Missing, m => m.Name == "Claymore");
        Assert.Contains("2 items missing", r.Summary("Havel"));
        Assert.Equal("Life Ring", now[Ring1]?.Name);   // kept, not stripped
        Assert.Equal("Longsword", now[R1]?.Name);
        Assert.Equal("Dagger", now[L1]?.Name);         // the rest still applied
    }

    [Fact]
    public void Apply_does_not_use_storage_and_falls_back_to_another_upgrade_of_the_same_item()
    {
        var store = SavedLoadouts.Load(_dir);
        var lo = new SavedLoadout("Old", Game.Ds3,
            [new SavedSlot(SlotKind.RightHand, 0, 2000000, Upgrade: 3, Name: "Longsword"),
             new SavedSlot(SlotKind.Ring, 1, 20020, Name: "Stored Ring")], DateTime.UtcNow);
        var d = new LoadoutDraft(Character(new InventoryItem(ItemCategory.Ring, 20020, 1, Name: "Stored Ring", InStorage: true)), Rules);

        var r = SavedLoadouts.Apply(lo, d, Rules);

        Assert.Equal(5, d[R1]!.Upgrade);   // no +3 held: the best Longsword
        var miss = Assert.Single(r.Missing);
        Assert.Equal("Stored Ring", miss.Name);
        Assert.Contains("1 item missing", r.Summary("Old"));
    }

    [Fact]
    public void Rename_and_delete()
    {
        var d = new LoadoutDraft(Character(), Rules);
        var store = SavedLoadouts.Load(_dir);
        var a = store.Save("A", d);
        var b = store.Save("B", d);
        int changes = 0;
        store.Changed += () => changes++;

        Assert.False(store.Rename(a, "b"));       // taken
        Assert.False(store.Rename(a, "   "));     // empty
        Assert.True(store.Rename(a, "Pyromancer"));
        Assert.Equal(["Pyromancer", "B"], store.Items.Select(l => l.Name));
        Assert.True(store.Rename(store.Items[0], new string('x', 50)));
        Assert.Equal(SavedLoadouts.MaxNameLength, store.Items[0].Name.Length);

        Assert.True(store.Delete(b));
        Assert.False(store.Delete(b));
        Assert.Equal(3, changes);
        Assert.Single(SavedLoadouts.Load(_dir).Items);
    }

    [Fact]
    public void A_damaged_file_starts_empty_with_a_problem()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, SavedLoadouts.FileName), "{ not json");
        var store = SavedLoadouts.Load(_dir);
        Assert.Empty(store.Items);
        Assert.NotNull(store.Problem);
    }

    [Fact]
    public void Another_games_loadout_applies_nothing()
    {
        var lo = new SavedLoadout("DS2", Game.Ds2, [new SavedSlot(SlotKind.Head, 0, 11060100)], DateTime.UtcNow);
        var d = new LoadoutDraft(Character(), Rules);
        var r = SavedLoadouts.Apply(lo, d, Rules);
        Assert.Equal(0, r.Equipped);
        Assert.Single(r.Missing);
        Assert.Equal("Knight Helm", d[Head]?.Name);
    }
}
