using DSCollection.Core.Model;

namespace DSCollection.Launcher.Model.Inventory;

/// <summary>
/// Where an Equipment-page slot sits in the running game's equip id array (the overlay "equip" message and the DLL's
/// equip_set / equip_clear slot numbers, dscboot equip_live.h and inv_apply.cpp). Hands are L1 R1 L2 R2 (L3 R3) from 0
/// in every game; armour and rings follow each game's own layout (LiveEquipment reads the same places).
/// </summary>
public static class LiveEquipSlots
{
    /// <summary>The game's slot number, or null where the game takes no change from the launcher (spells, a slot it lacks).</summary>
    public static int? IndexOf(Game game, EquipSlot slot)
    {
        int hands = SlotLayout.HandSlots(game), rings = SlotLayout.RingSlots(game);
        int head = game switch { Game.Dsr => 8, Game.Ds2 => 6, _ => 12 };
        int ring = game switch { Game.Dsr => 13, Game.Ds2 => 16, _ => 17 };
        return slot.Kind switch
        {
            SlotKind.RightHand when slot.Index >= 0 && slot.Index < hands => 1 + 2 * slot.Index,
            SlotKind.LeftHand when slot.Index >= 0 && slot.Index < hands => 2 * slot.Index,
            SlotKind.Head => head,
            SlotKind.Chest => head + 1,
            SlotKind.Hands => head + 2,
            SlotKind.Legs => head + 3,
            SlotKind.Ring when slot.Index >= 0 && slot.Index < rings => ring + slot.Index,
            _ => null,
        };
    }
}
