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
    /// <summary>A trade (a boss soul and souls) rather than a plain sale.</summary>
    public bool Trade => CostItem != null;
    public bool Unlimited => Stock < 0;
}

/// <summary>A merchant from data/npcs/merchants.tsv and their stock, in the game's own row order.</summary>
/// <param name="Model">A data/codex/models.tsv title, "chr cXXXX", "human &lt;id&gt;", or "" for none.</param>
public sealed record Merchant(Game Game, string Id, string Name, string Model, string Where, string Note, IReadOnlyList<ShopLine> Stock)
{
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
                DataFiles.FindUp(Path.Combine("data", "npcs", $"shops-{Key(game)}.tsv")));
        }
    }

    public static string Key(Game game) => game switch { Game.Dsr => "dsr", Game.Ds2 => "ds2", _ => "ds3" };

    /// <summary>Reads the two tables; a merchant with nothing listed is left out.</summary>
    public static IReadOnlyList<Merchant> Load(Game game, string? merchantsPath, string? shopsPath)
    {
        if (merchantsPath == null || shopsPath == null) return [];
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
            lines.Add(new ShopLine(row, CategoryOf(f[2]), item, price, cost, cost == null ? 0 : Math.Max(1, costCount), units, f[8].Trim(), bosses));
        }
        string key = Key(game);
        var merchants = new List<Merchant>();
        foreach (var f in Rows(merchantsPath, "game"))
        {
            if (f.Length < 5 || f[0] != key || !stock.TryGetValue(f[1], out var lines) || lines.Count == 0) continue;
            merchants.Add(new Merchant(game, f[1], f[2], f[3] == "-" ? "" : f[3], f[4], f.Length > 5 ? f[5] : "", lines));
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

    static IEnumerable<string[]> Rows(string path, string header) =>
        File.ReadLines(path).Where(l => l.Length > 0 && !l.StartsWith('#') && !l.StartsWith(header + "\t")).Select(l => l.Split('\t'));
}
