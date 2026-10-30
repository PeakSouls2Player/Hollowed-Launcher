using DSCollection.Core.Migration;
using DSCollection.Core.Model;
using DSCollection.Core.Saves;

namespace DSCollection.Launcher.Model.Inventory;

/// <summary>The Inventory page's categories, in the rail's order.</summary>
public enum OwnedCategory { Weapons, Shields, Catalysts, Head, Chest, Hands, Legs, Rings, Spells, Consumables, Upgrades, KeyItems, Ammo, Other }

public enum OwnedSort { Name, Type, Game, Quantity, Acquired }

/// <summary>
/// One entry of a character's inventory as the Inventory page lists it. <see cref="HeldIn"/> is the game whose save holds
/// it; <see cref="Origin"/> the game the item comes from: the same, except for a mod row of another game's item (a DS2
/// piece in DS3 through Bonfire Collection, a DS1 piece in DS2 through Echoes of Lordran). <see cref="Order"/> is the
/// entry's position in that save's inventory (the games append, so a higher number was picked up later).
/// </summary>
public sealed record OwnedItem(Game HeldIn, Game Origin, InventoryItem Item, OwnedCategory Category, string Name, bool Equipped, int Order,
    CatalogItem? Catalog = null)
{
    public bool Ported => Origin != HeldIn;
    public bool Stackable => Item.Category is ItemCategory.Goods or ItemCategory.Ammo;
}

/// <summary>One game's inventory, or why it could not be read.</summary>
public sealed record GameInventory(Game Game, IReadOnlyList<OwnedItem> Items, string? Unavailable = null);

/// <summary>
/// Turns the characters the saves hold (DS3's, plus DS2's and DSR's synced copies) into the Inventory page's list: each
/// entry with its category (from the master catalog and the item standard when it knows the item, else from the reader's
/// category), its game of origin, and whether it is equipped. Pure: no Godot, no files.
/// </summary>
public static class OwnedItems
{
    public static readonly OwnedCategory[] Rail = Enum.GetValues<OwnedCategory>();

    public static string Label(OwnedCategory c) => c switch
    {
        OwnedCategory.KeyItems => "Key items",
        OwnedCategory.Upgrades => "Upgrade materials",
        _ => c.ToString(),
    };

    public static bool IsArmor(OwnedCategory c) => c is OwnedCategory.Head or OwnedCategory.Chest or OwnedCategory.Hands or OwnedCategory.Legs;

    /// <summary>The inventory of <paramref name="character"/> (held and in storage), or a note when there is none.</summary>
    public static GameInventory From(Game game, GameCharacter? character, string? problem, ItemCatalog? catalog, EquipmentRules? rules = null)
    {
        if (character == null) return new GameInventory(game, [], problem ?? $"No {GameNames.Short(game)} character read");
        var equipped = EquippedIds(character.Equipped);
        var items = new List<OwnedItem>(character.Inventory.Count);
        for (int i = 0; i < character.Inventory.Count; i++)
        {
            var item = character.Inventory[i];
            if (IsGesture(game, item, catalog)) continue;
            var key = (Family(item.Category), item.Id);
            int left = item.InStorage ? 0 : equipped.GetValueOrDefault(key);
            bool isEquipped = left > 0;
            if (isEquipped) equipped[key] = left - 1;
            items.Add(Classify(game, item, i, isEquipped, catalog, rules));
        }
        return new GameInventory(game, items, character.Inventory.Count == 0 && character.Warnings.Count > 0 ? character.Warnings[0] : null);
    }

    /// <summary>
    /// A gesture: the saves keep the learnt gestures as goods (DSR and DS3 9000+, DS2 63000000+), but they are not
    /// carried, so the Inventory leaves them out (and out of every count). The catalog's gesture rows decide; for an id
    /// it does not know, the games' gesture ranges.
    /// </summary>
    public static bool IsGesture(Game game, InventoryItem item, ItemCatalog? catalog)
    {
        if (catalog?.Find(game, item)?.Item is { Category: CatalogCategory.Goods, Subtype: "gesture" }) return true;
        if (item.Category is not (ItemCategory.Goods or ItemCategory.Other)) return false;
        return game == Game.Ds2 ? item.Id is >= 63000000 and < 64000000 : item.Id is >= 9000 and < 9100;
    }

    public static OwnedItem Classify(Game game, InventoryItem item, int order, bool equipped, ItemCatalog? catalog, EquipmentRules? rules = null)
    {
        var hit = catalog?.Find(game, item);
        var category = hit != null ? CategoryOf(hit.Item) ?? Fallback(game, item, rules) : Fallback(game, item, rules);
        var origin = hit != null && hit.IsMod ? OriginOf(hit.Item, game) : game;
        string name = item.Name is { Length: > 0 } n ? n : hit?.Item.Name ?? $"#{item.Id}";
        return new OwnedItem(game, origin, item, category, name, equipped, order, hit?.Item);
    }

    /// <summary>The catalog's family and subtype as a rail category, or null when it says nothing usable.</summary>
    public static OwnedCategory? CategoryOf(CatalogItem c)
    {
        if (c.Standard is { } std)
            return std.Category switch
            {
                "ring" => OwnedCategory.Rings,
                "ammo" => OwnedCategory.Ammo,
                "upgrade" => OwnedCategory.Upgrades,
                "key" or "covenant" => OwnedCategory.KeyItems,
                _ => OwnedCategory.Consumables,
            };
        return c.Category switch
        {
            CatalogCategory.Weapon => OwnedCategory.Weapons,
            CatalogCategory.Shield => OwnedCategory.Shields,
            CatalogCategory.Catalyst => OwnedCategory.Catalysts,
            CatalogCategory.Ring => OwnedCategory.Rings,
            CatalogCategory.Spell => OwnedCategory.Spells,
            CatalogCategory.Ammo => OwnedCategory.Ammo,
            CatalogCategory.Armor => c.Subtype switch
            {
                "head" => OwnedCategory.Head,
                "chest" => OwnedCategory.Chest,
                "hands" => OwnedCategory.Hands,
                "legs" => OwnedCategory.Legs,
                _ => null,
            },
            CatalogCategory.Goods => c.Subtype switch
            {
                "key" or "progression" => OwnedCategory.KeyItems,
                "material" => OwnedCategory.Upgrades,
                "gesture" => OwnedCategory.Other,
                _ => OwnedCategory.Consumables,
            },
            _ => null,
        };
    }

    /// <summary>The reader's own category (armor pieces by their id scheme) for items the catalog does not know.</summary>
    static OwnedCategory Fallback(Game game, InventoryItem item, EquipmentRules? rules) => item.Category switch
    {
        ItemCategory.Weapon => OwnedCategory.Weapons,
        ItemCategory.Armor => rules?.ArmorSlot(game, item.Id) switch
        {
            SlotKind.Head => OwnedCategory.Head,
            SlotKind.Chest => OwnedCategory.Chest,
            SlotKind.Hands => OwnedCategory.Hands,
            SlotKind.Legs => OwnedCategory.Legs,
            _ => OwnedCategory.Other,
        },
        ItemCategory.Ring => OwnedCategory.Rings,
        ItemCategory.Spell => OwnedCategory.Spells,
        ItemCategory.Ammo => OwnedCategory.Ammo,
        ItemCategory.Goods => OwnedCategory.Consumables,
        _ => OwnedCategory.Other,
    };

    /// <summary>The game a mod row's item is native to: the first other game with a vanilla id for it (DSR before DS2 before DS3).</summary>
    static Game OriginOf(CatalogItem c, Game heldIn)
    {
        foreach (var g in ItemCatalog.AllGames)
            if (g != heldIn && c.For(g).Source == MappingSource.Native) return g;
        foreach (var g in ItemCatalog.AllGames)
            if (g != heldIn && c.For(g).Present) return g;
        if (c.Standard is { } std && std.Natives.FirstOrDefault(n => !n.IsMod && n.Game != heldIn) is { } native) return native.Game;
        return heldIn;
    }

    static ItemCategory Family(ItemCategory c) => c == ItemCategory.Other ? ItemCategory.Ring : c;

    /// <summary>Equipped ids by family, counted (two copies of one weapon can both be equipped).</summary>
    static Dictionary<(ItemCategory, int), int> EquippedIds(Loadout? lo)
    {
        var d = new Dictionary<(ItemCategory, int), int>();
        if (lo == null) return d;
        void Add(ItemCategory c, int? id)
        {
            if (id is int v) d[(c, v)] = d.GetValueOrDefault((c, v)) + 1;
        }
        foreach (var w in lo.RightHand.Concat(lo.LeftHand)) Add(ItemCategory.Weapon, w);
        foreach (var a in new[] { lo.Head, lo.Chest, lo.Hands, lo.Legs }) Add(ItemCategory.Armor, a);
        foreach (var r in lo.Rings) Add(ItemCategory.Ring, r);
        foreach (var s in lo.Spells) Add(ItemCategory.Spell, s);
        return d;
    }

    /// <summary>Entries in <paramref name="category"/> (null = all), held in one of <paramref name="games"/> (null = all), whose name contains <paramref name="search"/>.</summary>
    public static IEnumerable<OwnedItem> Filter(IEnumerable<OwnedItem> items, OwnedCategory? category, IReadOnlySet<Game>? games, string? search)
    {
        string s = search?.Trim() ?? "";
        return items.Where(i => (category == null || i.Category == category)
            && (games == null || games.Contains(i.HeldIn))
            && (s.Length == 0 || DisplayName(i).Contains(s, StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>Counts per rail category (and the total under null) for the rail, after the game filter and search.</summary>
    public static IReadOnlyDictionary<OwnedCategory, int> Counts(IEnumerable<OwnedItem> items) =>
        items.GroupBy(i => i.Category).ToDictionary(g => g.Key, g => g.Count());

    /// <summary>Games in the rail's order of worlds (DSR, DS2, DS3), for the Game sort.</summary>
    static int GameOrder(Game g) => g switch { Game.Dsr => 0, Game.Ds2 => 1, _ => 2 };

    /// <summary>The name as sorted: gestures' quotes ignored, rows with no name ("#id") after every named item.</summary>
    static string NameKey(OwnedItem i) => i.Name.StartsWith('#') ? "\uffff" + i.Name : i.Name.TrimStart('"', '\'', '\u201c');

    public static IEnumerable<OwnedItem> Sort(IEnumerable<OwnedItem> items, OwnedSort sort) => sort switch
    {
        OwnedSort.Type => items.OrderBy(i => i.Category).ThenBy(NameKey, StringComparer.OrdinalIgnoreCase).ThenBy(i => GameOrder(i.HeldIn)),
        OwnedSort.Game => items.OrderBy(i => GameOrder(i.HeldIn)).ThenBy(i => i.Category).ThenBy(NameKey, StringComparer.OrdinalIgnoreCase),
        OwnedSort.Quantity => items.OrderByDescending(i => i.Item.Quantity).ThenBy(NameKey, StringComparer.OrdinalIgnoreCase),
        OwnedSort.Acquired => items.OrderByDescending(i => i.Order).ThenBy(i => GameOrder(i.HeldIn)),
        _ => items.OrderBy(NameKey, StringComparer.OrdinalIgnoreCase).ThenBy(i => i.Item.Upgrade).ThenBy(i => GameOrder(i.HeldIn)),
    };

    /// <summary>The name with infusion and "+N", as the games' menus write it.</summary>
    public static string DisplayName(OwnedItem i)
    {
        string name = i.Name;
        if (i.Item.Infusion is { Length: > 0 } inf && !name.StartsWith(inf, StringComparison.OrdinalIgnoreCase)) name = $"{inf} {name}";
        if (i.Item.Upgrade > 0) name += $" +{i.Item.Upgrade}";
        return name;
    }

    /// <summary>The tile's corner: "+N" for reinforced gear, the count for a stack of more than one.</summary>
    public static string Corner(OwnedItem i) =>
        i.Item.Upgrade > 0 ? $"+{i.Item.Upgrade}" : i.Item.Quantity > 1 && i.Stackable ? i.Item.Quantity.ToString() : "";

    /// <summary>The Equipment tab can put it on: a held DS3 weapon, armor piece, ring or spell (the one character is DS3's).</summary>
    public static bool Equippable(OwnedItem i) =>
        i.HeldIn == Game.Ds3 && !i.Item.InStorage && i.Item.Category is ItemCategory.Weapon or ItemCategory.Armor or ItemCategory.Ring or ItemCategory.Spell;
}
