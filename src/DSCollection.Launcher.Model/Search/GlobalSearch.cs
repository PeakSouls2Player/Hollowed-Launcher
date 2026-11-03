using System.Globalization;
using System.Text;
using DSCollection.Core.Model;

namespace DSCollection.Launcher.Model.Search;

/// <summary>What a search result is; it decides where choosing it goes.</summary>
public enum SearchKind { Page, Boss, Npc, Bonfire, Area, Spell, Weapon, Armor, Ring, Item, Pin }

/// <summary>
/// One thing the launcher can find: a name, its world (null for the launcher's own pages), a short line under it, and
/// the key that opens it (an area, a boss id, a page name, a pin id ... per kind). Aliases are other words that find it
/// ("stats" finds the Journey page).
/// </summary>
public sealed record SearchEntry(SearchKind Kind, string Title, Game? Game, string Detail, string Key, IReadOnlyList<string>? Aliases = null);

public sealed record SearchHit(SearchEntry Entry, double Score)
{
    /// <summary>Found only through a typo allowance.</summary>
    public bool Fuzzy { get; init; }
}

/// <summary>
/// The launcher-wide search: items, spells, bosses, NPCs, bonfires, areas, map pins and the launcher's pages of all three
/// worlds in one list. Instant (an in-memory word index), typo tolerant ("artorais" finds Artorias), and a game word
/// ("ds1", "ds2", "ds3", "sotfs") narrows to that world. Results rank whole-name and word-start matches first.
/// </summary>
public sealed class GlobalSearch
{
    sealed record Row(SearchEntry Entry, string Key, string[] Words, string[][] AliasWords);

    readonly List<Row> _rows = [];
    readonly HashSet<(SearchKind, Game?, string)> _seen = [];

    public int Count => _rows.Count;

    public GlobalSearch(IEnumerable<SearchEntry>? entries = null)
    {
        if (entries != null) foreach (var e in entries) Add(e);
    }

    /// <summary>Adds an entry; the same kind, world and name twice (an item's upgrade levels) is kept once.</summary>
    public void Add(SearchEntry e)
    {
        string key = Normalize(e.Title);
        if (key.Length == 0 || !_seen.Add((e.Kind, e.Game, key))) return;
        var aliases = (e.Aliases ?? []).Select(Normalize).Where(a => a.Length > 0).Select(a => a.Split(' ')).ToArray();
        _rows.Add(new Row(e, key, key.Split(' '), aliases));
    }

    public void AddRange(IEnumerable<SearchEntry> entries) { foreach (var e in entries) Add(e); }

    /// <summary>Lower case, accents and apostrophes dropped, other punctuation as spaces: "Havel's Ring" = "havels ring".</summary>
    public static string Normalize(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (char c in s.Normalize(NormalizationForm.FormD).ToLowerInvariant())
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
            if (c is '\'' or '’' or '`') continue;
            if (char.IsLetterOrDigit(c)) sb.Append(c);
            else if (sb.Length > 0 && sb[^1] != ' ') sb.Append(' ');
        }
        return sb.ToString().Trim();
    }

    public static Game? GameWord(string w) => w switch
    {
        "ds1" or "dsr" or "ptde" or "lordran" => Game.Dsr,
        "ds2" or "sotfs" or "drangleic" => Game.Ds2,
        "ds3" or "lothric" => Game.Ds3,
        _ => null,
    };

    static readonly HashSet<string> StopWords = ["of", "the", "a", "an", "and", "in", "to", "on", "for", "at"];

    /// <summary>
    /// The best matches for <paramref name="query"/>, at most <paramref name="limit"/>. <paramref name="kinds"/> keeps only
    /// those kinds (null = all); <paramref name="game"/> only that world (pages stay, they belong to every world).
    /// </summary>
    public IReadOnlyList<SearchHit> Find(string query, int limit = 40, IReadOnlySet<SearchKind>? kinds = null, Game? game = null)
    {
        var words = Normalize(query).Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        foreach (var w in words.ToList())
            if (GameWord(w) is { } g && words.Count > 1) { game ??= g; words.Remove(w); }
        if (words.Count > 1) words.RemoveAll(w => StopWords.Contains(w));
        if (words.Count == 0) return [];
        string phrase = string.Join(' ', words);

        var hits = new List<SearchHit>();
        foreach (var row in _rows)
        {
            if (kinds != null && !kinds.Contains(row.Entry.Kind)) continue;
            if (game != null && row.Entry.Game != null && row.Entry.Game != game) continue;
            var (score, fuzzy) = Score(row.Key, row.Words, phrase, words);
            foreach (var alias in row.AliasWords)
            {
                var (a, af) = Score(string.Join(' ', alias), alias, phrase, words);
                if (a * 0.9 > score) (score, fuzzy) = (a * 0.9, af);
            }
            if (score <= 0) continue;
            score += KindBonus(row.Entry.Kind);
            hits.Add(new SearchHit(row.Entry, score) { Fuzzy = fuzzy });
        }
        // Typo matches only when nothing matches as written: "soul" should not bring "Sol" while Soul Arrow is there.
        if (hits.Any(h => !h.Fuzzy)) hits.RemoveAll(h => h.Fuzzy);
        return hits.OrderByDescending(h => h.Score).ThenBy(h => h.Entry.Title.Length).ThenBy(h => h.Entry.Title, StringComparer.OrdinalIgnoreCase)
            .Take(limit).ToList();
    }

    /// <summary>
    /// How well a name matches: every query word must find a name word (whole word 3, start of a word 2, inside one 1,
    /// one or two typos 0.8), plus bonuses for the whole name, its start, and few words left unmatched.
    /// </summary>
    static (double Score, bool Fuzzy) Score(string key, string[] keyWords, string phrase, List<string> words)
    {
        double total = 0;
        bool fuzzy = false;
        var used = new bool[keyWords.Length];
        foreach (var w in words)
        {
            double best = 0;
            int bestAt = -1;
            for (int i = 0; i < keyWords.Length; i++)
            {
                var k = keyWords[i];
                double s = k == w ? 3 : k.StartsWith(w, StringComparison.Ordinal) ? 2 : w.Length >= 3 && k.Contains(w, StringComparison.Ordinal) ? 1
                    : Typo(w, k) ? 0.8 : 0;
                if (used[i]) s *= 0.5; // two query words on one name word count less
                if (s > best) { best = s; bestAt = i; }
            }
            if (best == 0) return (0, false);
            if (best == 0.8 || best == 0.4) fuzzy = true;
            used[bestAt] = true;
            total += best;
        }
        if (key == phrase) total += 6;
        else if (key.StartsWith(phrase, StringComparison.Ordinal)) total += 3;
        else if (key.Contains(phrase, StringComparison.Ordinal)) total += 1.5;
        int unmatched = keyWords.Count(k => !StopWords.Contains(k)) - used.Count(u => u);
        return (total - 0.15 * Math.Max(0, unmatched), fuzzy);
    }

    /// <summary>
    /// A typo of the whole word ("artorais", "seigward"), or of its start once five letters are typed ("drangl" for
    /// "drangleic" with one letter wrong).
    /// </summary>
    static bool Typo(string w, string k)
    {
        int cap = Allowed(w);
        if (cap == 0) return false;
        if (Distance(w, k, cap) <= cap) return true;
        return w.Length >= 5 && k.Length > w.Length && Distance(w, k[..w.Length], 1) <= 1;
    }

    /// <summary>Ties go to the things people look up most: lords, people and places before the long item lists.</summary>
    static double KindBonus(SearchKind kind) => kind switch
    {
        SearchKind.Page => 0.5,
        SearchKind.Boss => 0.4,
        SearchKind.Npc => 0.3,
        SearchKind.Pin => 0.3,
        SearchKind.Area => 0.25,
        SearchKind.Bonfire => 0.2,
        SearchKind.Spell => 0.1,
        _ => 0,
    };

    static int Allowed(string w) => w.Length >= 8 ? 2 : w.Length >= 4 ? 1 : 0;

    /// <summary>Edits (insert, delete, change, swap two letters) between two words, stopping once past <paramref name="cap"/>.</summary>
    public static int Distance(string a, string b, int cap)
    {
        if (Math.Abs(a.Length - b.Length) > cap) return cap + 1;
        var prev2 = new int[b.Length + 1];
        var prev = new int[b.Length + 1];
        var cur = new int[b.Length + 1];
        for (int j = 0; j <= b.Length; j++) prev[j] = j;
        for (int i = 1; i <= a.Length; i++)
        {
            cur[0] = i;
            int rowMin = cur[0];
            for (int j = 1; j <= b.Length; j++)
            {
                int cost = a[i - 1] == b[j - 1] ? 0 : 1;
                int v = Math.Min(Math.Min(prev[j] + 1, cur[j - 1] + 1), prev[j - 1] + cost);
                if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1]) v = Math.Min(v, prev2[j - 2] + 1);
                cur[j] = v;
                rowMin = Math.Min(rowMin, v);
            }
            if (rowMin > cap) return cap + 1;
            (prev2, prev, cur) = (prev, cur, prev2);
        }
        return prev[b.Length];
    }

    /// <summary>The kind's name in the result list and its filter chip.</summary>
    public static string KindName(SearchKind kind) => kind switch
    {
        SearchKind.Page => "Launcher",
        SearchKind.Boss => "Lord",
        SearchKind.Npc => "NPC",
        SearchKind.Bonfire => "Bonfire",
        SearchKind.Area => "Area",
        SearchKind.Spell => "Spell",
        SearchKind.Weapon => "Weapon",
        SearchKind.Armor => "Armor",
        SearchKind.Ring => "Ring",
        SearchKind.Pin => "Map pin",
        _ => "Item",
    };
}
