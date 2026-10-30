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
    readonly List<WikiPage> _all = [];
    WikiSearch? _search;
    public IReadOnlyList<WikiSourceInfo> Sources { get; }
    public IReadOnlyCollection<WikiPage> Pages => _byTitle.Values;
    /// <summary>Every page of every wiki, including a title both wikis have (which <see cref="Pages"/> holds once).</summary>
    public IReadOnlyList<WikiPage> AllPages => _all;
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
                _all.Add(p);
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
    /// A boss fight's page. Fights of two are often titled the other way round on the wikis ("Lothric, Younger Prince
    /// and Lorian, Elder Prince" is "Lorian, Elder Prince and Lothric, Younger Prince") or by their short names
    /// ("Lud and Zallen, the King's Pets" is "Lud and Zallen"). Null when no page is for <paramref name="game"/>.
    /// </summary>
    public WikiPage? FindBoss(string name, Game game)
    {
        var names = new List<string> { name };
        int and = name.IndexOf(" and ", StringComparison.Ordinal);
        if (and > 0) names.Add($"{name[(and + 5)..]} and {name[..and]}");
        int comma = name.LastIndexOf(", ", StringComparison.Ordinal);
        if (and > 0 && comma > and) names.Add(name[..comma]);
        foreach (var n in names)
            if (Find(n, game) is { } page && (page.Game == null || page.Game == game))
                return page;
        return null;
    }

    /// <summary>
    /// A picture for a title: the main picture of the game's own page, else of another page with that name (another
    /// wiki, then another game's). Null when no such page has a picture.
    /// </summary>
    public (WikiPage Page, string File)? PictureOf(string title, Game? game = null)
    {
        foreach (var name in NameVariants(title))
            if (PictureOfTitle(name, game) is { } found) return found;
        return null;
    }

    static readonly (string Short, string Long)[] Abbreviations =
        [("Crys.", "Crystal"), ("Str.", "Straight"), ("Silv.", "Silver"), ("Ctlyst.", "Catalyst"), ("Gr.", "Great"), ("Sw.", "Sword")];

    static readonly string[] Infusions =
        ["Heavy", "Sharp", "Refined", "Simple", "Crystal", "Fire", "Chaos", "Lightning", "Deep", "Dark", "Poison", "Blood", "Raw",
         "Hollow", "Blessed", "Magic", "Enchanted", "Occult", "Mundane", "Divine"];

    /// <summary>
    /// The names an item's picture may be under: as the game writes it, with DS1's shortened words spelled out
    /// ("Crys. Barbed Str. Sword"), without its upgrade level ("Life Ring+2") and without an infusion ("Heavy Longbow").
    /// </summary>
    public static IEnumerable<string> NameVariants(string name)
    {
        yield return name;
        string full = string.Join(' ', name.Split(' ').Select(w => Abbreviations.FirstOrDefault(a => a.Short == w).Long ?? w));
        if (full != name) yield return full;
        string bare = System.Text.RegularExpressions.Regex.Replace(full, @"\s*\+\d+$", "");
        if (bare != full) yield return bare;
        foreach (var inf in Infusions.Distinct())
            if (bare.StartsWith(inf + " ", StringComparison.Ordinal) && bare.Length > inf.Length + 3)
                yield return bare[(inf.Length + 1)..];
    }

    (WikiPage Page, string File)? PictureOfTitle(string title, Game? game)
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
        var rendered = Wikitext.Render(page.Wikitext, WikiClassifier.BaseTitle(page.Title));
        lock (_rendered) _rendered[page] = rendered;
        return rendered;
    }

    /// <summary>
    /// Ranked search over titles and redirects (whole name, word starts, small typos), then page text. Optional
    /// filters by game and kind; "ds1"/"ds2"/"ds3" in the query also picks the game.
    /// </summary>
    public List<WikiHit> Search(string query, Game? game = null, WikiKind? kind = null, int limit = 60)
    {
        var search = _search;
        if (search == null)
        {
            var aliases = _redirects.Select(r => (r.Key, Find(r.Value))).Where(r => r.Item2 != null).Select(r => (r.Key, r.Item2!));
            _search = search = new WikiSearch(_all, aliases);
        }
        return search.Search(query, game, kind, limit, (p, w) => Snippet(p, w));
    }

    /// <summary>The rendered page's text around the first use of the word, cut at whole words.</summary>
    string Snippet(WikiPage page, string word)
    {
        string text = Wikitext.PlainText(Render(page).Bbcode).Replace('\n', ' ');
        int at = text.IndexOf(word, StringComparison.OrdinalIgnoreCase);
        if (at < 0) return "";
        int start = Math.Max(0, at - 60), end = Math.Min(text.Length, at + 100);
        while (start > 0 && text[start - 1] != ' ') start--;
        while (end < text.Length && text[end] != ' ') end++;
        return (start > 0 ? "…" : "") + text[start..end].Trim() + (end < text.Length ? "…" : "");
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
