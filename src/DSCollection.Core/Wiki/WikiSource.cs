namespace DSCollection.Core.Wiki;

/// <summary>
/// A community wiki the Codex copies pages from. Only openly licensed wikis belong here: their text may be copied with
/// attribution (license name, link to the license, link back to each page). Images and videos on these wikis are not
/// covered by the text license (they are mostly FromSoftware's screenshots), so the Codex keeps text only.
/// See docs/research/wiki.md for the license check.
/// </summary>
/// <param name="Id">Short folder-safe id, e.g. "fandom".</param>
/// <param name="ApiUrl">The MediaWiki api.php endpoint.</param>
/// <param name="PageUrl">Prefix that a page title (spaces as underscores) is appended to.</param>
/// <param name="DefaultGame">The game a page belongs to when nothing on the page says otherwise; null for a wiki
/// covering all three games.</param>
public sealed record WikiSource(
    string Id,
    string Name,
    string ApiUrl,
    string PageUrl,
    string License,
    string LicenseUrl,
    DSCollection.Core.Model.Game? DefaultGame = null)
{
    /// <summary>The Dark Souls Wiki on Fandom: all three games (DS2 and DS3 pages carry "(Dark Souls II)" etc.). CC BY-SA 3.0.</summary>
    public static readonly WikiSource Fandom = new(
        "fandom", "Dark Souls Wiki (Fandom)",
        "https://darksouls.fandom.com/api.php", "https://darksouls.fandom.com/wiki/",
        "CC BY-SA 3.0", "https://creativecommons.org/licenses/by-sa/3.0/");

    /// <summary>The Dark Souls II Wiki on wiki.gg: DS2 only. CC BY-SA 4.0.</summary>
    public static readonly WikiSource Ds2WikiGg = new(
        "ds2wikigg", "Dark Souls II Wiki (wiki.gg)",
        "https://darksouls2.wiki.gg/api.php", "https://darksouls2.wiki.gg/wiki/",
        "CC BY-SA 4.0", "https://creativecommons.org/licenses/by-sa/4.0/",
        DSCollection.Core.Model.Game.Ds2);

    /// <summary>
    /// Sources the Codex imports by default. Fextralife is deliberately absent: its content is not openly licensed and
    /// its robots.txt forbids automated fetches.
    /// </summary>
    public static readonly IReadOnlyList<WikiSource> Defaults = [Fandom, Ds2WikiGg];

    public static WikiSource? ById(string id) =>
        Defaults.FirstOrDefault(s => s.Id.Equals(id, StringComparison.OrdinalIgnoreCase));

    public string UrlOf(string title) => PageUrl + Uri.EscapeDataString(title.Replace(' ', '_')).Replace("%2F", "/").Replace("%3A", ":");

    public string HistoryUrlOf(string title) => UrlOf(title) + "?action=history";
}
