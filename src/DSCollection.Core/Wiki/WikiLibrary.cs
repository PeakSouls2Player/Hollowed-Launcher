using DSCollection.Core.Model;

namespace DSCollection.Core.Wiki;

/// <summary>A search hit: the page and a short snippet around the match.</summary>
public sealed record WikiHit(WikiPage Page, string Snippet, int Score);

/// <summary>
/// Every imported wiki, loaded for reading and search. Pages are looked up by title, through redirects, with or
/// without a game suffix ("Darksign" finds "Darksign (Dark Souls III)" when DS3 is preferred).
/// </summary>
public sealed class WikiLibrary
{
    readonly Dictionary<string, WikiPage> _byTitle = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, string> _redirects = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, List<WikiPage>> _byBase = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, WikiSource> _sources = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, WikiImages> _images = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<WikiPage, WikiDocument> _rendered = new(ReferenceEqualityComparer.Instance);
    public IReadOnlyList<WikiSourceInfo> Sources { get; }
    public IReadOnlyCollection<WikiPage> Pages => _byTitle.Values;
    public bool IsEmpty => _byTitle.Count == 0;

    public WikiLibrary(IEnumerable<(WikiSource Source, IEnumerable<WikiPage> Pages, IEnumerable<(string From, string To)> Redirects, WikiSourceInfo? Info)> sources)
    {
        var infos = new List<WikiSourceInfo>();
        foreach (var (source, pages, redirects, info) in sources)
        {
            _sources[source.Id] = source;
            if (info != null) infos.Add(info);
            foreach (var p in pages)
            {
                // The first source listed wins a title both wikis have; the other page still serves Find by game.
                _byTitle.TryAdd(p.Title, p);
                string baseTitle = WikiClassifier.BaseTitle(p.Title);
                if (!_byBase.TryGetValue(baseTitle, out var list)) _byBase[baseTitle] = list = [];
                list.Add(p);
            }
            foreach (var (from, to) in redirects) _redirects.TryAdd(from, to);
        }
        Sources = infos;
    }

    /// <summary>Loads every source that has been imported under <paramref name="root"/>.</summary>
    public static WikiLibrary Load(string? root = null, IEnumerable<WikiSource>? sources = null)
    {
        var stores = (sources ?? WikiSource.Defaults).Select(s => (Source: s, Store: WikiStore.For(s, root))).Where(x => x.Store.Exists).ToList();
        var lib = new WikiLibrary(stores.Select(x => (x.Source, (IEnumerable<WikiPage>)x.Store.LoadPages().ToList(),
            (IEnumerable<(string, string)>)x.Store.LoadRedirects(), x.Store.LoadInfo())));
        foreach (var (source, store) in stores) lib._images[source.Id] = new WikiImages(store);
        return lib;
    }

    /// <summary>The picture cache of the wiki a page came from (null for a library built without stores).</summary>
    public WikiImages? ImagesOf(WikiPage page) => _images.GetValueOrDefault(page.SourceId);

    public WikiSource? SourceOf(WikiPage page) => _sources.GetValueOrDefault(page.SourceId);

    /// <summary>The page for a title or link target, or null. Prefers <paramref name="game"/> when the bare title is ambiguous.</summary>
    public WikiPage? Find(string title, Game? game = null)
    {
        title = title.Replace('_', ' ').Trim();
        for (int hops = 0; hops < 4 && _redirects.TryGetValue(title, out var to); hops++) title = to;
        if (game != null && _byBase.TryGetValue(title, out var forGame) && forGame.FirstOrDefault(p => p.Game == game) is { } exact)
            return exact;
        if (_byTitle.TryGetValue(title, out var page)) return page;
        if (_byBase.TryGetValue(WikiClassifier.BaseTitle(title), out var list))
            return list.FirstOrDefault(p => p.Game == game) ?? list[0];
        return null;
    }

    /// <summary>
    /// A picture for a title: the main picture of the game's own page, else of another page with that name (another
    /// wiki, then another game's). Null when no such page has a picture.
    /// </summary>
    public (WikiPage Page, string File)? PictureOf(string title, Game? game = null)
    {
        var first = Find(title, game);
        if (first == null) return null;
        var candidates = new List<WikiPage> { first };
        if (_byBase.TryGetValue(WikiClassifier.BaseTitle(first.Title), out var same))
            candidates.AddRange(same.Where(p => p != first).OrderBy(p => p.Game == first.Game ? 0 : 1));
        foreach (var page in candidates)
            if (Render(page).Images is { Count: > 0 } images)
                return (page, images[0]);
        return null;
    }

    /// <summary>The page rendered for display (cached).</summary>
    public WikiDocument Render(WikiPage page)
    {
        lock (_rendered)
            if (_rendered.TryGetValue(page, out var doc)) return doc;
        var rendered = Wikitext.Render(page.Wikitext);
        lock (_rendered) _rendered[page] = rendered;
        return rendered;
    }

    /// <summary>
    /// Ranked search: exact title, then title prefix, then all words in the title, then all words in the text.
    /// Optional filters by game and kind.
    /// </summary>
    public List<WikiHit> Search(string query, Game? game = null, WikiKind? kind = null, int limit = 60)
    {
        query = query.Trim();
        var words = query.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var hits = new List<WikiHit>();
        foreach (var p in _byTitle.Values)
        {
            if (game != null && p.Game != game) continue;
            if (kind != null && p.Kind != kind) continue;
            if (words.Length == 0)
            {
                hits.Add(new(p, "", 0));
                continue;
            }
            string title = WikiClassifier.BaseTitle(p.Title).ToLowerInvariant();
            int score;
            if (title == query.ToLowerInvariant()) score = 1000;
            else if (title.StartsWith(query, StringComparison.OrdinalIgnoreCase)) score = 600;
            else if (words.All(title.Contains)) score = 400;
            else if (words.All(w => p.Wikitext.Contains(w, StringComparison.OrdinalIgnoreCase))) score = 100;
            else continue;
            // Short titles and real articles before long lists.
            score -= Math.Min(title.Length, 60);
            if (p.Kind == WikiKind.Other) score -= 20;
            hits.Add(new(p, score >= 300 ? "" : Snippet(p.Wikitext, words[0]), score));
        }
        return hits.OrderByDescending(h => h.Score).ThenBy(h => h.Page.Title, StringComparer.OrdinalIgnoreCase).Take(limit).ToList();
    }

    static string Snippet(string text, string word)
    {
        int at = text.IndexOf(word, StringComparison.OrdinalIgnoreCase);
        if (at < 0) return "";
        int start = Math.Max(0, at - 60), end = Math.Min(text.Length, at + 100);
        string s = Wikitext.PlainText(Wikitext.Render(text[start..end]).Bbcode).Replace('\n', ' ');
        // The cut can fall inside a link or template; drop the half markup it leaves.
        s = System.Text.RegularExpressions.Regex.Replace(s, @"\[\[(?:[^|\]]*\|)?|\]\]|\{\{|\}\}|\|", "");
        return (start > 0 ? "…" : "") + s + (end < text.Length ? "…" : "");
    }

    /// <summary>The credit line under a page: wiki, license, link to the page and its history (its authors).</summary>
    public string CreditOf(WikiPage page)
    {
        var s = SourceOf(page);
        if (s == null) return "";
        return $"From [url=web:{s.UrlOf(page.Title)}]{Wikitext.Escape(page.Title)}[/url] on {Wikitext.Escape(s.Name)}, " +
               $"by [url=web:{s.HistoryUrlOf(page.Title)}]its contributors[/url], under [url=web:{s.LicenseUrl}]{s.License}[/url]. " +
               $"Revision {page.RevisionId}, {page.Timestamp:yyyy-MM-dd}. Formatting simplified. " +
               "Pictures are FromSoftware's and the wiki's uploaders', not under that license: cached on this PC for your own use, never shared.";
    }
}
