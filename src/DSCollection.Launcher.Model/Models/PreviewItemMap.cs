using System.Text.Json;
using DSCollection.Core.Model;

namespace DSCollection.Launcher.Model.Models;

/// <summary>
/// Finds the DS3 row to draw for a DS2 or DSR item, so a character from any game can be shown on the DS3 body.
/// Preview only: this is not the item mapping the save sync uses.
/// Order: DSR goes to DS2 through Echoes of Lordran's item map (data/ref/ds1-to-ds2-item-map.tsv); DS2 goes to
/// DS3 through Bonfire Collection's rows (ds2-weapon-rows.tsv, ds2-armor-rows.tsv); anything left is matched by
/// its English name against DS3's own rows (Elite Knight Helm is a DS3 item too).
/// </summary>
public sealed class PreviewItemMap
{
    readonly Dictionary<int, int> _ds1ToDs2 = new();
    readonly Dictionary<int, int> _ds2WeaponToDs3 = new(), _ds2ArmorToDs3 = new();
    readonly Dictionary<int, int> _ds3ToDs2Weapon = new(), _ds3ToDs2Armor = new();
    readonly Dictionary<string, int> _ds3WeaponByName = new(StringComparer.OrdinalIgnoreCase), _ds3ArmorByName = new(StringComparer.OrdinalIgnoreCase);

    public PreviewItemMap(string? refDir = null)
    {
        // Look for a file, not the folder: a build output can hold a data/ref with only paramdefs in it.
        refDir ??= Path.GetDirectoryName(DataFiles.FindUp(Path.Combine("data", "ref", "ds2-weapon-rows.tsv")) ?? "");
        if (string.IsNullOrEmpty(refDir)) return;
        foreach (var c in Rows(Path.Combine(refDir, "ds1-to-ds2-item-map.tsv")))
            if (c.Length >= 6 && int.TryParse(c[1], out int ds1) && int.TryParse(c[5], out int ds2) && c[0] != "ds1_param")
                _ds1ToDs2.TryAdd(Key(c[0].Contains("Protector") ? ItemCategory.Armor : ItemCategory.Weapon, ds1), ds2);
        foreach (var c in Rows(Path.Combine(refDir, "ds2-weapon-rows.tsv")))
            if (c.Length >= 2 && int.TryParse(c[0], out int a) && int.TryParse(c[1], out int b)) { _ds2WeaponToDs3.TryAdd(a, b); _ds3ToDs2Weapon.TryAdd(b, a); }
        foreach (var c in Rows(Path.Combine(refDir, "ds2-armor-rows.tsv")))
            if (c.Length >= 2 && int.TryParse(c[0], out int a) && int.TryParse(c[1], out int b)) { _ds2ArmorToDs3.TryAdd(a, b); _ds3ToDs2Armor.TryAdd(b, a); }
        string names = Path.Combine(refDir, "rownames", "DS3", "Param Row Names", "English");
        LoadNames(Path.Combine(names, "EquipParamWeapon.json"), _ds3WeaponByName, id => id % 10000 == 0);
        LoadNames(Path.Combine(names, "EquipParamProtector.json"), _ds3ArmorByName, _ => true);
    }

    /// <summary>The DS3 row to draw, or null when nothing maps. <paramref name="name"/> is the item's name in its own game.</summary>
    public int? ToDs3(Game game, ItemCategory category, int id, string? name)
    {
        if (game == Game.Ds3) return id;
        if (category is not (ItemCategory.Weapon or ItemCategory.Armor)) return null;
        int? ds2 = game == Game.Ds2 ? id : _ds1ToDs2.TryGetValue(Key(category, id), out int m) ? m : null;
        if (ds2 is int d2)
        {
            var table = category == ItemCategory.Weapon ? _ds2WeaponToDs3 : _ds2ArmorToDs3;
            if (table.TryGetValue(d2, out int ds3)) return ds3;
            // DS2 item ids of armor are the ArmorParam row + 10000000 (Tseldora Cap: item 22460100, ArmorParam 12460100).
            if (category == ItemCategory.Armor && table.TryGetValue(d2 - 10_000_000, out ds3)) return ds3;
        }
        if (name != null && (category == ItemCategory.Weapon ? _ds3WeaponByName : _ds3ArmorByName).TryGetValue(name.Trim(), out int byName))
            return byName;
        return null;
    }

    /// <summary>
    /// The DS2 item a DS3 item is Bonfire Collection's port of (Lion Warrior Helm 120261000: ArmorParam 13081100; a weapon by its
    /// base row, upgrade and infusion digits dropped), or null for DS3's own items.
    /// </summary>
    public int? Ds3ToDs2(ItemCategory category, int id) => category switch
    {
        ItemCategory.Armor => _ds3ToDs2Armor.TryGetValue(id, out int a) ? a : null,
        ItemCategory.Weapon => _ds3ToDs2Weapon.TryGetValue(id - id % 10000, out int w) ? w : null,
        _ => null,
    };

    static int Key(ItemCategory category, int id) => category == ItemCategory.Armor ? -id - 1 : id;

    static IEnumerable<string[]> Rows(string path)
    {
        if (!File.Exists(path)) yield break;
        foreach (var line in File.ReadLines(path))
            if (line.Length > 0 && line[0] != '#') yield return line.Split('\t');
    }

    static void LoadNames(string path, Dictionary<string, int> into, Func<int, bool> keep)
    {
        if (!File.Exists(path)) return;
        using var doc = JsonDocument.Parse(File.ReadAllBytes(path));
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in doc.RootElement.GetProperty("Entries").EnumerateArray())
        {
            int id = e.GetProperty("ID").GetInt32();
            if (!keep(id) || !e.TryGetProperty("Entries", out var n) || n.GetArrayLength() == 0) continue;
            string name = (n[0].GetString() ?? "").Trim();
            if (name.Length == 0) continue;
            // A name used by two rows is ambiguous: drop it rather than guess.
            if (!seen.Add(name)) into.Remove(name);
            else into[name] = id;
        }
    }
}
