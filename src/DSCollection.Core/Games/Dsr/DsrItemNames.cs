using System.Text.Json;
using DSCollection.Core.Common;
using DSCollection.Core.Model;

namespace DSCollection.Core.Games.Dsr;

/// <summary>
/// DSR item names from the Smithbox row-name files in data/ref/rownames/DS1R/Param Row Names/English, kept per category
/// because DS1 ids repeat across params (e.g. 100 is both a goods row and a ring row). Also decodes DS1's
/// "upgrade baked into the id" scheme: a weapon id is <c>base + infusionPath*100 + level</c> (base ends in 000),
/// an armor id is <c>base + level</c>. Infusion paths 1-9 = Crystal, Lightning, Raw, Magic, Enchanted, Divine, Occult,
/// Fire, Chaos (DSRSave ItemInfusion, sl2-analyzer DS1_INFUSION, and the Smithbox row names "[Crystal]" at +100 agree).
/// </summary>
public sealed class DsrItemNames
{
    public const string RelativeDir = "data/ref/rownames/DS1R/Param Row Names/English";

    public static IReadOnlyList<string> InfusionNames { get; } =
        ["Normal", "Crystal", "Lightning", "Raw", "Magic", "Enchanted", "Divine", "Occult", "Fire", "Chaos"];

    readonly Dictionary<int, string> _weapons, _armor, _rings, _goods, _spells;

    public string? SourceDirectory { get; }
    public bool Loaded => _weapons.Count > 0;

    static readonly string[] Files = ["EquipParamWeapon.json", "EquipParamProtector.json", "EquipParamAccessory.json", "EquipParamGoods.json", "Magic.json"];

    /// <summary>The five name tables of one row-name folder, loaded once per process (<see cref="RowNameCache"/>).</summary>
    sealed record Tables(Dictionary<int, string>[] ByFile);

    public DsrItemNames(string? rowNamesDirectory = null)
    {
        SourceDirectory = rowNamesDirectory ?? FindDefaultDirectory();
        if (SourceDirectory == null || !Directory.Exists(SourceDirectory))
        {
            SourceDirectory = null;
            _weapons = _armor = _rings = _goods = _spells = RowNameCache.Empty<string>();
            return;
        }
        string dir = SourceDirectory;
        var t = RowNameCache.Get(nameof(DsrItemNames), Files.Select(f => Path.Combine(dir, f)),
            () => new Tables(Files.Select(f => Load(Path.Combine(dir, f))).ToArray()));
        (_weapons, _armor, _rings, _goods, _spells) = (t.ByFile[0], t.ByFile[1], t.ByFile[2], t.ByFile[3], t.ByFile[4]);
    }

    static Dictionary<int, string> Load(string path)
    {
        var into = new Dictionary<int, string>();
        if (!File.Exists(path)) return into;
        using var doc = JsonDocument.Parse(File.ReadAllBytes(path));
        foreach (var row in doc.RootElement.GetProperty("Entries").EnumerateArray())
        {
            var entries = row.GetProperty("Entries");
            if (entries.GetArrayLength() == 0) continue;
            string? name = entries[0].GetString();
            if (string.IsNullOrWhiteSpace(name) || name is "UNKNOWN" or "Empty") continue;
            into.TryAdd(row.GetProperty("ID").GetInt32(), name);
        }
        return into;
    }

    /// <summary>A decoded inventory/equipment id.</summary>
    /// <param name="RowId">The param row id (upgrade level removed; infusion path kept, as the params key it).</param>
    public readonly record struct Decoded(ItemCategory Category, int RowId, int Level, string? Infusion, string? Name);

    /// <summary>Decodes a stored id given its inventory record type (0x0/0x1/0x2/0x4 in the top nibble).</summary>
    public Decoded Decode(uint recordType, int storedId)
    {
        switch (recordType & 0xF0000000)
        {
            case DsrSaveLayout.TypeWeapon:
            {
                var cat = storedId is >= 2_000_000 and < 2_200_000 ? ItemCategory.Ammo : ItemCategory.Weapon;
                // Pyromancy Flames keep the level in the hundreds digit (row 1330000 + level*100, "Pyromancy Flame +3" is
                // row 1330300; DSRSave InventoryItem.upgradeLevel). Report them as base row + level, never as an infusion.
                if (FlameFamily(storedId) is int flame)
                    return new(cat, flame, (storedId - flame) / 100, null, _weapons.GetValueOrDefault(flame));
                if (_weapons.TryGetValue(storedId, out var n) || !Loaded)
                    return new(cat, storedId, 0, InfusionOf(storedId), n);
                int row = storedId - storedId % 100;
                if (_weapons.TryGetValue(row, out n)) return new(cat, row, storedId % 100, InfusionOf(row), n);
                // A GearPort weapon port (data/items/gear-ports.tsv; the Collection's DSR param patch only): row base + path*100,
                // level in the last two digits, as the template it was cloned from.
                if (Migration.GearPorts.WeaponFamily(Game.Dsr, row) is { } gp && row % 1000 / 100 is int path && path is >= 0 and <= 9)
                    return new(cat, row, storedId % 100, InfusionOf(row), gp.Name + (path == 0 ? "" : $" [{InfusionOf(row)}]"));
                // A GearPort ammo port (port-ammo: the dsr lines 2,0xx,000 / 2,1xx,000 of data/items/goods-ports.tsv), stored
                // like any arrow or bolt. Unnamed, the writer's re-read refused every write that added one (2026-11-16).
                if (cat == ItemCategory.Ammo && Loaded && Migration.GoodsPorts.Get(Game.Dsr, storedId) is { } ap)
                    return new(cat, storedId, 0, null, ap.Name);
                return new(cat, storedId, 0, null, null);
            }
            case DsrSaveLayout.TypeArmor:
            {
                if (_armor.TryGetValue(storedId, out var n) || !Loaded) return new(ItemCategory.Armor, storedId, 0, null, n);
                int row = storedId - storedId % 100;
                if (_armor.TryGetValue(row, out n)) return new(ItemCategory.Armor, row, storedId % 100, null, n);
                if (Migration.GearPorts.Get(Game.Dsr, storedId) is { IsArmor: true } ga) return new(ItemCategory.Armor, storedId, 0, null, ga.Name);
                return new(ItemCategory.Armor, storedId, 0, null, null);
            }
            case DsrSaveLayout.TypeRing:
                // A GearPort ring port (data/items/ring-ports.tsv, 200+; the Collection's DSR param patch only) reads as the ring
                // it is: unnamed, the writer's verification refused every write that added one (2026-11-15 offline check).
                if (!_rings.ContainsKey(storedId) && Loaded && Migration.RingPorts.Get(Game.Dsr, storedId) is { } rp)
                    return new(ItemCategory.Ring, storedId, 0, null, rp.Name);
                return new(ItemCategory.Ring, storedId, 0, null, _rings.GetValueOrDefault(storedId));
            case DsrSaveLayout.TypeGoods:
                // DS1 files spells as goods; the Magic param tells them apart (sl2-analyzer does the same).
                if (_spells.TryGetValue(storedId, out var s)) return new(ItemCategory.Spell, storedId, 0, null, s);
                // A GearPort spell port (the Collection's DSR param patch only) reads as the spell it is.
                if (!_goods.ContainsKey(storedId) && Migration.SpellPorts.Get(Game.Dsr, storedId) is { } port)
                    return new(ItemCategory.Spell, storedId, 0, null, port.Name);
                // A GearPort goods port (data/items/goods-ports.tsv, 1200+: Lifegems, firebombs ...) reads as the goods it is
                // (2026-11-16: unnamed, the writer's re-read refused every DSR write of a character holding one).
                if (!_goods.ContainsKey(storedId) && Loaded && Migration.GoodsPorts.Get(Game.Dsr, storedId) is { } gport)
                    return new(ItemCategory.Goods, storedId, 0, null, gport.Name);
                return new(ItemCategory.Goods, storedId, 0, null, _goods.GetValueOrDefault(storedId));
            default:
                return new(ItemCategory.Other, storedId, 0, null, null);
        }
    }

    /// <summary>Plain row-name lookups (no upgrade decoding).</summary>
    public string? WeaponName(int id) => _weapons.GetValueOrDefault(id);
    public string? ArmorName(int id) => _armor.GetValueOrDefault(id);
    public string? RingName(int id) => _rings.GetValueOrDefault(id);

    /// <summary>Infusion name of a weapon row (hundreds digit), or null. The Pyromancy Flames and the variant rows of the
    /// boss/unique weapons (<see cref="IsVariantRow"/>) use the hundreds digit for something else and carry no infusion.</summary>
    public static string? InfusionOf(int weaponRowId)
    {
        if (FlameFamily(weaponRowId) != null || IsVariantRow(weaponRowId)) return null;
        int path = weaponRowId % 1000 / 100;
        return path == 0 ? null : InfusionNames[path];
    }

    /// <summary>
    /// True for a row base + 100..900 of a boss/unique weapon family, where the hundreds digit names a variant row, not an
    /// infusion: the base (row ending in 000) is not infusable and reinforces to +5 or not at all in DSRSave items.json
    /// (DsrItemTable, source), and the Smithbox row names call those rows "&lt;weapon&gt; [&lt;other weapon&gt;]" with no infusion
    /// ("Lifehunt Scythe [Whip]" 1151600, "Golem Axe [Battle Axe]" 704100; observed in data/ref: 19 families, including the
    /// cursed Greatsword of Artorias 311000-312799). DSRSave items.json lists nine such rows as player items (1151600, 704100,
    /// 314200 ...). DS1 boss weapons cannot be infused, so reading that digit as an infusion was wrong (it made the writer
    /// refuse every Items plan for a slot holding one). The Straight Sword Hilt (not infusable but +15, rows named
    /// "[Crystal]" ...) is not a variant family and keeps the infusion reading.
    /// </summary>
    public static bool IsVariantRow(int weaponRowId)
    {
        if (weaponRowId is >= ArtoriasCursedFirst and <= ArtoriasCursedLast) return true;
        if (weaponRowId % 1000 / 100 == 0 || FlameFamily(weaponRowId) != null) return false;
        return DsrItemTable.FindWeaponFamily(weaponRowId) is { Infusable: false, MaxUpgrade: <= 5 };
    }

    /// <summary>Greatsword of Artorias (cursed) rows 311000..312700 ("Greatsword of Artorias [Dagger]" ...): not infusions
    /// (DSRSave isArtoriasCursedRange; one case of <see cref="IsVariantRow"/>).</summary>
    public const int ArtoriasCursedFirst = 311000, ArtoriasCursedLast = 312799;
    /// <summary>Pyromancy Flame 1330000 (+0..+15 as rows 1330000 + 100*level) and Ascended 1332000 (+0..+5).</summary>
    public const int PyromancyFlame = 1330000, AscendedPyromancyFlame = 1332000;

    /// <summary>The flame base row when <paramref name="storedId"/> is a Pyromancy Flame level row, else null.</summary>
    public static int? FlameFamily(int storedId) => storedId switch
    {
        >= PyromancyFlame and <= PyromancyFlame + 1500 when storedId % 100 == 0 => PyromancyFlame,
        >= AscendedPyromancyFlame and <= AscendedPyromancyFlame + 500 when storedId % 100 == 0 => AscendedPyromancyFlame,
        _ => null,
    };

    /// <summary>The stored id of weapon row <paramref name="rowId"/> at <paramref name="level"/> (inverse of <see cref="Decode"/>).</summary>
    public static int EncodeWeapon(int rowId, int level) => FlameFamily(rowId) is int f && f == rowId ? rowId + 100 * level : rowId + level;

    /// <summary>True when the row-name files list weapon/armor/ring/goods/spell row <paramref name="id"/>.</summary>
    public bool HasRow(ItemCategory category, int id) => category switch
    {
        ItemCategory.Weapon or ItemCategory.Ammo => _weapons.ContainsKey(id),
        ItemCategory.Armor => _armor.ContainsKey(id),
        ItemCategory.Ring => _rings.ContainsKey(id),
        ItemCategory.Spell => _spells.ContainsKey(id),
        ItemCategory.Goods => _goods.ContainsKey(id) && !_spells.ContainsKey(id),
        _ => false,
    };

    static string? FindDefaultDirectory() => DsrPaths.FindUp(RelativeDir);
}

internal static class DsrPaths
{
    /// <summary>Walks up from the app and current directories to find a repo-relative path.</summary>
    public static string? FindUp(string relative) => RepoPaths.FindUp(relative);
}
