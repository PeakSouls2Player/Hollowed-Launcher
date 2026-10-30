using DSCollection.Core.Model;
using Godot;

namespace DSCollection.Launcher.UI.Shell;

/// <summary>
/// Lords felled in each world, from the save's defeat flags in play order with the death count.
/// Main bosses first; optional and DLC bosses are marked. No boss art ships with the launcher (see
/// docs: boss images are FromSoftware's), so the cards are typographic.
/// </summary>
public partial class BossesPage : Control
{
    readonly Roster _roster;
    Game _game;
    readonly Dictionary<Game, Button> _tabs = new();
    Label _tally = null!, _deaths = null!, _who = null!;
    VBoxContainer _list = null!;
    ScrollContainer _scroll = null!;

    public event Action<Game>? WorldFocused;

    public BossesPage(Roster roster, Game game)
    {
        _roster = roster;
        _game = game;
    }

    public BossesPage() : this(null!, Game.Ds3) { }

    public override void _Ready()
    {
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        var col = Ui.VBox(18);
        var margin = Ui.Margin(col, 96, 36, 96, 28);
        margin.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(margin);

        var head = Ui.HBox(28);
        var titles = Ui.VBox(0);
        titles.AddChild(Ui.Label("LORDS FELLED", "Caption"));
        _tally = Ui.Label("", "TitleLabel");
        titles.AddChild(_tally);
        _who = Ui.Label("", "ItalicLabel");
        titles.AddChild(_who);
        head.AddChild(titles);
        head.AddChild(Ui.Spacer());
        var deathsBox = Ui.VBox(0);
        deathsBox.AddChild(Ui.Label("DEATHS", "Caption", HorizontalAlignment.Right));
        _deaths = Ui.Label("", "TitleLabel", HorizontalAlignment.Right);
        deathsBox.AddChild(_deaths);
        head.AddChild(deathsBox);
        col.AddChild(head);

        var tabs = Ui.HBox(28);
        var group = new ButtonGroup();
        foreach (var style in WorldStyle.All)
        {
            var g = style.Game;
            var b = new Button { Text = style.Title, ThemeTypeVariation = "NavButton", ToggleMode = true, ButtonGroup = group, MouseDefaultCursorShape = CursorShape.PointingHand };
            b.Pressed += () => { Show(g); WorldFocused?.Invoke(g); };
            _tabs[g] = b;
            tabs.AddChild(b);
        }
        col.AddChild(tabs);
        col.AddChild(Ui.Rule(1400));

        _scroll = new ScrollContainer { SizeFlagsVertical = SizeFlags.ExpandFill, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        _list = Ui.VBox(22);
        _list.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _scroll.AddChild(_list);
        col.AddChild(_scroll);

        _roster.Changed += Rebuild;
        Show(_game);
    }

    public override void _ExitTree() => _roster.Changed -= Rebuild;

    /// <summary>Follows the world chosen on Home.</summary>
    public void Show(Game game)
    {
        _game = game;
        if (_tabs.TryGetValue(game, out var tab)) tab.SetPressedNoSignal(true);
        Rebuild();
    }

    void Rebuild()
    {
        if (_list == null) return;
        _list.QueueFreeChildren();
        var bosses = BossList.For(_game);
        var c = _roster.Of(_game)?.Character;
        var felled = c?.BossesDefeated.ToHashSet() ?? [];
        int main = bosses.Count(b => !b.Optional && !b.Dlc), mainFelled = bosses.Count(b => !b.Optional && !b.Dlc && felled.Contains(b.Id));
        _tally.Text = $"{bosses.Count(b => felled.Contains(b.Id))} / {bosses.Count}";
        _who.Text = c == null ? (_roster.ProblemOf(_game) ?? "No character") : $"{c.Name}  ·  {mainFelled} of {main} required lords  ·  {WorldStyle.For(_game).Realm}";
        _deaths.Text = c?.Deaths?.ToString("N0") ?? "—";

        if (bosses.Count == 0)
        {
            _list.AddChild(Ui.Label("No boss list found (data/bosses).", "DimLabel"));
            return;
        }

        // One grid in play order (the TSVs are in play order); each card names its area.
        var grid = new GridContainer { Columns = 4, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        grid.AddThemeConstantOverride("h_separation", 12);
        grid.AddThemeConstantOverride("v_separation", 12);
        foreach (var boss in bosses) grid.AddChild(Card(boss, felled.Contains(boss.Id)));
        _list.AddChild(grid);
        Ui.EnterPage(_list, reduceMotion: true);
    }

    static Control Card(BossEntry boss, bool felled)
    {
        var card = new PanelContainer { ThemeTypeVariation = felled ? "CardFelled" : "CardDim", CustomMinimumSize = new Vector2(330, 74), SizeFlagsHorizontal = SizeFlags.ExpandFill };
        var col = Ui.VBox(2);
        card.AddChild(col);
        var area = Ui.Label(boss.Area.ToUpperInvariant(), "Caption");
        area.ClipText = true;
        area.AddThemeFontSizeOverride("font_size", 10);
        col.AddChild(area);
        var top = Ui.HBox(8);
        var name = Ui.Label(boss.Name, "BodyLabel");
        name.AddThemeColorOverride("font_color", felled ? LauncherTheme.Bone : new Color(LauncherTheme.Text, 0.5f));
        name.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        name.ClipText = true;
        name.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        name.TooltipText = boss.Name;
        name.MouseFilter = MouseFilterEnum.Pass;
        top.AddChild(name);
        if (felled) top.AddChild(new TextureRect { Texture = LauncherTheme.Diamond(10, LauncherTheme.Accent), StretchMode = TextureRect.StretchModeEnum.KeepCentered });
        col.AddChild(top);
        var tags = new List<string> { felled ? "FELLED" : "NOT YET" };
        if (boss.Dlc) tags.Add("DLC");
        else if (boss.Optional) tags.Add("OPTIONAL");
        var tagLabel = Ui.Label(string.Join("  ·  ", tags), "Caption");
        if (!felled) tagLabel.AddThemeColorOverride("font_color", new Color(LauncherTheme.TextDim, 0.6f));
        col.AddChild(tagLabel);
        return card;
    }
}
