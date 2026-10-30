using System.Globalization;
using System.Text;
using DSCollection.Core.Model;
using DSCollection.Core.Common;

namespace DSCollection.Core.Migration;

// The master item catalog: one row per canonical item, with its id in each game.
// Data: data/items/master-items.tsv, built by ItemCatalogBuilder from Michael's tables and the Smithbox row names
// (rules and coverage: docs/migration.md). This file only loads and queries it, so a hand edit of the TSV takes effect
// without rebuilding the code. Every id follows the save READERS' conventions (see BaseId / PlannedId below).

/// <summary>What kind of item a catalog row is. Weapon, Shield and Catalyst share the weapon param in every game.</summary>
public enum CatalogCategory { Weapon, Shield, Catalyst, Armor, Ring, Spell, Ammo, Goods }

/// <summary>
/// Shared: the item may travel between games. GameBound: key items, progression goods, Estus, Darksign, covenant
/// items and gestures. They never leave their game: the migrator keeps the target slot's own copies and never writes
/// another game's.
/// </summary>
public enum ItemScope { Shared, GameBound }

/// <summary>Where a row's id in one game comes from.</summary>
public enum MappingSource
{
    /// <summary>No id in this game.</summary>
    None,
    /// <summary>The row was built from this game's own row names (the game the item was first listed in).</summary>
    Native,
    /// <summary>Michael's ds1-to-ds2-item-map.tsv "shared": the same item exists in both vanilla games.</summary>
    VanillaSameItem,
    /// <summary>DS2 id of a DS1 item that exists only with Michael's Echoes of Lordran mod, id written in Michael's table.</summary>
    ModEchoes,
    /// <summary>DS2 id of an Echoes of Lordran item derived from the id pattern seen in Michael's DS2 save. Not confirmed.</summary>
    ModEchoesInferred,
    /// <summary>DS3 row that exists only with Michael's Bonfire Collection mod (data/ref/ds2-weapon-rows.tsv, ds2-armor-rows.tsv).</summary>
    ModBonfire,
    /// <summary>Same normalized English name in the same item family and armor slot (Smithbox row names).</summary>
    NameMatch,
    /// <summary>A hand link: data/items/manual-links.tsv, or Michael's ds2-item-map.tsv "same item".</summary>
    Manual,
}

/// <summary>One game's view of a catalog row (its vanilla id, or one of its mod ids).</summary>
/// <param name="Id">Base id in this game (no upgrade level, no infusion), or null.</param>
/// <param name="AltIds">Other ids of this game that read as the same item (duplicate rows with the same name).</param>
/// <param name="MaxUpgrade">Highest reinforcement level on the normal path; 0 = cannot be reinforced; null = unknown.</param>
/// <param name="MaxBasis">How MaxUpgrade was found: infusable / no-infusion-rows (observed in the row names), rule, inferred.</param>
public sealed record GameMapping(int? Id, MappingSource Source, IReadOnlyList<int> AltIds, int? MaxUpgrade, string MaxBasis)
{
    public static GameMapping Empty { get; } = new(null, MappingSource.None, [], null, "");
    public bool Present => Id is not null;
    public bool IsMod => Source is MappingSource.ModBonfire or MappingSource.ModEchoes or MappingSource.ModEchoesInferred;
    /// <summary>The id was derived from a pattern, not given by a table: never written unless the caller opts in.</summary>
    public bool IsInferred => Source == MappingSource.ModEchoesInferred;
    /// <summary>The row names list infused variants of this weapon (DSR [Crystal].. rows, DS3 Heavy.. rows).</summary>
    public bool Infusable => MaxBasis == "infusable";
}

public sealed record CatalogItem
{
    public required string Key { get; init; }
    public required CatalogCategory Category { get; init; }
    /// <summary>Armor: head/chest/hands/legs. Weapon: bow. Goods: key, estus, progression, gesture, multiplayer, material, soul, consumable. Ring: covenant.</summary>
    public string Subtype { get; init; } = "";
    public ItemScope Scope { get; init; }
    public required string Name { get; init; }
    /// <summary>Vanilla (or native) ids.</summary>
    public GameMapping Dsr { get; init; } = GameMapping.Empty;
    public GameMapping Ds2 { get; init; } = GameMapping.Empty;
    public GameMapping Ds3 { get; init; } = GameMapping.Empty;
    /// <summary>DS2 id that exists only with Echoes of Lordran (given or inferred).</summary>
    public GameMapping Ds2Mod { get; init; } = GameMapping.Empty;
    /// <summary>DS3 row that exists only with Bonfire Collection.</summary>
    public GameMapping Ds3Mod { get; init; } = GameMapping.Empty;
    public string Notes { get; init; } = "";

    /// <summary>The vanilla id in <paramref name="game"/>.</summary>
    public GameMapping For(Game game) => game switch
    {
        Game.Dsr => Dsr,
        Game.Ds2 => Ds2,
        Game.Ds3 => Ds3,
        _ => throw new ArgumentOutOfRangeException(nameof(game)),
    };

    /// <summary>The mod-only id in <paramref name="game"/> (DSR has none).</summary>
    public GameMapping ModFor(Game game) => game switch
    {
        Game.Ds2 => Ds2Mod,
        Game.Ds3 => Ds3Mod,
        _ => GameMapping.Empty,
    };

    /// <summary>True when the item has any id (vanilla or mod) in <paramref name="game"/>.</summary>
    public bool InGame(Game game) => For(game).Present || ModFor(game).Present;

    public ItemCategory ModelCategory => ItemCatalog.ModelCategoryOf(Category);
    public bool IsWeaponFamily => Category is CatalogCategory.Weapon or CatalogCategory.Shield or CatalogCategory.Catalyst;
    /// <summary>Stackable items keep a quantity; weapons, armor, rings and spells are one entry per copy.</summary>
    public bool Stackable => Category is CatalogCategory.Goods or CatalogCategory.Ammo;
}

/// <summary>A directional "closest item" conversion (lossy, many-to-one): Michael's system-map and ds2-item-map rows.
/// The migrator only names them as a suggestion in the report; it never applies them on its own.</summary>
public sealed record ItemConversion(Game From, string FromKey, Game To, string ToKey, string Source, string Why);

/// <summary>Result of looking up a stored item in the catalog.</summary>
/// <param name="BaseId">The id with upgrade level and infusion removed (the catalog's key for this game).</param>
/// <param name="IsMod">True when the id is the row's mod id (Echoes / Bonfire Collection), false for its vanilla id.</param>
public sealed record CatalogHit(CatalogItem Item, int BaseId, bool IsMod, bool IsPrimary);

/// <summary>Loads data/items/master-items.tsv and answers id lookups for the three games.</summary>
public sealed class ItemCatalog
{
    public const string RelativePath = "data/items/master-items.tsv";
    public const string ConversionsFileName = "conversions.tsv";

    public static readonly string[] Columns =
    [
        "canonical_key", "category", "subtype", "scope", "display_name",
        "dsr_id", "ds2_id", "ds3_id", "dsr_source", "ds2_source", "ds3_source",
        "ds2_mod_id", "ds2_mod_source", "ds3_mod_id", "ds3_mod_source",
        "dsr_alt_ids", "ds2_alt_ids", "ds3_alt_ids", "dsr_max", "ds2_max", "ds3_max", "max_basis", "notes",
    ];

    readonly List<CatalogItem> _items;
    readonly Dictionary<string, CatalogItem> _byKey;
    // (game, param family, base id) -> hits; a family is weapon / armor / ring / goods (DS1 reuses small ids across params).
    readonly Dictionary<(Game, ItemFamily, int), List<CatalogHit>> _byId = new();
    readonly List<ItemConversion> _conversions;

    public IReadOnlyList<CatalogItem> Items => _items;
    public IReadOnlyList<ItemConversion> Conversions => _conversions;
    public string? SourcePath { get; }

    public ItemCatalog(IEnumerable<CatalogItem> items, IEnumerable<ItemConversion>? conversions = null, string? sourcePath = null)
    {
        _items = items.ToList();
        _byKey = new Dictionary<string, CatalogItem>(StringComparer.Ordinal);
        foreach (var it in _items)
        {
            if (!_byKey.TryAdd(it.Key, it)) throw new InvalidDataException($"duplicate canonical key '{it.Key}'");
            foreach (var g in AllGames)
            {
                var m = it.For(g);
                if (m.Id is int id) Index(g, it, id, false, true);
                foreach (var alt in m.AltIds) Index(g, it, alt, false, false);
                var mod = it.ModFor(g);
                if (mod.Id is int mid) Index(g, it, mid, true, true);
            }
        }
        _conversions = (conversions ?? []).ToList();
        SourcePath = sourcePath;
    }

    void Index(Game g, CatalogItem it, int id, bool mod, bool primary)
    {
        var k = (g, FamilyOf(it.Category), id);
        if (!_byId.TryGetValue(k, out var list)) _byId[k] = list = [];
        list.Add(new CatalogHit(it, id, mod, primary));
    }

    public static readonly Game[] AllGames = [Game.Dsr, Game.Ds2, Game.Ds3];

    public CatalogItem? this[string key] => _byKey.GetValueOrDefault(key);
    public bool Contains(string key) => _byKey.ContainsKey(key);

    // ------------------------------------------------------------------ id conventions

    /// <summary>
    /// Base id of a stored item as the reader reports it (<see cref="InventoryItem.Id"/>):
    /// DSR weapons: the reader gives base + infusionPath*100 (level separate), so the base is id - id % 1000;
    /// DS2: ItemParam id (upgrade and infusion are separate record bytes), so the id itself;
    /// DS3 weapons: full id = base + infusion*100 + level, so id - id % 10000.
    /// Ammo, armor, rings and goods are their own base id in all three games (the DSR reader already removes armor levels).
    /// </summary>
    public static int BaseId(Game game, ItemCategory category, int id) => (game, category) switch
    {
        (Game.Dsr, ItemCategory.Weapon) => id - id % 1000,
        (Game.Ds3, ItemCategory.Weapon) => id - id % 10000,
        _ => id,
    };

    /// <summary>
    /// The id a <see cref="PlannedItem"/> carries for <paramref name="game"/>: the reader's <see cref="InventoryItem.Id"/>
    /// convention, so a writer can compare its read-back field by field.
    /// DSR weapon: base + infusionPath*100 (level in Upgrade). DS2: base (Upgrade/Infusion separate). DS3 weapon: base + infusion*100 + level.
    /// </summary>
    public static int PlannedId(Game game, ItemCategory category, int baseId, int level, int infusionIndex) => (game, category) switch
    {
        (Game.Dsr, ItemCategory.Weapon) => baseId + infusionIndex * 100,
        (Game.Ds3, ItemCategory.Weapon) => baseId + infusionIndex * 100 + level,
        _ => baseId,
    };

    enum ItemFamily { Weapon, Armor, Ring, Goods }

    static ItemFamily FamilyOf(CatalogCategory c) => c switch
    {
        CatalogCategory.Weapon or CatalogCategory.Shield or CatalogCategory.Catalyst or CatalogCategory.Ammo => ItemFamily.Weapon,
        CatalogCategory.Armor => ItemFamily.Armor,
        CatalogCategory.Ring => ItemFamily.Ring,
        _ => ItemFamily.Goods,
    };

    static ItemFamily? FamilyOf(Game game, ItemCategory c) => c switch
    {
        ItemCategory.Weapon or ItemCategory.Ammo => ItemFamily.Weapon,
        ItemCategory.Armor => ItemFamily.Armor,
        ItemCategory.Ring => ItemFamily.Ring,
        ItemCategory.Goods or ItemCategory.Spell => ItemFamily.Goods,
        // DS2 gestures (63M) are read as Other (goods); DS3 covenant accessories are read as Other (rings).
        ItemCategory.Other => game == Game.Ds3 ? ItemFamily.Ring : ItemFamily.Goods,
        _ => null,
    };

    public static ItemCategory ModelCategoryOf(CatalogCategory c) => c switch
    {
        CatalogCategory.Weapon or CatalogCategory.Shield or CatalogCategory.Catalyst => ItemCategory.Weapon,
        CatalogCategory.Armor => ItemCategory.Armor,
        CatalogCategory.Ring => ItemCategory.Ring,
        CatalogCategory.Spell => ItemCategory.Spell,
        CatalogCategory.Ammo => ItemCategory.Ammo,
        _ => ItemCategory.Goods,
    };

    /// <summary>
    /// Finds the catalog row of a stored item (an id as the reader reports it). When one id is both a vanilla row and a
    /// mod row of another item (DS3 Alva armor 80000000-80003000 vs Bonfire Collection armor), <paramref name="preferMod"/>
    /// decides: false (default) reads it as the vanilla item.
    /// </summary>
    public CatalogHit? Find(Game game, ItemCategory category, int id, bool preferMod = false)
    {
        var fam = FamilyOf(game, category);
        if (fam == null) return null;
        int baseId = BaseId(game, category, id);
        if (!_byId.TryGetValue((game, fam.Value, baseId), out var hits) || hits.Count == 0)
        {
            // An exact id (a weapon row whose id does not end in zeros) may be indexed as is.
            if (baseId == id || !_byId.TryGetValue((game, fam.Value, id), out hits) || hits.Count == 0) return null;
        }
        if (hits.Count == 1) return hits[0];
        return hits.OrderByDescending(h => preferMod ? h.IsMod : !h.IsMod).ThenByDescending(h => h.IsPrimary).First();
    }

    public CatalogHit? Find(Game game, InventoryItem item, bool preferMod = false) => Find(game, item.Category, item.Id, preferMod);

    /// <summary>Ids of one game that more than one row claims (vanilla vs mod collisions; for the self-check and docs).</summary>
    public IEnumerable<(Game Game, int Id, IReadOnlyList<CatalogHit> Hits)> Collisions()
    {
        foreach (var kv in _byId)
            if (kv.Value.Select(h => h.Item.Key).Distinct().Count() > 1)
                yield return (kv.Key.Item1, kv.Key.Item3, kv.Value);
    }

    /// <summary>Rows that carry a vanilla id in <paramref name="game"/>, optionally only shared ones.</summary>
    public IEnumerable<CatalogItem> InGame(Game game, bool sharedOnly = false) =>
        _items.Where(i => i.For(game).Present && (!sharedOnly || i.Scope == ItemScope.Shared));

    /// <summary>The closest-item conversion Michael's tables suggest for <paramref name="key"/> into <paramref name="to"/>, if any.</summary>
    public ItemConversion? ConversionFor(string key, Game to) => _conversions.FirstOrDefault(c => c.FromKey == key && c.To == to);

    // ------------------------------------------------------------------ loading

    public static ItemCatalog Load(string? path = null)
    {
        path ??= FindUp(RelativePath) ?? throw new FileNotFoundException($"{RelativePath} not found above {AppContext.BaseDirectory}");
        var items = ParseTsv(File.ReadAllLines(path));
        string conv = Path.Combine(Path.GetDirectoryName(path)!, ConversionsFileName);
        var conversions = File.Exists(conv) ? ParseConversions(File.ReadAllLines(conv)) : [];
        return new ItemCatalog(items, conversions, path);
    }

    static ItemCatalog? _default;
    static readonly object Gate = new();

    /// <summary>The repo's catalog, loaded once (null if data/items/master-items.tsv cannot be found).</summary>
    public static ItemCatalog? Default
    {
        get
        {
            lock (Gate)
            {
                if (_default == null && FindUp(RelativePath) is { } p) _default = Load(p);
                return _default;
            }
        }
    }

    public static string? FindUp(string relative) => RepoPaths.FindUp(relative);

    public static List<CatalogItem> ParseTsv(IEnumerable<string> lines)
    {
        var list = new List<CatalogItem>();
        int[]? col = null;
        int lineNo = 0;
        foreach (var raw in lines)
        {
            lineNo++;
            if (raw.Length == 0 || raw[0] == '#') continue;
            var f = raw.Split('\t');
            if (col == null)
            {
                col = Columns.Select(c => Array.IndexOf(f, c)).ToArray();
                var missing = Columns.Where((c, i) => col[i] < 0).ToArray();
                if (missing.Length > 0) throw new InvalidDataException($"master-items.tsv header lacks {string.Join(", ", missing)}");
                continue;
            }
            string Get(string name) { int i = col[Array.IndexOf(Columns, name)]; return i < f.Length ? f[i].Trim() : ""; }
            try
            {
                var basis = ParseBasis(Get("max_basis"));
                GameMapping Map(string p) => new(
                    ParseInt(Get(p + "_id")), ParseSource(Get(p + "_source")), ParseIds(Get(p + "_alt_ids")),
                    ParseInt(Get(p + "_max")), basis.GetValueOrDefault(p, ""));
                GameMapping Mod(string p) => Get(p + "_mod_id") is { Length: > 0 } s
                    ? new GameMapping(ParseInt(s), ParseSource(Get(p + "_mod_source")), [], null, "")
                    : GameMapping.Empty;
                var item = new CatalogItem
                {
                    Key = Get("canonical_key"),
                    Category = Enum.Parse<CatalogCategory>(Get("category"), ignoreCase: true),
                    Subtype = Get("subtype"),
                    Scope = Get("scope") switch
                    {
                        "game-bound" => ItemScope.GameBound,
                        "shared" => ItemScope.Shared,
                        var s => throw new FormatException($"unknown scope '{s}'"),
                    },
                    Name = Get("display_name"),
                    Dsr = Map("dsr"),
                    Ds2 = Map("ds2"),
                    Ds3 = Map("ds3"),
                    Ds2Mod = Mod("ds2"),
                    Ds3Mod = Mod("ds3"),
                    Notes = Get("notes"),
                };
                if (item.Key.Length == 0) throw new FormatException("empty canonical_key");
                if (!item.Dsr.Present && !item.Ds2.Present && !item.Ds3.Present && !item.Ds2Mod.Present && !item.Ds3Mod.Present)
                    throw new FormatException($"'{item.Key}' has no id in any game");
                list.Add(item);
            }
            catch (Exception ex) when (ex is FormatException or ArgumentException or OverflowException)
            {
                throw new InvalidDataException($"master-items.tsv line {lineNo}: {ex.Message}", ex);
            }
        }
        return list;
    }

    static List<ItemConversion> ParseConversions(IEnumerable<string> lines)
    {
        var list = new List<ItemConversion>();
        bool header = true;
        foreach (var raw in lines)
        {
            if (raw.Length == 0 || raw[0] == '#') continue;
            if (header) { header = false; continue; }
            var f = raw.Split('\t');
            if (f.Length < 6) continue;
            list.Add(new ItemConversion(ParseGame(f[0]), f[1], ParseGame(f[2]), f[3], f[4], f[5]));
        }
        return list;
    }

    static Dictionary<string, string> ParseBasis(string s)
    {
        var d = new Dictionary<string, string>();
        foreach (var part in s.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            int c = part.IndexOf(':');
            if (c > 0) d[part[..c]] = part[(c + 1)..];
        }
        return d;
    }

    static int? ParseInt(string s) => s.Length == 0 ? null : int.Parse(s, CultureInfo.InvariantCulture);
    static IReadOnlyList<int> ParseIds(string s) =>
        s.Length == 0 ? [] : s.Split(';', StringSplitOptions.RemoveEmptyEntries).Select(x => int.Parse(x, CultureInfo.InvariantCulture)).ToArray();

    public static Game ParseGame(string s) => s.ToLowerInvariant() switch
    {
        "dsr" => Game.Dsr,
        "ds2" => Game.Ds2,
        "ds3" => Game.Ds3,
        _ => throw new FormatException($"unknown game '{s}'"),
    };

    public static string GameToken(Game g) => g switch { Game.Dsr => "dsr", Game.Ds2 => "ds2", _ => "ds3" };

    public static string SourceToken(MappingSource s) => s switch
    {
        MappingSource.None => "",
        MappingSource.Native => "native",
        MappingSource.VanillaSameItem => "vanilla-same-item",
        MappingSource.ModEchoes => "mod-echoes",
        MappingSource.ModEchoesInferred => "mod-echoes-inferred",
        MappingSource.ModBonfire => "mod-bonfire",
        MappingSource.NameMatch => "name-match",
        MappingSource.Manual => "manual",
        _ => throw new ArgumentOutOfRangeException(nameof(s)),
    };

    public static MappingSource ParseSource(string s) => s switch
    {
        "" => MappingSource.None,
        "native" => MappingSource.Native,
        "vanilla-same-item" => MappingSource.VanillaSameItem,
        "mod-echoes" => MappingSource.ModEchoes,
        "mod-echoes-inferred" => MappingSource.ModEchoesInferred,
        "mod-bonfire" => MappingSource.ModBonfire,
        "name-match" => MappingSource.NameMatch,
        "manual" => MappingSource.Manual,
        _ => throw new FormatException($"unknown mapping source '{s}'"),
    };

    public static string CategoryToken(CatalogCategory c) => c.ToString().ToLowerInvariant();

    /// <summary>Writes rows in the master-items.tsv format (comment lines, header, one line per row).</summary>
    public static string ToTsv(IEnumerable<CatalogItem> items, IEnumerable<string>? headerComments = null)
    {
        var sb = new StringBuilder();
        foreach (var c in headerComments ?? []) sb.Append("# ").Append(c).Append('\n');
        sb.Append(string.Join('\t', Columns)).Append('\n');
        static string N(int? v) => v?.ToString(CultureInfo.InvariantCulture) ?? "";
        foreach (var it in items)
        {
            static string Ids(IReadOnlyList<int> ids) => string.Join(';', ids);
            string Basis()
            {
                var parts = new List<string>();
                foreach (var (p, m) in new[] { ("dsr", it.Dsr), ("ds2", it.Ds2), ("ds3", it.Ds3) })
                    if (m.MaxBasis.Length > 0) parts.Add($"{p}:{m.MaxBasis}");
                return string.Join(' ', parts);
            }
            string[] f =
            [
                it.Key, CategoryToken(it.Category), it.Subtype, it.Scope == ItemScope.GameBound ? "game-bound" : "shared", Clean(it.Name),
                N(it.Dsr.Id), N(it.Ds2.Id), N(it.Ds3.Id),
                SourceToken(it.Dsr.Source), SourceToken(it.Ds2.Source), SourceToken(it.Ds3.Source),
                N(it.Ds2Mod.Id), SourceToken(it.Ds2Mod.Source), N(it.Ds3Mod.Id), SourceToken(it.Ds3Mod.Source),
                Ids(it.Dsr.AltIds), Ids(it.Ds2.AltIds), Ids(it.Ds3.AltIds),
                N(it.Dsr.MaxUpgrade), N(it.Ds2.MaxUpgrade), N(it.Ds3.MaxUpgrade),
                Basis(), Clean(it.Notes),
            ];
            sb.Append(string.Join('\t', f)).Append('\n');
        }
        return sb.ToString();
    }

    static string Clean(string s) => s.Replace('\t', ' ').Replace('\n', ' ').Replace('\r', ' ');
}
