using DSCollection.Core.Lore;
using DSCollection.Launcher.UI.Shell;
using Godot;

namespace DSCollection.Launcher.UI.Codex;

/// <summary>
/// The NPC Quests tab: the characters worth following in each game, where they are first met, what is easy to
/// miss, and their questline from the wiki as steps to tick. Ticks are kept on this PC (npc-quests.json).
/// A step that names a boss the character has felled is marked, as a hint that the story has moved on.
/// </summary>
public partial class NpcView : HBoxContainer
{
    readonly CodexPage _page;
    LineEdit _search = null!;
    ItemList _list = null!;
    Label _hint = null!;
    VBoxContainer _content = null!;
    ScrollContainer _scroll = null!;
    readonly List<Npc> _rows = [];
    Npc? _shown;

    public NpcView(CodexPage page) => _page = page;

    public NpcView() : this(null!) { }

    public override void _Ready()
    {
        AddThemeConstantOverride("separation", 22);
        var (col, search, list) = CodexUi.ListColumn("Find an NPC…");
        _search = search;
        _list = list;
        _hint = Ui.Label("", "DimLabel");
        _hint.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        col.AddChild(_hint);
        AddChild(col);
        var (card, content, scroll) = CodexUi.ReadingPane();
        _content = content;
        _scroll = scroll;
        AddChild(card);
        _search.TextChanged += _ => Refresh();
        _list.ItemSelected += i => { if (i < _rows.Count) ShowNpc(_rows[(int)i]); };
    }

    NpcQuests? Quests => _page.Data?.Npcs;

    List<QuestStep> StepsOf(Npc npc) =>
        NpcQuests.StepsFrom(_page.Data?.Wiki.Find(npc.WikiTitle, npc.Game), _page.Bosses().Where(b => b.Game == npc.Game).Select(b => b.Name));

    public void Refresh()
    {
        if (Quests is not { } quests) return;
        _list.Clear();
        _rows.Clear();
        string q = _search.Text.Trim();
        foreach (var npc in quests.Npcs.Where(n => (_page.World == null || n.Game == _page.World) && (q.Length == 0 || n.Name.Contains(q, StringComparison.OrdinalIgnoreCase))))
        {
            var steps = StepsOf(npc);
            int done = quests.DoneCount(npc, steps);
            _rows.Add(npc);
            string progress = steps.Count > 0 ? $"   {done}/{steps.Count}" : "";
            int i = _list.AddItem($"{npc.Name}   ·  {CodexUi.Short(npc.Game)}{progress}");
            if (steps.Count > 0 && done == steps.Count) _list.SetItemCustomFgColor(i, LauncherTheme.Accent);
        }
        bool wiki = _page.Data?.Wiki.IsEmpty == false;
        _hint.Text = wiki ? "Steps come from each NPC's page on the wiki. Tick them as you go."
            : "Download the wiki (Wiki tab) to see each NPC's steps.";
        if (_shown != null && _rows.Contains(_shown)) ShowNpc(_shown);
        else if (_rows.Count > 0) ShowNpc(_rows[0]);
    }

    void ShowNpc(Npc npc)
    {
        if (Quests is not { } quests) return;
        _shown = npc;
        foreach (var c in _content.GetChildren()) c.QueueFree();

        _content.AddChild(Ui.Label($"{WorldStyle.For(npc.Game).Title}{(npc.FirstMet is { } where ? "  ·  FIRST MET: " + where.ToUpperInvariant() : "")}", "Caption"));
        var title = CodexUi.Wrapped(npc.Name, "TitleLabel");
        title.AddThemeFontSizeOverride("font_size", 34);
        _content.AddChild(title);
        _content.AddChild(Ui.Rule(600, jewel: true));
        var portrait = CodexUi.Picture(new Vector2(560, 280));
        _content.AddChild(portrait);
        _page.LoadPicture(npc.WikiTitle, npc.Game, portrait);
        if (npc.WatchOut is { } warn)
        {
            var w = CodexUi.Wrapped("Watch out: " + warn, "BodyLabel");
            w.AddThemeColorOverride("font_color", LauncherTheme.Danger);
            _content.AddChild(w);
        }

        var steps = StepsOf(npc);
        var felled = _page.Bosses().Where(b => b.Game == npc.Game && b.Felled).Select(b => b.Name).ToHashSet();
        if (steps.Count == 0)
            _content.AddChild(CodexUi.Wrapped(_page.Data?.Wiki.IsEmpty == false
                ? "The wiki page has no questline section to turn into steps. Read the full page below."
                : "Download the wiki in the Wiki tab to list this NPC's steps.", "ItalicLabel"));
        foreach (var step in steps)
        {
            var row = Ui.HBox(10);
            var tick = new CheckBox { ButtonPressed = quests.IsDone(npc, step), FocusMode = FocusModeEnum.None, SizeFlagsVertical = SizeFlags.ShrinkBegin };
            tick.Toggled += on => { quests.SetDone(npc, step, on); UpdateListRow(npc); };
            row.AddChild(tick);
            var text = CodexUi.Rich(18);
            text.Text = step.Bbcode;
            text.MetaClicked += meta => _page.FollowLink(meta.AsString(), npc.Game);
            row.AddChild(text);
            _content.AddChild(row);
            var done = step.Bosses.Where(felled.Contains).ToList();
            if (done.Count > 0)
            {
                var hint = Ui.Label($"YOU HAVE FELLED {string.Join(", ", done).ToUpperInvariant()}", "Caption");
                hint.AddThemeColorOverride("font_color", LauncherTheme.Accent);
                _content.AddChild(Ui.Margin(hint, 34, -6, 0, 0));
            }
        }
        var links = Ui.HBox(10);
        links.AddChild(Ui.Spacer());
        links.AddChild(CodexUi.SmallButton("Read the full page", () => _page.OpenWikiPage(npc.WikiTitle, npc.Game)));
        _content.AddChild(links);
        if (steps.Count > 0)
        {
            var credit = Ui.Label("Steps from the wiki's questline section; see the full page for its credit and license.", "DimLabel");
            _content.AddChild(credit);
        }
    }

    void UpdateListRow(Npc npc)
    {
        int i = _rows.IndexOf(npc);
        if (i < 0 || Quests is not { } quests) return;
        var steps = StepsOf(npc);
        int done = quests.DoneCount(npc, steps);
        _list.SetItemText(i, $"{npc.Name}   ·  {CodexUi.Short(npc.Game)}   {done}/{steps.Count}");
        _list.SetItemCustomFgColor(i, done == steps.Count ? LauncherTheme.Accent : LauncherTheme.Text);
    }
}
