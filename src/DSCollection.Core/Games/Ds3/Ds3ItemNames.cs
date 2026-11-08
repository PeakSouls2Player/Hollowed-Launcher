using System.Text.Json;
using DSCollection.Core.Common;
using DSCollection.Core.Model;

namespace DSCollection.Core.Games.Ds3;

/// <summary>What a typed DS3 item id means: category, param row, upgrade, infusion, name.</summary>
public sealed record Ds3ItemInfo(
    ItemCategory Category,
    int Id,
    int BaseRow,
    int Upgrade,
    string? Infusion,
    string? Name,
    bool Modded,
    string? Note);

/// <summary>
/// DS3 item id -> English name, from the Smithbox row names in data/ref/rownames/DS3/Param Row Names/English
/// (EquipParamWeapon, EquipParamProtector, EquipParamAccessory, EquipParamGoods, Magic), plus the DS2-in-DS3 mod rows
/// of BonfireCollection.sl2 from data/ref/ds2-weapon-rows.tsv (ds3Row 40000000-56730000) and ds2-armor-rows.tsv
/// (ds3Row 120000000-120444000; before 2026-10-30 Bonfire used 80000000+, which collided with vanilla rows).
///
/// Item ids carry a type nibble in the top 4 bits: 0 weapon, 1 armor, 2 ring, 4 goods. A weapon id is
/// base row + infusion * 100 + upgrade level (the infused rows exist in EquipParamWeapon, e.g. 2010100 "Heavy Longsword";
/// the level is not a row). Ammo (400000-499999) is a weapon row with no infusion or level.
/// </summary>
public sealed class Ds3ItemNames
{
    public const string RowNamesRelativeDir = "data/ref/rownames/DS3/Param Row Names/English";
    public const string RefRelativeDir = "data/ref";

    /// <summary>DS3 infusion index (hundreds digit of a weapon id) to name, checked against the infused rows of EquipParamWeapon.</summary>
    public static readonly IReadOnlyList<string> InfusionNames =
    [
        "", "Heavy", "Sharp", "Refined", "Simple", "Crystal", "Fire", "Chaos", "Lightning", "Deep", "Dark", "Poison",
        "Blood", "Raw", "Blessed", "Hollow",
    ];

    public const int FistsId = 110000;
    public const int BareArmorFirst = 900000, BareArmorLast = 903000;
    /// <summary>Hidden goods every character carries ("Dummy for PC animation reproduction when blood character is created").</summary>
    public const int HiddenDummyGoods = 94;

    readonly Dictionary<int, string> _weapons, _armor, _rings, _goods, _magic;
    readonly Dictionary<int, string> _modWeapons, _modArmor;
    readonly Dictionary<int, int> _modArmorSlot;

    public string? RowNamesDirectory { get; }
    public string? RefDirectory { get; }
    public bool Loaded => _weapons.Count > 0;
    public bool ModTablesLoaded => _modWeapons.Count > 0;

    static readonly string[] JsonFiles = ["EquipParamWeapon.json", "EquipParamProtector.json", "EquipParamAccessory.json", "EquipParamGoods.json", "Magic.json"];
    static readonly string[] TsvFiles = ["ds2-weapon-rows.tsv", "ds2-armor-rows.tsv"];

    sealed record ModTables(Dictionary<int, string> Weapons, Dictionary<int, string> Armor, Dictionary<int, int> ArmorSlot);

    public Ds3ItemNames(string? rowNamesDirectory = null, string? refDirectory = null)
    {
        RowNamesDirectory = rowNamesDirectory ?? FindUp(RowNamesRelativeDir);
        RefDirectory = refDirectory ?? FindUp(RefRelativeDir);
        // Both table sets are loaded once per process per folder (RowNameCache) and shared, read-only, by every instance.
        _weapons = _armor = _rings = _goods = _magic = _modWeapons = _modArmor = RowNameCache.Empty<string>();
        _modArmorSlot = RowNameCache.Empty<int>();
        if (RowNamesDirectory != null && Directory.Exists(RowNamesDirectory))
        {
            string dir = RowNamesDirectory;
            var t = RowNameCache.Get(nameof(Ds3ItemNames) + ".json", JsonFiles.Select(f => Path.Combine(dir, f)),
                () => JsonFiles.Select(f => LoadJson(Path.Combine(dir, f))).ToArray());
            (_weapons, _armor, _rings, _goods, _magic) = (t[0], t[1], t[2], t[3], t[4]);
        }
        if (RefDirectory != null && Directory.Exists(RefDirectory))
        {
            string dir = RefDirectory;
            var m = RowNameCache.Get(nameof(Ds3ItemNames) + ".tsv", TsvFiles.Select(f => Path.Combine(dir, f)), () =>
            {
                Dictionary<int, string> weapons = [], armor = [];
                Dictionary<int, int> slots = [];
                LoadTsv(Path.Combine(dir, TsvFiles[0]), weapons);
                LoadTsv(Path.Combine(dir, TsvFiles[1]), armor, slots);
                // GearPort's DS1 gear in DS3 (data/items/gear-ports.tsv, installed in the same Bonfire Collection build): mod rows too.
                // Port ids are numbered one after another (110004000 Shadow Mask, 110005000 Shadow Garb...), so their thousands
                // digit is not the piece (95 of 159 read 4-9). The piece is the source's: every DS3 armour port is DS1 gear, and
                // DSR armour ids keep head/body/arms/legs in the thousands digit as DS3's do.
                foreach (var gp in Migration.GearPorts.All.Where(g => g.Game == Game.Ds3))
                {
                    if (!gp.IsArmor) { weapons.TryAdd(gp.Id, gp.Name); continue; }
                    if (armor.TryAdd(gp.Id, gp.Name)) slots.TryAdd(gp.Id, ArmorPortPiece(gp));
                }
                return new ModTables(weapons, armor, slots);
            });
            (_modWeapons, _modArmor, _modArmorSlot) = (m.Weapons, m.Armor, m.ArmorSlot);
        }
    }

    /// <summary>The armour piece (0 head, 1 body, 2 arms, 3 legs) of a GearPort armour port in DS3: its DS1 source's thousands
    /// digit; -1 when the source is not DS1 armour (the writer then refuses the row rather than guess).</summary>
    public static int ArmorPortPiece(Migration.GearPort gp) =>
        gp.SourceGame == Game.Dsr && gp.SourceId / 1000 % 10 is var d and >= 0 and <= 3 ? d : -1;

    static Dictionary<int, string> LoadJson(string path)
    {
        var into = new Dictionary<int, string>();
        if (!File.Exists(path)) return into;
        using var doc = JsonDocument.Parse(File.ReadAllBytes(path));
        foreach (var e in doc.RootElement.GetProperty("Entries").EnumerateArray())
        {
            int id = e.GetProperty("ID").GetInt32();
            string name = e.TryGetProperty("Entries", out var names) && names.GetArrayLength() > 0 ? names[0].GetString() ?? "" : "";
            name = name.Trim();
            if (name.Length > 0) into.TryAdd(id, name);
        }
        return into;
    }

    static void LoadTsv(string path, Dictionary<int, string> into, Dictionary<int, int>? slotInto = null)
    {
        if (!File.Exists(path)) return;
        foreach (var line in File.ReadLines(path))
        {
            if (line.Length == 0 || line[0] == '#') continue;
            var cols = line.Split('\t');
            if (cols.Length < 4 || !int.TryParse(cols[1], out int row)) continue;
            string name = cols[3];
            int jp = name.IndexOf(" -- ", StringComparison.Ordinal); // "English -- Japanese" rows keep the English part
            if (jp >= 0) name = name[..jp];
            into.TryAdd(row, name.Trim());
            if (slotInto != null && int.TryParse(cols[2], out int slot)) slotInto.TryAdd(row, slot);
        }
    }

    static string? FindUp(string relative) => RepoPaths.FindUp(relative, RepoPaths.Kind.Directory);

    /// <summary>Estus Flask (goods 150-171) or Ashen Estus Flask (190-211): two ids per flask level (+0 to +10).</summary>
    public static bool IsEstus(int goodsId) => goodsId is >= 150 and <= 171 or >= 190 and <= 211;

    /// <summary>The empty-flask id of a flask level (even id). Source: er-save-manager catalog.py ("even = empty, odd = filled,
    /// quantity = charges"); consistent with Michael's saves (a fresh Knight holds 151 x3 and 191 x1; a Knight that drank all
    /// three charges holds 150).</summary>
    public static bool IsEmptyEstus(int goodsId) => IsEstus(goodsId) && goodsId % 2 == 0;

    public bool IsVanillaWeaponRow(int row) => _weapons.ContainsKey(row);
    public bool IsVanillaArmorRow(int row) => _armor.ContainsKey(row);
    public bool IsModWeaponRow(int row) => _modWeapons.ContainsKey(row);
    public bool IsModArmorRow(int row) => _modArmor.ContainsKey(row);
    /// <summary>Named EquipParamGoods or Magic row (spells are goods).</summary>
    public bool IsGoodsRow(int id) => _goods.ContainsKey(id) || _magic.ContainsKey(id);
    public bool IsMagicRow(int id) => _magic.ContainsKey(id);
    /// <summary>Named EquipParamAccessory row (rings, and covenants below 20000).</summary>
    public bool IsAccessoryRow(int id) => _rings.ContainsKey(id);
    /// <summary>Armour piece (0 head, 1 chest, 2 hands, 3 legs) of a DS2-in-DS3 mod armour row, from the slot column of
    /// ds2-armor-rows.tsv; null when the row is not a mod row. Mod rows do not follow the vanilla thousands-digit rule.</summary>
    public int? ModArmorSlot(int row) => _modArmorSlot.TryGetValue(row, out int s) ? s : null;

    /// <summary>True for ids that only exist as DS2-in-DS3 mod rows (vanilla DS3 has no row with that id).</summary>
    public bool IsUnambiguouslyModded(uint typedId)
    {
        int id = (int)(typedId & 0x0FFFFFFF);
        return (typedId >> 28) switch
        {
            0 => _modWeapons.ContainsKey(id - id % 10000) && !_weapons.ContainsKey(id - id % 100),
            1 => _modArmor.ContainsKey(id) && !_armor.ContainsKey(id),
            _ => false,
        };
    }

    /// <summary>Decodes a typed item id. <paramref name="modded"/>: prefer the DS2-in-DS3 mod rows where they exist.</summary>
    public Ds3ItemInfo Describe(uint typedId, bool modded)
    {
        int kind = (int)(typedId >> 28);
        int id = (int)(typedId & 0x0FFFFFFF);
        switch (kind)
        {
            case 0: return DescribeWeapon(id, modded);
            case 1:
            {
                if (modded && _modArmor.TryGetValue(id, out var mn))
                    return new(ItemCategory.Armor, id, id, 0, null, mn, true,
                        _armor.ContainsKey(id) ? $"id {id} is both vanilla '{_armor[id]}' and DS2-mod '{mn}'; mod name used" : null);
                return new(ItemCategory.Armor, id, id, 0, null, _armor.GetValueOrDefault(id), false, null);
            }
            case 2:
                // Covenant items are accessory rows below the first real ring (Life Ring 20000).
                return new(id < 20000 ? ItemCategory.Other : ItemCategory.Ring, id, id, 0, null, _rings.GetValueOrDefault(id), false,
                    id < 20000 ? "covenant" : null);
            case 4:
            {
                // A GearPort spell port (Bonfire Collection build only) reads as the spell it is.
                var port = _goods.ContainsKey(id) || _magic.ContainsKey(id) ? null : Migration.SpellPorts.Get(Game.Ds3, id);
                bool spell = _magic.ContainsKey(id) || port != null;
                string? name = _goods.GetValueOrDefault(id) ?? _magic.GetValueOrDefault(id) ?? port?.Name;
                return new(spell ? ItemCategory.Spell : ItemCategory.Goods, id, id, 0, null, name, false, null);
            }
            default:
                return new(ItemCategory.Other, id, id, 0, null, null, false, $"unknown item type nibble {kind}");
        }
    }

    static string? Inf(int i) => i > 0 && i < InfusionNames.Count ? InfusionNames[i] : null;

    Ds3ItemInfo DescribeWeapon(int id, bool modded)
    {
        if (id is >= 400000 and < 500000)
            return new(ItemCategory.Ammo, id, id, 0, null, _weapons.GetValueOrDefault(id), false, null);

        int upgrade = id % 100;
        int row = id - upgrade;            // infused row (exists in EquipParamWeapon for infusable weapons)
        int infusion = row % 10000 / 100;
        int baseRow = row - infusion * 100;

        if (modded || !_weapons.ContainsKey(row))
        {
            if (_modWeapons.TryGetValue(baseRow, out var mn))
                return new(ItemCategory.Weapon, id, baseRow, upgrade, Inf(infusion), mn, true,
                    "DS2-in-DS3 mod row; upgrade/infusion digits assumed to follow the DS3 rule (unverified)");
        }
        if (Inf(infusion) != null && _weapons.TryGetValue(baseRow, out var baseName))
            return new(ItemCategory.Weapon, id, baseRow, upgrade, InfusionNames[infusion], baseName, false, null);
        if (_weapons.TryGetValue(row, out var rowName))
            return new(ItemCategory.Weapon, id, row, upgrade, null, rowName, false, null);
        if (_weapons.TryGetValue(id, out var exact))
            return new(ItemCategory.Weapon, id, id, 0, null, exact, false, null);
        return new(ItemCategory.Weapon, id, baseRow, upgrade, Inf(infusion), null, false,
            "no row name for this weapon id");
    }
}
