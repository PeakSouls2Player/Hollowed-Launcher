using System.Text.RegularExpressions;
using DSCollection.Core.Model;

namespace DSCollection.Core.Wiki;

/// <summary>How an item is come by, for the tags beside each way.</summary>
public enum SourceKind { Found, Drop, Merchant, BossSoul, Trade, Reward, Starting }

/// <summary>One way to get an item, as the wiki words it: BBCode with [url=page:...] links.</summary>
public sealed record ItemSourceEntry(string Bbcode, IReadOnlyList<SourceKind> Kinds);

/// <summary>
/// An enemy that drops the item or a merchant that sells it, found on that enemy's or merchant's own page (their
/// Drops and Wares lists). <paramref name="Detail"/> is the drop rate or the price as the wiki gives it.
/// </summary>
public sealed record ItemSourceLink(string PageTitle, string Name, SourceKind Kind, string Detail);

/// <summary>Where to get an item in one game: its wiki page's Availability (or Location) and who drops or sells it.</summary>
public sealed record GameItemSources(
    Game Game, WikiPage Page, IReadOnlyList<ItemSourceEntry> Entries, IReadOnlyList<ItemSourceLink> ListedBy, string Credit)
{
    public IEnumerable<SourceKind> Kinds =>
        Entries.SelectMany(e => e.Kinds).Concat(ListedBy.Select(l => l.Kind)).Distinct().OrderBy(k => k);

    public bool IsEmpty => Entries.Count == 0 && ListedBy.Count == 0;
}

/// <summary>
/// "Where do I get this?": for an item and a game, the places, drops, merchants and trades the imported wikis list.
/// Two sources, both read from the pages already on this PC: the item page's own Availability / Location section
/// (or its infobox's "found" line), and every enemy and merchant page whose Drops or Wares list names the item.
/// Only pages about that game count, so a DS1 item never shows DS3's places.
/// </summary>
public sealed partial class ItemSources
{
    readonly WikiLibrary _wiki;
    Dictionary<(Game, string), List<ItemSourceLink>>? _listed;
    readonly Dictionary<(Game, string), GameItemSources?> _cache = new();

    public ItemSources(WikiLibrary wiki) => _wiki = wiki;

    public static string KindLabel(SourceKind kind) => kind switch
    {
        SourceKind.Found => "Found",
        SourceKind.Drop => "Drop",
        SourceKind.Merchant => "Merchant",
        SourceKind.BossSoul => "Boss soul",
        SourceKind.Trade => "Trade",
        SourceKind.Reward => "Reward",
        _ => "Starting gift",
    };

    /// <summary>Where to get <paramref name="name"/> in <paramref name="game"/>; null when no page about that game has the item.</summary>
    public GameItemSources? For(string name, Game game)
    {
        lock (_cache)
            if (_cache.TryGetValue((game, name), out var hit)) return hit;
        GameItemSources? found = null;
        // A bare title can redirect to a disambiguation page ("Moonlight Greatsword"): the game's own title is tried too.
        var pages = WikiLibrary.NameVariants(name)
            .SelectMany(v => new[] { _wiki.Find(v, game), _wiki.Find($"{v} ({GameTitle(game)})", game) })
            .Where(p => p != null && p.Game == game).Distinct();
        foreach (var page in pages)
            if (Read(page!, game) is { IsEmpty: false } s)
            {
                found = s;
                break;
            }
        lock (_cache) _cache[(game, name)] = found;
        return found;
    }

    static string GameTitle(Game game) => game switch { Game.Dsr => "Dark Souls", Game.Ds2 => "Dark Souls II", _ => "Dark Souls III" };

    /// <summary>
    /// The item in each game that has it: <paramref name="home"/> first (an item from another world is found only
    /// there), then the others in DS1, DS2, DS3 order.
    /// </summary>
    public List<GameItemSources> Across(IEnumerable<(string Name, Game Game)> items, Game? home = null) =>
        items.DistinctBy(i => i.Game)
            .OrderBy(i => i.Game == home ? -1 : (int)i.Game)
            .Select(i => For(i.Name, i.Game)).OfType<GameItemSources>().ToList();

    GameItemSources Read(WikiPage page, Game game)
    {
        string text = AvailabilityOf(page.Wikitext);
        var entries = Split(text).Select(raw =>
        {
            string bbcode = Wikitext.Render(raw, WikiClassifier.BaseTitle(page.Title)).Bbcode;
            return new ItemSourceEntry(bbcode, Classify(Wikitext.PlainText(bbcode)));
        }).Where(e => e.Bbcode.Length > 0 && !SourceHeadingRegex().IsMatch(Wikitext.PlainText(e.Bbcode).Trim(' ', ':', '\'', ';'))).ToList();

        // Pages the availability already links to (an enemy, a merchant) are not listed a second time below it.
        var linked = new HashSet<string>(Wikitext.Render(text).Links.Select(l => WikiClassifier.BaseTitle(l)), StringComparer.OrdinalIgnoreCase);
        var listed = ListedBy(game, WikiClassifier.BaseTitle(page.Title))
            .Where(l => !linked.Contains(WikiClassifier.BaseTitle(l.PageTitle)) && !linked.Contains(l.Name))
            .DistinctBy(l => (l.PageTitle, l.Kind)).ToList();
        return new GameItemSources(game, page, entries, listed, Credit(page));
    }

    /// <summary>The short credit under the list: the page, its wiki, its contributors and the license, each linked.</summary>
    string Credit(WikiPage page)
    {
        if (_wiki.SourceOf(page) is not { } s) return "";
        return $"From [url=web:{s.UrlOf(page.Title)}]{Wikitext.Escape(page.Title)}[/url] on {Wikitext.Escape(s.Name)}, by " +
               $"[url=web:{s.HistoryUrlOf(page.Title)}]its contributors[/url], under [url=web:{s.LicenseUrl}]{s.License}[/url].";
    }

    // ------------------------------------------------------------------ the item's own page

    /// <summary>
    /// The wikitext of the page's Availability / Location / Acquisition sections (any heading level, up to the next
    /// heading of the same or a higher level). When there is none, the infobox's found / location value.
    /// </summary>
    public static string AvailabilityOf(string wikitext)
    {
        var parts = new List<string>();
        var headings = HeadingRegex().Matches(wikitext);
        int taken = 0; // a "Locations" heading inside "Availability" is already part of it
        for (int i = 0; i < headings.Count; i++)
        {
            var h = headings[i];
            if (h.Index < taken || !SourceHeadingRegex().IsMatch(h.Groups[2].Value.Trim())) continue;
            int level = h.Groups[1].Length, end = wikitext.Length;
            for (int j = i + 1; j < headings.Count; j++)
                if (headings[j].Groups[1].Length <= level) { end = headings[j].Index; break; }
            taken = end;
            string body = wikitext[(h.Index + h.Length)..end].Trim();
            // A navigation box or category at the end of the last section is not part of it.
            body = TrailerRegex().Replace(body, "").Trim();
            if (body.Length > 0) parts.Add(body);
        }
        if (parts.Count > 0) return string.Join("\n\n", parts);
        foreach (Match m in InfoboxFoundRegex().Matches(wikitext))
        {
            string v = m.Groups[1].Value.Trim();
            if (v.Length > 0 && v != "-" && !v.StartsWith("N/A", StringComparison.OrdinalIgnoreCase)) parts.Add(BreakRegex().Replace(v, "\n\n"));
        }
        return string.Join("\n\n", parts);
    }

    /// <summary>
    /// Splits a section into the ways it lists: each top-level bullet with the bullets under it ("* High Wall /
    /// ** at the end of the upper path"), each paragraph, each table whole.
    /// </summary>
    public static List<string> Split(string text)
    {
        var parts = new List<string>();
        var current = new List<string>();
        int tableDepth = 0;
        void Flush()
        {
            if (current.Count > 0 && string.Join("\n", current).Trim() is { Length: > 0 } s) parts.Add(s);
            current.Clear();
        }
        foreach (var raw in text.Split('\n'))
        {
            string line = raw.TrimEnd();
            if (tableDepth > 0)
            {
                current.Add(line);
                if (line.TrimStart().StartsWith("{|")) tableDepth++;
                if (line.TrimStart().StartsWith("|}") && --tableDepth == 0) Flush();
                continue;
            }
            if (line.TrimStart().StartsWith("{|")) { Flush(); tableDepth = 1; current.Add(line); continue; }
            if (line.Length == 0) { Flush(); continue; }
            bool top = line.StartsWith('*') && !line.StartsWith("**") || line.StartsWith('#') && !line.StartsWith("##");
            if (top) Flush();
            current.Add(line);
        }
        Flush();
        // A lone heading-like bullet ("* [[Irithyll]]") followed by its details stays one way; nothing else to merge.
        return parts;
    }

    /// <summary>What kinds of way a sentence describes, from its words.</summary>
    public static List<SourceKind> Classify(string text)
    {
        var kinds = new List<SourceKind>();
        bool bossSoul = TransposeRegex().IsMatch(text) || SoulNameRegex().IsMatch(text) && SoulTraderRegex().IsMatch(text);
        bool drop = DropRegex().IsMatch(text);
        if (bossSoul) kinds.Add(SourceKind.BossSoul);
        // A price alone ("Vamos - 800 souls") is a merchant's; a transposition's price is not.
        if (MerchantRegex().IsMatch(text) || PriceRegex().IsMatch(text) && !bossSoul && !drop) kinds.Add(SourceKind.Merchant);
        if (drop) kinds.Add(SourceKind.Drop);
        if (!bossSoul && TradeRegex().IsMatch(text)) kinds.Add(SourceKind.Trade);
        if (RewardRegex().IsMatch(text)) kinds.Add(SourceKind.Reward);
        if (StartingRegex().IsMatch(text)) kinds.Add(SourceKind.Starting);
        if (kinds.Count == 0 || FoundRegex().IsMatch(text)) kinds.Add(SourceKind.Found);
        return kinds.Distinct().OrderBy(k => k).ToList();
    }

    // ------------------------------------------------------------------ enemies' and merchants' pages

    /// <summary>The enemies and merchants of <paramref name="game"/> whose pages list the item (built once, on first use).</summary>
    public IReadOnlyList<ItemSourceLink> ListedBy(Game game, string itemTitle)
    {
        var index = _listed;
        if (index == null)
        {
            index = BuildIndex(_wiki.AllPages);
            _listed = index;
        }
        return index.GetValueOrDefault((game, ItemKey(itemTitle))) ?? [];
    }

    static string ItemKey(string title) => WikiClassifier.BaseTitle(title.Replace('_', ' ').Trim()).ToLowerInvariant();

    static Dictionary<(Game, string), List<ItemSourceLink>> BuildIndex(IEnumerable<WikiPage> pages)
    {
        var index = new Dictionary<(Game, string), List<ItemSourceLink>>();
        foreach (var page in pages)
        {
            if (page.Game is not { } game) continue;
            string name = WikiClassifier.BaseTitle(page.Title);
            foreach (var (item, kind, detail) in Listings(page.Wikitext))
            {
                var key = (game, ItemKey(item));
                if (!index.TryGetValue(key, out var list)) index[key] = list = [];
                list.Add(new ItemSourceLink(page.Title, name, kind, detail));
            }
        }
        return index;
    }

    /// <summary>
    /// The items a page's Drops and Wares name: Fandom's {{Drops|name|picture|rate}} and {{Wares|name|picture|price}}
    /// templates, and the DS2 wiki's tables under "Drops", "Drop rates" and "Wares" headings (one linked item per row).
    /// </summary>
    public static IEnumerable<(string Item, SourceKind Kind, string Detail)> Listings(string wikitext)
    {
        foreach (Match m in ListTemplateRegex().Matches(wikitext))
        {
            var kind = m.Groups[1].Value.Equals("Drops", StringComparison.OrdinalIgnoreCase) ? SourceKind.Drop : SourceKind.Merchant;
            string body = Balanced(wikitext, m.Index);
            foreach (var line in body.Split('\n'))
            {
                string l = line.Trim();
                if (!l.StartsWith('|') || l.Contains('=') && !l.Contains("{{!}}") && EqualsLine().IsMatch(l)) continue;
                var cells = TemplateRegex().Replace(l[1..].Replace("{{!}}", "\u0001"), "").Split('|').Select(c => c.Trim()).ToList();
                if (cells.Count == 0 || cells[0].Length == 0) continue;
                string item = cells[0].Split('\u0001')[0].Trim();
                if (item.StartsWith("{{") || item.Contains('[')) continue;
                string detail = cells.Count >= 3 ? Plain(cells[2]) : "";
                yield return (item, kind, detail);
            }
        }
        foreach (Match h in HeadingRegex().Matches(wikitext))
        {
            string title = h.Groups[2].Value.Trim();
            bool drops = DropHeadingRegex().IsMatch(title), wares = WaresHeadingRegex().IsMatch(title);
            if (!drops && !wares) continue;
            int start = h.Index + h.Length;
            var next = HeadingRegex().Match(wikitext, start);
            string body = wikitext[start..(next.Success ? next.Index : wikitext.Length)];
            if (body.Contains("{{Drops") || body.Contains("{{Wares")) continue;
            foreach (var row in body.Split("\n|-"))
            {
                var link = RowLinkRegex().Matches(row).FirstOrDefault(x => !x.Groups[1].Value.StartsWith("File:", StringComparison.OrdinalIgnoreCase)
                                                                          && !x.Groups[1].Value.StartsWith("Category:", StringComparison.OrdinalIgnoreCase));
                if (link == null || !row.Contains("\n|") && !row.TrimStart().StartsWith('|')) continue;
                var cells = row.Split('\n').Where(c => c.StartsWith('|') && !c.StartsWith("|}") && !c.StartsWith("|+"))
                    .SelectMany(c => c[1..].Split("||")).Select(c => Plain(CellText(c))).ToList();
                string detail = drops ? cells.FirstOrDefault(c => c.Contains('%')) ?? "" : cells.LastOrDefault(c => SoulsRegex().IsMatch(c)) ?? "";
                yield return (link.Groups[1].Value.Trim(), drops ? SourceKind.Drop : SourceKind.Merchant, detail);
            }
        }
    }

    /// <summary>A table cell's content without its attributes ("style=... | 1,300" is "1,300").</summary>
    static string CellText(string cell)
    {
        int depth = 0;
        for (int i = 0; i < cell.Length; i++)
        {
            char c = cell[i];
            if (c is '[' or '{') depth++;
            else if (c is ']' or '}') depth--;
            else if (c == '|' && depth == 0) return cell[(i + 1)..];
        }
        return cell;
    }

    /// <summary>A template from its opening braces to the matching closing ones.</summary>
    static string Balanced(string text, int at)
    {
        int depth = 0;
        for (int i = at; i < text.Length - 1; i++)
        {
            if (text[i] == '{' && text[i + 1] == '{') { depth++; i++; }
            else if (text[i] == '}' && text[i + 1] == '}' && --depth == 0) return text[at..(i + 2)];
            else if (text[i] == '}' && text[i + 1] == '}') i++;
        }
        return text[at..];
    }

    static string Plain(string wikitext)
    {
        string s = TemplateRegex().Replace(wikitext, "");
        s = Wikitext.PlainText(Wikitext.Render(s).Bbcode);
        return Regex.Replace(s, @"\s+", " ").Trim();
    }

    [GeneratedRegex(@"^(={2,5})\s*(.+?)\s*\1\s*$", RegexOptions.Multiline)]
    private static partial Regex HeadingRegex();

    [GeneratedRegex(@"^(availability|locations?|acquisition|acquiring|obtaining|how to (obtain|acquire|get)|where to find|information & location|location & availability)$", RegexOptions.IgnoreCase)]
    private static partial Regex SourceHeadingRegex();

    [GeneratedRegex(@"(\{\{[A-Za-z]*Nav[^}]*\}\}|\[\[Category:[^\]]*\]\]|\[\[[a-z]{2}(-[a-z]+)?:[^\]]*\]\]|<gallery[\s\S]*?</gallery>)", RegexOptions.IgnoreCase)]
    private static partial Regex TrailerRegex();

    [GeneratedRegex(@"^\|\s*(?:found|location|availability|acquired)\s*=\s*(.+)$", RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex InfoboxFoundRegex();

    [GeneratedRegex(@"\{\{\s*(Drops|Wares)\s*\n", RegexOptions.IgnoreCase)]
    private static partial Regex ListTemplateRegex();

    [GeneratedRegex(@"^\|\s*[a-z-]+\s*=", RegexOptions.IgnoreCase)]
    private static partial Regex EqualsLine();

    [GeneratedRegex(@"^(drops?|drop rates?|drop rate table|items? dropped)$", RegexOptions.IgnoreCase)]
    private static partial Regex DropHeadingRegex();

    [GeneratedRegex(@"^(wares|shop|inventory|items? (for sale|sold))$", RegexOptions.IgnoreCase)]
    private static partial Regex WaresHeadingRegex();

    [GeneratedRegex(@"\[\[([^\]|#]+)(?:#[^\]|]*)?(?:\|[^\]]*)?\]\]")]
    private static partial Regex RowLinkRegex();

    [GeneratedRegex(@"<br\s*/?>", RegexOptions.IgnoreCase)]
    private static partial Regex BreakRegex();

    [GeneratedRegex(@"\{\{[^{}]*\}\}")]
    private static partial Regex TemplateRegex();

    [GeneratedRegex(@"^\d{1,3}(,\d{3})*$|^\d+$")]
    private static partial Regex SoulsRegex();

    [GeneratedRegex(@"\b(transpos\w*|Ludleth|Straid|Ornifex|boss soul)", RegexOptions.IgnoreCase)]
    private static partial Regex TransposeRegex();

    [GeneratedRegex(@"\bSoul of\b|\b\w+ Soul\b")]
    private static partial Regex SoulNameRegex();

    [GeneratedRegex(@"\b(Giant Blacksmith|Weaver|trad\w+|exchang\w*)\b", RegexOptions.IgnoreCase)]
    private static partial Regex SoulTraderRegex();

    [GeneratedRegex(@"\b(sold|sells?|purchas\w*|buy|bought|souls each|merchant|handmaid|vendor|wares)\b", RegexOptions.IgnoreCase)]
    private static partial Regex MerchantRegex();

    [GeneratedRegex(@"\b\d[\d,]* souls\b", RegexOptions.IgnoreCase)]
    private static partial Regex PriceRegex();

    [GeneratedRegex(@"\b(drops?|dropped|dropping|drop rate|loot from)\b", RegexOptions.IgnoreCase)]
    private static partial Regex DropRegex();

    [GeneratedRegex(@"\b(trade[sd]?|trading|exchang\w*|Snuggly|Pale Shade|Crow|nest|swap)\b", RegexOptions.IgnoreCase)]
    private static partial Regex TradeRegex();

    [GeneratedRegex(@"\b(reward\w*|covenant|rank \d|questline|quest|given (to you )?by|gifted|gives? (it|you|the player)|upon (talking|completing|defeating)|after (completing|exhausting)|achievement)\b", RegexOptions.IgnoreCase)]
    private static partial Regex RewardRegex();

    [GeneratedRegex(@"\b(starting (equipment|class|gift|item|sorcery|spell|miracle|pyromancy|weapon|armor|ring|catalyst|shield)|starts? with|burial gift|initial equipment|start(ing)? classes?)\b", RegexOptions.IgnoreCase)]
    private static partial Regex StartingRegex();

    [GeneratedRegex(@"\b(found|locat\w*|lying|chest|corpse|on a body|picked up|pick up|in plain sight|on the (ground|floor)|mimic)\b", RegexOptions.IgnoreCase)]
    private static partial Regex FoundRegex();
}
