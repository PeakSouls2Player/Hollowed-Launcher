using DSCollection.Core.Games.Ds2;
using DSCollection.Core.Games.Ds3;
using DSCollection.Core.Games.Dsr;
using DSCollection.Core.Model;

namespace DSCollection.Core.Saves;

/// <summary>
/// One inventory record of the running game, as the in-game DLL reads it from memory (overlay "inv" lines, dscboot
/// inv_live.h). <paramref name="Type"/> is the record type nibble (DSR/DS3: 0 weapon, 1 armour, 2 ring, 4 goods; DS2: 0),
/// <paramref name="Id"/> the raw id without it (DSR: the stored id, upgrade digits included; DS3: typed id &amp; 0x0FFFFFFF;
/// DS2: the ItemParam id), <paramref name="Extra"/> DS2's upgrade | infusion &lt;&lt; 8 (else 0).
/// </summary>
public sealed record LiveItem(bool InBox, int Type, int Id, int Quantity, int Extra = 0)
{
    public uint TypedId => ((uint)Type << 28) | ((uint)Id & 0x0FFFFFFF);
}

/// <summary>
/// Turns the running game's inventory (<see cref="LiveItem"/>s) into <see cref="InventoryItem"/>s with exactly the rules
/// each save reader applies to the save's own copy: the same placeholders left out (fists, naked pieces, DS3's hidden
/// goods), DSR ids decoded to row + level, DS3 typed ids described with the DS2-mod check, DS2 quantities, upgrades and
/// infusions as the DS2 reader keeps them. <see cref="InventoryItem.InStorage"/> is the game's own box.
/// </summary>
public static class LiveInventory
{
    static readonly Lazy<DsrItemNames> DsrNames = new(() => new DsrItemNames());
    static readonly Lazy<Ds3ItemNames> Ds3Names = new(() => new Ds3ItemNames());
    static readonly Lazy<Ds2ItemNames> Ds2Names = new(() => new Ds2ItemNames());

    public static IReadOnlyList<InventoryItem> ToItems(Game game, IReadOnlyList<LiveItem> live,
        DsrItemNames? dsr = null, Ds3ItemNames? ds3 = null, Ds2ItemNames? ds2 = null) => game switch
    {
        Game.Dsr => Dsr(live, dsr ?? DsrNames.Value),
        Game.Ds3 => Ds3(live, ds3 ?? Ds3Names.Value),
        _ => Ds2(live, ds2 ?? Ds2Names.Value),
    };

    // DsrSaveReader.ReadInventory / ReadBox.
    static List<InventoryItem> Dsr(IReadOnlyList<LiveItem> live, DsrItemNames names)
    {
        var items = new List<InventoryItem>();
        foreach (var e in live)
        {
            if (e.Type is not (0 or 1 or 2 or 4) || e.Id is 0 or 0x0FFFFFFF) continue;
            uint type = (uint)e.Type << 28;
            if (type == DsrSaveLayout.TypeWeapon && e.Id == DsrSaveLayout.FistsId) continue;
            if (type == DsrSaveLayout.TypeArmor && e.Id is >= DsrSaveLayout.NakedArmorFirst and <= DsrSaveLayout.NakedArmorLast) continue;
            var d = names.Decode(type, e.Id);
            items.Add(new InventoryItem(d.Category, d.RowId, e.Quantity, d.Level, d.Infusion, d.Name, InStorage: e.InBox));
        }
        return items;
    }

    // Ds3SaveReader: Describe(typed id, modded), placeholders out.
    static List<InventoryItem> Ds3(IReadOnlyList<LiveItem> live, Ds3ItemNames names)
    {
        bool modded = live.Any(e => names.IsUnambiguouslyModded(e.TypedId));
        var items = new List<InventoryItem>();
        foreach (var e in live)
        {
            if (e.Id is 0 or 0x0FFFFFFF) continue;
            var info = names.Describe(e.TypedId, modded);
            bool placeholder = e.Type switch
            {
                0 => info.Id == Ds3ItemNames.FistsId,
                1 => info.Id is >= Ds3ItemNames.BareArmorFirst and <= Ds3ItemNames.BareArmorLast && info.Id % 1000 == 0,
                4 => info.Id == Ds3ItemNames.HiddenDummyGoods,
                _ => false,
            };
            if (placeholder) continue;
            items.Add(new InventoryItem(info.Category, info.Id, e.Quantity, info.Upgrade, info.Infusion, info.Name, InStorage: e.InBox));
        }
        return items;
    }

    // Ds2SaveReader.ReadInventory.
    static List<InventoryItem> Ds2(IReadOnlyList<LiveItem> live, Ds2ItemNames names)
    {
        var items = new List<InventoryItem>();
        foreach (var e in live)
        {
            if (e.Id is 0 or -1) continue;
            var cat = Ds2ItemNames.Categorize(e.Id);
            int upgrade = e.Extra & 0xFF, infusionId = (e.Extra >> 8) & 0xFF, qty = 1;
            string? infusion = null;
            switch (cat)
            {
                case ItemCategory.Weapon:
                    if (infusionId > 0) infusion = infusionId < Ds2SaveReader.InfusionNames.Count ? Ds2SaveReader.InfusionNames[infusionId] : $"Unknown({infusionId})";
                    break;
                case ItemCategory.Armor:
                    break;
                case ItemCategory.Goods or ItemCategory.Ammo or ItemCategory.Other:
                    qty = Math.Max(1, e.Quantity);
                    upgrade = 0;
                    break;
                default:
                    upgrade = 0;
                    break;
            }
            items.Add(new InventoryItem(cat, e.Id, qty, upgrade, infusion, names.Get(e.Id)) { InStorage = e.InBox });
        }
        return items;
    }

    /// <summary>
    /// The character's inventory as the running game holds it: the live held items and the live box. When the DLL could
    /// not read the game's box (<paramref name="boxKnown"/> false) the save's box items stay as the save has them.
    /// </summary>
    public static IReadOnlyList<InventoryItem> Merge(IReadOnlyList<InventoryItem> saved, IReadOnlyList<InventoryItem> live, bool boxKnown) =>
        boxKnown ? live : [.. live.Where(i => !i.InStorage), .. saved.Where(i => i.InStorage)];

    /// <summary>
    /// The DSR record (type nibble, stored id) an item of the DSR reader stands for: the inverse of <see cref="ToItems"/>
    /// for DSR (weapons and armour get their level back into the id, a Pyromancy Flame's in the hundreds). Null for a
    /// category DSR does not store.
    /// </summary>
    public static (int Type, int Id)? DsrRecordOf(InventoryItem item) => item.Category switch
    {
        ItemCategory.Weapon or ItemCategory.Ammo => (0, DsrItemNames.EncodeWeapon(item.Id, item.Upgrade)),
        ItemCategory.Armor => (1, item.Id + item.Upgrade),
        ItemCategory.Ring => (2, item.Id),
        ItemCategory.Goods or ItemCategory.Spell or ItemCategory.Other => (4, item.Id),
        _ => null,
    };

    /// <summary>
    /// The DS3 record (type nibble, id) an item of the DS3 reader stands for: its Id is the stored id as is (upgrade and
    /// infusion digits included); covenants are rings. Null for a category DS3 does not store.
    /// </summary>
    public static (int Type, int Id)? Ds3RecordOf(InventoryItem item) => item.Category switch
    {
        ItemCategory.Weapon or ItemCategory.Ammo => (0, item.Id),
        ItemCategory.Armor => (1, item.Id),
        ItemCategory.Ring or ItemCategory.Other => (2, item.Id),
        ItemCategory.Goods or ItemCategory.Spell => (4, item.Id),
        _ => null,
    };

    /// <summary>Same items in the same order (the page redraws only when this is false).</summary>
    public static bool Same(IReadOnlyList<InventoryItem>? a, IReadOnlyList<InventoryItem>? b) =>
        a != null && b != null && a.SequenceEqual(b);
}
