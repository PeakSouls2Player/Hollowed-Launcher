using DSCollection.Core.Lore;
using DSCollection.Core.Model;
using DSCollection.Core.Wiki;
using DSCollection.Launcher.UI.Shell;
using Godot;

namespace DSCollection.Launcher.UI.Codex;

/// <summary>
/// The Lore tab: item and boss descriptions in the games' own words. Only what the character has found shows by
/// default (an item in any save's inventory, a boss felled); "Show what you haven't found" reveals the rest.
/// Each entry links to the same item in the other games and to its wiki page.
/// </summary>
public partial class LoreView : HBoxContainer
{
    static readonly (string Label, ItemCategory? Category, bool Bosses)[] Filters =
    [
        ("Everything", null, false), ("Bosses", null, true), ("Weapons", ItemCategory.Weapon, false), ("Armor", ItemCategory.Armor, false),
        ("Rings", ItemCategory.Ring, false), ("Items", ItemCategory.Goods, false), ("Spells", ItemCategory.Spell, false),
    ];

    readonly CodexPage _page;
    LoreCodex? _codex;
    LineEdit _search = null!;
    ItemList _list = null!;
    OptionButton _filter = null!;
    CheckButton _spoilers = null!;
    Label _count = null!;
    VBoxContainer _content = null!;
    ScrollContainer _scroll = null!;
    readonly List<object> _rows = [];
    double _searchDelay = -1;

    public LoreView(CodexPage page) => _page = page;

    public LoreView() : this(null!) { }

    public override void _Ready()
    {
        AddThemeConstantOverride("separation", 22);
        var (col, search, list) = CodexUi.ListColumn("Search names and descriptions…");
        _search = search;
        _list = list;
        _filter = new OptionButton();
        foreach (var (label, _, _) in Filters) _filter.AddItem(label);
        _filter.ItemSelected += _ => Refresh();
        col.AddChild(_filter);
        col.MoveChild(_filter, 1);
        _spoilers = new CheckButton { Text = "Show what you haven't found" };
        _spoilers.Toggled += _ => Refresh();
        col.AddChild(_spoilers);
        _count = Ui.Label("", "DimLabel");
        _count.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        col.AddChild(_count);
        AddChild(col);

        var (card, content, scroll) = CodexUi.ReadingPane();
        _content = content;
        _scroll = scroll;
        AddChild(card);

        _search.TextChanged += _ => _searchDelay = 0.2;
        _list.ItemSelected += i => { if (i < _rows.Count) ShowRow(_rows[(int)i]); };
    }

    public override void _Process(double delta)
    {
        if (_searchDelay < 0) return;
        _searchDelay -= delta;
        if (_searchDelay < 0) Refresh();
    }

    public void Rebuild(LoreCodex codex)
    {
        _codex = codex;
        if (IsNodeReady()) Refresh();
    }

    public void Refresh()
    {
        _searchDelay = -1;
        if (_codex is not { } codex) return;
        _list.Clear();
        _rows.Clear();
        var (_, category, bosses) = Filters[Math.Max(0, _filter.Selected)];
        bool all = _spoilers.ButtonPressed;
        string q = _search.Text.Trim();
        var game = _page.World;

        if (bosses)
        {
            foreach (var b in codex.Bosses.Where(b => game == null || b.Boss.Game == game)
                         .Where(b => q.Length == 0 || b.Boss.Name.Contains(q, StringComparison.OrdinalIgnoreCase)))
            {
                if (!all && !b.Boss.Felled) continue;
                _rows.Add(b);
                int i = _list.AddItem($"{b.Boss.Name}   ·  {CodexUi.Short(b.Boss.Game)}");
                if (!b.Boss.Felled) _list.SetItemCustomFgColor(i, LauncherTheme.TextDim);
            }
        }
        else
        {
            foreach (var e in codex.Search(q, game, category, unlockedOnly: !all).Take(1500))
            {
                _rows.Add(e);
                int i = _list.AddItem($"{e.Name}   ·  {CodexUi.Short(e.Game)}");
                if (!codex.IsUnlocked(e)) _list.SetItemCustomFgColor(i, LauncherTheme.TextDim);
            }
        }

        int total = codex.Entries.Count(e => game == null || e.Game == game);
        int found = codex.UnlockedCount(game);
        int felled = codex.Bosses.Count(b => (game == null || b.Boss.Game == game) && b.Boss.Felled);
        _count.Text = total == 0
            ? "No game texts found. The Codex reads them from your installs and unpacked data (see Settings)."
            : $"{found:N0} of {total:N0} descriptions found · {felled} lords felled";
        if (_rows.Count == 0) ShowEmpty(total == 0);
    }

    /// <summary>Searches everything, found or not, and opens the first hit (DSC_CODEX=lore:&lt;name&gt; screenshots).</summary>
    public void Open(string name)
    {
        _spoilers.SetPressedNoSignal(true);
        _search.Text = name;
        Refresh();
        if (_rows.Count == 0) return;
        _list.Select(0);
        ShowRow(_rows[0]);
    }

    void ClearPane()
    {
        foreach (var c in _content.GetChildren()) c.QueueFree();
        _scroll.ScrollVertical = 0;
    }

    void ShowEmpty(bool noTexts)
    {
        ClearPane();
        var note = CodexUi.Wrapped(noTexts
            ? "The lore comes from the games' own text files on this PC, and none were found."
            : _spoilers.ButtonPressed ? "Nothing matches." : "Nothing found here yet. Pick things up, fell lords, and their stories gather here.", "ItalicLabel");
        // A width of its own: laid out while the tab is still hidden, a wrapped label can end up a letter wide.
        note.CustomMinimumSize = new Vector2(360, 0);
        _content.AddChild(note);
    }

    void ShowRow(object row)
    {
        if (row is LoreEntry e) ShowEntry(e);
        else if (row is BossLore b) ShowBoss(b);
    }

    void Heading(string caption, string title)
    {
        _content.AddChild(Ui.Label(caption, "Caption"));
        var t = CodexUi.Wrapped(title, "TitleLabel");
        t.AddThemeFontSizeOverride("font_size", 34);
        _content.AddChild(t);
        _content.AddChild(Ui.Rule(600, jewel: true));
    }

    void ShowEntry(LoreEntry e)
    {
        if (_codex is not { } codex) return;
        ClearPane();
        bool unlocked = codex.IsUnlocked(e);
        Heading($"{WorldStyle.For(e.Game).Title}  ·  {CategoryName(e.Category).ToUpperInvariant()}{(unlocked ? "" : "  ·  NOT FOUND YET")}", e.Name);
        if (e.Effect is { Length: > 0 } effect) _content.AddChild(CodexUi.Wrapped(effect, "ItalicLabel"));
        var row = Ui.HBox(20);
        var icon = CodexUi.Picture(new Vector2(160, 160));
        row.AddChild(icon);
        var text = CodexUi.Rich(21, selectable: true);
        text.Text = Wikitext.Escape(e.Text);
        if (!unlocked) text.Modulate = new Color(1, 1, 1, 0.75f);
        row.AddChild(text);
        _content.AddChild(row);
        Picture(e, icon);
        var counterparts = codex.Counterparts(e).ToList();
        Links(e.Name, e.Game, counterparts, e);
        if (_page.Data is { } data)
        {
            var items = counterparts.Select(o => (o.Name, o.Game)).Prepend((e.Name, e.Game)).ToList();
            ItemSourcesView.Fill(_content, () => data.Sources.Across(items, e.Game), (meta, game) => _page.FollowLink(meta, game));
        }
    }

    void ShowBoss(BossLore b)
    {
        if (_codex is not { } codex) return;
        ClearPane();
        Heading($"{WorldStyle.For(b.Boss.Game).Title}  ·  {b.Boss.Area.ToUpperInvariant()}  ·  {(b.Boss.Felled ? "FELLED" : "NOT YET FELLED")}", b.Boss.Name);
        var portrait = CodexUi.Picture(new Vector2(560, 300));
        _content.AddChild(portrait);
        _page.LoadPicture(b.Boss.Name, b.Boss.Game, portrait);
        if (b.Soul != null && (b.Boss.Felled || _spoilers.ButtonPressed))
        {
            _content.AddChild(Ui.Label(b.Soul.Name.ToUpperInvariant(), "Caption"));
            var row = Ui.HBox(20);
            var icon = CodexUi.Picture(new Vector2(120, 120));
            row.AddChild(icon);
            var text = CodexUi.Rich(21);
            text.Text = Wikitext.Escape(b.Soul.Text);
            row.AddChild(text);
            _content.AddChild(row);
            Picture(b.Soul, icon);
        }
        else if (b.Soul != null)
            _content.AddChild(CodexUi.Wrapped("Fell this lord to read their soul's story.", "ItalicLabel"));
        else
            _content.AddChild(CodexUi.Wrapped("This lord leaves no soul of their own; the wiki tells their story.", "ItalicLabel"));
        Links(b.Boss.Name, b.Boss.Game, []);
    }

    void Links(string name, Game game, List<LoreEntry> counterparts, LoreEntry? item = null)
    {
        var row = Ui.HBox(10);
        if (counterparts.Count > 0)
        {
            row.AddChild(Ui.Label("ALSO IN", "Caption"));
            foreach (var other in counterparts.GroupBy(o => o.Game).Select(g => g.First()))
                row.AddChild(CodexUi.SmallButton(WorldStyle.For(other.Game).Title, () => ShowEntry(other)));
        }
        row.AddChild(Ui.Spacer());
        // Gear and spells the planner knows: straight into the plan on the Builds tab.
        if (item != null && _page.Builds?.ItemFor(item.Game, item.Category, item.Id) is { } gear)
            row.AddChild(CodexUi.SmallButton("Plan a build with it", () => _page.PlanWith(gear)));
        row.AddChild(CodexUi.SmallButton("Read on the wiki", () => _page.OpenWikiPage(name, game)));
        _content.AddChild(row);
    }

    /// <summary>
    /// The item's picture: the game's own menu icon when the unpacked data has it (DS3), otherwise the main picture
    /// of the item's wiki page (cached on this PC). The game icon wins whichever arrives first.
    /// </summary>
    void Picture(LoreEntry e, TextureRect icon)
    {
        bool fromGame = false;
        if (e.Game == Game.Ds3 && e.Category != ItemCategory.Spell)
            Inventory.InventoryData.Icon(e.Game, new InventoryItem(e.Category, e.Id, 1), tex =>
            {
                if (!IsInstanceValid(icon)) return;
                fromGame = true;
                icon.Texture = tex;
                icon.Visible = true;
            });
        if (!fromGame) _page.LoadPicture(e.Name, e.Game, icon, () => fromGame);
    }

    static string CategoryName(ItemCategory c) => c switch
    {
        ItemCategory.Goods => "Item",
        ItemCategory.Spell => "Spell",
        _ => c.ToString(),
    };
}
