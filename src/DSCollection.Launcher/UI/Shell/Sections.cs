namespace DSCollection.Launcher.UI.Shell;

/// <summary>
/// One tab of a section's header row. It opens <see cref="Page"/> (a name in LauncherRoot.Pages); with
/// <see cref="View"/> &gt;= 0 it opens that view of the page (<see cref="ISectionViews"/>: the Codex's Wiki / Lore /
/// Questlines, the Journey's Overview / Timeline / Achievements). <see cref="Also"/> names further pages the tab stands
/// for (Status: Respec and Covenants, which switch between themselves on the page). <see cref="Quit"/> is System's last
/// entry: it opens no page, it asks "Quit to desktop?".
/// </summary>
public sealed record SectionTab(string Label, string Page, int View = -1, string[]? Also = null, bool Quit = false)
{
    public bool Covers(string page) => Page == page || Also != null && Array.IndexOf(Also, page) >= 0;
}

/// <summary>A section of the launcher: its name, the drawn icon of the quick menu, and its pages as one row of tabs.</summary>
public sealed record Section(string Name, SectionIcon.Kind Icon, string Blurb, params SectionTab[] Tabs);

/// <summary>
/// The launcher's map (the overhaul of 2026-11-16): no permanent top-level row. Home is the bonfire with one menu; each
/// entry opens a section, which is one window with one header: the section's name and its pages as the only row of tabs.
/// The flat page list (LauncherRoot.Pages) is unchanged, so every DSC_PAGE hook and GoToPage(name) still works.
/// </summary>
public static class Sections
{
    public static readonly Section Character = new("Character", SectionIcon.Kind.Character, "Equipment, inventory, attributes and looks",
        new("Equipment", "Character"), new("Inventory", "Inventory"), new("Status", "Respec", Also: ["Covenants"]),
        new("Builds", "Planner"), new("Appearance", "Appearance"));

    public static readonly Section World = new("World", SectionIcon.Kind.World, "Bonfires, the map, lords and merchants",
        new("Warp", "Bonfires"), new("Map", "Map"), new("Lords", "Bosses"), new("Merchants", "Merchants"));

    public static readonly Section Codex = new("Codex", SectionIcon.Kind.Codex, "The wikis, item lore and questlines",
        new("Wiki", "Codex", 0), new("Lore", "Codex", 1), new("Questlines", "Codex", 2));

    public static readonly Section Journey = new("Journey", SectionIcon.Kind.Journey, "Progress, timeline, achievements and photos",
        new("Overview", "Journey", 0), new("Timeline", "Journey", 1), new("Achievements", "Journey", 2), new("Gallery", "Gallery"));

    public static readonly Section Multiplayer = new("Multiplayer", SectionIcon.Kind.Multiplayer, "Co-op and the arena",
        new("Co-op", "Multiplayer"), new("PvP Arena", "PvP"));

    public static readonly Section System = new("System", SectionIcon.Kind.System, "Options, restore points, quit",
        new("Options", "Settings"), new("Restore Points", "Saves"), new("Quit", "", Quit: true));

    /// <summary>In the order of Home's menu and the quick menu.</summary>
    public static readonly IReadOnlyList<Section> All = [Character, World, Codex, Journey, Multiplayer, System];

    /// <summary>The section a page belongs to; null for Home (and names that are not pages).</summary>
    public static Section? Of(string page) => All.FirstOrDefault(s => s.Tabs.Any(t => t.Covers(page)));

    public static Section? Named(string name) => All.FirstOrDefault(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>The tab that shows <paramref name="page"/> at <paramref name="view"/> (the page's first tab when the view has none).</summary>
    public static int TabOf(Section section, string page, int view)
    {
        int first = -1;
        for (int i = 0; i < section.Tabs.Length; i++)
        {
            var t = section.Tabs[i];
            if (!t.Covers(page)) continue;
            if (t.View < 0 || t.View == view) return i;
            if (first < 0) first = i;
        }
        return first;
    }
}

/// <summary>
/// A page whose own views are tabs of its section's header (the Codex: Wiki, Lore, Questlines; the Journey: Overview,
/// Timeline, Achievements), so the window never shows a second row of page tabs.
/// </summary>
public interface ISectionViews
{
    /// <summary>The view shown now, as <see cref="SectionTab.View"/> counts them.</summary>
    int SectionView { get; }

    void ShowSectionView(int view);

    /// <summary>The page changed its view by itself (a link, a search result): the header follows.</summary>
    event Action? SectionViewChanged;
}
