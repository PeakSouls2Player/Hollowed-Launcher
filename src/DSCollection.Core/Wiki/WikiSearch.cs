using System.Text;
using DSCollection.Core.Model;

namespace DSCollection.Core.Wiki;

/// <summary>
/// The Codex's search: titles and their redirects (old names, nicknames) matched by whole name, by the start of each
/// word, and with a typo or two ("lothirc knigt" finds Lothric Knight), then page text. "ds1", "ds2" or "ds3" in the
/// query picks the game. One page per name and game when both wikis have it.
/// </summary>
sealed class WikiSearch
{
    sealed record Entry(WikiPage Page, string Key, string[] Words, bool Alias);

    readonly List<Entry> _entries = [];

    public WikiSearch(IEnumerable<WikiPage> pages, IEnumerable<(string From, WikiPage To)> aliases)
    {
        foreach (var p in pages) Add(p, WikiClassifier.BaseTitle(p.Title), alias: false);
        foreach (var (from, to) in aliases) Add(to, WikiClassifier.BaseTitle(from), alias: true);
    }

    void Add(WikiPage page, string title, bool alias)
    {
        string key = Normalize(title);
        if (key.Length > 0) _entries.Add(new Entry(page, key, key.Split(' '), alias));
    }

    /// <summary>Lower case, apostrophes dropped, other punctuation as spaces: "Havel's Ring" and "havels ring" match.</summary>
    public static string Normalize(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (char c in s.ToLowerInvariant())
        {
            if (c is '\'' or '’' or '`') continue;
            if (char.IsLetterOrDigit(c)) sb.Append(c);
            else if (sb.Length > 0 && sb[^1] != ' ') sb.Append(' ');
        }
        return sb.ToString().Trim();
    }

    static Game? GameWord(string w) => w switch
    {
        "ds1" or "dsr" or "ds" or "ptde" => Game.Dsr,
        "ds2" or "sotfs" => Game.Ds2,
        "ds3" => Game.Ds3,
        _ => null,
    };

    public List<WikiHit> Search(string query, Game? game, WikiKind? kind, int limit, Func<WikiPage, string, string> snippet)
    {
        var words = Normalize(query).Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        // "ds3 sword": a game word picks the game when other words remain.
        if (words.Count > 1 && words.FirstOrDefault(w => GameWord(w) != null) is { } gw)
        {
            game = GameWord(gw);
            words.Remove(gw);
        }
        string q = string.Join(' ', words);

        var best = new Dictionary<WikiPage, int>(ReferenceEqualityComparer.Instance);
        var order = new Dictionary<WikiPage, int>(ReferenceEqualityComparer.Instance);
        foreach (var e in _entries)
        {
            order.TryAdd(e.Page, order.Count);
            if (game != null && e.Page.Game != game) continue;
            if (kind != null && e.Page.Kind != kind) continue;
            int score = words.Count == 0 ? 0 : TitleScore(e, q, words);
            if (score <= 0 && words.Count > 0) continue;
            if (e.Alias) score -= 40;
            // Short names and real articles before long lists.
            score -= Math.Min(e.Key.Length, 60) / 2;
            if (e.Page.Kind == WikiKind.Other) score -= 25;
            if (!best.TryGetValue(e.Page, out var had) || score > had) best[e.Page] = score;
        }

        // Then the text of every page whose title missed: all the words somewhere in it.
        bool textSearch = words.Count > 0 && words.Sum(w => w.Length) >= 3 && best.Count < limit;
        if (textSearch)
        {
            var raw = query.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Where(w => GameWord(Normalize(w)) == null && !StopWords.Contains(w)).ToList();
            string phrase = string.Join(' ', raw);
            foreach (var e in raw.Count == 0 ? [] : _entries)
            {
                if (e.Alias || best.ContainsKey(e.Page)) continue;
                if (game != null && e.Page.Game != game) continue;
                if (kind != null && e.Page.Kind != kind) continue;
                string text = e.Page.Wikitext;
                if (!raw.All(w => text.Contains(w, StringComparison.OrdinalIgnoreCase))) continue;
                // Pages that use the word most, and the words together, first.
                best[e.Page] = 100 + Count(text, raw[0])
                    + (raw.Count > 1 && text.Contains(phrase, StringComparison.OrdinalIgnoreCase) ? 40 : 0)
                    - Math.Min(e.Key.Length, 60) / 2 - (e.Page.Kind == WikiKind.Other ? 25 : 0);
            }
        }

        // One page per name and game: the first wiki listed wins a tie.
        return best.OrderByDescending(kv => kv.Value).ThenBy(kv => Normalize(WikiClassifier.BaseTitle(kv.Key.Title)), StringComparer.Ordinal).ThenBy(kv => order[kv.Key])
            .DistinctBy(kv => (Normalize(WikiClassifier.BaseTitle(kv.Key.Title)), kv.Key.Game))
            .Take(limit)
            .Select(kv => new WikiHit(kv.Key, kv.Value < 300 && words.Count > 0 ? snippet(kv.Key, words[0]) : "", kv.Value))
            .ToList();
    }

    static readonly HashSet<string> StopWords = new(["of", "the", "a", "an", "and", "in", "to", "on", "for", "at"], StringComparer.OrdinalIgnoreCase);

    /// <summary>How often a word is in a text, up to 30.</summary>
    static int Count(string text, string word)
    {
        int n = 0;
        for (int at = text.IndexOf(word, StringComparison.OrdinalIgnoreCase); at >= 0 && n < 30;
             at = text.IndexOf(word, at + word.Length, StringComparison.OrdinalIgnoreCase)) n++;
        return n;
    }

    static int TitleScore(Entry e, string q, List<string> words)
    {
        if (e.Key == q) return 1000;
        if (e.Key.StartsWith(q, StringComparison.Ordinal)) return 820;
        // Every word starts a word of the title, in any order: "great hammer demon".
        if (words.All(w => e.Words.Any(t => t.StartsWith(w, StringComparison.Ordinal)))) return 640;
        if (words.All(w => e.Key.Contains(w, StringComparison.Ordinal))) return 520;
        // Typos: each word close to a title word (or to its start, while still typing).
        int typos = 0;
        foreach (var w in words)
        {
            int d = e.Words.Min(t => Distance(w, t.Length > w.Length + 1 ? t[..(w.Length + 1)] : t, Allowed(w) + 1));
            int d2 = e.Words.Min(t => t.Length > w.Length ? Distance(w, t[..w.Length], Allowed(w) + 1) : int.MaxValue);
            d = Math.Min(d, d2);
            if (d > Allowed(w)) return 0;
            typos += d;
        }
        return 420 - 40 * typos;
    }

    static int Allowed(string w) => w.Length >= 8 ? 2 : w.Length >= 4 ? 1 : 0;

    /// <summary>Edits (insert, delete, change, swap two letters) between two words, stopping once past <paramref name="cap"/>.</summary>
    internal static int Distance(string a, string b, int cap)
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
}
