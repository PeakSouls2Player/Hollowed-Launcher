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
    /// <summary>A row of the cross-game item standard (data/items/standard/item-standard.tsv): goods, rings, ammo, covenants.</summary>
    Standard,
    /// <summary>A spell GearPort ported into the game (data/items/spell-ports.tsv); exists only with the Collection's mods.</summary>
    ModGearPort,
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
    public bool IsMod => Source is MappingSource.ModBonfire or MappingSource.ModEchoes or MappingSource.ModEchoesInferred or MappingSource.ModGearPort;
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
    /// <summary>DSR row that exists only with the Collection's DSR param patch (GearPort spell ports).</summary>
    public GameMapping DsrMod { get; init; } = GameMapping.Empty;
    public string Notes { get; init; } = "";
    /// <summary>Set for goods, rings, ammo and covenant items: the row comes from the item standard
    /// (data/items/standard/item-standard.tsv), whose rule the migrator follows. Null for master-items.tsv rows.</summary>
    public StandardInfo? Standard { get; init; }

    /// <summary>The vanilla id in <paramref name="game"/>.</summary>
    public GameMapping For(Game game) => game switch
    {
        Game.Dsr => Dsr,
        Game.Ds2 => Ds2,
        Game.Ds3 => Ds3,
        _ => throw new ArgumentOutOfRangeException(nameof(game)),
    };

    /// <summary>The mod-only id in <paramref name="game"/> (DSR: GearPort spell ports only).</summary>
    public GameMapping ModFor(Game game) => game switch
    {
        Game.Dsr => DsrMod,
        Game.Ds2 => Ds2Mod,
        Game.Ds3 => Ds3Mod,
        _ => GameMapping.Empty,
    };

    /// <summary>True when the item has any id (vanilla or mod) in <paramref name="game"/>.</summary>
    public bool InGame(Game game) => For(game).Present || ModFor(game).Present;

    /// <summary>
    /// The most of native item <paramref name="id"/> a plan writes into one stack in <paramref name="game"/>: the item standard's
    /// <c>max_num</c> for that row (observed: taken from the params, DSR from Michael's patched params), never above what the
    /// game's writer accepts (<see cref="ItemCatalog.WriterStackCap"/>). A row without max_num gets the writer's cap, which was
    /// the assumed hold cap before the standard had the column. See <see cref="ItemCatalog.HoldCapOf"/>.
    /// </summary>
    public int HoldCap(Game game, int id) => ItemCatalog.HoldCapOf(game, this, id).Cap;

    /// <summary>The standard's <c>max_num</c> of native item <paramref name="id"/> in <paramref name="game"/>, or null (no standard
    /// row, an inferred Echoes id, or a standard file without the column).</summary>
    public int? HoldCapFromStandard(Game game, int id) => Standard?.Native(game, id)?.MaxNum;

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
    /// <summary>Old catalog keys (goods, rings, ammo before the item standard) -> standard ids, for launcher files written
    /// before the switch. Generated by ItemCatalogBuilder.</summary>
    public const string AliasesRelativePath = "data/items/key-aliases.tsv";
    /// <summary>Standard ids an earlier item standard had -> the id that replaced them (ours, hand-kept). ItemCatalogBuilder
    /// turns each line into a key-aliases.tsv line; the loader reads only key-aliases.tsv.</summary>
    public const string RenamesRelativePath = "data/items/standard-renames.tsv";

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
    readonly Dictionary<string, string> _aliases;

    public IReadOnlyList<CatalogItem> Items => _items;
    public IReadOnlyList<ItemConversion> Conversions => _conversions;
    public string? SourcePath { get; }
    /// <summary>The item standard the goods, ring, ammo and covenant rows came from (null for a catalog built without it).</summary>
    public ItemStandard? Standard { get; }
    /// <summary>Old key -> standard id (see <see cref="AliasesRelativePath"/>).</summary>
    public IReadOnlyDictionary<string, string> Aliases => _aliases;
    /// <summary>What loading noticed (master rows the standard replaced, ...).</summary>
    public IReadOnlyList<string> LoadNotes { get; }
    /// <summary>DS2 ids <see cref="Load"/> dropped because their mod is not in the Collection's DS2 (<see cref="Ds2ModAllowed"/>):
    /// the Echoes of Lordran ids. A DS2 slot record with one of them is not the game's item: the migrator moves it to the vault.</summary>
    public IReadOnlySet<int> ExcludedDs2Ids { get; init; } = new HashSet<int>();

    public ItemCatalog(IEnumerable<CatalogItem> items, IEnumerable<ItemConversion>? conversions = null, string? sourcePath = null,
        ItemStandard? standard = null, IReadOnlyDictionary<string, string>? aliases = null, IReadOnlyList<string>? loadNotes = null)
    {
        _items = items.ToList();
        _byKey = new Dictionary<string, CatalogItem>(StringComparer.Ordinal);
        foreach (var it in _items)
        {
            if (!_byKey.TryAdd(it.Key, it)) throw new InvalidDataException($"duplicate canonical key '{it.Key}'");
            if (it.Standard is { } std)
            {
                // Standard rows are indexed by the family the save reader reports for each native row (DS3 covenants are
                // read as Other = ring family, DS2 Echoes arrows 66M as Goods), so a lookup by reader category finds them.
                foreach (var n in std.Natives)
                    if (n.Id is int nid)
                    {
                        var m = n.IsMod ? it.ModFor(n.Game) : it.For(n.Game);
                        Index(n.Game, it, nid, n.IsMod, m.Id == nid, FamilyOf(n.Game, n.ReaderCategory) ?? FamilyOf(it.Category));
                    }
                continue;
            }
            foreach (var g in AllGames)
            {
                var m = it.For(g);
                if (m.Id is int id) Index(g, it, id, false, true);
                foreach (var alt in m.AltIds) Index(g, it, alt, false, false);
                var mod = it.ModFor(g);
                if (mod.Id is int mid) Index(g, it, mid, true, true);
                foreach (var alt in mod.AltIds) Index(g, it, alt, true, false);
            }
        }
        _conversions = (conversions ?? []).ToList();
        SourcePath = sourcePath;
        Standard = standard;
        _aliases = new Dictionary<string, string>(aliases ?? new Dictionary<string, string>(), StringComparer.Ordinal);
        LoadNotes = loadNotes ?? [];
    }

    void Index(Game g, CatalogItem it, int id, bool mod, bool primary) => Index(g, it, id, mod, primary, FamilyOf(it.Category));

    void Index(Game g, CatalogItem it, int id, bool mod, bool primary, ItemFamily family)
    {
        var k = (g, family, id);
        if (!_byId.TryGetValue(k, out var list)) _byId[k] = list = [];
        list.Add(new CatalogHit(it, id, mod, primary));
    }

    /// <summary>The row of <paramref name="key"/>, following <see cref="Aliases"/> for an old key.</summary>
    public CatalogItem? Resolve(string key) => _byKey.GetValueOrDefault(key) ?? (_aliases.TryGetValue(key, out var k) ? _byKey.GetValueOrDefault(k) : null);

    public static readonly Game[] AllGames = [Game.Dsr, Game.Ds2, Game.Ds3];

    /// <summary>
    /// The largest stack the game's save writer accepts for an item it adds (observed in the writers): DSR ammo 999 and every
    /// other DSR stack 99 (DsrSaveWriter checks DSRSave's MaxStackCount, which is 999 for every DSR ammo row and agrees with the
    /// standard's max_num for every DSR goods and ring row); DS2 99 (Ds2SaveWriter MaxStack, alfizari's editor cap); DS3 99
    /// (Ds3SaveWriter MaxHeldStack). Before the item standard had max_num these were also the assumed hold caps (inferred from
    /// the wikis).
    /// </summary>
    public static int WriterStackCap(Game game, CatalogCategory category) => game == Game.Dsr && category == CatalogCategory.Ammo ? 999 : 99;

    /// <summary>
    /// The hold cap of <paramref name="id"/> for <paramref name="item"/> in <paramref name="game"/> and where it comes from:
    /// "max_num" (the standard's column, observed in the params), "writer" (max_num is higher than the writer accepts, e.g. DS2
    /// Iron Arrow max_num 999 but Ds2SaveWriter caps every stack at 99), or "assumed" (no max_num: the writer's cap).
    /// </summary>
    public static (int Cap, string Basis) HoldCapOf(Game game, CatalogItem item, int id)
    {
        int writer = WriterStackCap(game, item.Category);
        return item.HoldCapFromStandard(game, id) switch
        {
            int m when m <= writer => (m, "max_num"),
            int => (writer, "writer"),
            null => (writer, "assumed"),
        };
    }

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
    /// mod row of another item (none since Bonfire Collection moved its DS2 armor to 120000000+), <paramref name="preferMod"/>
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

    /// <summary>False: the Collection's DS2 pack (C:\Modding\Ds2Collection\pack) is vanilla DS2 plus GearPort, so Echoes-only
    /// DS2 ids (ModEchoes / ModEchoesInferred) are not attached when the catalog loads.</summary>
    public const bool EchoesContentInDs2 = false;

    /// <summary>The one switch for mod ids in DS2: GearPort's rows (spell ports) are Collection content; Echoes of Lordran's
    /// (master-items.tsv mod-echoes / mod-echoes-inferred, the item standard's DS2 mod rows) only with <see cref="EchoesContentInDs2"/>.</summary>
    public static bool Ds2ModAllowed(MappingSource source) =>
        source == MappingSource.ModGearPort || (EchoesContentInDs2 && source is MappingSource.ModEchoes or MappingSource.ModEchoesInferred);

    /// <summary>
    /// Loads master-items.tsv (weapons, shields, catalysts, armor, spells, and the few goods the standard leaves out:
    /// gestures) and the item standard (goods, rings, ammo, covenants), plus conversions.tsv, standard-overrides.tsv and
    /// key-aliases.tsv. The standard, the overrides and the aliases are required: each is looked for next to the catalog
    /// (standard/item-standard.tsv, standard-overrides.tsv, key-aliases.tsv), then above the app folder. A master row of
    /// the goods/ring/ammo families that shares an id with the standard is dropped (the standard is the source of truth).
    /// </summary>
    public static ItemCatalog Load(string? path = null, string? standardPath = null)
    {
        path ??= FindUp(RelativePath) ?? throw new FileNotFoundException($"{RelativePath} not found above {AppContext.BaseDirectory}");
        var master = ParseTsv(File.ReadAllLines(path));
        string dir = Path.GetDirectoryName(path)!;
        string conv = Path.Combine(dir, ConversionsFileName);
        var conversions = File.Exists(conv) ? ParseConversions(File.ReadAllLines(conv)) : [];
        standardPath ??= Beside(dir, "standard/item-standard.tsv", ItemStandard.RelativePath)
            ?? throw new FileNotFoundException($"{ItemStandard.RelativePath} (the item standard: goods, rings, ammo, covenants) not found next to {path} or above {AppContext.BaseDirectory}");
        // The overrides and the aliases are required too: without the overrides King's Ring and Covenant of Artorias would
        // silently become shared (displaced from a slot written over: audit fix 3), without the aliases an old launcher
        // file's goods/rings/ammo would all read as unknown keys and the inferred Echoes ids would be lost.
        string overridesPath = Beside(dir, "standard-overrides.tsv", ItemStandard.OverridesRelativePath)
            ?? throw new FileNotFoundException($"{ItemStandard.OverridesRelativePath} not found next to {path} or above {AppContext.BaseDirectory}");
        var standard = ItemStandard.Load(standardPath, overridesPath);
        var aliasPath = Beside(dir, "key-aliases.tsv", AliasesRelativePath)
            ?? throw new FileNotFoundException($"{AliasesRelativePath} not found next to {path} or above {AppContext.BaseDirectory}");
        var aliasLines = File.ReadAllLines(aliasPath);
        var aliases = ParseAliases(aliasLines);
        var std = AttachInferred(standard.ToCatalogItems(ItemStandard.VanillaFromRowNames()), ParseInferred(aliasLines));
        var (items, notes) = Merge(master, std);
        // The Collection's DS2 pack carries no Echoes of Lordran content (Michael 2026-11-03: Echoes was a source of code and
        // tooling only), so DS2 mod ids that exist only with Echoes are dropped: the launcher never writes them into a DS2 save.
        var excluded = new HashSet<int>();
        items = items.Select(i => WithoutDisallowedDs2Mods(i, excluded))
                     // a row that only existed as an Echoes item (e.g. its DS2 copies of DS1 keys and covenant rings) goes too
                     .Where(i => i.Dsr.Present || i.Ds2.Present || i.Ds3.Present || i.DsrMod.Present || i.Ds2Mod.Present || i.Ds3Mod.Present)
                     .ToList();
        // GearPort's spell ports (spell-ports.tsv) are hand data next to the generated catalog, attached as mod ids.
        string portsPath = Path.Combine(dir, "spell-ports.tsv");
        if (File.Exists(portsPath)) items = SpellPorts.Attach(items, SpellPorts.Parse(File.ReadLines(portsPath)), notes);
        // GearPort's weapon and armour ports (gear-ports.tsv): the same item as their source, attached as mod ids.
        string gearPath = Path.Combine(dir, "gear-ports.tsv");
        if (File.Exists(gearPath)) items = GearPorts.Attach(items, GearPorts.Parse(File.ReadLines(gearPath)), notes);
        excluded.ExceptWith(items.SelectMany(i => IdsOf(i, Game.Ds2)));
        return new ItemCatalog(items, conversions, path, standard, aliases, notes) { ExcludedDs2Ids = excluded };
    }

    /// <summary>
    /// <paramref name="item"/> without the DS2 ids of a mod <see cref="Ds2ModAllowed"/> refuses: its master mod id, and its item
    /// standard DS2 mod rows (an Echoes ring 43M, goods 52M+, arrow 66M, or an id inferred from the Echoes pattern). Before
    /// 2026-11-03 only the mod id went, so the standard rows were still found and written (Echoes ids back in DS2 slot 4).
    /// </summary>
    static CatalogItem WithoutDisallowedDs2Mods(CatalogItem item, HashSet<int> excluded)
    {
        if (item.Ds2Mod.Present && !Ds2ModAllowed(item.Ds2Mod.Source))
        {
            excluded.UnionWith(IdsOf(item with { Ds2 = GameMapping.Empty }, Game.Ds2));
            item = item with { Ds2Mod = GameMapping.Empty };
        }
        // Every DS2 mod row of the standard is an Echoes row (ItemStandard.ToCatalogItems: source mod-echoes), except the rings
        // ring-ports.tsv lists as in the Collection DS2 pack (source mod-gearport).
        if (item.Standard is { } std && !Ds2ModAllowed(MappingSource.ModEchoes)
            && std.Natives.Where(n => n.Game == Game.Ds2 && (n.IsMod || n.Inferred) && !(n.Id is int id && (RingPorts.Get(Game.Ds2, id) != null || GoodsPorts.Get(Game.Ds2, id) != null))).ToList() is { Count: > 0 } echoes)
        {
            excluded.UnionWith(echoes.Where(n => n.Id != null).Select(n => n.Id!.Value));
            item = item with { Standard = std with { Natives = std.Natives.Except(echoes).ToList() } };
        }
        return item;
    }

    static string? Beside(string dir, string name, string relative)
    {
        string p = Path.Combine(dir, name);
        return File.Exists(p) ? p : FindUp(relative);
    }

    /// <summary>Master rows plus standard rows. A master goods/ring/ammo row that shares an id with a standard row is dropped.</summary>
    public static (List<CatalogItem> Items, List<string> Notes) Merge(IEnumerable<CatalogItem> master, IEnumerable<CatalogItem> standard) =>
        Merge(master, standard, out _);

    /// <summary>As <see cref="Merge(IEnumerable{CatalogItem}, IEnumerable{CatalogItem})"/>; <paramref name="inferred"/> lists the
    /// inferred Echoes ids of replaced master rows that were kept on the standard item (key-aliases.tsv carries them).</summary>
    public static (List<CatalogItem> Items, List<string> Notes) Merge(IEnumerable<CatalogItem> master, IEnumerable<CatalogItem> standard,
        out List<(string StdId, int Ds2Id, string Name)> inferred)
    {
        inferred = [];
        var std = standard.ToList();
        var claimed = new Dictionary<(Game, int), int>();
        for (int i = 0; i < std.Count; i++)
            foreach (var n in std[i].Standard!.Natives)
                if (n.Id is int id) claimed.TryAdd((n.Game, id), i);
        var notes = new List<string>();
        var items = new List<CatalogItem>();
        foreach (var m in master)
        {
            bool family = m.Category is CatalogCategory.Ring or CatalogCategory.Goods or CatalogCategory.Ammo;
            var by = family ? AllGames.SelectMany(g => IdsOf(m, g).Select(id => claimed.TryGetValue((g, id), out int k) ? k : -1)).Where(k => k >= 0).Distinct().ToList() : [];
            if (by.Count == 0) { items.Add(m); continue; }
            notes.Add($"master row '{m.Key}' replaced by the item standard");
            // An Echoes id inferred from the id pattern (52M + 1000 x DS1 goods id; docs/migration.md 1.4) has no row name, so
            // the standard (built from named rows) lacks it. It is kept on the standard item as a read-only DS2 row, so a DS2
            // save holding it (Michael's slot 4 holds 54014000, DS1 Key to Depths) still reads as that item. Never written cross-game.
            if (by.Count == 1 && m.Ds2Mod is { Id: int x, IsInferred: true } && !claimed.ContainsKey((Game.Ds2, x)))
            {
                std[by[0]] = WithInferred(std[by[0]], x, m.Name);
                claimed[(Game.Ds2, x)] = by[0];
                inferred.Add((std[by[0]].Key, x, m.Name));
            }
        }
        var keys = items.Select(i => i.Key).ToHashSet(StringComparer.Ordinal);
        foreach (var s in std)
        {
            if (!keys.Add(s.Key)) throw new InvalidDataException($"standard id '{s.Key}' is also a master-items.tsv key");
            items.Add(s);
        }
        return (items, notes);
    }

    static CatalogItem WithInferred(CatalogItem s, int ds2Id, string name)
    {
        var cat = ItemStandard.ReaderCategory(Game.Ds2, s.Category == CatalogCategory.Ring ? "ring" : s.Category == CatalogCategory.Ammo ? "ammo" : "goods", ds2Id);
        return s with { Standard = s.Standard! with { Natives = [.. s.Standard.Natives, new StandardNative(Game.Ds2, ds2Id, name + " (Echoes, inferred id)", "goods", StandardDirection.In, 1, 0, true, cat, Inferred: true)] } };
    }

    /// <summary>Puts the inferred Echoes ids listed in key-aliases.tsv on their standard items (read-only DS2 rows).</summary>
    public static List<CatalogItem> AttachInferred(List<CatalogItem> standard, IEnumerable<(string StdId, int Ds2Id, string Name)> inferred)
    {
        var at = standard.Select((s, i) => (s.Key, i)).ToDictionary(x => x.Key, x => x.i, StringComparer.Ordinal);
        var taken = standard.SelectMany(s => s.Standard!.Natives).Where(n => n.Game == Game.Ds2 && n.Id != null).Select(n => n.Id!.Value).ToHashSet();
        foreach (var (k, id, name) in inferred)
            if (at.TryGetValue(k, out int i) && taken.Add(id)) standard[i] = WithInferred(standard[i], id, name);
        return standard;
    }

    static IEnumerable<int> IdsOf(CatalogItem m, Game g)
    {
        foreach (var map in new[] { m.For(g), m.ModFor(g) })
        {
            if (map.Id is int id) yield return id;
            foreach (var a in map.AltIds) yield return a;
        }
    }

    /// <summary>key-aliases.tsv column <c>ds2_inferred_id</c>: (std_id, id, old name).</summary>
    public static List<(string StdId, int Ds2Id, string Name)> ParseInferred(IEnumerable<string> lines)
    {
        var list = new List<(string, int, string)>();
        bool header = true;
        foreach (var raw in lines)
        {
            if (raw.Length == 0 || raw[0] == '#') continue;
            if (header) { header = false; continue; }
            var f = raw.Split('\t');
            if (f.Length >= 4 && int.TryParse(f[3], NumberStyles.None, CultureInfo.InvariantCulture, out int id)) list.Add((f[1], id, f[2]));
        }
        return list;
    }

    /// <summary>standard-renames.tsv: <c>old_std_id</c>, <c>new_std_id</c>, <c>why</c> (tab separated, # comments, one header line).</summary>
    public static List<(string Old, string New, string Why)> ParseRenames(IEnumerable<string> lines)
    {
        var list = new List<(string, string, string)>();
        bool header = true;
        int lineNo = 0;
        foreach (var raw in lines)
        {
            lineNo++;
            if (raw.Length == 0 || raw[0] == '#') continue;
            if (header) { header = false; continue; }
            var f = raw.Split('\t');
            if (f.Length < 2 || f[0].Trim().Length == 0 || f[1].Trim().Length == 0)
                throw new InvalidDataException($"standard-renames.tsv line {lineNo}: expected old_std_id, new_std_id, why");
            list.Add((f[0].Trim(), f[1].Trim(), f.Length > 2 ? f[2].Trim() : ""));
        }
        return list;
    }

    /// <summary>key-aliases.tsv: <c>old_key</c>, <c>std_id</c>.</summary>
    public static Dictionary<string, string> ParseAliases(IEnumerable<string> lines)
    {
        var d = new Dictionary<string, string>(StringComparer.Ordinal);
        bool header = true;
        foreach (var raw in lines)
        {
            if (raw.Length == 0 || raw[0] == '#') continue;
            if (header) { header = false; continue; }
            var f = raw.Split('\t');
            if (f.Length >= 2 && f[0].Length > 0 && f[1].Length > 0) d[f[0]] = f[1];
        }
        return d;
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
        MappingSource.Standard => "standard",
        MappingSource.ModGearPort => "mod-gearport",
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
        "standard" => MappingSource.Standard,
        "mod-gearport" => MappingSource.ModGearPort,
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
        static GameMapping Tsv(GameMapping m) => m.Source == MappingSource.ModGearPort ? GameMapping.Empty : m;
        // rows SpellPorts.Attach made for ports of cut spells come from spell-ports.tsv, not from master-items.tsv
        foreach (var it in items.Where(i => !SpellPorts.IsPortOnly(i)))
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
                // GearPort spell ports live in spell-ports.tsv, not in this file: written as no mod id.
                N(Tsv(it.Ds2Mod).Id), SourceToken(Tsv(it.Ds2Mod).Source), N(Tsv(it.Ds3Mod).Id), SourceToken(Tsv(it.Ds3Mod).Source),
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
