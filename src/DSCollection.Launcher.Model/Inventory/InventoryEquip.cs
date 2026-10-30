using DSCollection.Core.Model;

namespace DSCollection.Launcher.Model.Inventory;

/// <summary>
/// The Inventory page's Equip: which held item of the Equipment tab's <see cref="LoadoutDraft"/> an inventory entry
/// is, which slots it can go in, and which one to offer first. Only the draft is changed (through
/// <see cref="LoadoutDraft.Equip"/>), so the Inventory and the Equipment tab share one loadout and one save path.
/// The one character is DS3's: a DS1 or DS2 copy equips through the same item held in DS3, when there is one. Pure.
/// </summary>
public static class InventoryEquip
{
    /// <summary>
    /// The draft's own copy of <paramref name="item"/> (a DS3 entry listed from <paramref name="source"/>, the
    /// character the Inventory read), or null when the draft does not hold it. Same save and slot: the entry at the
    /// same inventory position; otherwise the first equal held item (one already equipped preferred).
    /// </summary>
    public static InventoryItem? DraftCopy(LoadoutDraft draft, GameCharacter? source, OwnedItem item)
    {
        if (item.HeldIn != draft.Game || item.Item.InStorage) return null;
        var inv = draft.Character.Inventory;
        if (source != null && source.Slot == draft.Character.Slot && source.Inventory.Count == inv.Count
            && item.Order >= 0 && item.Order < inv.Count && inv[item.Order] == item.Item && !inv[item.Order].InStorage)
            return inv[item.Order];
        var equal = draft.Held.Where(h => h == item.Item).ToList();
        return equal.FirstOrDefault(h => draft.SlotOf(h) != null) ?? equal.FirstOrDefault();
    }

    /// <summary>
    /// For a DS1 or DS2 entry: the same item (the master catalog's row) held in DS3, out of storage, so Equip can put
    /// that copy on. Prefers one already equipped, then the highest upgrade. Null when DS3 holds none.
    /// </summary>
    public static OwnedItem? Ds3Counterpart(OwnedItem item, IEnumerable<OwnedItem> ds3Items)
    {
        if (item.HeldIn == Game.Ds3 || item.Catalog is not { } c) return null;
        return ds3Items.Where(i => i.HeldIn == Game.Ds3 && !i.Item.InStorage && i.Catalog?.Key == c.Key && OwnedItems.Equippable(i))
            .OrderByDescending(i => i.Equipped).ThenByDescending(i => i.Item.Upgrade).FirstOrDefault();
    }

    /// <summary>Slots of the draft that <paramref name="item"/> fits, in the Equipment tab's order.</summary>
    public static IReadOnlyList<EquipSlot> SlotsFor(LoadoutDraft draft, InventoryItem item, EquipmentRules rules) =>
        draft.Slots.Where(s => rules.Fits(draft.Game, s, item)).ToList();

    /// <summary>The slot the picker starts on: where the item already is, else the first empty one, else the first.</summary>
    public static EquipSlot? DefaultSlot(LoadoutDraft draft, InventoryItem item, IReadOnlyList<EquipSlot> slots)
    {
        if (draft.SlotOf(item) is EquipSlot at && slots.Contains(at)) return at;
        foreach (var s in slots)
            if (draft[s] == null) return s;
        return slots.Count > 0 ? slots[0] : null;
    }

    /// <summary>The picker's short slot names: R1-R3, L1-L3, Ring 1-4, Spell 1-10, Head…</summary>
    public static string ShortLabel(EquipSlot slot) => slot.Kind switch
    {
        SlotKind.RightHand => $"R{slot.Index + 1}",
        SlotKind.LeftHand => $"L{slot.Index + 1}",
        _ => slot.Label,
    };
}
