using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Inventory;

namespace DSCollection.Launcher.Model.Items;

/// <summary>
/// The character-wide numbers a loadout gives, as the game's status screen shows them next to the equipment list:
/// attack rating of the weapons in the first right- and left-hand slots, absorption (stacked as the game stacks it),
/// resistances, poise and equipped weight. Two of these side by side are the equip preview: what improves and what
/// gets worse when one slot changes.
/// </summary>
public static class LoadoutStats
{
    /// <summary>
    /// The numbers for whatever <paramref name="itemIn"/> puts in each slot. Stats are the character's own (DS3 names:
    /// STR, DEX, INT, FTH, LCK ...), used for attack rating.
    /// </summary>
    public static IReadOnlyList<ItemStat> Of(Ds3ItemCatalog catalog, IEnumerable<EquipSlot> slots, Func<EquipSlot, InventoryItem?> itemIn,
        IReadOnlyDictionary<string, int> stats)
    {
        var result = new List<ItemStat>();
        var all = slots.ToList();
        var right = itemIn(new EquipSlot(SlotKind.RightHand, 0));
        var left = itemIn(new EquipSlot(SlotKind.LeftHand, 0));
        void Attack(string group, InventoryItem? weapon)
        {
            var ar = weapon == null ? [] : catalog.AttackRating(weapon, stats);
            // Always list physical so an empty hand reads 0 instead of disappearing from the comparison.
            if (ar.All(a => a.Name != "Physical")) result.Add(new(group, "Physical", 0));
            foreach (var a in ar) result.Add(a with { Group = group });
        }
        Attack("Right hand", right);
        Attack("Left hand", left);

        var details = all.Select(itemIn).OfType<InventoryItem>().Distinct().Select(catalog.Details).OfType<ItemDetails>().ToList();
        var armor = details.Where(d => d.Category == ItemCategory.Armor).ToList();
        double Value(ItemDetails d, string group, string name) => d.Stats.FirstOrDefault(s => s.Group == group && s.Name == name)?.Value ?? 0;
        foreach (var kind in new[] { "Physical", "Strike", "Slash", "Thrust", "Magic", "Fire", "Lightning", "Dark" })
        {
            double through = armor.Aggregate(1.0, (acc, d) => acc * (1 - Value(d, "Absorption", kind) / 100));
            result.Add(new("Absorption", kind, Math.Round((1 - through) * 100, 1), "0.0"));
        }
        foreach (var kind in new[] { "Bleed", "Poison", "Frost", "Curse" })
            result.Add(new("Resistance", kind, armor.Sum(d => Value(d, "Resistance", kind))));
        result.Add(new("Equipment", "Poise", Math.Round(armor.Sum(d => Value(d, "Other", "Poise")), 1), "0.0"));
        double weight = details.Where(d => d.Category is ItemCategory.Weapon or ItemCategory.Armor or ItemCategory.Ring).Sum(d => d.Weight);
        result.Add(new("Equipment", "Weight", Math.Round(weight, 1), "0.0", LowerIsBetter: true));
        return result;
    }
}
