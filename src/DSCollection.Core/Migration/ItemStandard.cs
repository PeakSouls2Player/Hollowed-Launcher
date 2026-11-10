using System.Globalization;
using System.Text.RegularExpressions;
using DSCollection.Core.Games.Ds2;
using DSCollection.Core.Games.Ds3;
using DSCollection.Core.Games.Dsr;
using DSCollection.Core.Model;

namespace DSCollection.Core.Migration;

// The cross-game item standard: data/items/standard/item-standard.tsv. Another thread builds it from the real params
// (data/items/standard/tools/build.py); this file only reads it. It is the source of truth for GOODS, RINGS, AMMO and
// COVENANT items: ItemCatalog turns each standard item into one catalog row, and the Migrator follows its rule.
// Rules and their use here: docs/migration.md, section 1.

/// <summary>How a standard item crosses games (item-standard.tsv column <c>rule</c>).</summary>
public enum StandardRule
{
    /// <summary>The same item in each game that has it: written 1:1.</summary>
    Same,
    /// <summary>Several native items read as one standard item; written 1:1 as the target's "both" row.</summary>
    Merge,
    /// <summary>Exists in one game only: it travels with the master and waits in the stash (the vault) in the other games.</summary>
    Native,
    /// <summary>A soul item: matched by soul value. A game without an item of that value gets its own soul items worth the
    /// same, greedily, with the remainder added to the held souls. The original items wait in the stash.</summary>
    Value,
    /// <summary>A key or progress item: it never leaves its game's save (the target keeps its own; nothing is copied).</summary>
    World,
    /// <summary>Owned by another thread (Estus: the spells thread). Estus rows are kept in each slot as they are.</summary>
    Owned,
}

/// <summary>How one native row is used (item-standard.tsv column <c>direction</c>).</summary>
public enum StandardDirection
{
    /// <summary>Read and written: the row the standard item is written as in this game.</summary>
    Both,
    /// <summary>Read only (a mod duplicate or a variant): recognised, never written cross-game.</summary>
    In,
    /// <summary>Written for that "+N" tier (ring tiers, Estus levels).</summary>
    Tier,
    /// <summary>The game has no row yet (it needs a new param row): nothing to read or write, the item stays in the stash.</summary>
    NewRow,
}

/// <summary>One line of item-standard.tsv, as written.</summary>
public sealed record StandardRow(
    string StdId, string StdName, string Category, StandardRule Rule, Game Game, int? NativeId, string NativeName,
    string NativeKind, StandardDirection Direction, int Units, string Balance, string Notes, string Confidence, string Owner, int Line,
    int? MaxNum = null);

/// <summary>One native item of a standard item in one game.</summary>
/// <param name="Kind">goods, ring, ammo or covenant (the standard's native_kind).</param>
/// <param name="Units">How many standard units one of these items is (Twin Humanities = 2).</param>
/// <param name="Tier">The "+N" tier of the row (0 for the base row).</param>
/// <param name="IsMod">The row has no vanilla row name: it exists only with Michael's mod (DS2 Echoes of Lordran, DS3 Bonfire Collection).</param>
/// <param name="ReaderCategory">The category the game's save reader reports for this id (DS3 covenants: Other; DS2 Echoes ammo 66M: Goods).</param>
/// <param name="Inferred">Not a standard row: an Echoes id the old catalog inferred from the id pattern (read only, recognition).</param>
/// <param name="MaxNum">How many of this item one character can hold in that game (the param's maxNum, column <c>max_num</c>),
/// or null when the standard gives none (an inferred Echoes id, a standard file from before the column).</param>
public sealed record StandardNative(Game Game, int? Id, string Name, string Kind, StandardDirection Direction, int Units, int Tier, bool IsMod, ItemCategory ReaderCategory, bool Inferred = false, int? MaxNum = null)
{
    /// <summary>The migrator may write this row (both, or a tier row), when it has an id.</summary>
    public bool Writable => Id != null && Direction is StandardDirection.Both or StandardDirection.Tier;
}

/// <summary>What the standard says about one standard item (all its rows).</summary>
public sealed record StandardInfo(
    string Category, StandardRule Rule, long? SoulValue, string Owner, string Confidence, string Balance, string Notes,
    IReadOnlyList<StandardNative> Natives, string? RuleOverride = null)
{
    public IEnumerable<StandardNative> In(Game game) => Natives.Where(n => n.Game == game);

    /// <summary>The row of <paramref name="id"/> in <paramref name="game"/>, or null.</summary>
    public StandardNative? Native(Game game, int id) => Natives.FirstOrDefault(n => n.Game == game && n.Id == id);

    /// <summary>Estus items: kept in each slot exactly as they are (the spells thread owns them).</summary>
    public bool IsEstus => Category == "estus";
}

/// <summary>Loads data/items/standard/item-standard.tsv.</summary>
public sealed class ItemStandard
{
    public const string RelativePath = "data/items/standard/item-standard.tsv";
    /// <summary>Hand overrides of a standard item's rule (data/items/standard-overrides.tsv, ours). Each one is a row we
    /// report to the standard's owner as wrong; the standard file itself is never edited here.</summary>
    public const string OverridesRelativePath = "data/items/standard-overrides.tsv";

    /// <summary>Required columns, found by header name (the column order may change).</summary>
    public static readonly string[] Columns =
        ["std_id", "std_name", "category", "rule", "game", "native_id", "native_name", "native_kind", "direction", "units", "balance", "notes", "confidence", "owner"];
    /// <summary>Optional columns: read when the header has them. <c>max_num</c> (added 2026-10-30) is the hold cap per native row.</summary>
    public static readonly string[] OptionalColumns = ["max_num"];

    /// <summary>The standard ids whose held counts are recorded on the master (information only; owner: spells thread).</summary>
    public const string EstusShard = "estus.shard", EstusBone = "estus.bone";

    public IReadOnlyList<StandardRow> Rows { get; }
    /// <summary>std_id -> (rule, why), from the overrides file.</summary>
    public IReadOnlyDictionary<string, (StandardRule Rule, string Why)> Overrides { get; }
    /// <summary>Rows that load but look wrong (reported, never fixed here).</summary>
    public IReadOnlyList<string> Warnings { get; }
    public string? SourcePath { get; }

    ItemStandard(List<StandardRow> rows, Dictionary<string, (StandardRule, string)> overrides, List<string> warnings, string? path)
    {
        Rows = rows;
        Overrides = overrides;
        Warnings = warnings;
        SourcePath = path;
    }

    public static ItemStandard Load(string path, string? overridesPath = null)
    {
        var rows = Parse(File.ReadAllLines(path));
        // GearPort's ring ports (data/items/ring-ports.tsv, beside the overrides): written rows of their standard item
        if (overridesPath != null && Path.Combine(Path.GetDirectoryName(Path.GetFullPath(overridesPath))!, RingPorts.FileName) is var ports && File.Exists(ports))
            rows = AddRingPorts(rows, RingPorts.Parse(File.ReadLines(ports)));
        // ... and its goods ports (data/items/goods-ports.tsv), the same way
        if (overridesPath != null && Path.Combine(Path.GetDirectoryName(Path.GetFullPath(overridesPath))!, GoodsPorts.FileName) is var gports && File.Exists(gports))
            rows = AddRingPorts(rows, RingPorts.Parse(File.ReadLines(gports)), GoodsPorts.FileName);
        var ov = overridesPath != null && File.Exists(overridesPath) ? ParseOverrides(File.ReadAllLines(overridesPath)) : [];
        var std = Create(rows, ov, path);
        // per-game "not ported, and why" marks (data/items/standard-marks.tsv, beside the overrides)
        if (overridesPath != null && Path.Combine(Path.GetDirectoryName(Path.GetFullPath(overridesPath))!, MarksFileName) is var marks && File.Exists(marks))
            std.Marks = ParseMarks(File.ReadLines(marks), std.Rows);
        return std;
    }

    public static ItemStandard Create(List<StandardRow> rows, Dictionary<string, (StandardRule, string)>? overrides = null, string? path = null)
    {
        overrides ??= [];
        var warnings = new List<string>();
        foreach (var g in rows.GroupBy(r => r.StdId))
        {
            var first = g.First();
            if (g.Any(r => r.Rule != first.Rule || r.Category != first.Category))
                throw new InvalidDataException($"item-standard.tsv line {g.First(r => r.Rule != first.Rule || r.Category != first.Category).Line}: '{first.StdId}' has rows with different rule or category");
            foreach (var gg in g.GroupBy(r => r.Game))
            {
                int both = gg.Count(r => r.Direction == StandardDirection.Both);
                bool written = first.Rule is StandardRule.Same or StandardRule.Merge or StandardRule.Value || (first.Rule == StandardRule.Owned && first.Category != "estus");
                if (both > 1 && written)
                    warnings.Add($"{first.StdId} {gg.Key}: {both} rows marked 'both' ({string.Join(", ", gg.Where(r => r.Direction == StandardDirection.Both).Select(r => $"{r.NativeId} {r.NativeName}"))}); the first is written");
                if (written && both == 0 && gg.Any(r => r.Direction == StandardDirection.In) && !gg.Any(r => r.Direction == StandardDirection.Tier))
                    warnings.Add($"{first.StdId} {gg.Key}: only read-only rows ({string.Join(", ", gg.Select(r => $"{r.NativeId} {r.NativeName}"))}); the item is read there but never written");
            }
            if (first.Rule == StandardRule.Value && SoulValueOf(first.StdId) == null)
                warnings.Add($"{first.StdId}: rule 'value' but the id carries no soul value (soul.N)");
        }
        foreach (var k in overrides.Keys.Where(k => rows.All(r => r.StdId != k)).ToList())
        {
            warnings.Add($"standard-overrides.tsv: '{k}' is not in the standard (ignored; remove the line)");
            overrides.Remove(k);
        }
        foreach (var (k, (rule, _)) in overrides.ToList())
            if (rows.First(r => r.StdId == k).Rule == rule)
                warnings.Add($"standard-overrides.tsv: '{k}' is already rule {StandardRuleToken(rule)} in the standard (the override changes nothing; remove the line)");
        return new ItemStandard(rows, overrides, warnings, path);
    }

    /// <summary>Adds each GearPort ring port as a written ("both") ring row of its standard item. A standard item that was
    /// rule native (one game only) becomes rule same: it now exists in more than one game.</summary>
    public static List<StandardRow> AddRingPorts(List<StandardRow> rows, IReadOnlyList<RingPort> ports, string fileName = RingPorts.FileName)
    {
        if (ports.Count == 0) return rows;
        var ported = ports.Select(p => p.StdId).ToHashSet();
        var result = rows.Select(r => ported.Contains(r.StdId) && r.Rule == StandardRule.Native ? r with { Rule = StandardRule.Same } : r).ToList();
        int line = -1;
        foreach (var p in ports)
        {
            var first = result.FirstOrDefault(r => r.StdId == p.StdId)
                ?? throw new InvalidDataException($"{fileName}: '{p.StdId}' is not in the item standard");
            // a ring the standard already writes at this id (the DS1 rings at their Echoes-scheme DS2 ids, now in the Collection
            // pack): the line only says the id is Collection content (catalog source mod-gearport, not mod-echoes). A read-only
            // ("in") row at that id stays read-only: the game already writes the item another way (DS2 Purple Moss Clump reads as Poison Moss).
            if (result.Any(r => r.StdId == p.StdId && r.Game == p.Game && r.NativeId == p.Id)) continue;
            if (result.Any(r => r.StdId == p.StdId && r.Game == p.Game && r.Direction == StandardDirection.Both))
                throw new InvalidDataException($"{fileName}: '{p.StdId}' already has a written {p.Game} row");
            result.Add(new StandardRow(p.StdId, first.StdName, first.Category, first.Rule, p.Game, p.Id, p.Name, first.NativeKind, StandardDirection.Both, 1,
                first.Balance, first.Notes, first.Confidence, first.Owner, line--, first.MaxNum));
        }
        return result;
    }

    public const string MarksFileName = "standard-marks.tsv";
    const string NoEffectPrefix = "no effect: ";

    /// <summary>std_id -> (game, why): games a standard item is deliberately not in, with the reason (Michael 2026-11-09:
    /// items that can't apply to a game may be marked instead of ported). Shown in the item's notes as "Not in DS1: why"; a
    /// why starting "no effect: " marks a game the item IS in whose engine can't do its effect ("No effect in DS2: why").</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<(Game Game, string Why)>> Marks { get; private set; } = new Dictionary<string, IReadOnlyList<(Game, string)>>();

    public static Dictionary<string, IReadOnlyList<(Game, string)>> ParseMarks(IEnumerable<string> lines, IReadOnlyList<StandardRow> rows)
    {
        var d = new Dictionary<string, List<(Game, string)>>();
        foreach (var l in lines)
        {
            if (l.Length == 0 || l[0] == '#' || l.StartsWith("std_id\t", StringComparison.Ordinal)) continue;
            var f = l.Split('\t');
            if (f.Length < 3) throw new InvalidDataException($"{MarksFileName}: expected std_id, game, why: {l}");
            var game = f[1] switch { "ds1" => Game.Dsr, "ds2" => Game.Ds2, "ds3" => Game.Ds3, _ => throw new InvalidDataException($"{MarksFileName}: unknown game '{f[1]}' (ds1, ds2 or ds3)") };
            if (!rows.Any(r => r.StdId == f[0])) throw new InvalidDataException($"{MarksFileName}: '{f[0]}' is not in the item standard");
            // "no effect: why" = the item is in that game but its effect is not (a ring the game's engine can't do)
            bool noEffect = f[2].StartsWith(NoEffectPrefix, StringComparison.OrdinalIgnoreCase);
            if (noEffect && !rows.Any(r => r.StdId == f[0] && r.Game == game && r.Direction is StandardDirection.Both or StandardDirection.Tier))
                throw new InvalidDataException($"{MarksFileName}: '{f[0]}' is not written in {f[1]}; mark it as not there instead of no effect");
            if (!noEffect && rows.Any(r => r.StdId == f[0] && r.Game == game && r.Direction is StandardDirection.Both or StandardDirection.Tier))
                throw new InvalidDataException($"{MarksFileName}: '{f[0]}' is written in {f[1]}; it cannot be marked as not there");
            (d.TryGetValue(f[0], out var list) ? list : d[f[0]] = []).Add((game, f[2]));
        }
        return d.ToDictionary(kv => kv.Key, kv => (IReadOnlyList<(Game, string)>)kv.Value);
    }

    /// <summary>A world item of one game (rule world: keys, story items, that game's online items) says why it stays there
    /// (Michael 2026-11-09: items that have to be game-specific are marked as that), e.g. "DS1 only: a key or story item of
    /// DS1's world".</summary>
    static string WorldOnlyNote(StandardRule rule, string category, IReadOnlyList<StandardNative> natives)
    {
        if (rule != StandardRule.World) return "";
        var games = natives.Where(n => n.Id != null).Select(n => n.Game).Distinct().ToList();
        if (games.Count != 1) return "";
        string g = GameLabel(games[0]);
        return category switch
        {
            "multiplayer" => $"; {g} only: an online item of {g}",
            "covenant" => $"; {g} only: a covenant item of {g}",
            _ => $"; {g} only: a key or story item of {g}'s world",
        };
    }

    public static string GameLabel(Game g) => g switch { Game.Dsr => "DS1", Game.Ds2 => "DS2", _ => "DS3" };

    static readonly Regex TierRx = new(@"\+(\d+)$", RegexOptions.CultureInvariant);

    /// <summary>The soul value of a "soul.N" standard id.</summary>
    public static long? SoulValueOf(string stdId) =>
        stdId.StartsWith("soul.", StringComparison.Ordinal) && long.TryParse(stdId[5..], NumberStyles.None, CultureInfo.InvariantCulture, out var v) ? v : null;

    public static List<StandardRow> Parse(IEnumerable<string> lines)
    {
        var rows = new List<StandardRow>();
        int[]? col = null;
        int lineNo = 0;
        var seen = new Dictionary<(Game, string, int), int>();
        foreach (var raw in lines)
        {
            lineNo++;
            if (raw.Length == 0 || raw[0] == '#') continue;
            var f = raw.Split('\t');
            if (col == null)
            {
                col = Columns.Concat(OptionalColumns).Select(c => Array.IndexOf(f, c)).ToArray();
                var missing = Columns.Where((c, i) => col[i] < 0).ToArray();
                if (missing.Length > 0) throw new InvalidDataException($"item-standard.tsv header lacks {string.Join(", ", missing)}");
                continue;
            }
            string Get(string name)
            {
                int at = Array.IndexOf(Columns, name);
                int i = at >= 0 ? col[at] : col[Columns.Length + Array.IndexOf(OptionalColumns, name)];
                return i >= 0 && i < f.Length ? f[i].Trim() : "";
            }
            try
            {
                var rule = Get("rule") switch
                {
                    "same" => StandardRule.Same, "merge" => StandardRule.Merge, "native" => StandardRule.Native,
                    "value" => StandardRule.Value, "world" => StandardRule.World, "owned" => StandardRule.Owned,
                    var s => throw new FormatException($"unknown rule '{s}'"),
                };
                var dir = ParseDirection(Get("direction"));
                var game = Get("game") switch
                {
                    "ds1" => Game.Dsr, "ds2" => Game.Ds2, "ds3" => Game.Ds3,
                    var s => throw new FormatException($"unknown game '{s}'"),
                };
                string kind = Get("native_kind");
                if (kind is not ("goods" or "ring" or "ammo" or "covenant")) throw new FormatException($"unknown native_kind '{kind}'");
                string idText = Get("native_id");
                int? id = idText.Length == 0 ? null : int.Parse(idText, NumberStyles.None, CultureInfo.InvariantCulture);
                if (id == null && dir != StandardDirection.NewRow) throw new FormatException("native_id is empty but direction is not new-row");
                int units = Get("units") is { Length: > 0 } u ? int.Parse(u, NumberStyles.None, CultureInfo.InvariantCulture) : 1;
                if (units < 1) throw new FormatException($"units {units} < 1");
                int? maxNum = Get("max_num") is { Length: > 0 } mx ? int.Parse(mx, NumberStyles.None, CultureInfo.InvariantCulture) : null;
                if (maxNum < 1) throw new FormatException($"max_num {maxNum} < 1");
                string stdId = Get("std_id");
                if (stdId.Length == 0) throw new FormatException("empty std_id");
                if (id is int nid)
                {
                    // The standard keys native items on (game, native_kind, native_id): DS1/DS3 goods and ring ids overlap.
                    if (seen.TryGetValue((game, kind, nid), out int other)) throw new FormatException($"{Get("game")} {kind} {nid} is also on line {other}");
                    seen[(game, kind, nid)] = lineNo;
                }
                rows.Add(new StandardRow(stdId, Get("std_name"), Get("category"), rule, game, id, Get("native_name"), kind, dir, units,
                    Get("balance"), Get("notes"), Get("confidence"), Get("owner"), lineNo, maxNum));
            }
            catch (Exception ex) when (ex is FormatException or OverflowException)
            {
                throw new InvalidDataException($"item-standard.tsv line {lineNo}: {ex.Message}", ex);
            }
        }
        if (col == null) throw new InvalidDataException("item-standard.tsv has no header");
        return rows;
    }

    static StandardDirection ParseDirection(string s) => s switch
    {
        "both" => StandardDirection.Both, "in" => StandardDirection.In, "tier" => StandardDirection.Tier, "new-row" => StandardDirection.NewRow,
        _ => throw new FormatException($"unknown direction '{s}'"),
    };

    public static StandardRule ParseRule(string s) => s switch
    {
        "same" => StandardRule.Same, "merge" => StandardRule.Merge, "native" => StandardRule.Native,
        "value" => StandardRule.Value, "world" => StandardRule.World, "owned" => StandardRule.Owned,
        _ => throw new FormatException($"unknown rule '{s}'"),
    };

    /// <summary>standard-overrides.tsv: <c>std_id</c>, <c>rule</c>, <c>why</c> (tab separated, # comments).</summary>
    public static Dictionary<string, (StandardRule, string)> ParseOverrides(IEnumerable<string> lines)
    {
        var d = new Dictionary<string, (StandardRule, string)>(StringComparer.Ordinal);
        bool header = true;
        int lineNo = 0;
        foreach (var raw in lines)
        {
            lineNo++;
            if (raw.Length == 0 || raw[0] == '#') continue;
            if (header) { header = false; continue; }
            var f = raw.Split('\t');
            if (f.Length < 2) throw new InvalidDataException($"standard-overrides.tsv line {lineNo}: expected std_id, rule, why");
            try { d[f[0].Trim()] = (ParseRule(f[1].Trim()), f.Length > 2 ? f[2].Trim() : ""); }
            catch (FormatException ex) { throw new InvalidDataException($"standard-overrides.tsv line {lineNo}: {ex.Message}", ex); }
        }
        return d;
    }

    // ------------------------------------------------------------------ catalog rows

    /// <summary>The category the save reader reports for a standard row (the writers take the same).</summary>
    public static ItemCategory ReaderCategory(Game game, string kind, int id) => game switch
    {
        Game.Ds2 => Ds2ItemNames.Categorize(id),
        Game.Ds3 when kind == "covenant" => ItemCategory.Other,
        _ => kind switch { "ring" or "covenant" => ItemCategory.Ring, "ammo" => ItemCategory.Ammo, _ => ItemCategory.Goods },
    };

    /// <summary>
    /// "Is this id a vanilla row?" from the readers' Smithbox row names (data/ref/rownames). The standard was built from
    /// DS2 Echoes of Lordran and DS3 Bonfire Collection params, so a row the vanilla names lack exists only with the mod.
    /// Observed: the 8 DS2 Echoes ammo rows 66000000-66120000 are the only such rows. When the row names are not found,
    /// every row counts as vanilla. DSR rows are never mod rows (see <see cref="ToCatalogItems"/>).
    /// </summary>
    public static Func<Game, ItemCategory, int, bool> VanillaFromRowNames(string? repoRoot = null)
    {
        string? Dir(string rel) => repoRoot == null ? null : Path.Combine(repoRoot, rel);
        var dsr = new Lazy<DsrItemNames>(() => new DsrItemNames(Dir(DsrItemNames.RelativeDir)));
        var ds2 = new Lazy<Ds2ItemNames>(() => new Ds2ItemNames(Dir(Ds2ItemNames.RelativeDir)));
        var ds3 = new Lazy<Ds3ItemNames>(() => new Ds3ItemNames(Dir(Ds3ItemNames.RowNamesRelativeDir)));
        return (game, cat, id) => game switch
        {
            Game.Dsr => !dsr.Value.Loaded || dsr.Value.HasRow(cat == ItemCategory.Other ? ItemCategory.Goods : cat, id),
            Game.Ds2 => !ds2.Value.Loaded || ds2.Value.Get(id) != null,
            _ => !ds3.Value.Loaded || cat switch
            {
                ItemCategory.Ammo => ds3.Value.IsVanillaWeaponRow(id),
                ItemCategory.Ring or ItemCategory.Other => ds3.Value.IsAccessoryRow(id),
                _ => ds3.Value.IsGoodsRow(id),
            },
        };
    }

    /// <summary>One catalog row per standard item. <paramref name="isVanilla"/> tells vanilla rows from mod-only rows
    /// (default: every row is vanilla).</summary>
    public List<CatalogItem> ToCatalogItems(Func<Game, ItemCategory, int, bool>? isVanilla = null)
    {
        var list = new List<CatalogItem>();
        foreach (var g in Rows.GroupBy(r => r.StdId))
        {
            var first = g.First();
            var rule = Overrides.TryGetValue(first.StdId, out var ov) ? ov.Rule : first.Rule;
            var natives = g.Select(r =>
            {
                var cat = r.NativeId is int id ? ReaderCategory(r.Game, r.NativeKind, id) : ItemCategory.Goods;
                int tier = r.Direction == StandardDirection.Both ? 0 : TierRx.Match(r.NativeName) is { Success: true } m ? int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : 0;
                // DSR rows are never mod rows: the standard's DSR rows come from Michael's patched DSR params, which are the DSR
                // he plays, and DSR has no mod id column (CatalogItem.ModFor). Observed: Estus Shard goods 2700 (added by his DSR
                // patch) is the one DSR row without a Smithbox row name; it is a normal DSR row.
                bool mod = r.Game != Game.Dsr && r.NativeId is int nid && isVanilla != null && !isVanilla(r.Game, cat, nid);
                return new StandardNative(r.Game, r.NativeId, r.NativeName, r.NativeKind, r.Direction, r.Units, tier, mod, cat, MaxNum: r.MaxNum);
            }).ToList();
            var info = new StandardInfo(first.Category, rule, rule == StandardRule.Value ? SoulValueOf(first.StdId) : null, first.Owner,
                first.Confidence, first.Balance, first.Notes, natives, Overrides.ContainsKey(first.StdId) ? $"{StandardRuleToken(first.Rule)} -> {StandardRuleToken(ov.Rule)}: {ov.Why}" : null);
            // Family: rings and covenant accessories are rings, ammo is ammo, everything else goods (DS3 covenant tokens are goods).
            var kinds = natives.Select(n => n.Kind).Distinct().ToList();
            var category = kinds.All(k => k is "ring" or "covenant") ? CatalogCategory.Ring : kinds.All(k => k == "ammo") ? CatalogCategory.Ammo : CatalogCategory.Goods;
            bool gameBound = rule == StandardRule.World || (rule == StandardRule.Owned && info.IsEstus);

            GameMapping Map(Game game, bool mod)
            {
                var rows = natives.Where(n => n.Game == game && n.Id != null && n.IsMod == mod).ToList();
                if (rows.Count == 0) return GameMapping.Empty;
                var primary = rows.FirstOrDefault(n => n.Direction == StandardDirection.Both) ?? rows.FirstOrDefault(n => n.Writable);
                var alt = rows.Where(n => n != primary).Select(n => n.Id!.Value).ToArray();
                var src = mod ? (game == Game.Ds2 ? (RingPorts.Get(Game.Ds2, primary?.Id ?? 0) != null || GoodsPorts.Get(Game.Ds2, primary?.Id ?? 0) != null ? MappingSource.ModGearPort : MappingSource.ModEchoes) : MappingSource.ModBonfire) : MappingSource.Standard;
                return new GameMapping(primary?.Id, primary != null ? src : MappingSource.None, alt, primary != null ? 0 : null, "");
            }

            list.Add(new CatalogItem
            {
                Key = first.StdId,
                Category = category,
                Subtype = first.Category,
                Scope = gameBound ? ItemScope.GameBound : ItemScope.Shared,
                Name = first.StdName,
                Dsr = Map(Game.Dsr, false),
                Ds2 = Map(Game.Ds2, false),
                Ds3 = Map(Game.Ds3, false),
                Ds2Mod = Map(Game.Ds2, true),
                Ds3Mod = Map(Game.Ds3, true),
                Notes = $"standard: {StandardRuleToken(rule)}{(first.Owner.Length > 0 ? $", owner {first.Owner}" : "")}"
                    + (Marks.TryGetValue(first.StdId, out var marks) ? string.Concat(marks.Select(m => m.Why.StartsWith(NoEffectPrefix, StringComparison.OrdinalIgnoreCase)
                        ? $"; No effect in {GameLabel(m.Game)}: {m.Why[NoEffectPrefix.Length..]}" : $"; Not in {GameLabel(m.Game)}: {m.Why}")) : "")
                    + WorldOnlyNote(rule, first.Category, natives),
                Standard = info,
            });
        }
        return list;
    }

    public static string StandardRuleToken(StandardRule r) => r switch
    {
        StandardRule.Same => "same", StandardRule.Merge => "merge", StandardRule.Native => "native",
        StandardRule.Value => "value", StandardRule.World => "world", _ => "owned",
    };
}
