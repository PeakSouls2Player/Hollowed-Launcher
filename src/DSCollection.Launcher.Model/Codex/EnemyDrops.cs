using System.Globalization;
using System.Text.RegularExpressions;
using DSCollection.Core.Model;

namespace DSCollection.Launcher.Model.Codex;

/// <summary>
/// One thing an enemy can drop (data/codex/drops-&lt;game&gt;.tsv) and its vanilla chance per kill, before item discovery.
/// </summary>
/// <param name="Category">Weapon, Armor, Ring or Goods; null for DS2, whose item ids say what they are.</param>
/// <param name="Chance">Percent per kill; 100 is guaranteed.</param>
/// <param name="ChanceMax">The highest chance where placed enemies differ (equal to <see cref="Chance"/> when they don't).</param>
/// <param name="Carriers">How many of this enemy's placements can drop it, out of <paramref name="Placed"/>.</param>
/// <param name="Areas">Where those are, when not every area's do; empty otherwise.</param>
/// <param name="Once">A one-time drop (the game remembers it was given).</param>
public sealed record EnemyDrop(ItemCategory? Category, int Item, int Count, double Chance, double ChanceMax, int Carriers, int Placed,
    string Areas, bool Once)
{
    public bool Guaranteed => Chance >= 100;
    /// <summary>Only some of the enemy's placements drop it (the ones that carry that weapon, or in some areas).</summary>
    public bool Some => Carriers < Placed;

    /// <summary>"5%", "0.5%", "1–1.5%", "100%".</summary>
    public string ChanceText => Math.Abs(ChanceMax - Chance) < 0.001 ? $"{Format(Chance)}%" : $"{Format(Chance)}–{Format(ChanceMax)}%";

    static string Format(double p) => p >= 10 || p == Math.Floor(p) ? p.ToString("0.#", CultureInfo.InvariantCulture) : p.ToString("0.##", CultureInfo.InvariantCulture);
}

/// <summary>
/// What each enemy drops in each game: data/codex/drops-&lt;game&gt;.tsv, from the games' own params (DSR/DS3 NpcParam
/// and ItemLotParam over the placed enemies of every map, DS2 generator params, EnemyParam and ItemLotParam2_Chr),
/// written by tools/EnemyDrops. Keyed by Codex page title (without its game suffix). Item names and icons come from
/// the player's own games at run time, never from these files.
/// </summary>
public static class EnemyDrops
{
    static readonly Dictionary<Game, IReadOnlyDictionary<string, IReadOnlyList<EnemyDrop>>> Cache = new();
    static readonly object Gate = new();

    /// <summary>The drops for a Codex page in <paramref name="game"/>, most widely carried first; empty when none are known.</summary>
    public static IReadOnlyList<EnemyDrop> For(Game game, string title)
    {
        IReadOnlyDictionary<string, IReadOnlyList<EnemyDrop>> table;
        lock (Gate)
        {
            if (!Cache.TryGetValue(game, out table!))
                Cache[game] = table = Load(DataFiles.FindUp(Path.Combine("data", "codex", $"drops-{Key(game)}.tsv")));
        }
        return table.GetValueOrDefault(Normalize(title)) ?? [];
    }

    public static string Key(Game game) => game switch { Game.Dsr => "dsr", Game.Ds2 => "ds2", _ => "ds3" };

    /// <summary>A title as the table keys it: lower case, the game suffix ("(Dark Souls III)") and punctuation gone.</summary>
    public static string Normalize(string title)
    {
        string t = Regex.Replace(title, @"\s*\((Dark Souls( II| III| Remastered)?|DS[123R]?|SotFS)\)\s*$", "", RegexOptions.IgnoreCase);
        t = t.Replace("'", "").Replace("’", "").ToLowerInvariant();
        return Regex.Replace(t, @"[^a-z0-9]+", " ").Trim();
    }

    public static IReadOnlyDictionary<string, IReadOnlyList<EnemyDrop>> Load(string? path)
    {
        var table = new Dictionary<string, List<EnemyDrop>>();
        if (path == null || !File.Exists(path)) return new Dictionary<string, IReadOnlyList<EnemyDrop>>();
        var inv = CultureInfo.InvariantCulture;
        foreach (var line in File.ReadLines(path))
        {
            if (line.Length == 0 || line.StartsWith('#') || line.StartsWith("title\t")) continue;
            var f = line.Split('\t');
            if (f.Length < 7 || !int.TryParse(f[2], out int item)) continue;
            int.TryParse(f[3], out int count);
            if (!double.TryParse(f[4], NumberStyles.Float, inv, out double chance)) continue;
            double max = double.TryParse(f[5], NumberStyles.Float, inv, out double m) ? m : chance;
            int carriers = 1, placed = 1;
            if (f[6].Split('/') is [var a, var b]) { int.TryParse(a, out carriers); int.TryParse(b, out placed); }
            ItemCategory? category = f[1] switch
            {
                "weapon" => ItemCategory.Weapon,
                "armor" => ItemCategory.Armor,
                "ring" => ItemCategory.Ring,
                "goods" => ItemCategory.Goods,
                _ => null,
            };
            string key = Normalize(f[0]);
            if (!table.TryGetValue(key, out var list)) table[key] = list = [];
            list.Add(new EnemyDrop(category, item, Math.Max(1, count), chance, Math.Max(chance, max), carriers, Math.Max(carriers, placed),
                f.Length > 7 ? f[7].Trim() : "", f.Length > 8 && f[8].Trim() == "once"));
        }
        return table.ToDictionary(kv => kv.Key, kv => (IReadOnlyList<EnemyDrop>)kv.Value);
    }
}
