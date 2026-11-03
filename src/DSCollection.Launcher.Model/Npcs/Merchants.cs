using DSCollection.Core.Model;

namespace DSCollection.Launcher.Model.Npcs;

/// <summary>One line of a merchant's stock (data/npcs/shops-&lt;game&gt;.tsv). Names are not here: the game text has them.</summary>
/// <param name="Price">Souls; 0 is free.</param>
/// <param name="CostItem">A trade's other cost (a boss soul, a goods id), or null.</param>
/// <param name="Stock">How many before it sells out; -1 is unlimited.</param>
/// <param name="Unlock">When it goes on sale, in our own words; empty when it is there from the start.</param>
/// <param name="Bosses">data/bosses ids that must be felled first.</param>
public sealed record ShopLine(int Row, ItemCategory Category, int Item, int Price, int? CostItem, int CostCount, int Stock, string Unlock,
    IReadOnlyList<string> Bosses)
{
    /// <summary>What kind of thing it is (data/npcs/ware-kinds.tsv), for the page's filters.</summary>
    public WareKind Kind { get; init; } = WareKind.Tool;

    /// <summary>A trade (a boss soul and souls) rather than a plain sale.</summary>
    public bool Trade => CostItem != null;
    public bool Unlimited => Stock < 0;
}

/// <summary>A merchant from data/npcs/merchants.tsv and their stock, in the game's own row order; or an NPC who only serves.</summary>
/// <param name="Model">A data/codex/models.tsv title, "chr cXXXX", "human &lt;id&gt;", or "" for none.</param>
public sealed record Merchant(Game Game, string Id, string Name, string Model, string Where, string Note, IReadOnlyList<ShopLine> Stock)
{
    /// <summary>What they do besides selling (data/npcs/services.tsv), in the file's order.</summary>
    public IReadOnlyList<NpcService> Services { get; init; } = [];

    /// <summary>Their stock in each goods group, with spells counted by school.</summary>
    public IEnumerable<GoodsGroup> Groups => Stock.SelectMany(MerchantFilter.GroupsOf).Distinct();

    /// <summary>The shop's tiers in the order a shop shows them: what is there at once, the trades, then each unlock in turn.</summary>
    public IEnumerable<(string Title, IReadOnlyList<ShopLine> Lines)> Tiers()
    {
        var always = Stock.Where(l => !l.Trade && l.Unlock.Length == 0).ToList();
        if (always.Count > 0) yield return ("", always);
        var trades = Stock.Where(l => l.Trade).ToList();
        if (trades.Count > 0) yield return (TradeTitle, trades);
        foreach (var group in Stock.Where(l => !l.Trade && l.Unlock.Length > 0).GroupBy(l => l.Unlock))
            yield return (group.Key, group.ToList());
    }

    /// <summary>Ludleth transposes souls; Straid and Ornifex trade for them.</summary>
    string TradeTitle => Id == "ludleth" ? "Soul transposition" : "Boss soul trades";
}

/// <summary>Where a merchant is first met, split for the page's list: the area header, the rest of the place, where they go next.</summary>
/// <param name="Order">The area's place in the game's order of play (data/npcs/areas.tsv); unlisted areas sort last.</param>
/// <param name="Detail">The rest of the place ("Below the church"), capitalised; empty when there is none.</param>
/// <param name="MovesTo">Where they move on to ("Firelink Shrine"); empty when they stay.</param>
public sealed record MerchantPlace(string Area, int Order, string Detail, string MovesTo);

/// <summary>
/// The merchants of each world and what they sell: data/npcs/merchants.tsv for who and where, shops-&lt;game&gt;.tsv for
/// their stock (the game's ShopLineupParam: item ids, prices, stock, trades) with unlock lines in our own words. Item
/// names and icons come from the player's games at run time, never from these files.
/// </summary>
public static class Merchants
{
    static readonly Dictionary<Game, IReadOnlyList<Merchant>> Cache = new();
    static readonly object Gate = new();

    public static IReadOnlyList<Merchant> For(Game game)
    {
        lock (Gate)
        {
            if (Cache.TryGetValue(game, out var list)) return list;
            return Cache[game] = Load(game, DataFiles.FindUp(Path.Combine("data", "npcs", "merchants.tsv")),
                DataFiles.FindUp(Path.Combine("data", "npcs", $"shops-{Key(game)}.tsv")),
                DataFiles.FindUp(Path.Combine("data", "npcs", "ware-kinds.tsv")),
                DataFiles.FindUp(Path.Combine("data", "npcs", "services.tsv")));
        }
    }

    static readonly Dictionary<Game, IReadOnlyList<string>> AreaCache = new();

    /// <summary>The game's areas in order of play (data/npcs/areas.tsv).</summary>
    public static IReadOnlyList<string> Areas(Game game)
    {
        lock (Gate)
        {
            if (AreaCache.TryGetValue(game, out var list)) return list;
            var path = DataFiles.FindUp(Path.Combine("data", "npcs", "areas.tsv"));
            return AreaCache[game] = path == null ? [] : Rows(path, "game").Where(f => f.Length >= 2 && f[0] == Key(game)).Select(f => f[1].Trim()).ToList();
        }
    }

    public static MerchantPlace PlaceOf(Merchant m) => Place(m.Where, Areas(m.Game));

    /// <summary>
    /// Splits a merchants.tsv "where" ("Lower Undead Burg, then Firelink Shrine") into its area (the longest listed one
    /// it starts with, a leading "The" ignored), the rest of the place and where they move on to.
    /// </summary>
    public static MerchantPlace Place(string where, IReadOnlyList<string> areas)
    {
        static string Bare(string s) => s.StartsWith("The ", StringComparison.OrdinalIgnoreCase) ? s[4..] : s;
        string w = Bare(where.Trim());
        string area = "", rest;
        int order = int.MaxValue;
        for (int i = 0; i < areas.Count; i++)
        {
            string a = Bare(areas[i]);
            if (a.Length <= Bare(area).Length || !w.StartsWith(a, StringComparison.OrdinalIgnoreCase)) continue;
            if (w.Length > a.Length && w[a.Length] is not (',' or ' ')) continue;
            area = areas[i];
            order = i;
        }
        if (area.Length > 0) rest = w[Bare(area).Length..];
        else
        {
            int comma = where.IndexOf(',');
            area = comma < 0 ? where.Trim() : where[..comma].Trim();
            rest = comma < 0 ? "" : where[comma..];
        }
        rest = rest.TrimStart(',', ' ').Trim();
        string moves = "";
        int then = rest.StartsWith("then ", StringComparison.OrdinalIgnoreCase) ? 0 : rest.IndexOf(", then ", StringComparison.OrdinalIgnoreCase);
        if (then >= 0)
        {
            moves = rest[(then == 0 ? 5 : then + 7)..].Trim();
            rest = then == 0 ? "" : rest[..then].Trim();
        }
        if (rest.Length > 0) rest = char.ToUpperInvariant(rest[0]) + rest[1..];
        return new MerchantPlace(area, order, rest, moves);
    }

    public static string Key(Game game) => game switch { Game.Dsr => "dsr", Game.Ds2 => "ds2", _ => "ds3" };

    /// <summary>Reads the tables; an NPC with nothing to sell and no service is left out.</summary>
    public static IReadOnlyList<Merchant> Load(Game game, string? merchantsPath, string? shopsPath, string? kindsPath = null, string? servicesPath = null)
    {
        if (merchantsPath == null || shopsPath == null) return [];
        string key = Key(game);
        var kinds = new Dictionary<(string, int), WareKind>();
        if (kindsPath != null)
            foreach (var f in Rows(kindsPath, "game"))
                if (f.Length >= 4 && f[0] == key && int.TryParse(f[2], out int id) && KindOf(f[3]) is { } kind) kinds[(f[1], id)] = kind;
        var services = new Dictionary<string, List<NpcService>>();
        if (servicesPath != null)
            foreach (var f in Rows(servicesPath, "game"))
            {
                if (f.Length < 4 || f[0] != key || ServiceOf(f[2]) is not { } kind) continue;
                string At(int i) => i < f.Length ? f[i].Trim() : "";  // trailing empty columns may be trimmed away
                if (!services.TryGetValue(f[1], out var list)) services[f[1]] = list = [];
                list.Add(new NpcService(kind, f[3], At(4), At(5), At(6), At(7), At(8).Split(' ', StringSplitOptions.RemoveEmptyEntries),
                    At(9).Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToList()));
            }
        var stock = new Dictionary<string, List<ShopLine>>();
        foreach (var f in Rows(shopsPath, "merchant"))
        {
            if (f.Length < 9 || !int.TryParse(f[1], out int row) || !int.TryParse(f[3], out int item)) continue;
            int.TryParse(f[4], out int price);
            int? cost = int.TryParse(f[5], out int c) && c > 0 ? c : null;
            int.TryParse(f[6], out int costCount);
            int units = int.TryParse(f[7], out int s) ? s : -1;
            var bosses = f.Length > 9 ? f[9].Split(' ', StringSplitOptions.RemoveEmptyEntries) : [];
            if (!stock.TryGetValue(f[0], out var lines)) stock[f[0]] = lines = [];
            lines.Add(new ShopLine(row, CategoryOf(f[2]), item, price, cost, cost == null ? 0 : Math.Max(1, costCount), units, f[8].Trim(), bosses)
            {
                Kind = kinds.TryGetValue((f[2], item), out var kind) ? kind : DefaultKind(f[2]),
            });
        }
        var merchants = new List<Merchant>();
        foreach (var f in Rows(merchantsPath, "game"))
        {
            if (f.Length < 5 || f[0] != key) continue;
            var lines = stock.GetValueOrDefault(f[1]) ?? [];
            var serves = services.GetValueOrDefault(f[1]) ?? [];
            if (lines.Count == 0 && serves.Count == 0) continue;
            merchants.Add(new Merchant(game, f[1], f[2], f[3] == "-" ? "" : f[3], f[4], f.Length > 5 ? f[5] : "", lines) { Services = serves });
        }
        return merchants;
    }

    public static ItemCategory CategoryOf(string name) => name switch
    {
        "weapon" => ItemCategory.Weapon,
        "ammo" => ItemCategory.Ammo,
        "armor" => ItemCategory.Armor,
        "ring" => ItemCategory.Ring,
        "spell" => ItemCategory.Spell,
        "goods" => ItemCategory.Goods,
        _ => ItemCategory.Other,
    };

    public static WareKind? KindOf(string name) => Enum.TryParse<WareKind>(name, ignoreCase: true, out var kind) ? kind : null;

    /// <summary>For a ware ware-kinds.tsv does not list yet: its game-text category's nearest kind.</summary>
    static WareKind DefaultKind(string category) => category switch
    {
        "weapon" => WareKind.Weapon,
        "ammo" => WareKind.Ammo,
        "armor" => WareKind.Armor,
        "ring" => WareKind.Ring,
        "spell" => WareKind.Sorcery,
        _ => WareKind.Tool,
    };

    public static ServiceKind? ServiceOf(string name) => Enum.TryParse<ServiceKind>(name, ignoreCase: true, out var kind) ? kind : null;

    static IEnumerable<string[]> Rows(string path, string header) =>
        File.ReadLines(path).Where(l => l.Length > 0 && !l.StartsWith('#') && !l.StartsWith(header + "\t")).Select(l => l.Split('\t'));
}
