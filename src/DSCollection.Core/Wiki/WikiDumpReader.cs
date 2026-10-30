using System.Text.RegularExpressions;
using System.Xml;

namespace DSCollection.Core.Wiki;

/// <summary>Reads the article pages of a MediaWiki XML export (Special:Export or a database dump), streaming.</summary>
public static partial class WikiDumpReader
{
    /// <summary>One page; <paramref name="RedirectTo"/> is set for a redirect.</summary>
    public sealed record Entry(WikiPage Page, string? RedirectTo);

    public static IEnumerable<Entry> Read(Stream xml, string sourceId)
    {
        using var reader = XmlReader.Create(xml, new XmlReaderSettings { IgnoreWhitespace = true, DtdProcessing = DtdProcessing.Ignore });
        while (reader.ReadToFollowing("page"))
        {
            using var page = reader.ReadSubtree();
            string title = "", text = "";
            string? ns = null, redirect = null;
            long rev = 0;
            DateTimeOffset ts = default;
            // ReadElementContentAsString already moves to the next node, so the loop must not Read() past it.
            bool positioned = false;
            while (positioned || page.Read())
            {
                positioned = false;
                if (page.NodeType != XmlNodeType.Element) continue;
                string Content() { positioned = true; return page.ReadElementContentAsString(); }
                switch (page.LocalName)
                {
                    case "title": title = Content(); break;
                    case "ns": ns = Content(); break;
                    case "redirect": redirect = page.GetAttribute("title"); break;
                    // The page's own id sits directly under <page>; the one inside <revision> is the revision's.
                    case "id" when rev == 0 && page.Depth >= 2: long.TryParse(Content(), out rev); break;
                    case "timestamp": DateTimeOffset.TryParse(Content(), out ts); break;
                    case "text": text = Content(); break;
                }
            }
            if (ns != null && ns != "0") continue;
            var wikiPage = new WikiPage(sourceId, title, rev, ts, CategoriesOf(text), text);
            yield return new Entry(wikiPage, redirect);
        }
    }

    /// <summary>[[Category:Name]] and [[Category:Name|sort key]] links in the page text.</summary>
    public static List<string> CategoriesOf(string wikitext) =>
        CategoryRegex().Matches(wikitext).Select(m => m.Groups[1].Value.Trim().Replace('_', ' ')).Distinct().ToList();

    [GeneratedRegex(@"\[\[\s*Category\s*:\s*([^\]|]+)(?:\|[^\]]*)?\]\]", RegexOptions.IgnoreCase)]
    private static partial Regex CategoryRegex();
}
