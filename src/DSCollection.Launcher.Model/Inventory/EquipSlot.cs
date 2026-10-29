using DSCollection.Core.Model;

namespace DSCollection.Launcher.Model.Inventory;

public enum SlotKind { RightHand, LeftHand, Head, Chest, Hands, Legs, Ring, Spell }

/// <summary>One equipment slot. Index counts from 0 within its kind (Right Hand 1 is RightHand/0).</summary>
public readonly record struct EquipSlot(SlotKind Kind, int Index)
{
    public string Label => Kind switch
    {
        SlotKind.RightHand => $"Right Hand {Index + 1}",
        SlotKind.LeftHand => $"Left Hand {Index + 1}",
        SlotKind.Ring => $"Ring {Index + 1}",
        SlotKind.Spell => $"Spell {Index + 1}",
        _ => Kind.ToString(),
    };

    public bool IsArmor => Kind is SlotKind.Head or SlotKind.Chest or SlotKind.Hands or SlotKind.Legs;

    public override string ToString() => Label;
}

/// <summary>How many slots of each kind a game has.</summary>
public static class SlotLayout
{
    public static int HandSlots(Game game) => game == Game.Dsr ? 2 : 3;

    public static int RingSlots(Game game) => game == Game.Dsr ? 2 : 4;

    /// <summary>Spell slots shown: what the save has attuned, at least a row of 4, at most 10 (DSR's and DS2's cap).</summary>
    public static int SpellSlots(Game game, Loadout? loadout) => Math.Clamp(loadout?.Spells.Length ?? 0, 4, 10);

    public static IReadOnlyList<EquipSlot> For(Game game, Loadout? loadout)
    {
        var slots = new List<EquipSlot>();
        for (int i = 0; i < HandSlots(game); i++) slots.Add(new(SlotKind.RightHand, i));
        for (int i = 0; i < HandSlots(game); i++) slots.Add(new(SlotKind.LeftHand, i));
        slots.Add(new(SlotKind.Head, 0));
        slots.Add(new(SlotKind.Chest, 0));
        slots.Add(new(SlotKind.Hands, 0));
        slots.Add(new(SlotKind.Legs, 0));
        for (int i = 0; i < RingSlots(game); i++) slots.Add(new(SlotKind.Ring, i));
        for (int i = 0; i < SpellSlots(game, loadout); i++) slots.Add(new(SlotKind.Spell, i));
        return slots;
    }
}
