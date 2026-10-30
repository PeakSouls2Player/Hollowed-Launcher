using DSCollection.Core.Common;
using DSCollection.Core.Model;

namespace DSCollection.Core.Covenants;

/// <summary>
/// An item as the covenant tables name it: <c>family:id</c> with family weapon, armor, ring or goods, matched against the
/// save reader's inventory. Spells count as goods (DSR and DS3 keep them in the goods ids), DS3 covenant items (read as
/// <see cref="ItemCategory.Other"/>) as rings.
/// </summary>
public readonly record struct CovenantItem(string Family, int Id)
{
    public bool Matches(InventoryItem item) => item.Id == Id && Family == FamilyOf(item.Category);

    public static string FamilyOf(ItemCategory c) => c switch
    {
        ItemCategory.Weapon => "weapon",
        ItemCategory.Armor => "armor",
        ItemCategory.Ring or ItemCategory.Other => "ring",
        _ => "goods",
    };

    public static CovenantItem? Parse(string text)
    {
        int colon = text.IndexOf(':');
        if (colon <= 0 || !int.TryParse(text.AsSpan(colon + 1), out int id)) return null;
        string family = text[..colon].Trim().ToLowerInvariant();
        return family is "weapon" or "armor" or "ring" or "goods" ? new CovenantItem(family, id) : null;
    }

    public override string ToString() => $"{Family}:{Id}";
}

/// <summary>One rank of a covenant: what reaching it takes and gives. Rank 0 is what joining gives.</summary>
/// <param name="Required">Offerings (or victories) in all to reach the rank; null for rank 0.</param>
/// <param name="RewardItems">Items whose presence in the inventory shows the reward is held.</param>
/// <param name="Exclusive">Only the covenant gives the reward items, so holding one shows the rank was reached.</param>
/// <param name="Codex">The Codex (wiki copy) page of the reward, when it has one.</param>
public sealed record CovenantRank(int Rank, int? Required, string Reward, IReadOnlyList<CovenantItem> RewardItems, bool Exclusive,
    string? Codex, string Note);

/// <summary>One covenant of one game, from data/covenants/&lt;game&gt;.tsv.</summary>
/// <param name="Id">The value the game's save stores for it (<see cref="CovenantSave"/>).</param>
/// <param name="Offering">What is offered to rank up ("Sunlight Medal", "Victories"); null when it has no ranks.</param>
/// <param name="Source">Wiki page@revision the ranks were taken from (CC BY-SA, credited in the table header).</param>
public sealed record CovenantDef(Game Game, int Id, string Name, string? Offering, IReadOnlyList<CovenantItem> OfferingItems,
    IReadOnlyList<CovenantRank> Ranks, string Source)
{
    public int MaxRank => Ranks.Count == 0 ? 0 : Ranks.Max(r => r.Rank);
}

/// <summary>
/// The covenants of one game and their rank rewards (data/covenants/dsr|ds2|ds3.tsv). Each game has its own: nothing here
/// maps a covenant of one game onto another.
/// </summary>
public sealed class CovenantTable
{
    public Game Game { get; }
    public IReadOnlyList<CovenantDef> Covenants { get; }
    /// <summary>Rows that could not be read (wrong column count, bad numbers); empty for the shipped tables.</summary>
    public IReadOnlyList<string> Problems { get; }

    CovenantTable(Game game, IReadOnlyList<CovenantDef> covenants, IReadOnlyList<string> problems)
    {
        Game = game; Covenants = covenants; Problems = problems;
    }

    public CovenantDef? Find(int id) => Covenants.FirstOrDefault(c => c.Id == id);

    public static string FileName(Game game) => game switch { Game.Dsr => "dsr.tsv", Game.Ds2 => "ds2.tsv", _ => "ds3.tsv" };

    static readonly Dictionary<Game, CovenantTable> Cache = new();

    /// <summary>The shipped table of <paramref name="game"/>, found above the program or working directory; empty if missing.</summary>
    public static CovenantTable Load(Game game)
    {
        lock (Cache)
        {
            if (Cache.TryGetValue(game, out var t)) return t;
            string? path = RepoPaths.FindUp(Path.Combine("data", "covenants", FileName(game)), RepoPaths.Kind.File);
            t = path == null ? new CovenantTable(game, [], [$"data/covenants/{FileName(game)} not found"]) : Parse(game, File.ReadAllLines(path));
            return Cache[game] = t;
        }
    }

    static readonly string[] Columns =
        ["covenant_id", "covenant", "rank", "required", "offering", "offering_items", "reward", "reward_items", "exclusive", "codex", "note", "source"];

    /// <summary>Reads a table's lines: '#' comments, a header naming <see cref="Columns"/>, then one row per (covenant, rank).</summary>
    public static CovenantTable Parse(Game game, IEnumerable<string> lines)
    {
        var problems = new List<string>();
        var rows = new List<(int Id, string Name, string Offering, string OfferingItems, CovenantRank Rank, string Source)>();
        string[]? header = null;
        int n = 0;
        foreach (var line in lines)
        {
            n++;
            if (line.Length == 0 || line.StartsWith('#')) continue;
            var f = line.Split('\t');
            if (header == null)
            {
                header = f;
                foreach (var col in Columns)
                    if (Array.IndexOf(header, col) < 0) problems.Add($"header has no column {col}");
                if (problems.Count > 0) break;
                continue;
            }
            string Get(string col) { int i = Array.IndexOf(header, col); return i < f.Length ? f[i].Trim() : ""; }
            if (!int.TryParse(Get("covenant_id"), out int id) || !int.TryParse(Get("rank"), out int rank))
            {
                problems.Add($"line {n}: covenant_id and rank must be numbers");
                continue;
            }
            int? required = int.TryParse(Get("required"), out int req) ? req : null;
            var rewardItems = Items(Get("reward_items"), n, problems);
            string codex = Get("codex");
            rows.Add((id, Get("covenant"), Get("offering"), Get("offering_items"),
                new CovenantRank(rank, required, Get("reward"), rewardItems, Get("exclusive") == "yes", codex.Length == 0 ? null : codex, Get("note")),
                Get("source")));
        }
        var defs = rows.GroupBy(r => r.Id).Select(g =>
        {
            var first = g.First();
            if (g.Select(r => r.Name).Distinct().Count() > 1) problems.Add($"covenant {g.Key} has more than one name");
            var ranks = g.Select(r => r.Rank).OrderBy(r => r.Rank).ToList();
            for (int i = 1; i < ranks.Count; i++)
                if (ranks[i].Required is int a && ranks[i - 1].Required is int b && a < b) problems.Add($"{first.Name}: rank {ranks[i].Rank} needs fewer offerings than rank {ranks[i - 1].Rank}");
            return new CovenantDef(game, g.Key, first.Name, first.Offering.Length == 0 ? null : first.Offering,
                Items(first.OfferingItems, 0, problems), ranks, first.Source);
        }).ToList();
        return new CovenantTable(game, defs, problems);
    }

    static List<CovenantItem> Items(string text, int line, List<string> problems)
    {
        var list = new List<CovenantItem>();
        foreach (var part in text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (CovenantItem.Parse(part) is { } item) list.Add(item);
            else problems.Add($"line {line}: \"{part}\" is not family:id");
        }
        return list;
    }
}
