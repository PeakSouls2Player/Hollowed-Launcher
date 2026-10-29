using System.Text.Json;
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

    readonly Dictionary<int, string> _weapons = [], _armor = [], _rings = [], _goods = [], _spells = [];

    public string? SourceDirectory { get; }
    public bool Loaded => _weapons.Count > 0;

    public DsrItemNames(string? rowNamesDirectory = null)
    {
        SourceDirectory = rowNamesDirectory ?? FindDefaultDirectory();
        if (SourceDirectory == null || !Directory.Exists(SourceDirectory)) { SourceDirectory = null; return; }
        Load("EquipParamWeapon.json", _weapons);
        Load("EquipParamProtector.json", _armor);
        Load("EquipParamAccessory.json", _rings);
        Load("EquipParamGoods.json", _goods);
        Load("Magic.json", _spells);
    }

    void Load(string file, Dictionary<int, string> into)
    {
        string path = Path.Combine(SourceDirectory!, file);
        if (!File.Exists(path)) return;
        using var doc = JsonDocument.Parse(File.ReadAllBytes(path));
        foreach (var row in doc.RootElement.GetProperty("Entries").EnumerateArray())
        {
            var entries = row.GetProperty("Entries");
            if (entries.GetArrayLength() == 0) continue;
            string? name = entries[0].GetString();
            if (string.IsNullOrWhiteSpace(name) || name is "UNKNOWN" or "Empty") continue;
            into.TryAdd(row.GetProperty("ID").GetInt32(), name);
        }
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
                if (_weapons.TryGetValue(storedId, out var n) || !Loaded)
                    return new(cat, storedId, 0, InfusionOf(storedId), n);
                int row = storedId - storedId % 100;
                if (_weapons.TryGetValue(row, out n)) return new(cat, row, storedId % 100, InfusionOf(row), n);
                return new(cat, storedId, 0, null, null);
            }
            case DsrSaveLayout.TypeArmor:
            {
                if (_armor.TryGetValue(storedId, out var n) || !Loaded) return new(ItemCategory.Armor, storedId, 0, null, n);
                int row = storedId - storedId % 100;
                if (_armor.TryGetValue(row, out n)) return new(ItemCategory.Armor, row, storedId % 100, null, n);
                return new(ItemCategory.Armor, storedId, 0, null, null);
            }
            case DsrSaveLayout.TypeRing:
                return new(ItemCategory.Ring, storedId, 0, null, _rings.GetValueOrDefault(storedId));
            case DsrSaveLayout.TypeGoods:
                // DS1 files spells as goods; the Magic param tells them apart (sl2-analyzer does the same).
                if (_spells.TryGetValue(storedId, out var s)) return new(ItemCategory.Spell, storedId, 0, null, s);
                return new(ItemCategory.Goods, storedId, 0, null, _goods.GetValueOrDefault(storedId));
            default:
                return new(ItemCategory.Other, storedId, 0, null, null);
        }
    }

    /// <summary>Plain row-name lookups (no upgrade decoding).</summary>
    public string? WeaponName(int id) => _weapons.GetValueOrDefault(id);
    public string? ArmorName(int id) => _armor.GetValueOrDefault(id);
    public string? RingName(int id) => _rings.GetValueOrDefault(id);

    static string? InfusionOf(int weaponRowId)
    {
        int path = weaponRowId % 1000 / 100;
        return path == 0 ? null : InfusionNames[path];
    }

    static string? FindDefaultDirectory() => DsrPaths.FindUp(RelativeDir);
}

internal static class DsrPaths
{
    /// <summary>Walks up from the app and current directories to find a repo-relative path.</summary>
    public static string? FindUp(string relative)
    {
        foreach (var start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
            for (var dir = new DirectoryInfo(start); dir != null; dir = dir.Parent)
            {
                string candidate = Path.Combine(dir.FullName, relative);
                if (Directory.Exists(candidate) || File.Exists(candidate)) return candidate;
            }
        return null;
    }
}
