using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace DSCollection.Core.Wiki;

/// <summary>A wiki page made ready to show: BBCode for Godot's RichTextLabel plus the infobox and links.</summary>
/// <param name="Bbcode">The article body. Wiki links are [url=page:Title]...[/url] (see <see cref="Wikitext.LinkedPage"/>), web links [url=web:https://...]...[/url].</param>
/// <param name="Infobox">The page's infobox as (label, BBCode value) pairs, in the wiki's order.</param>
/// <param name="Summary">The first paragraph as plain text, for search results.</param>
/// <param name="Links">Titles of the wiki pages this page links to.</param>
/// <param name="Images">File names of the page's images ("Siegward.png", no "File:"), the infobox's main image first.</param>
public sealed record WikiDocument(
    string Bbcode,
    IReadOnlyList<(string Label, string Value)> Infobox,
    string Summary,
    IReadOnlyList<string> Sections,
    IReadOnlyList<string> Links)
{
    public IReadOnlyList<string> Images { get; init; } = [];
}

/// <summary>
/// Turns MediaWiki wikitext into BBCode. Not a full MediaWiki parser: templates are not expanded (the importer
/// stores source text, not rendered HTML). Instead infobox templates become a label/value table, quote and
/// description templates become quotes, and other templates are left out. Headings, lists, bold/italic, links,
/// tables and common HTML tags are kept; images, references, galleries and categories are dropped (images on the
/// wikis are not under the text license anyway).
/// </summary>
public static partial class Wikitext
{
    /// <summary>Godot RichTextLabel needs literal '[' escaped.</summary>
    public static string Escape(string text) => text.Replace("[", "[lb]");

    /// <summary>
    /// A link target as a [url=...] value. Godot reads a quote inside the tag as the start of a quoted value and then
    /// drops the whole link ("Filianore's Spear Ornament" vanished), so quotes and ']' are percent-encoded.
    /// </summary>
    static string UrlParam(string target) => target.Replace("]", "%5D").Replace("'", "%27").Replace("\"", "%22");

    /// <summary>The page title of a "page:..." link's meta (after "page:"), quotes and ']' decoded.</summary>
    public static string LinkedPage(string meta) => meta.Replace("%5D", "]").Replace("%27", "'").Replace("%22", "\"");

    /// <param name="pageName">The page's title, which {{PAGENAME}} stands for.</param>
    public static WikiDocument Render(string wikitext, string pageName = "")
    {
        var ctx = new Context { Title = pageName };
        // Gallery pictures are dropped from the text below; keep their file names first.
        foreach (Match g in Gallery().Matches(wikitext))
            ctx.Images.AddRange(FileNames().Matches(g.Groups[1].Value).Select(m => m.Value));
        string text = Clean(wikitext);
        text = ExtractBlocks(text, ctx, topLevel: true);

        var sb = new StringBuilder();
        string? summary = null;
        string? firstItem = null; // a page that opens with bullet points (DS2 wiki) is summed up by the first
        var para = new StringBuilder();
        void FlushPara()
        {
            string p = Spaces().Replace(para.ToString(), " ").Trim();
            para.Clear();
            if (p.Length == 0) return;
            summary ??= PlainText(p);
            sb.Append(p).Append("\n\n");
        }

        foreach (var raw in text.Split('\n'))
        {
            string line = raw.TrimEnd();
            if (line.Length == 0) { FlushPara(); continue; }
            if (BlockMarker().Match(line) is { Success: true } marker)
            {
                FlushPara();
                int index = int.Parse(marker.Groups[2].Value);
                sb.Append(marker.Groups[1].Value == "Q" ? ctx.Quotes[index] : ctx.Tables[index]).Append("\n\n");
                continue;
            }
            if (Heading().Match(line) is { Success: true } h)
            {
                FlushPara();
                string title = Inline(h.Groups[2].Value.Trim(), ctx);
                int level = h.Groups[1].Value.Length;
                ctx.Sections.Add(PlainText(title));
                int size = level <= 2 ? 26 : level == 3 ? 21 : 18;
                // A heading straight after a list still gets its own paragraph.
                if (sb.Length > 0 && !sb.ToString().EndsWith("\n\n")) sb.Append('\n');
                sb.Append($"[font_size={size}][color=#c9a55c]{title}[/color][/font_size]\n");
                continue;
            }
            if (line.StartsWith("----")) { FlushPara(); continue; }
            if (ListLine().Match(line) is { Success: true } li)
            {
                FlushPara();
                string marks = li.Groups[1].Value;
                string body = Inline(li.Groups[2].Value.Trim(), ctx);
                if (body.Length == 0) continue;
                if (summary == null) firstItem ??= PlainText(body);
                string indent = new(' ', Math.Max(0, marks.Length - 1) * 4);
                char last = marks[^1];
                string bullet = last switch { '*' => "•  ", '#' => "–  ", ';' => "", _ => "" };
                if (last == ';') body = $"[b]{body}[/b]";
                sb.Append(indent).Append(last == ':' ? "    " : "").Append(bullet).Append(body).Append('\n');
                continue;
            }
            // A line starting with a space is preformatted text in MediaWiki; here it is just a line of its own.
            para.Append(para.Length > 0 ? " " : "").Append(Inline(line.Trim(), ctx));
        }
        FlushPara();
        string result = MultiBlank().Replace(sb.ToString(), "\n\n").Trim();
        var images = ctx.MainImages.Concat(ctx.Images).Select(NormalizeFile).Where(f => f.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return new WikiDocument(result, ctx.Infobox, firstItem ?? summary ?? "", ctx.Sections, ctx.Links.Distinct().ToList()) { Images = images };
    }

    /// <summary>BBCode or wikitext down to plain words, for search snippets.</summary>
    public static string PlainText(string bbcode) => WebUtility.HtmlDecode(BbTag().Replace(bbcode.Replace("[lb]", "["), "")).Trim();

    sealed class Context
    {
        public readonly List<(string, string)> Infobox = [];
        public string Title = "";
        public readonly List<string> Quotes = [], Tables = [], Sections = [], Links = [], Images = [], MainImages = [];
    }

    static string Clean(string text)
    {
        text = text.Replace("\r", "");
        text = Comment().Replace(text, "");
        text = RefTag().Replace(text, "");
        // Tabs (an item's +1, +2...) show the first tab, which holds the page's infobox. Tabs may open with "|-|".
        text = Tabber().Replace(text, m =>
            TabLabel().Replace(m.Groups[1].Value.Split("|-|").FirstOrDefault(t => t.Trim().Length > 0) ?? "", "", 1).TrimStart());
        text = DropTags().Replace(text, "");
        text = BehaviorSwitch().Replace(text, "");
        text = NoIncludeTags().Replace(text, "");
        return text;
    }

    /// <summary>
    /// Pulls templates and tables out of the text. Infoboxes go to <see cref="Context.Infobox"/>; quotes and tables
    /// are replaced by a marker line that <see cref="Render"/> swaps for their BBCode.
    /// </summary>
    static string ExtractBlocks(string text, Context ctx, bool topLevel)
    {
        var sb = new StringBuilder();
        int i = 0;
        while (i < text.Length)
        {
            if (Starts(text, i, "{{") && !Starts(text, i, "{{{"))
            {
                int end = MatchBraces(text, i, "{{", "}}");
                if (end < 0) { sb.Append(text[i]); i++; continue; }
                string inner = text[(i + 2)..(end - 2)];
                // A template inside running text ("is a {{X|location}} in") is a word, not a block.
                bool midText = i > 0 && text[i - 1] != '\n';
                sb.Append(Template(inner, ctx, topLevel, midText));
                i = end;
                continue;
            }
            if (Starts(text, i, "{{{"))
            {
                // A template parameter outside a template: nothing to show.
                int end = MatchBraces(text, i, "{{{", "}}}");
                i = end < 0 ? i + 3 : end;
                continue;
            }
            if (Starts(text, i, "{|") && (i == 0 || text[i - 1] == '\n'))
            {
                int end = MatchBraces(text, i, "{|", "|}");
                if (end < 0) { sb.Append(text[i]); i++; continue; }
                ctx.Tables.Add(Table(text[(i + 2)..(end - 2)], ctx));
                sb.Append($"\n\u0001T{ctx.Tables.Count - 1}\n");
                i = end;
                continue;
            }
            sb.Append(text[i]);
            i++;
        }
        return sb.ToString();
    }

    static bool Starts(string s, int i, string what) => string.CompareOrdinal(s, i, what, 0, what.Length) == 0;

    /// <summary>Index just past the closer that balances the opener at <paramref name="start"/>; -1 when unbalanced.</summary>
    static int MatchBraces(string s, int start, string open, string close)
    {
        int depth = 0;
        for (int i = start; i < s.Length;)
        {
            if (Starts(s, i, open)) { depth++; i += open.Length; }
            else if (Starts(s, i, close))
            {
                depth--;
                i += close.Length;
                if (depth == 0) return i;
            }
            else i++;
        }
        return -1;
    }

    static string Template(string inner, Context ctx, bool topLevel, bool midText = false)
    {
        var parts = SplitTopLevel(inner, '|');
        string name = parts[0].Trim().Replace('_', ' ');
        string lname = name.ToLowerInvariant();
        var named = new List<(string Key, string Value)>();
        var positional = new List<string>();
        foreach (var p in parts.Skip(1))
        {
            int eq = TopLevelIndexOf(p, '=');
            if (eq > 0 && !p[..eq].Contains('\n')) named.Add((p[..eq].Trim(), p[(eq + 1)..].Trim()));
            else positional.Add(p.Trim());
        }

        if (lname.StartsWith("#") || lname.StartsWith("subst:") || lname.StartsWith("msgnw:")) return "";
        if (lname is "pagename" or "fullpagename" or "basepagename" or "subpagename") return ctx.Title;
        // Hatnotes ({{Confuse|Royal Rat Vanguard}}, {{For|...}}) point elsewhere; they are not part of a sentence.
        if (lname is "confuse" or "distinguish" or "for" or "about" or "main" or "see also" or "seealso" or "other uses" or "redirect") return "";
        // A name with its Japanese original ({{Japanese|'''Gwyn'''|グウィン|...|lead=yes}}): the name.
        if (lname is "japanese" or "nihongo" && positional.Count > 0) return positional[0];
        // What an NPC carries ({{NPC Equip|RH1=Frayed Blade|RH1-upg=5|RH1-img=...}}): one "Equipment" row, the item
        // names linked, without the pictures' file names.
        if (lname.Contains("equip"))
        {
            if (ctx.Infobox.Any(r => r.Item1 == "Equipment")) return "";
            var items = named.Where(n => !n.Key.Contains('-') && n.Value.Length > 0).Select(n =>
            {
                // "Knight Shield (Dark Souls III){{!}}Knight Shield" is a link target and its words.
                string v = n.Value.Replace("{{!}}", "|");
                string item = InlineNested(v.Contains("[[") ? v : $"[[{v}]]", ctx).Trim();
                string upg = named.FirstOrDefault(u => u.Key.Equals(n.Key + "-upg", StringComparison.OrdinalIgnoreCase)).Value ?? "";
                return upg.Length > 0 && upg != "0" ? $"{item} +{upg}" : item;
            }).Where(i => i.Length > 0).ToList();
            if (items.Count > 0) ctx.Infobox.Add(("Equipment", string.Join("\n", items)));
            return "";
        }

        // Any big template at the top can be the infobox, but not an achievement box or a navigation box.
        bool notInfobox = lname.Contains("achievement") || lname.Contains("trophy") || lname.Contains("nav");
        // A small template with a picture is an item's infobox too ({{Ring|image=...|found=...|effect=...}}), also
        // when a table or tabs wrap it.
        bool withPicture = named.Count >= 3 && named.Any(n => IsImageKey(n.Key) && !CaptionKey().IsMatch(n.Key) && FileNames().IsMatch(n.Value));
        if (lname.Contains("infobox") || (ctx.Infobox.Count == 0 && !notInfobox && (topLevel && named.Count >= 4 || withPicture)))
        {
            foreach (var (key, value) in named)
            {
                // "'''Varg'''<br>" on its own line: one line break, not a blank line.
                string v = BlankLines().Replace(InlineNested(InfoboxValue(value), ctx), "\n").Trim();
                if (IsImageKey(key))
                {
                    if (!CaptionKey().IsMatch(key)) ctx.MainImages.AddRange(FileNames().Matches(value).Select(m => m.Value));
                    continue;
                }
                if (v.Length == 0) continue;
                ctx.Infobox.Add((Label(key), v));
            }
            return "";
        }

        string? quoteText = null;
        if (QuoteName().IsMatch(lname))
            quoteText = named.FirstOrDefault(n => n.Key is "text" or "quote" or "description" or "1").Value ?? positional.FirstOrDefault();
        else if (named.Count == 0 && positional.Count == 1 && positional[0].Length > 60)
            quoteText = positional[0];
        if (quoteText is { Length: > 0 })
        {
            string q = InlineNested(quoteText.Replace("<br>", "\n").Replace("<br/>", "\n").Replace("<br />", "\n"), ctx);
            ctx.Quotes.Add($"[indent][i][color=#d8cfbd]{q.Trim()}[/color][/i][/indent]");
            return $"\n\u0001Q{ctx.Quotes.Count - 1}\n";
        }
        // Small inline helpers whose only argument is the word to show.
        if (InlineName().IsMatch(lname) && positional.Count > 0) return positional[^1];
        // Game-name templates ({{SotFS|1}}, {{DS3}}) stand for the game's name; their arguments are variants.
        if (GameNames.TryGetValue(lname, out var gameName)) return gameName;
        // Unknown link-style helpers in a sentence ({{DS1|location}}, {{Term|covenant}}): keep the word they show.
        if (midText && named.Count == 0 && positional.Count is 1 or 2 && positional[^1] is { Length: > 0 and <= 40 } word && !word.Contains('\n') && !word.All(char.IsDigit))
            return word;
        return "";
    }

    static readonly Dictionary<string, string> GameNames = new()
    {
        ["sotfs"] = "Scholar of the First Sin", ["ds1"] = "Dark Souls", ["dsr"] = "Dark Souls Remastered", ["ptde"] = "Prepare to Die Edition",
        ["ds2"] = "Dark Souls II", ["ds3"] = "Dark Souls III", ["aota"] = "Artorias of the Abyss",
        ["aoa"] = "Ashes of Ariandel", ["trc"] = "The Ringed City", ["sfs"] = "Scholar of the First Sin",
        ["dasiisk"] = "Crown of the Sunken King", ["cotsk"] = "Crown of the Sunken King",
        ["dasiioik"] = "Crown of the Old Iron King", ["cotoik"] = "Crown of the Old Iron King",
        ["dasiiik"] = "Crown of the Ivory King", ["cotik"] = "Crown of the Ivory King",
    };

    static bool IsImageKey(string key) => ImageKey().IsMatch(key);

    /// <summary>"File:Siegward_of_Catarina.png" -> "Siegward of Catarina.png", as the wiki's file title has it.</summary>
    public static string NormalizeFile(string name)
    {
        // A list of pictures ("A.png, B.png": the wiki.gg infoboxes with variants) arrives one name at a time, each after
        // the first with its separator in front.
        string n = name.Trim().TrimStart(',', ';', ' ').Replace('_', ' ');
        int colon = n.IndexOf(':');
        if (colon > 0 && n[..colon].Trim().ToLowerInvariant() is "file" or "image" or "media") n = n[(colon + 1)..].Trim();
        return n.Length == 0 ? n : char.ToUpperInvariant(n[0]) + n[1..];
    }

    [GeneratedRegex(@"<gallery[^>]*>(.*?)</gallery>", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex Gallery();

    // Lazy: "A.png, B.png, C.png" is three names, not one (a name may hold a comma itself: "Lothric, Younger Prince.png").
    [GeneratedRegex(@"[^|\[\]{}<>\n=:]+?\.(png|jpe?g|gif|webp)\b", RegexOptions.IgnoreCase)]
    private static partial Regex FileNames();

    [GeneratedRegex(@"caption|alt", RegexOptions.IgnoreCase)]
    private static partial Regex CaptionKey();

    /// <summary>"atk_physical" -> "Atk Physical".</summary>
    static string Label(string key)
    {
        var words = key.Replace('_', ' ').Replace('-', ' ').Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return string.Join(' ', words.Select(w => w.Length == 0 ? w : char.ToUpperInvariant(w[0]) + w[1..]));
    }

    /// <summary>
    /// Tidies an infobox field before it is rendered: "5,270&lt;small&gt;(Dragon Aerie)" gets its space; an edition mark
    /// after an entry ("[[Heide's Tower of Flame]] {{SFS}}") becomes a note in brackets, not a stray "Scholar of the
    /// First Sin"; a bracketed note on its own line joins the line above ("'''Ornstein'''&lt;br /&gt;(if killed
    /// last)"), and a bold name over one short value reads "Ornstein: 1642/2981" instead of two lines.
    /// </summary>
    static string InfoboxValue(string value)
    {
        string v = SmallAfterWord().Replace(value, " <small>");
        v = EditionMark().Replace(v, m => GameNames.TryGetValue(m.Groups[1].Value.Trim().ToLowerInvariant(), out var name) ? $" ({name})" : m.Value);
        v = NoteOnItsOwnLine().Replace(v, " $1");
        v = NamedValue().Replace(v, "$1: $2");
        // "'''Ornstein''' (if killed last)<br />[[Leo Ring]]<br />[[Soul of Ornstein]]": the name's links on its line.
        return NamedLinks().Replace(v, m => m.Groups[1].Value.TrimEnd() + ": "
            + string.Join(", ", m.Groups[2].Captures.Select(c => c.Value.Trim())));
    }

    static string InlineNested(string text, Context ctx)
    {
        string s = ExtractBlocks(text, ctx, topLevel: false);
        // Blocks inside an inline value (a quote in an infobox field) are kept as their text.
        s = BlockMarker().Replace(s, m => m.Groups[1].Value == "Q" ? ctx.Quotes[int.Parse(m.Groups[2].Value)] : "");
        string joined = string.Join("\n", s.Split('\n').Select(l => Inline(ListLine().Match(l) is { Success: true } li ? "•  " + li.Groups[2].Value.Trim() : l.Trim(), ctx)).Where(l => l.Length > 0));
        // "15,860 <br /> 5,709": no spaces around the line break the <br> became.
        return Spaces().Replace(SpacedBreak().Replace(joined, "\n"), " ");
    }

    /// <param name="nested">A table inside a table cell; Godot cannot nest tables, so its rows become lines of text in the outer cell.</param>
    static string Table(string body, Context ctx, bool nested = false)
    {
        var rows = new List<List<(string Text, bool Header)>>();
        List<(string, bool)>? row = null;
        var lines = body.Split('\n');
        for (int li = 0; li < lines.Length; li++)
        {
            string line = lines[li].Trim();
            if (line.Length == 0) continue;
            // A template over several lines stays in its cell; its "|name = ..." lines are not cells.
            while (Opens(line) > 0 && li + 1 < lines.Length) line += "\n" + lines[++li];
            if (line.StartsWith("{|"))
            {
                int depth = 1, end = li + 1;
                for (; end < lines.Length && depth > 0; end++)
                {
                    string l = lines[end].TrimStart();
                    if (l.StartsWith("{|")) depth++;
                    else if (l.StartsWith("|}")) depth--;
                }
                string inner = Table(string.Join('\n', lines[(li + 1)..Math.Max(li + 1, end - 1)]), ctx, nested: true);
                if (row == null) { row = []; rows.Add(row); }
                if (row.Count == 0) row.Add((inner, false));
                else row[^1] = (row[^1].Item1 + "\n" + inner, row[^1].Item2);
                li = end - 1;
                continue;
            }
            if (line.StartsWith("|+")) continue; // caption
            if (line.StartsWith("|-")) { row = null; continue; }
            if (line[0] is '|' or '!')
            {
                bool header = line[0] == '!';
                if (row == null) { row = []; rows.Add(row); }
                foreach (var cell in line[1..].Split(header ? "!!" : "||"))
                {
                    // "style=... | content": the part before a single '|' is cell formatting.
                    var bits = SplitTopLevel(cell, '|');
                    string content = bits.Count > 1 ? string.Join("|", bits.Skip(1)) : bits[0];
                    row.Add((InlineNested(content, ctx), header));
                }
            }
            else if (row is { Count: > 0 })
            {
                // A cell's text continuing on the next line.
                var (t, h) = row[^1];
                row[^1] = (t + " " + InlineNested(line, ctx), h);
            }
        }
        rows.RemoveAll(r => r.All(c => c.Text.Trim().Length == 0));
        if (rows.Count == 0) return "";
        if (nested)
            return string.Join("\n", rows.Select(r => string.Join("  —  ", r.Where(c => c.Text.Length > 0).Select(c => c.Header ? $"[b]{c.Text}[/b]" : c.Text))));
        int cols = rows.Max(r => r.Count);
        var sb = new StringBuilder($"[table={cols}]");
        foreach (var r in rows)
            for (int c = 0; c < cols; c++)
            {
                var (t, h) = c < r.Count ? r[c] : ("", false);
                sb.Append("[cell padding=6,2,6,2]").Append(h ? $"[b][color=#c9a55c]{t}[/color][/b]" : t).Append("[/cell]");
            }
        return sb.Append("[/table]").ToString();
    }

    /// <summary>How many more "{{" than "}}" a line has.</summary>
    static int Opens(string line) => Regex.Count(line, @"\{\{") - Regex.Count(line, @"\}\}");

    /// <summary>Splits on <paramref name="sep"/> outside [[...]], {{...}} and {|...|}.</summary>
    static List<string> SplitTopLevel(string s, char sep)
    {
        var parts = new List<string>();
        int depthLink = 0, depthTpl = 0, last = 0;
        for (int i = 0; i < s.Length; i++)
        {
            if (Starts(s, i, "[[")) { depthLink++; i++; }
            else if (Starts(s, i, "]]") && depthLink > 0) { depthLink--; i++; }
            else if (Starts(s, i, "{{")) { depthTpl++; i++; }
            else if (Starts(s, i, "}}") && depthTpl > 0) { depthTpl--; i++; }
            else if (s[i] == sep && depthLink == 0 && depthTpl == 0)
            {
                parts.Add(s[last..i]);
                last = i + 1;
            }
        }
        parts.Add(s[last..]);
        return parts;
    }

    static int TopLevelIndexOf(string s, char c)
    {
        int depth = 0;
        for (int i = 0; i < s.Length; i++)
        {
            if (Starts(s, i, "[[") || Starts(s, i, "{{")) { depth++; i++; }
            else if ((Starts(s, i, "]]") || Starts(s, i, "}}")) && depth > 0) { depth--; i++; }
            else if (s[i] == c && depth == 0) return i;
        }
        return -1;
    }

    /// <summary>One line of running text: links, bold/italic, HTML tags, entities. Output is escaped BBCode.</summary>
    static string Inline(string text, Context ctx)
    {
        var sb = new StringBuilder();
        bool bold = false, italic = false;
        int i = 0;
        while (i < text.Length)
        {
            if (Starts(text, i, "[["))
            {
                int end = MatchBraces(text, i, "[[", "]]");
                if (end < 0) { sb.Append("[lb]"); i++; continue; }
                sb.Append(WikiLink(text[(i + 2)..(end - 2)], ctx, text, ref end));
                i = end;
                continue;
            }
            if (text[i] == '[' && ExternalLink().Match(text, i) is { Success: true } ext && ext.Index == i)
            {
                string url = ext.Groups[1].Value, label = ext.Groups[2].Success ? ext.Groups[2].Value.Trim() : url;
                sb.Append($"[url=web:{UrlParam(url)}]{Escape(WebUtility.HtmlDecode(label))}[/url]");
                i += ext.Length;
                continue;
            }
            if (Starts(text, i, "'''''"))
            {
                sb.Append(bold ? "[/b]" : "[b]").Append(italic ? "[/i]" : "[i]");
                bold = !bold; italic = !italic; i += 5; continue;
            }
            if (Starts(text, i, "'''")) { sb.Append(bold ? "[/b]" : "[b]"); bold = !bold; i += 3; continue; }
            if (Starts(text, i, "''")) { sb.Append(italic ? "[/i]" : "[i]"); italic = !italic; i += 2; continue; }
            if (text[i] == '<' && HtmlTag().Match(text, i) is { Success: true } tag && tag.Index == i)
            {
                sb.Append(Html(tag.Groups[1].Value == "/", tag.Groups[2].Value.ToLowerInvariant()));
                i += tag.Length;
                continue;
            }
            if (text[i] == '&' && Entity().Match(text, i) is { Success: true } ent && ent.Index == i)
            {
                sb.Append(Escape(WebUtility.HtmlDecode(ent.Value)));
                i += ent.Length;
                continue;
            }
            sb.Append(text[i] == '[' ? "[lb]" : text[i].ToString());
            i++;
        }
        if (italic) sb.Append("[/i]");
        if (bold) sb.Append("[/b]");
        return sb.ToString();
    }

    static string Html(bool closing, string name) => name switch
    {
        "br" => "\n",
        "b" or "strong" => closing ? "[/b]" : "[b]",
        "i" or "em" => closing ? "[/i]" : "[i]",
        "u" => closing ? "[/u]" : "[u]",
        "s" or "del" or "strike" => closing ? "[/s]" : "[s]",
        "code" or "tt" => closing ? "[/code]" : "[code]",
        _ => "",
    };

    static string WikiLink(string inner, Context ctx, string text, ref int end)
    {
        var parts = SplitTopLevel(inner, '|');
        string target = parts[0].Trim();
        string lt = target.TrimStart(':').ToLowerInvariant();
        bool special = lt.StartsWith("file:") || lt.StartsWith("image:") || lt.StartsWith("media:") || lt.StartsWith("category:");
        // [[:Category:Locations|location]] is a visible link in MediaWiki: keep its words (no page here to open).
        if (special && target.StartsWith(':')) return Inline(parts.Count > 1 ? string.Join("|", parts.Skip(1)) : PipeTrick(target), ctx);
        if (special)
        {
            if (!lt.StartsWith("category:")) ctx.Images.Add(target.TrimStart(':')[(target.TrimStart(':').IndexOf(':') + 1)..]);
            return "";
        }
        // Interwiki and language links ("w:c:...", "es:...") have no page here: keep their words.
        bool interwiki = InterwikiPrefix().IsMatch(lt);
        string label = parts.Count > 1 ? string.Join("|", parts.Skip(1)) : target.TrimStart(':');
        if (parts.Count > 1 && label.Length == 0) label = PipeTrick(target);
        // Link trail: [[Ring]]s -> "Rings" as one link.
        var trail = LinkTrail().Match(text, end);
        if (trail.Success && trail.Index == end) { label += trail.Value; end += trail.Length; }
        string shown = Inline(label, ctx);
        if (interwiki) return shown;
        string page = target.TrimStart(':');
        int hash = page.IndexOf('#');
        if (hash == 0) return shown; // same-page section
        if (hash > 0) page = page[..hash];
        page = page.Replace('_', ' ').Trim();
        if (page.Length == 0) return shown;
        page = char.ToUpperInvariant(page[0]) + page[1..];
        ctx.Links.Add(page);
        return $"[url=page:{UrlParam(page)}]{shown}[/url]";
    }

    /// <summary>[[Darksign (Dark Souls III)|]] shows "Darksign".</summary>
    static string PipeTrick(string target) => Regex.Replace(target, @"\s*\([^)]*\)\s*$", "").Split(':')[^1];

    [GeneratedRegex(@"<!--.*?(-->|$)", RegexOptions.Singleline)]
    private static partial Regex Comment();

    [GeneratedRegex(@"<ref[^>/]*/>|<ref[^>]*>.*?</ref>", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex RefTag();

    [GeneratedRegex(@"<(gallery|references|math|timeline|imagemap|mainpage-\w+|inputbox|poem|syntaxhighlight|score|nowiki|youtube|video)[^>]*>.*?</\1>|<references\s*/>", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex DropTags();

    [GeneratedRegex(@"<tabber[^>]*>(.*?)</tabber>", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex Tabber();

    /// <summary>"Regular =" before a tab's content.</summary>
    [GeneratedRegex(@"^\s*[^=\n{}\[\]|]*=")]
    private static partial Regex TabLabel();

    [GeneratedRegex(@"</?(noinclude|includeonly|onlyinclude)[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex NoIncludeTags();

    [GeneratedRegex(@"__[A-Z]+__")]
    private static partial Regex BehaviorSwitch();

    [GeneratedRegex(@"^\u0001([QT])(\d+)$")]
    private static partial Regex BlockMarker();

    [GeneratedRegex(@"^(={2,6})(.+?)\1\s*$")]
    private static partial Regex Heading();

    [GeneratedRegex(@"^([*#:;]+)(.*)$")]
    private static partial Regex ListLine();

    [GeneratedRegex(@"\n{3,}")]
    private static partial Regex MultiBlank();

    /// <summary>Runs of spaces inside text, but not the two after a list bullet.</summary>
    [GeneratedRegex(@"(?<=[^\s•–]) {2,}")]
    private static partial Regex Spaces();

    [GeneratedRegex(@" *\n *")]
    private static partial Regex SpacedBreak();

    [GeneratedRegex(@"\n{2,}")]
    private static partial Regex BlankLines();

    [GeneratedRegex(@"(?<=[^\s>])<small>", RegexOptions.IgnoreCase)]
    private static partial Regex SmallAfterWord();

    /// <summary>A game-name template after text on the same line: "[[Heide's Tower of Flame]] {{SFS}}".</summary>
    [GeneratedRegex(@"(?<=\S)[ \t]*\{\{\s*([A-Za-z0-9]+)\s*(\|[^{}]*)?\}\}")]
    private static partial Regex EditionMark();

    /// <summary>"[[Dragon King Greataxe]]&lt;small&gt;&lt;br /&gt;(if tail is severed)&lt;/small&gt;": the note, with or without its small tags.</summary>
    [GeneratedRegex(@"\s*(?:<small>\s*)?<br\s*/?>\s*(?:<small>\s*)?(\([^()<>\n]{1,40}\))(?:\s*</small>)?(?=\s*(<br|$))", RegexOptions.IgnoreCase)]
    private static partial Regex NoteOnItsOwnLine();

    /// <summary>"'''Smough'''&lt;br&gt;2645/4094": a bold name, then one short plain value (no link, no markup) on its own line.</summary>
    [GeneratedRegex(@"('''[^'<>\n]{1,30}''')\s*<br\s*/?>\s*([^\s<>\[\]{}'][^<>\[\]{}\n]{0,30}?)(?=\s*(<br|$))", RegexOptions.IgnoreCase)]
    private static partial Regex NamedValue();

    /// <summary>A bold name (with an optional bracketed note) over lines that are each one link.</summary>
    [GeneratedRegex(@"('''[^'<>\n]{1,30}'''[^<>\[\]\n]{0,40})(?:\s*<br\s*/?>\s*(\[\[[^\[\]\n]+\]\]))+?(?=\s*<br\s*/?>\s*'''|\s*$)", RegexOptions.IgnoreCase)]
    private static partial Regex NamedLinks();

    [GeneratedRegex(@"\[/?[a-z_]+(=[^\]]*)?( [^\]]*)?\]")]
    private static partial Regex BbTag();

    [GeneratedRegex(@"\G\[((?:https?:)?//[^\s\]]+)(?:\s+([^\]]*))?\]")]
    private static partial Regex ExternalLink();

    [GeneratedRegex(@"\G<(/?)([a-zA-Z]+)(\s[^>]*)?/?>")]
    private static partial Regex HtmlTag();

    [GeneratedRegex(@"\G&(#\d+|#x[0-9a-fA-F]+|[a-zA-Z]+);")]
    private static partial Regex Entity();

    [GeneratedRegex(@"\G[a-z]+")]
    private static partial Regex LinkTrail();

    [GeneratedRegex(@"^(w|wikipedia|wiktionary|c|commons|[a-z]{2}(-[a-z]+)?):")]
    private static partial Regex InterwikiPrefix();

    [GeneratedRegex(@"quote|description|desc\b|itemtext|ingame|in-game|flavor|flavour|lore")]
    private static partial Regex QuoteName();

    [GeneratedRegex(@"^(nowrap|small|big|sic|color|colour|font|abbr|tooltip|nobr|nw|text|ds\d? ?link|link|l)$")]
    private static partial Regex InlineName();

    [GeneratedRegex(@"image|icon|caption|^img|img$|^file|^picture|^gallery", RegexOptions.IgnoreCase)]
    private static partial Regex ImageKey();
}
