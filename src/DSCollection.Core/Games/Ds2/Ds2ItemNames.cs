using System.Text.Json;
using DSCollection.Core.Common;
using DSCollection.Core.Model;

namespace DSCollection.Core.Games.Ds2;

/// <summary>
/// ItemParam id -> English name, from the Smithbox row-name files in data/ref/rownames/DS2S/Param Row Names/English
/// (ItemParam.json covers weapons, shields, armor, spells, rings and goods; ArmorParam/RingParam/SpellParam are the
/// fallbacks). Every DS2 inventory id is an ItemParam id. Equipped armor is stored as an ArmorParam id, which the reader
/// converts (+10,000,000) before lookup.
/// </summary>
public sealed class Ds2ItemNames
{
    public const string RelativeDir = "data/ref/rownames/DS2S/Param Row Names/English";
    readonly Dictionary<int, string> _names;

    /// <summary>Where the names were loaded from, or null if the directory was not found.</summary>
    public string? SourceDirectory { get; }

    // ItemParam first: it is the inventory's own param. The others only fill gaps.
    static readonly (string File, int IdOffset)[] Files =
        [("ItemParam.json", 0), ("RingParam.json", 0), ("SpellParam.json", 0), ("ArmorParam.json", Ds2SaveLayout.ArmorParamToItemParam)];

    public Ds2ItemNames(string? rowNamesDirectory = null)
    {
        SourceDirectory = rowNamesDirectory ?? FindDefaultDirectory();
        if (SourceDirectory == null || !Directory.Exists(SourceDirectory)) { SourceDirectory = null; _names = RowNameCache.Empty<string>(); return; }
        string dir = SourceDirectory;
        // Loaded once per process for this folder (RowNameCache); the merge order is the one above.
        _names = RowNameCache.Get(nameof(Ds2ItemNames), Files.Select(f => Path.Combine(dir, f.File)), () =>
        {
            var names = new Dictionary<int, string>();
            foreach (var (file, offset) in Files) Load(Path.Combine(dir, file), offset, names);
            return names;
        });
    }

    static void Load(string path, int idOffset, Dictionary<int, string> into)
    {
        if (!File.Exists(path)) return;
        using var doc = JsonDocument.Parse(File.ReadAllBytes(path));
        foreach (var row in doc.RootElement.GetProperty("Entries").EnumerateArray())
        {
            int id = row.GetProperty("ID").GetInt32();
            var entries = row.GetProperty("Entries");
            if (entries.GetArrayLength() == 0) continue;
            string? name = entries[0].GetString();
            if (string.IsNullOrWhiteSpace(name) || name is "UNKNOWN" or "Empty") continue;
            if (name.Contains(" -- ")) continue; // untranslated developer rows ("1001 [Body] - Head -- ...")
            into.TryAdd(id + idOffset, name);
        }
    }

    /// <summary>The English name of an ItemParam id, or null if the row-name files do not name it.</summary>
    public string? Get(int itemParamId) => _names.GetValueOrDefault(itemParamId);

    public bool Loaded => _names.Count > 0;

    /// <summary>
    /// Category by ItemParam id range (Michael's ds2-re-notes "Item id ranges by kind", checked against the row names):
    /// weapons 1M-9.99M and shields 11M-19.99M, armor 21M-29.99M, spells 31M-39.99M, rings 40M-49.99M,
    /// ammo 60,760,000-60,969,999, gestures 63M (Other), other goods/keys 50M-69.99M.
    /// </summary>
    public static ItemCategory Categorize(int id) => id switch
    {
        >= 1_000_000 and < 10_000_000 => ItemCategory.Weapon,
        >= 11_000_000 and < 20_000_000 => ItemCategory.Weapon,
        >= 21_000_000 and < 30_000_000 => ItemCategory.Armor,
        >= 31_000_000 and < 40_000_000 => ItemCategory.Spell,
        >= 40_000_000 and < 50_000_000 => ItemCategory.Ring,
        >= 60_760_000 and < 60_970_000 => ItemCategory.Ammo,
        >= 63_000_000 and < 64_000_000 => ItemCategory.Other,
        >= 50_000_000 and < 70_000_000 => ItemCategory.Goods,
        _ => ItemCategory.Other,
    };

    static string? FindDefaultDirectory() => RepoPaths.FindUp(RelativeDir, RepoPaths.Kind.Directory);
}
