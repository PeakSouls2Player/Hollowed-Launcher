using System.Globalization;
using System.Text;
using System.Text.Json;
using DSCollection.Core.Model;

namespace DSCollection.Core.Migration;

/// <summary>
/// Builds data/items/master-items.tsv (and conversions.tsv, unmapped.tsv, coverage.tsv, key-aliases.tsv) from:
/// <list type="bullet">
/// <item>Smithbox row names, data/ref/rownames/{DS1R,DS2S,DS3} (item id to English name; every game's item list);</item>
/// <item>Michael's data/ref/ds1-to-ds2-item-map.tsv (DS1 id to DS2 ItemParam id; "shared" = in both vanilla games,
/// "new" = in DS2 only with Echoes of Lordran, "system-*" = system items, "via-spell" = the goods row of a spell);</item>
/// <item>Michael's data/ref/ds2-weapon-rows.tsv and ds2-armor-rows.tsv (DS2 weapon/ArmorParam id to the DS3 row of his
/// Bonfire Collection mod) and data/ref/ds2-item-map.tsv (DS2 goods/spell/ring name to the closest DS3 name);</item>
/// <item>data/items/manual-links.tsv (hand links and blocked name matches, each with a reason);</item>
/// <item>the item standard, data/items/standard/item-standard.tsv (another thread's output, read only): it is the source of
/// truth for goods, rings, ammo and covenants. Every goods/ring/ammo row built here that shares an id with the standard is
/// left out of master-items.tsv (ItemCatalog loads the standard beside it), its old key is written to key-aliases.tsv,
/// and coverage is computed on master rows + standard rows.</item>
/// </list>
/// Deterministic: the same inputs always give the same files. Rules: docs/migration.md.
/// Vanilla ids and mod-only ids are kept in separate columns (ds2_mod_id = Echoes, ds3_mod_id = Bonfire Collection), so the
/// migrator can prefer the vanilla item and use a mod row only where no vanilla item exists.
/// </summary>
public sealed class ItemCatalogBuilder
{
    public sealed record Result(
        IReadOnlyList<CatalogItem> Items,
        IReadOnlyList<ItemConversion> Conversions,
        IReadOnlyList<string> Log,
        IReadOnlyList<CoverageLine> Coverage,
        IReadOnlyList<UnmappedLine> Unmapped)
    {
        /// <summary>The standard's rows as catalog rows (loaded at run time from item-standard.tsv, not written to master-items.tsv).</summary>
        public IReadOnlyList<CatalogItem> Standard { get; init; } = [];
        /// <summary>Old goods/ring/ammo key -> standard id (key-aliases.tsv).</summary>
        public IReadOnlyList<(string Old, string Std, string Name, int? Ds2Inferred)> Aliases { get; init; } = [];
    }

    /// <summary>Shared items native to <see cref="From"/> (by category) and how many of them have an id in <see cref="To"/>.</summary>
    /// <param name="MappedVanilla">Target id is a vanilla row.</param>
    /// <param name="MappedMod">No vanilla row, but a mod row from Michael's tables (Bonfire Collection; Echoes ids he wrote down).</param>
    /// <param name="MappedInferred">Only an Echoes id inferred from the id pattern (not written by default).</param>
    public sealed record CoverageLine(Game From, Game To, string Category, int Items, int MappedVanilla, int MappedMod, int MappedInferred)
    {
        public int Mapped => MappedVanilla + MappedMod;
        public int Unmapped => Items - Mapped;
    }

    public sealed record UnmappedLine(Game From, Game To, string Key, string Category, string Name, int FromId, string Note);

    // ------------------------------------------------------------------ source items

    enum Family { Weapon, Armor, Ring, Goods }

    sealed record Src(Game Game, int Id, string Name, CatalogCategory Category, string Subtype, ItemScope Scope, bool Infusable)
    {
        public List<int> Dups { get; } = [];
        public Family Family => FamilyOf(Category);
    }

    sealed class Slot
    {
        public int? Id;
        public MappingSource Src;
        public readonly List<int> Alt = [];
        public string Name = "";
        public bool Infusable;
        public CatalogCategory? Category;
        public string Subtype = "";
        public int? Max;
        public string Basis = "";
    }

    sealed class Row
    {
        public CatalogCategory Category;
        public string Subtype = "";
        public ItemScope Scope;
        public readonly Dictionary<Game, Slot> G = new();
        public readonly Dictionary<Game, Slot> Mod = new();
        public readonly List<string> Notes = [];
        public string Key = "";
        /// <summary>Set on rows added after the first catalog release (DS1 boss-soul weapons): when their name is taken,
        /// they get "-dsr" instead of renaming the row that already had the key.</summary>
        public bool LateDsrRow;
        public bool Has(Game g) => G.TryGetValue(g, out var s) && s.Id != null;
        public bool HasMod(Game g) => Mod.TryGetValue(g, out var s) && s.Id != null;
        public Slot S(Game g) => G.TryGetValue(g, out var s) ? s : G[g] = new Slot();
        public Slot M(Game g) => Mod.TryGetValue(g, out var s) ? s : Mod[g] = new Slot();
        public Family Family => FamilyOf(Category);
    }

    static Family FamilyOf(CatalogCategory c) => c switch
    {
        CatalogCategory.Weapon or CatalogCategory.Shield or CatalogCategory.Catalyst or CatalogCategory.Ammo => Family.Weapon,
        CatalogCategory.Armor => Family.Armor,
        CatalogCategory.Ring => Family.Ring,
        _ => Family.Goods,
    };

    readonly string _root;
    readonly List<string> _log = [];
    readonly List<Row> _rows = [];
    readonly Dictionary<(Game, Family, int), Row> _rowOf = new();
    readonly Dictionary<(Game, Family, int), Src> _src = new();
    readonly HashSet<(Game, int, Game, int)> _blocked = [];
    // Conversion targets are resolved after every row exists, so a target item can still be linked by name first.
    readonly List<(Game From, Row FromRow, Game To, Src ToSrc, string Source, string Why)> _conv = [];

    ItemCatalogBuilder(string repoRoot) => _root = repoRoot;

    /// <summary>Builds the catalog from the repo at <paramref name="repoRoot"/> (the folder that holds data/).</summary>
    public static Result Build(string repoRoot) => new ItemCatalogBuilder(repoRoot).Run();

    /// <summary>The four generated files, by file name under data/items.</summary>
    public static IReadOnlyDictionary<string, string> Render(Result r) => new Dictionary<string, string>
    {
        ["master-items.tsv"] = MasterTsv(r),
        ["conversions.tsv"] = ConversionsTsv(r),
        ["unmapped.tsv"] = UnmappedTsv(r),
        ["coverage.tsv"] = CoverageTsv(r),
        ["key-aliases.tsv"] = AliasesTsv(r),
    };

    public static string AliasesTsv(Result r)
    {
        var sb = new StringBuilder();
        sb.Append("# Old catalog keys of goods, rings and ammo (before the item standard) -> the standard id that replaced them. GENERATED.\n");
        sb.Append("# Migrator uses it for launcher files written before the switch. An old key whose ids the standard split across several\n");
        sb.Append("# standard ids has one line per game instead ('old-key@dsr'), chosen by the game the entry was read from.\n");
        sb.Append("# ds2_inferred_id: the old row's Echoes id inferred from the id pattern (no row name, so not in the standard); ItemCatalog\n");
        sb.Append("# keeps it on the standard item as a read-only DS2 row so a DS2 save holding it still reads as that item.\n");
        sb.Append("old_key\tstd_id\told_name\tds2_inferred_id\n");
        foreach (var (o, n, name, inf) in r.Aliases) sb.Append($"{o}\t{n}\t{name}\t{inf}\n");
        return sb.ToString();
    }

    /// <summary>Builds and writes the generated files under data/items. Returns the result.</summary>
    public static Result BuildAndWrite(string repoRoot)
    {
        var r = Build(repoRoot);
        string dir = Path.Combine(repoRoot, "data", "items");
        Directory.CreateDirectory(dir);
        foreach (var (name, text) in Render(r)) File.WriteAllText(Path.Combine(dir, name), text);
        return r;
    }

    public static string MasterTsv(Result r) => ItemCatalog.ToTsv(r.Items,
    [
        "DSCollection master item catalog: one row per canonical item. GENERATED by ItemCatalogBuilder (src/DSCollection.Core/Migration);",
        "regenerate with: DSC_REGEN_CATALOG=1 dotnet test --filter CatalogFilesAreUpToDate. Hand links go in manual-links.tsv, not here.",
        "Ids follow the save readers: dsr_id = DSR param row (weapon: normal path, level 0), ds2_id = DS2 ItemParam id (armor too),",
        "ds3_id = DS3 base row (no infusion, no level). dsr/ds2/ds3_id are vanilla ids; ds2_mod_id exists only with Echoes of Lordran,",
        "ds3_mod_id only with Bonfire Collection. *_source: native | vanilla-same-item | mod-echoes | mod-echoes-inferred | mod-bonfire | name-match | manual.",
        "*_max: highest reinforcement (0 = none, empty = unknown). max_basis per game: param (the game's reinforce params), infusable / no-infusion-rows (observed in row names), rule, inferred.",
        "Goods, rings, ammo and covenants are NOT here: they come from the item standard (data/items/standard/item-standard.tsv),",
        "which ItemCatalog.Load reads beside this file. Only gestures (no standard row) stay here as goods.",
        "Rules, labels and coverage: docs/migration.md.",
    ]);

    public static string ConversionsTsv(Result r)
    {
        var sb = new StringBuilder();
        sb.Append("# Directional 'closest item' conversions (lossy, many-to-one). GENERATED by ItemCatalogBuilder from Michael's\n");
        sb.Append("# ds1-to-ds2-item-map.tsv (result system-map) and ds2-item-map.tsv (rows whose reason is not 'same item').\n");
        sb.Append("# The migrator never applies them: it names them as a suggestion when the item goes to the vault.\n");
        sb.Append("from_game\tfrom_key\tto_game\tto_key\tsource\twhy\n");
        foreach (var c in r.Conversions)
            sb.Append($"{ItemCatalog.GameToken(c.From)}\t{c.FromKey}\t{ItemCatalog.GameToken(c.To)}\t{c.ToKey}\t{c.Source}\t{c.Why}\n");
        return sb.ToString();
    }

    public static string UnmappedTsv(Result r)
    {
        var sb = new StringBuilder();
        sb.Append("# Shared items native to from_game that have no writable id in to_game: they go to the to_game vault when migrated. GENERATED.\n");
        sb.Append("# note 'inferred Echoes id only' = an Echoes id derived from the id pattern exists (MigrationOptions.WriteInferredModIds writes it).\n");
        sb.Append("from\tto\tcanonical_key\tcategory\tdisplay_name\tfrom_id\tnote\n");
        foreach (var u in r.Unmapped)
            sb.Append($"{ItemCatalog.GameToken(u.From)}\t{ItemCatalog.GameToken(u.To)}\t{u.Key}\t{u.Category}\t{u.Name}\t{u.FromId}\t{u.Note}\n");
        return sb.ToString();
    }

    public static string CoverageTsv(Result r)
    {
        var sb = new StringBuilder();
        sb.Append("# Coverage of shared items per direction and category. GENERATED. items = shared items native to 'from';\n");
        sb.Append("# vanilla = target id is a vanilla row; mod = only a mod row from Michael's tables; inferred = only an inferred Echoes id (vaulted by default).\n");
        sb.Append("from\tto\tcategory\titems\tmapped_vanilla\tmapped_mod\tinferred_only\tunmapped\n");
        foreach (var c in r.Coverage)
            sb.Append($"{ItemCatalog.GameToken(c.From)}\t{ItemCatalog.GameToken(c.To)}\t{c.Category}\t{c.Items}\t{c.MappedVanilla}\t{c.MappedMod}\t{c.MappedInferred}\t{c.Unmapped}\n");
        return sb.ToString();
    }

    // ------------------------------------------------------------------ run

    Result Run()
    {
        var dsr = ExtractDsr();
        var ds2 = ExtractDs2();
        var ds3 = ExtractDs3();
        foreach (var s in dsr.Concat(ds2).Concat(ds3))
        {
            _src[(s.Game, s.Family, s.Id)] = s;
            foreach (var d in s.Dups) _src.TryAdd((s.Game, s.Family, d), s);
        }
        LoadManual(out var manualLinks);

        // 1. DSR items are the first rows.
        foreach (var s in dsr) NewRow(s);

        // 2. Michael's DS1 -> DS2 table (authoritative for DS1 <-> DS2: no name matching between those two).
        ApplyDs1ToDs2();

        // 3. DS2 items that DS1 does not have.
        foreach (var s in ds2) if (!_rowOf.ContainsKey((Game.Ds2, s.Family, s.Id))) NewRow(s);

        // 4. DS2 -> DS3: Bonfire Collection rows (mod column), then Michael's DS2 -> DS3 goods names.
        ApplyBonfireRows();
        ApplyDs2ItemMap(ds3);

        // 5. Hand links (before name matching, so they win).
        foreach (var (ga, ia, gb, ib, why) in manualLinks) ApplyManualLink(ga, ia, gb, ib, why);

        // 6. Name matching: vanilla DS3 items against the DS1 and DS2 names of every row (this is also the DS1 -> DS3 chain).
        NameMatch(ds3, Game.Ds3);

        // 7. DS3 items still unattached.
        foreach (var s in ds3) if (!_rowOf.ContainsKey((Game.Ds3, s.Family, s.Id))) NewRow(s);

        ApplyOnly();
        foreach (var row in _rows) Finish(row);
        AssignKeys();

        var built = _rows.Select(ToItem).ToList();

        // Armour never links between games (Michael 2026-11-08: "the knight armor from Ds3 Ds2 and Ds1 are all unique
        // versions"; he chose "Split into separate items per game"). A row with vanilla pieces in several games becomes one
        // row per game, keyed <key>-<game>; launcher files holding the old key are re-keyed per game (key-aliases.tsv).
        var armorSplit = new List<(string Old, Game Game, string New, string Name)>();
        built = built.SelectMany(i => SplitArmour(i, armorSplit)).ToList();

        // The item standard replaces every goods/ring/ammo row it covers.
        string stdPath = Path.Combine(_root, ItemStandard.RelativePath);
        var standard = ItemStandard.Load(stdPath, Path.Combine(_root, ItemStandard.OverridesRelativePath));
        var stdItems = standard.ToCatalogItems(ItemStandard.VanillaFromRowNames(_root));
        var (merged, _) = ItemCatalog.Merge(built, stdItems, out var inferred);
        stdItems = merged.Where(i => i.Standard != null).ToList();
        var kept = merged.Where(i => i.Standard == null).ToList();
        var keptKeys = kept.Select(i => i.Key).ToHashSet(StringComparer.Ordinal);
        var stdCatalog = new ItemCatalog(stdItems);
        var aliases = new List<(string, string, string, int?)>();
        foreach (var old in built.Where(i => !keptKeys.Contains(i.Key)))
        {
            var targets = new HashSet<string>(StringComparer.Ordinal);
            var perGame = new Dictionary<Game, HashSet<string>>();
            foreach (var g in ItemCatalog.AllGames)
                foreach (var m in new[] { old.For(g), old.ModFor(g) })
                    foreach (var id in (m.Id is int x ? new[] { x } : []).Concat(m.AltIds))
                        if (stdCatalog.Find(g, old.ModelCategory == ItemCategory.Ring && g == Game.Ds3 && id < 20000 ? ItemCategory.Other : old.ModelCategory, id) is { } hit)
                        {
                            targets.Add(hit.Item.Key);
                            (perGame.TryGetValue(g, out var set) ? set : perGame[g] = new HashSet<string>(StringComparer.Ordinal)).Add(hit.Item.Key);
                        }
            if (targets.Count == 1) { aliases.Add((old.Key, targets.First(), old.Name, old.Ds2Mod is { Id: int x, IsInferred: true } && inferred.Any(i => i.Ds2Id == x) ? x : null)); continue; }
            // The standard split the old row (e.g. DS1/DS2 Soul of a Nameless Soldier = 800 souls, DS3's = 2000): one alias per
            // game, "old-key@game", chosen by the game the entry was read from.
            foreach (var (g, set) in perGame.OrderBy(kv => kv.Key))
                if (set.Count == 1) aliases.Add(($"{old.Key}@{ItemCatalog.GameToken(g)}", set.First(), old.Name, null));
            _log.Add($"standard: old key '{old.Key}' maps to {targets.Count} standard ids ({string.Join(", ", targets.Order(StringComparer.Ordinal))}); aliased per game");
        }
        // Standard ids an earlier item standard had (data/items/standard-renames.tsv, ours, hand-kept): a launcher file written
        // with that standard holds them, so each gets an alias to the id that replaced it.
        string renamesPath = Path.Combine(_root, ItemCatalog.RenamesRelativePath);
        if (File.Exists(renamesPath))
        {
            var stdKeys = stdItems.ToDictionary(i => i.Key, StringComparer.Ordinal);
            foreach (var (o, n, _) in ItemCatalog.ParseRenames(File.ReadAllLines(renamesPath)))
            {
                if (stdKeys.ContainsKey(o)) { _log.Add($"standard-renames.tsv: '{o}' is a standard id again; no alias"); continue; }
                if (!stdKeys.TryGetValue(n, out var to)) { _log.Add($"standard-renames.tsv: '{o}' -> '{n}', which is not a standard id; no alias"); continue; }
                if (aliases.Any(x => x.Item1 == o)) continue;
                aliases.Add((o, n, to.Name, null));
            }
        }
        else _log.Add($"{ItemCatalog.RenamesRelativePath} not found: no aliases for renamed standard ids");
        foreach (var (o, g, n, name) in armorSplit) aliases.Add(($"{o}@{ItemCatalog.GameToken(g)}", n, name, null));
        // Catalog keys a hand link retired (data/items/key-renames.tsv, ours, hand-kept: old_key, new_key, why): a launcher file
        // written before the link holds the old key, so it gets an alias to the merged row's key.
        string keyRenames = Path.Combine(_root, "data", "items", "key-renames.tsv");
        if (File.Exists(keyRenames))
            foreach (var line in File.ReadLines(keyRenames))
            {
                if (line.Length == 0 || line[0] == '#') continue;
                var f = line.Split('\t');
                if (f.Length < 3 || f[0] == "old_key") continue;
                if (keptKeys.Contains(f[0])) { _log.Add($"key-renames.tsv: '{f[0]}' is a catalog key again; no alias"); continue; }
                var to = kept.FirstOrDefault(i => i.Key == f[1]);
                if (to == null) { _log.Add($"key-renames.tsv: '{f[0]}' -> '{f[1]}', which is not a catalog key; no alias"); continue; }
                if (aliases.Any(x => x.Item1 == f[0])) continue;
                aliases.Add((f[0], f[1], to.Name, null));
            }
        // without a game (an old vault entry): the row of the game the item was first listed in (its native row)
        foreach (var grp in armorSplit.GroupBy(x => x.Old)) aliases.Add((grp.Key, grp.First().New, grp.First().Name, null));
        foreach (var w in standard.Warnings) _log.Add($"standard: {w}");
        var alias = aliases.ToDictionary(a => a.Item1, a => a.Item2, StringComparer.Ordinal);
        string Key(string k) => alias.GetValueOrDefault(k, k);
        var allKeys = merged.Select(i => i.Key).ToHashSet(StringComparer.Ordinal);
        // Michael's closest-item suggestions follow the alias; a pair the standard now merges into one item is dropped.
        var conversions = _conv
            .Where(c => _rowOf.ContainsKey((c.To, c.ToSrc.Family, c.ToSrc.Id)) && _rows.Contains(c.FromRow))
            .Select(c => new ItemConversion(c.From, Key(c.FromRow.Key), c.To, Key(_rowOf[(c.To, c.ToSrc.Family, c.ToSrc.Id)].Key), c.Source, c.Why))
            .Where(c => c.FromKey != c.ToKey && allKeys.Contains(c.FromKey) && allKeys.Contains(c.ToKey))
            .Distinct().ToList();
        var (coverage, unmapped) = Coverage(merged);
        return new Result(kept, conversions, _log, coverage, unmapped) { Standard = stdItems, Aliases = aliases };
    }

    // ------------------------------------------------------------------ extraction

    static Dictionary<int, string> LoadNames(string path)
    {
        var d = new Dictionary<int, string>();
        if (!File.Exists(path)) throw new FileNotFoundException(path);
        using var doc = JsonDocument.Parse(File.ReadAllBytes(path));
        foreach (var e in doc.RootElement.GetProperty("Entries").EnumerateArray())
        {
            int id = e.GetProperty("ID").GetInt32();
            var names = e.GetProperty("Entries");
            string name = names.GetArrayLength() > 0 ? (names[0].GetString() ?? "") : "";
            d.TryAdd(id, name.Trim());
        }
        return d;
    }

    string RowNames(string game, string file) => Path.Combine(_root, "data", "ref", "rownames", game, "Param Row Names", "English", file + ".json");

    /// <summary>Developer, cut, debug and placeholder rows that no player can hold.</summary>
    public static bool IsJunkName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return true;
        if (name is "None" or "UNKNOWN" or "Empty" or "Unknown") return true;
        if (name.Contains(" -- ", StringComparison.Ordinal)) return true;          // untranslated DS2 developer rows
        if (name.Contains("(under creation)", StringComparison.OrdinalIgnoreCase)) return true;
        foreach (var p in new[] { "[Unused]", "(Debug)", "TestData", "Test ", "Dummy", "ID Monitoring", "Balance adjustment", "Cutscene", "NPC -", "Weapon without correction", "Ghoul head" })
            if (name.StartsWith(p, StringComparison.OrdinalIgnoreCase)) return true;
        if (name.Contains("[NPC]", StringComparison.Ordinal)) return true;
        return false;
    }

    static bool IsCatalystName(string n) =>
        n.Contains("Staff", StringComparison.OrdinalIgnoreCase) || n.Contains("Chime", StringComparison.OrdinalIgnoreCase) ||
        n.Contains("Talisman", StringComparison.OrdinalIgnoreCase) || n.Contains("Catalyst", StringComparison.OrdinalIgnoreCase) ||
        n.Contains("Pyromancy Flame", StringComparison.OrdinalIgnoreCase) || n.Contains("Sage's Candlestick", StringComparison.OrdinalIgnoreCase);

    static bool IsBowName(string n) =>
        n.EndsWith("Bow", StringComparison.OrdinalIgnoreCase) || n.Contains("Greatbow", StringComparison.OrdinalIgnoreCase) ||
        n.Contains("Crossbow", StringComparison.OrdinalIgnoreCase) || n.Contains("Arbalest", StringComparison.OrdinalIgnoreCase) ||
        n == "Avelyn";

    static bool IsShieldName(string n) =>
        n.Contains("Shield", StringComparison.OrdinalIgnoreCase) || n.Contains("Parma", StringComparison.OrdinalIgnoreCase) ||
        n.Contains("Buckler", StringComparison.OrdinalIgnoreCase);

    static string ArmorSlot(int k) => k switch { 0 => "head", 1 => "chest", 2 => "hands", 3 => "legs", _ => "" };

    static string GoodsSubtype(string n)
    {
        if (n.StartsWith("Estus Flask", StringComparison.Ordinal) || n.StartsWith("Ashen Estus", StringComparison.Ordinal)) return "estus";
        if (n.Contains("Soapstone") || n.Contains("Eye Orb") || n.Contains("Separation Crystal") || n.Contains("Dried Finger") || n.Contains("Dragon Eye")) return "multiplayer";
        if (n.Contains("Titanite") || n.EndsWith(" Gem") || n.EndsWith("stone") || n.EndsWith(" Stone") || n.Contains("Dragon Scale") || (n.Contains("Ember") && n != "Ember") || n.Contains("Dragon Bone")) return "material";
        if (n.Contains("Soul")) return "soul";
        if (n.Contains("Carving")) return "multiplayer";
        return "consumable";
    }

    List<Src> ExtractDsr()
    {
        var w = LoadNames(RowNames("DS1R", "EquipParamWeapon"));
        var a = LoadNames(RowNames("DS1R", "EquipParamProtector"));
        var r = LoadNames(RowNames("DS1R", "EquipParamAccessory"));
        var g = LoadNames(RowNames("DS1R", "EquipParamGoods"));
        var m = LoadNames(RowNames("DS1R", "Magic"));
        var list = new List<Src>();
        foreach (var (id, name0) in w)
        {
            // Base rows end in 000; +100..+900 are the infusion-path rows (DsrItemNames), levels are not rows.
            if (id % 1000 != 0 || IsJunkName(name0) || id == Games.Dsr.DsrSaveLayout.FistsId) continue;
            var (name, boss) = DsrBossWeaponName(id, name0);
            // Boss-soul weapons use the hundreds digit for variants, not infusion paths (DSRSave items.json: CanInfuse false).
            bool infusable = !boss && Enumerable.Range(1, 9).Any(p => w.ContainsKey(id + p * 100));
            CatalogCategory c; string sub = "";
            if (id is >= 2_000_000 and < 2_200_000) c = CatalogCategory.Ammo;
            else if (id is >= 1_200_000 and < 1_300_000) { c = CatalogCategory.Weapon; sub = "bow"; }
            else if (id is >= 1_300_000 and < 1_400_000) c = CatalogCategory.Catalyst;
            else if (id is >= 1_400_000 and < 1_600_000) c = CatalogCategory.Shield;
            else if (id >= 9_000_000) c = IsShieldName(name) ? CatalogCategory.Shield : IsCatalystName(name) ? CatalogCategory.Catalyst : CatalogCategory.Weapon;
            else c = CatalogCategory.Weapon;
            if (c == CatalogCategory.Weapon && sub == "" && IsBowName(name)) sub = "bow";
            list.Add(new Src(Game.Dsr, id, name, c, sub, ItemScope.Shared, infusable));
        }
        foreach (var (id, name) in a)
        {
            if (id < 10_000 || id % 1000 != 0 || IsJunkName(name)) continue;
            if (id is >= Games.Dsr.DsrSaveLayout.NakedArmorFirst and <= Games.Dsr.DsrSaveLayout.NakedArmorLast) continue;
            list.Add(new Src(Game.Dsr, id, name, CatalogCategory.Armor, ArmorSlot(id % 10000 / 1000), ItemScope.Shared, false));
        }
        foreach (var (id, name) in r)
        {
            if (IsJunkName(name)) continue;
            // Covenant of Artorias (138) is progression: without it the Abyss (Four Kings, a Lord Soul) kills the player.
            // Shared, a first write over a slot would move it to the Displaced vault and lock that slot out of the Abyss.
            bool key = id == 138;
            list.Add(new Src(Game.Dsr, id, name, CatalogCategory.Ring, key ? "key" : "", key ? ItemScope.GameBound : ItemScope.Shared, false));
        }
        // A spell is held as the goods row of the same id; a Magic row without one (5710 Karmic Justice's explosion) is no item.
        foreach (var (id, name) in m)
            if (!IsJunkName(name) && g.ContainsKey(id)) list.Add(new Src(Game.Dsr, id, name, CatalogCategory.Spell, "", ItemScope.Shared, false));
        foreach (var (id, name) in g)
        {
            if (m.ContainsKey(id) || IsJunkName(name)) continue;
            var (scope, sub) = DsrGoodsScope(id, name);
            list.Add(new Src(Game.Dsr, id, name, CatalogCategory.Goods, sub, scope, false));
        }
        return Dedupe(list);
    }

    /// <summary>
    /// DS1 boss-soul weapons. The Smithbox row names call every row of one "&lt;weapon&gt; [&lt;weapon it is made from&gt;]"
    /// ("Smough's Hammer [Club]" 856000, "Chaos Blade [Uchigatana]" 503000). These ARE the player items: DSRSave items.json
    /// (src/DSCollection.Core/Games/Dsr/DsrItemTable.cs) lists 856000 "Smough's Hammer", 503000 "Chaos Blade",
    /// 311000 "Greatsword of Artorias (cursed)" and so on, all +5 and not infusable (observed in that table). The name is
    /// cut at the bracket, so the variant rows of one weapon (856000/857000, 1411000..1414000) read as one item.
    /// Rows 311000-312799 are the cursed Greatsword of Artorias, a separate item from 307000 (DSRSave; DsrItemNames).
    /// Ghost rows ("[Ghost] Dagger") start with the bracket and stay junk (Michael's table leaves them out).
    /// </summary>
    static (string Name, bool Boss) DsrBossWeaponName(int id, string name)
    {
        int br = name.IndexOf(" [", StringComparison.Ordinal);
        if (br <= 0) return (name, false);
        if (id is >= Games.Dsr.DsrItemNames.ArtoriasCursedFirst and <= Games.Dsr.DsrItemNames.ArtoriasCursedLast)
            return ("Greatsword of Artorias (cursed)", true);
        return (name[..br].Trim(), true);
    }

    // DSR goods that never leave DSR. Ids: data/ref/rownames/DS1R EquipParamGoods; Michael's result column adds the
    // system-drop / system-new / skip-gesture rows in ApplyDs1ToDs2.
    static (ItemScope, string) DsrGoodsScope(int id, string name)
    {
        if (id is >= 200 and <= 215) return (ItemScope.GameBound, "estus");
        if (id is 117) return (ItemScope.GameBound, "darksign");
        if (id is 103) return (ItemScope.GameBound, "multiplayer");
        if (id is 115 or 116) return (ItemScope.GameBound, "quest");                 // Black Eye Orb (Shiva/Lautrec quest item)
        if (id is >= 390 and <= 396) return (ItemScope.GameBound, "progression");    // Fire Keeper Souls (Estus reinforcement)
        if (id is >= 800 and <= 813) return (ItemScope.GameBound, "progression");    // embers (unlock infusion paths)
        if (id is >= 2000 and <= 2999) return (ItemScope.GameBound, "key");          // keys, Lordvessel, Lord Souls, Rite of Kindling
        if (id is 384) return (ItemScope.GameBound, "key");                          // Peculiar Doll (opens the Painted World)
        if (id is >= 9000 and <= 9999) return (ItemScope.GameBound, "gesture");
        return (ItemScope.Shared, GoodsSubtype(name));
    }

    List<Src> ExtractDs2()
    {
        var ip = LoadNames(RowNames("DS2S", "ItemParam"));
        var list = new List<Src>();
        foreach (var (id, name) in ip)
        {
            if (IsJunkName(name) || id < 1_000_000 || id >= 100_000_000) continue;
            if (id == Games.Ds2.Ds2SaveLayout.BareHandId) continue;
            if (id is >= Games.Ds2.Ds2SaveLayout.NakedArmorFirst + Games.Ds2.Ds2SaveLayout.ArmorParamToItemParam
                and <= Games.Ds2.Ds2SaveLayout.NakedArmorLast + Games.Ds2.Ds2SaveLayout.ArmorParamToItemParam) continue;
            var mc = Games.Ds2.Ds2ItemNames.Categorize(id);
            CatalogCategory c; string sub = ""; var scope = ItemScope.Shared;
            switch (mc)
            {
                case ItemCategory.Weapon:
                    c = id >= 11_000_000 ? CatalogCategory.Shield : IsCatalystName(name) ? CatalogCategory.Catalyst : CatalogCategory.Weapon;
                    if (c == CatalogCategory.Weapon && IsBowName(name)) sub = "bow";
                    break;
                case ItemCategory.Armor: c = CatalogCategory.Armor; sub = ArmorSlot(id % 10); break;
                case ItemCategory.Spell: c = CatalogCategory.Spell; break;
                case ItemCategory.Ring:
                    c = CatalogCategory.Ring;
                    // King's Ring opens the King's Gates (Drangleic Castle, Forest of Fallen Giants, Shaded Woods) and leaves the
                    // inventory on a new cycle like a key (Fextralife "King's Ring"): game-bound, so a slot never loses it.
                    if (id == 40_510_000) { sub = "key"; scope = ItemScope.GameBound; }
                    break;
                case ItemCategory.Ammo: c = CatalogCategory.Ammo; break;
                case ItemCategory.Other: c = CatalogCategory.Goods; sub = "gesture"; scope = ItemScope.GameBound; break;
                default:
                    c = CatalogCategory.Goods;
                    (scope, sub) = Ds2GoodsScope(id, name);
                    break;
            }
            list.Add(new Src(Game.Ds2, id, name, c, sub, scope, false));
        }
        return Dedupe(list);
    }

    // DS2 goods that never leave DS2 (ids from data/ref/rownames/DS2S ItemParam; key range from Michael's ds2-re-notes).
    static (ItemScope, string) Ds2GoodsScope(int id, string name)
    {
        if (id is >= 50_000_000 and < 54_000_000) return (ItemScope.GameBound, "key");                // keys and progression
        if (id is >= 60_155_000 and <= 60_155_030) return (ItemScope.GameBound, "estus");
        if (id is 60_525_000 or 60_526_000) return (ItemScope.GameBound, "progression");             // Estus Flask Shard, Sublime Bone Dust
        if (id is 60_360_000) return (ItemScope.GameBound, "darksign");
        if (id is 62_160_000) return (ItemScope.GameBound, "multiplayer");                           // Black Separation Crystal
        return (ItemScope.Shared, GoodsSubtype(name));
    }

    List<Src> ExtractDs3()
    {
        var w = LoadNames(RowNames("DS3", "EquipParamWeapon"));
        var a = LoadNames(RowNames("DS3", "EquipParamProtector"));
        var r = LoadNames(RowNames("DS3", "EquipParamAccessory"));
        var g = LoadNames(RowNames("DS3", "EquipParamGoods"));
        var m = LoadNames(RowNames("DS3", "Magic"));
        var list = new List<Src>();
        foreach (var (id, name) in w)
        {
            if (IsJunkName(name)) continue;
            if (id is >= 400_000 and < 500_000)
            {
                list.Add(new Src(Game.Ds3, id, name, CatalogCategory.Ammo, "", ItemScope.Shared, false));
                continue;
            }
            if (id < 1_000_000 || id % 10_000 != 0) continue;   // throwables (<1M) and infused rows (+100..+1500)
            bool infusable = Enumerable.Range(1, 15).Any(k => w.ContainsKey(id + k * 100));
            CatalogCategory c; string sub = "";
            if (id is >= 13_000_000 and < 14_000_000) { c = IsBowName(name) ? CatalogCategory.Weapon : CatalogCategory.Catalyst; if (c == CatalogCategory.Weapon) sub = "bow"; }
            else if (id is >= 14_000_000 and < 15_000_000) { c = CatalogCategory.Weapon; sub = "bow"; }
            else if (id is >= 20_000_000 and < 24_000_000) c = CatalogCategory.Shield;
            else c = IsShieldName(name) ? CatalogCategory.Shield : CatalogCategory.Weapon;   // Giant Door Shield 16120000
            list.Add(new Src(Game.Ds3, id, name, c, sub, ItemScope.Shared, infusable));
        }
        foreach (var (id, name) in a)
        {
            // Ids below 1,000,000 are body-only sets with DS1/DS2 names and no head piece (101000 "Embraced Armor of
            // Favor", 271000 "Ornstein's Armor"): NPC/cut rows (inferred from that pattern); the player items sit at 1M+.
            if (id < 1_000_000 || id % 1000 != 0 || IsJunkName(name)) continue;
            if (id is >= Games.Ds3.Ds3ItemNames.BareArmorFirst and <= Games.Ds3.Ds3ItemNames.BareArmorLast) continue;
            list.Add(new Src(Game.Ds3, id, name, CatalogCategory.Armor, ArmorSlot(id % 10_000 / 1000), ItemScope.Shared, false));
        }
        foreach (var (id, name) in r)
        {
            if (IsJunkName(name)) continue;
            bool covenant = id < 20_000;   // Ds3ItemNames: accessory rows below Life Ring (20000) are covenants
            list.Add(new Src(Game.Ds3, id, name, CatalogCategory.Ring, covenant ? "covenant" : "", covenant ? ItemScope.GameBound : ItemScope.Shared, false));
        }
        // DS3 holds a spell as the goods row of the same id. Magic rows without one are cut spells no save can hold
        // (observed: 2600000 Dark Orb, 2410000 Combustion, 3513000, 3750000 have no EquipParamGoods row; Dark Orb and
        // Combustion are also missing from the DS3 spell lists). Writing their id would make an item that does not exist.
        foreach (var (id, name) in m)
            if (!IsJunkName(name) && g.ContainsKey(id)) list.Add(new Src(Game.Ds3, id, name, CatalogCategory.Spell, "", ItemScope.Shared, false));
        foreach (var (id, name) in g)
        {
            if (m.ContainsKey(id) || IsJunkName(name) || id >= 100_000 || id == Games.Ds3.Ds3ItemNames.HiddenDummyGoods) continue;
            var (scope, sub) = Ds3GoodsScope(id, name);
            list.Add(new Src(Game.Ds3, id, name, CatalogCategory.Goods, sub, scope, false));
        }
        return Dedupe(list);
    }

    // DS3 goods that never leave DS3 (ids from data/ref/rownames/DS3 EquipParamGoods).
    static (ItemScope, string) Ds3GoodsScope(int id, string name)
    {
        if (Games.Ds3.Ds3ItemNames.IsEstus(id)) return (ItemScope.GameBound, "estus");
        if (id is 117) return (ItemScope.GameBound, "darksign");
        if (id is 103 or 108 or 119) return (ItemScope.GameBound, "multiplayer");   // Black Separation Crystal, Roster of Knights, Way of White Circlet
        if (id is 115) return (ItemScope.GameBound, "quest");                        // Black Eye Orb (Leonhard quest item)
        if (id is 390 or 351 or 490 or 650 or 651) return (ItemScope.GameBound, "progression"); // Fire Keeper Soul, Coiled Sword Fragment, Dark Sigil, spear fragments
        if (id is >= 2000 and <= 2999) return (ItemScope.GameBound, "key");
        if (id is >= 9000 and <= 9999) return (ItemScope.GameBound, "gesture");
        return (ItemScope.Shared, GoodsSubtype(name));
    }

    /// <summary>Rows of one game with the same normalized name, family, armor slot and scope become one item; the lowest id is primary.</summary>
    List<Src> Dedupe(List<Src> list)
    {
        var result = new List<Src>();
        foreach (var grp in list.GroupBy(s => (s.Family, s.Category == CatalogCategory.Armor ? s.Subtype : "", s.Scope, Norm(s.Name))).OrderBy(x => x.Min(s => s.Id)))
        {
            // DSR: a row DSRSave items.json lists (DsrItemTable) is primary over one it does not (observed: Humanity is
            // goods 500 there; row 350 has the same name but is no player item), so a planned DSR id is a holdable one.
            var ordered = grp.OrderBy(s => s.Game == Game.Dsr && !DsrListed(s) ? 1 : 0).ThenBy(s => s.Id).ToList();
            var first = ordered[0];
            foreach (var d in ordered.Skip(1)) first.Dups.Add(d.Id);
            if (ordered.Count > 1)
                _log.Add($"{first.Game}: '{first.Name}' has {ordered.Count} rows ({string.Join(", ", ordered.Select(s => s.Id))}); {first.Id} is primary, the rest read as the same item");
            result.Add(first);
        }
        return result.OrderBy(s => s.Id).ThenBy(s => s.Family).ToList();
    }

    static bool DsrListed(Src s) => Games.Dsr.DsrItemTable.Find(s.Family switch
    {
        Family.Weapon => 0,
        Family.Armor => 1,
        Family.Ring => 2,
        _ => 4,
    }, s.Id) != null;

    // ------------------------------------------------------------------ rows

    Row NewRow(Src s)
    {
        var row = new Row { Category = s.Category, Subtype = s.Subtype, Scope = s.Scope };
        _rows.Add(row);
        Attach(row, s, MappingSource.Native);
        return row;
    }

    void Attach(Row row, Src s, MappingSource how)
    {
        var slot = row.S(s.Game);
        if (slot.Id == null)
        {
            slot.Id = s.Id;
            slot.Src = how;
            slot.Name = s.Name;
            slot.Infusable = s.Infusable;
            slot.Category = s.Category;
            slot.Subtype = s.Subtype;
            slot.Alt.AddRange(s.Dups);
        }
        else
        {
            slot.Alt.Add(s.Id);
            slot.Alt.AddRange(s.Dups);
        }
        if (s.Scope == ItemScope.GameBound && row.Scope != ItemScope.GameBound)
        {
            row.Scope = ItemScope.GameBound;
            row.Notes.Add($"game-bound because the {s.Game} item is");
        }
        _rowOf[(s.Game, s.Family, s.Id)] = row;
        foreach (var d in s.Dups) _rowOf[(s.Game, s.Family, d)] = row;
    }

    void AttachMod(Row row, Game g, int id, MappingSource how, string name)
    {
        var slot = row.M(g);
        if (slot.Id != null) { if (slot.Id != id) _log.Add($"{g} mod id {id} for '{name}': row already has mod id {slot.Id}; ignored"); return; }
        slot.Id = id; slot.Src = how; slot.Name = name;
    }

    Dictionary<int, int>? _ds2WeaponMax;

    /// <summary>data/ref/ds2-weapon-max.tsv: DS2 weapon item id -> maximum reinforcement (empty when the file is missing).</summary>
    Dictionary<int, int> Ds2WeaponMax()
    {
        if (_ds2WeaponMax != null) return _ds2WeaponMax;
        _ds2WeaponMax = new();
        string path = Path.Combine(_root, "data", "ref", "ds2-weapon-max.tsv");
        if (!File.Exists(path)) return _ds2WeaponMax;
        foreach (var line in File.ReadLines(path))
        {
            if (line.StartsWith('#') || line.StartsWith("ds2_id", StringComparison.Ordinal) || line.Length == 0) continue;
            var f = line.Split('\t');
            _ds2WeaponMax[int.Parse(f[0], CultureInfo.InvariantCulture)] = int.Parse(f[1], CultureInfo.InvariantCulture);
        }
        return _ds2WeaponMax;
    }

    Dictionary<int, int>? _ds3WeaponMax;

    /// <summary>data/ref/ds3-weapon-max.tsv: DS3 weapon base row -> maximum reinforcement (empty when the file is missing).</summary>
    Dictionary<int, int> Ds3WeaponMax()
    {
        if (_ds3WeaponMax != null) return _ds3WeaponMax;
        _ds3WeaponMax = new();
        string path = Path.Combine(_root, ModWeaponMax.RelativePath.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(path)) return _ds3WeaponMax;
        foreach (var (g, id, max) in ModWeaponMax.Parse(File.ReadLines(path))) if (g == Game.Ds3) _ds3WeaponMax[id] = max;
        return _ds3WeaponMax;
    }

    Src? SrcOf(Game g, Family f, int id) => _src.GetValueOrDefault((g, f, id));

    static bool Compatible(CatalogCategory a, string subA, CatalogCategory b, string subB)
    {
        if (FamilyOf(a) != FamilyOf(b)) return false;
        if ((a == CatalogCategory.Ammo) != (b == CatalogCategory.Ammo)) return false;
        if (a == CatalogCategory.Armor && subA != subB) return false;
        if ((a == CatalogCategory.Spell) != (b == CatalogCategory.Spell)) return false;
        return true;
    }

    // ------------------------------------------------------------------ DS1 -> DS2 (Michael)

    /// <summary>
    /// Echoes of Lordran DS2 ids of DS1 items that vanilla DS2 lacks, by the pattern OBSERVED in Michael's DS2 save
    /// (DS2SOFS0000.sl2, read with Ds2SaveReader: unnamed weapon 7204000 = 7,000,000 + Balder Side Sword 204000 (slot 2);
    /// unnamed weapon 8103000 = 7,000,000 + Gargoyle's Halberd 1103000 and unnamed goods 54014000 = 52,000,000 + 1000 *
    /// Key to Depths 2014 (slot 4); all three are "new" rows in Michael's table, and no vanilla DS2 row has these ids).
    /// Shields use 17,000,000 + id (INFERRED from the milestone-2 brief "7M/17M+ weapons" and ds2-re-notes "shields 11M+
    /// (we use 18M)"; no Echoes shield has been seen in a save). The pattern for any other item is INFERRED from those
    /// three samples, not confirmed by Michael's Echoes ItemParam. Null where no pattern is known (armor, rings, spells,
    /// ammo, DS1 weapons at 9,000,000+).
    /// </summary>
    public static int? EchoesInferredId(CatalogCategory category, int ds1Id) => category switch
    {
        CatalogCategory.Weapon or CatalogCategory.Catalyst when ds1Id < 1_400_000 => 7_000_000 + ds1Id,
        CatalogCategory.Shield when ds1Id is >= 1_400_000 and < 1_600_000 => 17_000_000 + ds1Id,
        CatalogCategory.Goods when ds1Id is > 0 and < 10_000 => 52_000_000 + ds1Id * 1000,
        _ => null,
    };

    void ApplyDs1ToDs2()
    {
        string path = Path.Combine(_root, "data", "ref", "ds1-to-ds2-item-map.tsv");
        var vanillaDs2 = new HashSet<int>(_src.Keys.Where(k => k.Item1 == Game.Ds2).Select(k => k.Item3));
        var listed = new HashSet<(Family, int)>();
        foreach (var line in File.ReadLines(path).Skip(1))
        {
            var f = line.Split('\t');
            if (f.Length < 5) continue;
            string param = f[0], result = f[4];
            int ds1 = int.Parse(f[1], CultureInfo.InvariantCulture);
            int? ds2 = f.Length > 5 && f[5].Length > 0 ? int.Parse(f[5], CultureInfo.InvariantCulture) : null;
            Family fam = param switch
            {
                "EquipParamWeapon" => Family.Weapon,
                "EquipParamProtector" => Family.Armor,
                "EquipParamAccessory" => Family.Ring,
                _ => Family.Goods,
            };
            listed.Add((fam, ds1));
            if (result == "via-spell") continue; // the spell's Magic row carries the mapping
            if (!_rowOf.TryGetValue((Game.Dsr, fam, ds1), out var row))
            {
                _log.Add($"ds1-to-ds2: DS1 {param} {ds1} '{f[2]}' is not a DSR catalog item (junk or level row); skipped");
                continue;
            }
            switch (result)
            {
                case "shared":
                {
                    if (ds2 == null) { _log.Add($"ds1-to-ds2: {ds1} '{f[2]}' shared without a DS2 id"); break; }
                    var s2 = SrcOf(Game.Ds2, fam, ds2.Value);
                    if (s2 == null) { _log.Add($"ds1-to-ds2: {ds1} '{f[2]}' -> DS2 {ds2} has no DS2 row name; not linked"); break; }
                    if (!Compatible(row.Category, row.Subtype, s2.Category, s2.Subtype))
                    {
                        _log.Add($"ds1-to-ds2: {ds1} '{f[2]}' ({row.Category} {row.Subtype}) -> DS2 {ds2} '{s2.Name}' ({s2.Category} {s2.Subtype}) categories differ; not linked");
                        break;
                    }
                    if (_rowOf.TryGetValue((Game.Ds2, s2.Family, s2.Id), out var other) && other != row)
                    {
                        var dsrSrc = SrcOf(Game.Dsr, fam, ds1)!;
                        _rows.Remove(row);
                        if (!other.Has(Game.Dsr))
                        {
                            // The DS2 row was created first (as the target of a system-map conversion): the DS1 item joins it.
                            Attach(other, dsrSrc, MappingSource.Native);
                            other.S(Game.Ds2).Src = MappingSource.VanillaSameItem;
                            for (int i = 0; i < _conv.Count; i++)
                                if (_conv[i].FromRow == row) _conv[i] = _conv[i] with { FromRow = other };
                            break;
                        }
                        // Two DS1 rows name the same DS2 item: keep the first link, record the second DS1 id as an alternate.
                        other.S(Game.Dsr).Alt.Add(ds1);
                        other.S(Game.Dsr).Alt.AddRange(dsrSrc.Dups);
                        _rowOf[(Game.Dsr, fam, ds1)] = other;
                        foreach (var d in dsrSrc.Dups) _rowOf[(Game.Dsr, fam, d)] = other;
                        other.Notes.Add($"DS1 {ds1} '{f[2]}' also maps to this DS2 item (Michael's table)");
                        break;
                    }
                    Attach(row, s2, MappingSource.VanillaSameItem);
                    if (Norm(s2.Name) != Norm(row.S(Game.Dsr).Name)) row.Notes.Add($"DS1 name '{row.S(Game.Dsr).Name}', DS2 name '{s2.Name}' (Michael's table)");
                    break;
                }
                case "new":
                {
                    if (ds2 != null)
                    {
                        AttachMod(row, Game.Ds2, ds2.Value, MappingSource.ModEchoes, f.Length > 6 ? f[6] : "");
                        break;
                    }
                    int? inferred = EchoesInferredId(row.Category, ds1);
                    if (inferred is int id)
                    {
                        if (vanillaDs2.Contains(id)) { _log.Add($"echoes: inferred id {id} for DS1 {ds1} '{f[2]}' collides with a vanilla DS2 row; not used"); row.Notes.Add("in DS2 only with Echoes of Lordran; its Echoes id is unknown"); break; }
                        var want = row.Category is CatalogCategory.Shield or CatalogCategory.Catalyst ? ItemCategory.Weapon : ItemCatalog.ModelCategoryOf(row.Category);
                        if (Games.Ds2.Ds2ItemNames.Categorize(id) != want)
                        { _log.Add($"echoes: inferred id {id} for DS1 {ds1} falls in another DS2 id range; not used"); row.Notes.Add("in DS2 only with Echoes of Lordran; its Echoes id is unknown"); break; }
                        AttachMod(row, Game.Ds2, id, MappingSource.ModEchoesInferred, "");
                        row.Notes.Add("Echoes id inferred from the id pattern (3 samples in Michael's DS2 save), not confirmed");
                    }
                    else row.Notes.Add("in DS2 only with Echoes of Lordran; its Echoes id is unknown (no table in the repo)");
                    break;
                }
                case "system-map":
                {
                    if (ds2 == null) break;
                    var s2 = SrcOf(Game.Ds2, Family.Goods, ds2.Value);
                    if (s2 == null) { _log.Add($"ds1-to-ds2: system-map {ds1} -> {ds2} has no DS2 row"); break; }
                    _conv.Add((Game.Dsr, row, Game.Ds2, s2, "ds1-to-ds2-item-map system-map", $"'{f[2]}' -> '{(f.Length > 6 ? f[6] : "")}' (Michael's Echoes system mapping)"));
                    break;
                }
                case "system-drop" or "system-new" or "skip-gesture":
                    // Consumables Michael files as system items are still ordinary consumables for the launcher.
                    if (ds1 is 274 or 312) break; // Purging Stone, Transient Curse
                    if (row.Scope != ItemScope.GameBound)
                    {
                        row.Scope = ItemScope.GameBound;
                        row.Notes.Add($"game-bound: Michael's table files it as {result}");
                    }
                    break;
                default:
                    _log.Add($"ds1-to-ds2: unknown result '{result}' for {ds1}");
                    break;
            }
        }
        // Michael's table lists the DS1 items a player can hold (785 rows), except the DS1 boss-soul weapons (Smough's
        // Hammer, Chaos Blade ...), which are kept above. The other DSR base rows it leaves out are ghost, NPC, variant or
        // design rows (observed: every one of them in the build log), so they are dropped from the catalog. A save that
        // holds one anyway reads it as an unknown DSR-only item (vault).
        foreach (var row in _rows.Where(r => r.Has(Game.Dsr) && r.Scope == ItemScope.Shared && r.G.Count == 1).ToList())
            if (!listed.Contains((row.Family, row.S(Game.Dsr).Id!.Value)))
            {
                // DS1 boss-soul weapons are player items (DSRSave items.json) although Michael's table leaves them out:
                // kept as DSR-only rows (DS2/DS3 ids only by name match; no Echoes id is known for them).
                if (row.Family == Family.Weapon && Games.Dsr.DsrItemTable.Find(0, row.S(Game.Dsr).Id!.Value) != null)
                {
                    _log.Add($"ds1-to-ds2: DSR {row.Category} {row.S(Game.Dsr).Id} '{row.S(Game.Dsr).Name}' is not in Michael's table but is a DSRSave player item; kept");
                    row.Notes.Add("not in Michael's ds1-to-ds2 table; a player item in DSRSave items.json (DS1 boss-soul weapon)");
                    row.LateDsrRow = true;
                    continue;
                }
                _log.Add($"ds1-to-ds2: DSR {row.Category} {row.S(Game.Dsr).Id} '{row.S(Game.Dsr).Name}' is not in Michael's table; dropped as a non-player row");
                _rows.Remove(row);
                foreach (var k in _rowOf.Where(kv => kv.Value == row).Select(kv => kv.Key).ToList()) _rowOf.Remove(k);
            }
    }

    // ------------------------------------------------------------------ DS2 -> DS3 (Bonfire Collection)

    void ApplyBonfireRows()
    {
        var vanillaDs3 = new HashSet<(Family, int)>(_src.Keys.Where(k => k.Item1 == Game.Ds3).Select(k => (k.Item2, k.Item3)));
        foreach (var (file, fam) in new[] { ("ds2-weapon-rows.tsv", Family.Weapon), ("ds2-armor-rows.tsv", Family.Armor) })
        {
            foreach (var line in File.ReadLines(Path.Combine(_root, "data", "ref", file)))
            {
                if (line.Length == 0 || line[0] == '#') continue;
                var f = line.Split('\t');
                if (f.Length < 4) continue;
                int ds2 = int.Parse(f[0], CultureInfo.InvariantCulture), ds3 = int.Parse(f[1], CultureInfo.InvariantCulture);
                string name = f[3];
                if (name.Contains(" -- ", StringComparison.Ordinal)) continue; // developer rows
                Src? s;
                int item;
                if (fam == Family.Armor)
                {
                    // ds2-armor-rows keys ArmorParam ids; the inventory holds ItemParam ids = ArmorParam + 10,000,000 (Ds2SaveLayout).
                    item = ds2 + Games.Ds2.Ds2SaveLayout.ArmorParamToItemParam;
                    s = SrcOf(Game.Ds2, Family.Armor, item);
                    if (s == null) { _log.Add($"bonfire: armor {ds2} (ItemParam {item}) '{name}' has no DS2 ItemParam row name; skipped"); continue; }
                    if (ArmorSlot(int.Parse(f[2], CultureInfo.InvariantCulture)) != s.Subtype) { _log.Add($"bonfire: armor {ds2} slot {f[2]} differs from ItemParam {item} ({s.Subtype}); skipped"); continue; }
                }
                else
                {
                    item = ds2;
                    s = SrcOf(Game.Ds2, Family.Weapon, ds2);
                    if (s == null) { _log.Add($"bonfire: weapon {ds2} '{name}' has no DS2 ItemParam row name; skipped"); continue; }
                }
                if (!_rowOf.TryGetValue((Game.Ds2, s.Family, s.Id), out var row)) row = NewRow(s);
                if (item != row.S(Game.Ds2).Id)
                {
                    _log.Add($"bonfire: DS2 {item} '{name}' is an alternate row of {row.S(Game.Ds2).Id}; its DS3 row {ds3} is not used (the primary's link counts)");
                    continue;
                }
                if (vanillaDs3.Contains((fam, ds3)))
                {
                    // Guard only: Bonfire Collection moved its DS2 armor to 120000000+ (2026-10-30) so no row collides today.
                    _log.Add($"bonfire: DS3 mod row {ds3} '{name}' is also a vanilla DS3 row '{_src[(Game.Ds3, fam, ds3)].Name}' (id collision)");
                    row.Notes.Add($"Bonfire Collection row {ds3} collides with vanilla DS3 '{_src[(Game.Ds3, fam, ds3)].Name}': never written");
                }
                AttachMod(row, Game.Ds3, ds3, MappingSource.ModBonfire, name);
            }
        }
    }

    // ------------------------------------------------------------------ DS2 -> DS3 goods (Michael)

    void ApplyDs2ItemMap(List<Src> ds3)
    {
        var ds3ByName = ds3.GroupBy(s => (s.Family, Norm(s.Name))).ToDictionary(g => g.Key, g => g.OrderBy(s => s.Id).First());
        foreach (var line in File.ReadLines(Path.Combine(_root, "data", "ref", "ds2-item-map.tsv")))
        {
            if (line.Length == 0 || line[0] == '#') continue;
            var f = line.Split('\t');
            if (f.Length < 3) continue;
            string n2 = f[0], n3 = f[1], why = f[2];
            var row2 = _rows.FirstOrDefault(r => r.Has(Game.Ds2) && Norm(r.S(Game.Ds2).Name) == Norm(n2) && r.Family != Family.Weapon && r.Family != Family.Armor);
            if (row2 == null) { _log.Add($"ds2-item-map: DS2 '{n2}' not found"); continue; }
            if (!ds3ByName.TryGetValue((row2.Family, Norm(n3)), out var s3)) { _log.Add($"ds2-item-map: DS3 '{n3}' not found in {row2.Family}"); continue; }
            if (why == "same item")
            {
                if (_rowOf.TryGetValue((Game.Ds3, s3.Family, s3.Id), out var already) && already != row2) { _log.Add($"ds2-item-map: DS3 '{n3}' already linked"); continue; }
                Attach(row2, s3, MappingSource.Manual);
                row2.Notes.Add($"DS2 '{n2}' = DS3 '{n3}' (Michael's ds2-item-map: same item)");
            }
            else
            {
                _conv.Add((Game.Ds2, row2, Game.Ds3, s3, "ds2-item-map", why));
            }
        }
    }

    // ------------------------------------------------------------------ manual links

    /// <summary>manual-links.tsv "only" lines (2026-11-10): items that stay in their own game on purpose, because the
    /// other games have their own version of the thing (DS2's Torch tool, the Binoculars tool) or cannot hold it. The row
    /// becomes game-bound (it never travels; the launcher shows it as staying in its world) and carries the reason.</summary>
    readonly List<(Game Game, int Id, string Why)> _only = [];

    void ApplyOnly()
    {
        foreach (var (g, id, why) in _only)
        {
            var row = _rows.FirstOrDefault(r => r.Has(g) && (r.S(g).Id == id || r.S(g).Alt.Contains(id)));
            if (row == null) { _log.Add($"manual-links: only {g} {id} not found; skipped"); continue; }
            if (row.G.Keys.Any(o => o != g && row.Has(o))) { _log.Add($"manual-links: only {g} {id} is in another game too; skipped"); continue; }
            row.Scope = ItemScope.GameBound;
            row.Notes.Add($"{GameLabel(g)} only: {why}");
        }
    }

    static string GameLabel(Game g) => g switch { Game.Dsr => "DS1", Game.Ds2 => "DS2", _ => "DS3" };

    void LoadManual(out List<(Game, int, Game, int, string)> links)
    {
        links = [];
        string path = Path.Combine(_root, "data", "items", "manual-links.tsv");
        if (!File.Exists(path)) return;
        foreach (var line in File.ReadLines(path))
        {
            if (line.Length == 0 || line[0] == '#') continue;
            var f = line.Split('\t');
            if (f.Length < 6 || f[0] == "action") continue;
            var ga = ItemCatalog.ParseGame(f[1]); int ia = int.Parse(f[2], CultureInfo.InvariantCulture);
            if (f[0] == "only") { _only.Add((ga, ia, f[5])); continue; }
            var gb = ItemCatalog.ParseGame(f[3]); int ib = int.Parse(f[4], CultureInfo.InvariantCulture);
            if (f[0] == "block") { _blocked.Add((ga, ia, gb, ib)); _blocked.Add((gb, ib, ga, ia)); }
            else if (f[0] == "link") links.Add((ga, ia, gb, ib, f[5]));
            else throw new InvalidDataException($"manual-links.tsv: unknown action '{f[0]}'");
        }
    }

    void ApplyManualLink(Game ga, int ia, Game gb, int ib, string why)
    {
        var rowA = _rows.FirstOrDefault(r => r.Has(ga) && (r.S(ga).Id == ia || r.S(ga).Alt.Contains(ia)));
        var sb = _src.Values.FirstOrDefault(s => s.Game == gb && s.Id == ib);
        if (rowA == null || sb == null) { _log.Add($"manual-links: {ga} {ia} / {gb} {ib} not found; skipped"); return; }
        if (rowA.Has(gb)) { _log.Add($"manual-links: {ga} {ia} already has a {gb} id; skipped"); return; }
        if (_rowOf.TryGetValue((gb, sb.Family, sb.Id), out var rowB) && rowB != rowA)
        {
            if (rowB.G.Keys.Any(g => g != gb && rowB.Has(g)) || rowB.Mod.Count > 0) { _log.Add($"manual-links: {gb} {ib} is already part of another linked row; skipped"); return; }
            _rows.Remove(rowB);
        }
        Attach(rowA, sb, MappingSource.Manual);
        rowA.Notes.Add($"manual link: {why}");
    }

    // ------------------------------------------------------------------ name matching

    /// <summary>Normalized name: lower-case letters, digits and '+', so "Long Sword" = "Longsword" and "Darksword" = "Dark Sword".</summary>
    public static string Norm(string name)
    {
        var sb = new StringBuilder(name.Length);
        foreach (char ch in name.Normalize(NormalizationForm.FormD))
        {
            if (char.IsLetterOrDigit(ch)) sb.Append(char.ToLowerInvariant(ch));
            else if (ch == '+') sb.Append('+');
        }
        return sb.ToString();
    }

    void NameMatch(List<Src> items, Game game)
    {
        // Index every row by the names it has in the OTHER games (vanilla/native names only).
        var index = new Dictionary<(Family, string, string, ItemScope), List<Row>>();
        foreach (var row in _rows)
            foreach (var g in ItemCatalog.AllGames)
            {
                if (g == game || !row.Has(g)) continue;
                var k = (row.Family, row.Category == CatalogCategory.Armor ? row.Subtype : "", Norm(row.S(g).Name), row.Scope);
                if (!index.TryGetValue(k, out var l)) index[k] = l = [];
                if (!l.Contains(row)) l.Add(row);
            }

        foreach (var s in items)
        {
            if (_rowOf.ContainsKey((s.Game, s.Family, s.Id))) continue;
            // Game-bound items (keys, Estus, gestures, covenant items) never travel, and their names are the false friends
            // (DS2 'Tower Key' 52400000 is not DS3 'Tower Key' 2013): they are never linked by name.
            if (s.Scope == ItemScope.GameBound) continue;
            var k = (s.Family, s.Category == CatalogCategory.Armor ? s.Subtype : "", Norm(s.Name), s.Scope);
            if (!index.TryGetValue(k, out var cands)) continue;
            var ok = cands.Where(r =>
                    Compatible(r.Category, r.Subtype, s.Category, s.Subtype) && !r.Has(game) &&
                    !r.G.Any(kv => kv.Value.Id is int oid && _blocked.Contains((game, s.Id, kv.Key, oid))))
                .ToList();
            if (ok.Count == 0)
            {
                if (cands.Any(r => r.G.Any(kv => kv.Value.Id is int oid && _blocked.Contains((game, s.Id, kv.Key, oid)))))
                    _log.Add($"name-match: {game} '{s.Name}' ({s.Id}) blocked by manual-links.tsv");
                continue;
            }
            if (ok.Count > 1)
            {
                // Prefer the row that has both other games (the DS1 -> DS2 chain), then the one with DS2.
                var best = ok.OrderByDescending(r => r.G.Count(kv => kv.Value.Id != null)).ThenByDescending(r => r.Has(Game.Ds2)).ToList();
                if (best[0].G.Count(kv => kv.Value.Id != null) == best[1].G.Count(kv => kv.Value.Id != null) && best[0].Has(Game.Ds2) == best[1].Has(Game.Ds2))
                {
                    _log.Add($"name-match: {game} '{s.Name}' ({s.Id}) matches {ok.Count} rows; left unlinked");
                    continue;
                }
                ok = [best[0]];
            }
            Attach(ok[0], s, MappingSource.NameMatch);
        }
    }

    // ------------------------------------------------------------------ finishing

    void Finish(Row row)
    {
        foreach (var slot in row.G.Values) { var d = slot.Alt.Distinct().Where(a => a != slot.Id).OrderBy(a => a).ToList(); slot.Alt.Clear(); slot.Alt.AddRange(d); }

        // Category: the home game's view when it has a vanilla row, else the first game's.
        foreach (var g in new[] { Game.Ds3, Game.Ds2, Game.Dsr })
            if (row.Has(g) && row.S(g).Category is CatalogCategory c)
            {
                if (c != row.Category && FamilyOf(c) == FamilyOf(row.Category)) row.Category = c;
                if (row.S(g).Subtype.Length > 0) row.Subtype = row.S(g).Subtype;
                break;
            }

        if (row.Has(Game.Dsr) && row.Has(Game.Ds2) && row.Has(Game.Ds3) && row.S(Game.Ds2).Src == MappingSource.VanillaSameItem)
            row.Notes.Add("DS1 -> DS3 chained through DS2");

        if (row.Category is CatalogCategory.Weapon or CatalogCategory.Shield or CatalogCategory.Catalyst)
        {
            // DSR (rule: wiki; regular/special split observed in the row names): regular +15 when the row names list
            // infusion rows, special +5 otherwise; catalysts cannot be reinforced except the Pyromancy Flames.
            if (row.Has(Game.Dsr))
            {
                var s = row.S(Game.Dsr);
                if (s.Id == 1_330_000) { s.Max = 15; s.Basis = "rule"; }          // Pyromancy Flame
                else if (s.Id == 1_332_000) { s.Max = 5; s.Basis = "rule"; }      // Ascended Pyromancy Flame
                else if (s.Category == CatalogCategory.Catalyst && !s.Infusable) { s.Max = 0; s.Basis = "rule"; }
                else if (s.Infusable) { s.Max = 15; s.Basis = "infusable"; }
                else { s.Max = 5; s.Basis = "no-infusion-rows"; }
                // DSRSave items.json (DsrItemTable, the table the DSR writer checks against) wins where it disagrees with the
                // row-name rule (observed: Straight Sword Hilt 212000 takes no infusion, Crystal Shield 1471000 cannot be
                // reinforced). Basis "dsrsave" = observed in that table; never infusable.
                if (s.Id is int did && did != 1_330_000 && did != 1_332_000 && Games.Dsr.DsrItemTable.Find(0, did) is { } t &&
                    (t.MaxUpgrade >= 0 && t.MaxUpgrade != s.Max || t.Infusable != s.Infusable))
                {
                    s.Max = Math.Max(0, t.MaxUpgrade);
                    s.Infusable = t.Infusable;
                    s.Basis = t.Infusable ? "infusable" : "dsrsave";
                }
            }
            bool dsrSpecial = row.Has(Game.Dsr) && row.S(Game.Dsr).Basis == "no-infusion-rows";
            bool ds3Special = false;
            if (row.Has(Game.Ds3))
            {
                var s = row.S(Game.Ds3);
                // ReinforceParamWeapon of the Bonfire Collection build (data/ref/ds3-weapon-max.tsv) when the row is listed; an
                // infusable row keeps basis "infusable" (the catalog reads infusability from it) and takes the param's maximum too.
                int? pm3 = s.Id is int d3 && Ds3WeaponMax().TryGetValue(d3, out int m3) ? m3 : null;
                if (s.Infusable) { s.Max = pm3 ?? 10; s.Basis = "infusable"; }
                else if (pm3 != null) { s.Max = pm3; s.Basis = "param"; ds3Special = pm3 < 10; }
                // Bows and catalysts never have infusion rows in DS3, so the rows cannot tell regular (+10) from unique (+5):
                // +5 is assumed (a write never exceeds the real maximum; a regular one is under-levelled, reported as lossy).
                else if (row.Category == CatalogCategory.Catalyst || row.Subtype == "bow") { s.Max = 5; s.Basis = "inferred"; }
                else { s.Max = 5; s.Basis = "no-infusion-rows"; ds3Special = true; }
            }
            if (row.Has(Game.Ds2))
            {
                // DS2: WeaponReinforceParam.maxLevel (data/ref/ds2-weapon-max.tsv) when the row is listed; else +5 when the DS1
                // or DS3 twin is special, +10 otherwise (inferred). A +10 write on a +5 weapon crashed DS2 on load (MASTER, 2026-11-03).
                var s = row.S(Game.Ds2);
                if (s.Id is int d2 && Ds2WeaponMax().TryGetValue(d2, out int pm)) { s.Max = pm; s.Basis = "param"; }
                else if (row.Has(Game.Dsr) || row.Has(Game.Ds3)) { s.Max = dsrSpecial || ds3Special ? 5 : 10; s.Basis = "inferred"; }
                else { s.Max = null; s.Basis = "unknown"; }
            }
        }
        else if (row.Category == CatalogCategory.Armor)
        {
            // Armor reinforcement never crosses games (migrator rule), so these only document the games' rules.
            if (row.Has(Game.Dsr)) { row.S(Game.Dsr).Max = 10; row.S(Game.Dsr).Basis = "inferred"; }
            if (row.Has(Game.Ds2)) { row.S(Game.Ds2).Max = 10; row.S(Game.Ds2).Basis = "inferred"; }
            if (row.Has(Game.Ds3)) { row.S(Game.Ds3).Max = 0; row.S(Game.Ds3).Basis = "rule"; }
        }
        else
            foreach (var s in row.G.Values) if (s.Id != null) { s.Max = 0; s.Basis = ""; }
    }

    static string DisplayName(Row row)
    {
        foreach (var g in new[] { Game.Ds3, Game.Ds2, Game.Dsr })
            if (row.Has(g) && row.S(g).Name.Length > 0) return row.S(g).Name;
        foreach (var g in new[] { Game.Ds3, Game.Ds2 })
            if (row.HasMod(g) && row.M(g).Name.Length > 0) return row.M(g).Name;
        return "?";
    }

    public static string Kebab(string name)
    {
        var sb = new StringBuilder();
        foreach (char ch0 in name.Normalize(NormalizationForm.FormD))
        {
            if (char.GetUnicodeCategory(ch0) == UnicodeCategory.NonSpacingMark) continue;
            char ch = char.ToLowerInvariant(ch0);
            if (ch is >= 'a' and <= 'z' or >= '0' and <= '9') sb.Append(ch);
            else if (ch == '+') sb.Append("-plus-");
            else if (ch is '\'' or '’' or '.') continue;
            else sb.Append('-');
        }
        var s = System.Text.RegularExpressions.Regex.Replace(sb.ToString(), "-+", "-").Trim('-');
        return s.Length == 0 ? "item" : s;
    }

    void AssignKeys()
    {
        // Stable order: by the first game that has the row, then its id.
        static (int, int, int) Order(Row r)
        {
            foreach (var (g, i) in new[] { (Game.Dsr, 0), (Game.Ds2, 1), (Game.Ds3, 2) })
                if (r.Has(g)) return (i, (int)FamilyOf(r.Category), r.S(g).Id!.Value);
            return (3, 0, 0);
        }
        _rows.Sort((a, b) => Order(a).CompareTo(Order(b)));
        var used = new HashSet<string>(StringComparer.Ordinal);
        var baseCount = _rows.Where(r => !r.LateDsrRow).GroupBy(r => Kebab(DisplayName(r))).ToDictionary(g => g.Key, g => g.Count());
        foreach (var row in _rows.Where(r => !r.LateDsrRow).Concat(_rows.Where(r => r.LateDsrRow)))
        {
            string k = Kebab(DisplayName(row));
            // Keys are stable: a later row whose name is taken (DS1 Chaos Blade vs the DS2/DS3 Chaos Blade) gets "-dsr".
            if (row.LateDsrRow) { if (baseCount.ContainsKey(k) || used.Contains(k)) k += "-dsr"; }
            else if (baseCount[k] > 1) k = $"{k}-{ItemCatalog.CategoryToken(row.Category)}{(row.Category == CatalogCategory.Armor ? "-" + row.Subtype : "")}";
            if (!used.Add(k))
            {
                var first = ItemCatalog.AllGames.First(row.Has);
                k = $"{k}-{ItemCatalog.GameToken(first)}-{row.S(first).Id}";
                used.Add(k);
            }
            row.Key = k;
        }
    }

    /// <summary>One row per game for an armour row with vanilla pieces in more than one game (each game's version is its own
    /// item); other rows as they are. The native game's row comes first. A Bonfire Collection DS3 row is the DS2 piece's (it is
    /// DS2 armour in DS3); an Echoes DS2 row is the DS1 piece's.</summary>
    IEnumerable<CatalogItem> SplitArmour(CatalogItem it, List<(string Old, Game Game, string New, string Name)> split)
    {
        var games = ItemCatalog.AllGames.Where(g => it.For(g).Present).ToList();
        if (it.Category != CatalogCategory.Armor || games.Count < 2) { yield return it; yield break; }
        var first = games.FirstOrDefault(g => it.For(g).Source == MappingSource.Native, games[0]);
        foreach (var g in games.OrderBy(g => g == first ? 0 : 1).ThenBy(g => g))
        {
            string key = $"{it.Key}-{ItemCatalog.GameToken(g)}";
            split.Add((it.Key, g, key, it.Name));
            yield return new CatalogItem
            {
                Key = key, Category = it.Category, Subtype = it.Subtype, Scope = it.Scope, Name = it.Name,
                Dsr = g == Game.Dsr ? it.Dsr with { Source = MappingSource.Native } : GameMapping.Empty,
                Ds2 = g == Game.Ds2 ? it.Ds2 with { Source = MappingSource.Native } : GameMapping.Empty,
                Ds3 = g == Game.Ds3 ? it.Ds3 with { Source = MappingSource.Native } : GameMapping.Empty,
                Ds2Mod = g == Game.Dsr ? it.Ds2Mod : GameMapping.Empty,
                Ds3Mod = g == Game.Ds2 ? it.Ds3Mod : GameMapping.Empty,
                Notes = $"{ItemCatalog.GameToken(g).ToUpperInvariant()} version of {it.Name}: same-named armour is each game's own item (Michael 2026-11-08); was {it.Key}",
            };
        }
        _log.Add($"armour split: {it.Key} -> {string.Join(", ", games.Select(g => $"{it.Key}-{ItemCatalog.GameToken(g)}"))}");
    }

    static CatalogItem ToItem(Row row)
    {
        GameMapping M(Game g) => row.Has(g)
            ? new GameMapping(row.S(g).Id, row.S(g).Src, row.S(g).Alt.ToArray(), row.S(g).Max, row.S(g).Basis)
            : GameMapping.Empty;
        GameMapping Mod(Game g) => row.HasMod(g) ? new GameMapping(row.M(g).Id, row.M(g).Src, [], null, "") : GameMapping.Empty;
        return new CatalogItem
        {
            Key = row.Key,
            Category = row.Category,
            Subtype = row.Subtype,
            Scope = row.Scope,
            Name = DisplayName(row),
            Dsr = M(Game.Dsr),
            Ds2 = M(Game.Ds2),
            Ds3 = M(Game.Ds3),
            Ds2Mod = Mod(Game.Ds2),
            Ds3Mod = Mod(Game.Ds3),
            Notes = string.Join("; ", row.Notes.Distinct()),
        };
    }

    // ------------------------------------------------------------------ coverage

    static (List<CoverageLine>, List<UnmappedLine>) Coverage(List<CatalogItem> items)
    {
        var lines = new List<CoverageLine>();
        var unmapped = new List<UnmappedLine>();
        foreach (var from in ItemCatalog.AllGames)
            foreach (var to in ItemCatalog.AllGames)
            {
                if (from == to) continue;
                // Every shared item the source game has (vanilla id), whichever game the row started from.
                var src = items.Where(i => i.Scope == ItemScope.Shared && i.For(from).Present).ToList();
                foreach (var cat in src.GroupBy(i => i.Category).OrderBy(g => g.Key))
                {
                    int van = 0, mod = 0, inf = 0;
                    foreach (var i in cat)
                    {
                        // A soul item without a same-value item in the target is converted by value (always written).
                        if (i.Standard?.Rule == StandardRule.Value) { van++; continue; }
                        var v = i.For(to);
                        var m = i.ModFor(to);
                        bool collides = i.Notes.Contains("never written", StringComparison.Ordinal) && to == Game.Ds3;
                        if (v.Present) { van++; continue; }
                        if (m.Present && !m.IsInferred && !collides) { mod++; continue; }
                        string note = m.Present && m.IsInferred ? "inferred Echoes id only" : collides ? "Bonfire row collides with a vanilla row"
                            : i.Standard != null ? $"standard {ItemStandard.StandardRuleToken(i.Standard.Rule)}: waits in the stash" : "";
                        if (m.Present && m.IsInferred) inf++;
                        unmapped.Add(new(from, to, i.Key, ItemCatalog.CategoryToken(i.Category), i.Name, i.For(from).Id!.Value, note));
                    }
                    lines.Add(new CoverageLine(from, to, ItemCatalog.CategoryToken(cat.Key), cat.Count(), van, mod, inf));
                }
            }
        return (lines, unmapped);
    }
}
