using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Launch.Classic;
using Godot;

namespace DSCollection.Launcher.UI.Shell;

/// <summary>
/// "How it works" over Home: Cross and Classic side by side (each column picks its mode), then for the chosen world
/// what a Classic launch moves on this PC and whether that world is set up for Classic right now. Esc closes it.
/// </summary>
public partial class PlayModeGuidePanel : Control
{
    public event Action<PlayMode>? ModeChosen;

    readonly Func<Game, PlayModeGuide.GameGuide?> _guideFor;
    readonly Dictionary<PlayMode, PanelContainer> _columns = new();
    readonly Dictionary<PlayMode, Button> _choose = new();
    Label _worldCaption = null!, _status = null!;
    VBoxContainer _files = null!;
    PlayMode _mode;
    Game _world;

    public PlayModeGuidePanel(Func<Game, PlayModeGuide.GameGuide?> guideFor) => _guideFor = guideFor;

    public PlayModeGuidePanel() : this(_ => null) { }

    public override void _Ready()
    {
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        MouseFilter = MouseFilterEnum.Stop;
        Visible = false;

        var scrim = new Scrim(0.8f) { MouseFilter = MouseFilterEnum.Stop };
        scrim.GuiInput += e => { if (e is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left }) Close(); };
        AddChild(scrim);

        var card = new PanelContainer { ThemeTypeVariation = "Card" };
        card.AnchorLeft = card.AnchorRight = 0.5f;
        card.AnchorTop = 0;
        card.AnchorBottom = 1;
        card.OffsetLeft = -580;
        card.OffsetRight = 580;
        card.OffsetTop = 12;
        card.OffsetBottom = -12;
        AddChild(card);

        var scroll = new ScrollContainer { HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        card.AddChild(scroll);
        var col = Ui.VBox(6);
        col.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        scroll.AddChild(Ui.Margin(col, 12, 6, 18, 6));

        var head = Ui.HBox(12);
        var titles = Ui.VBox(0);
        titles.AddChild(Ui.Label("TWO WAYS TO PLAY", "Caption"));
        var guideTitle = Ui.Label("Cross Mode or Classic", "TitleLabel");
        guideTitle.AddThemeFontSizeOverride("font_size", 32);
        titles.AddChild(guideTitle);
        head.AddChild(titles);
        head.AddChild(Ui.Spacer());
        var close = new Button { Text = "Close  ×", ThemeTypeVariation = "NavButton", MouseDefaultCursorShape = CursorShape.PointingHand, SizeFlagsVertical = SizeFlags.ShrinkBegin };
        close.Pressed += Close;
        head.AddChild(close);
        col.AddChild(head);
        col.AddChild(Wrapped("The mode chosen on Home decides how the next Travel starts. Nothing moves until you travel, and whatever a Classic launch moves goes back as soon as the game closes.", "ItalicLabel"));
        col.AddChild(Ui.Margin(Ui.Rule(1080, jewel: true), 0, 2, 0, 4));

        var columns = Ui.HBox(20);
        columns.AddChild(Column(PlayMode.Collection, "Cross Mode", PlayModeChooser.Tagline(PlayMode.Collection)));
        columns.AddChild(Column(PlayMode.Classic, "Classic", PlayModeChooser.Tagline(PlayMode.Classic)));
        col.AddChild(columns);

        col.AddChild(Ui.Margin(Ui.Rule(1080), 0, 14, 0, 8));
        _worldCaption = Ui.Label("", "Caption");
        col.AddChild(_worldCaption);
        _status = Wrapped("", "BodyLabel");
        col.AddChild(_status);
        _files = Ui.VBox(10);
        col.AddChild(Ui.Margin(_files, 0, 8, 0, 4));
        col.AddChild(Ui.Margin(Wrapped("Both sides are copied and checked before anything is replaced, nothing moves while a game is running, and if the launcher or PC stops halfway the next start finishes putting your Cross files back.", "DimLabel"), 0, 10, 0, 0));
    }

    Control Column(PlayMode mode, string title, string tagline)
    {
        var panel = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsStretchRatio = 1, MouseDefaultCursorShape = CursorShape.PointingHand };
        panel.GuiInput += e => { if (e is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left }) Choose(mode); };
        _columns[mode] = panel;
        var col = Ui.VBox(4);
        col.MouseFilter = MouseFilterEnum.Ignore;
        panel.AddChild(col);
        var name = Ui.Label(title, "TitleLabel");
        name.AddThemeFontSizeOverride("font_size", 26);
        col.AddChild(name);
        col.AddChild(Ui.Label(tagline, "ItalicLabel"));
        col.AddChild(Ui.Margin(Ui.Rule(480), 0, 4, 0, 4));
        // The same words as "How will you play?", so the two never disagree.
        foreach (var (head, body) in mode == PlayMode.Classic ? PlayModeChooser.ClassicPoints : PlayModeChooser.CrossPoints)
        {
            col.AddChild(Ui.Label(head, "Caption"));
            var text = Wrapped(body, "BodyLabel");
            text.AddThemeFontSizeOverride("font_size", 16);
            text.AddThemeConstantOverride("line_spacing", 0);
            col.AddChild(Ui.Margin(text, 0, -2, 0, 2));
        }
        col.AddChild(new Control { SizeFlagsVertical = SizeFlags.ExpandFill, MouseFilter = MouseFilterEnum.Ignore });
        var choose = new Button { ThemeTypeVariation = "PrimaryButton", MouseDefaultCursorShape = CursorShape.PointingHand, SizeFlagsHorizontal = SizeFlags.Fill, CustomMinimumSize = new Vector2(0, 42) };
        choose.Pressed += () => Choose(mode);
        _choose[mode] = choose;
        col.AddChild(Ui.Margin(choose, 0, 4, 0, 0));
        return panel;
    }

    static Label Wrapped(string text, string variation)
    {
        var l = Ui.Label(text, variation);
        l.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        l.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        l.MouseFilter = MouseFilterEnum.Ignore;
        return l;
    }

    void Choose(PlayMode mode)
    {
        if (mode != _mode) ModeChosen?.Invoke(mode);
    }

    /// <summary>Opens the guide on <paramref name="mode"/> for <paramref name="world"/>.</summary>
    public void Open(PlayMode mode, Game world)
    {
        _world = world;
        Show(mode);
        Visible = true;
        Modulate = new Color(1, 1, 1, 0);
        CreateTween().TweenProperty(this, "modulate:a", 1f, Accessibility.Seconds(0.25f)).SetTrans(Tween.TransitionType.Sine);
        _choose[mode == PlayMode.Classic ? PlayMode.Collection : PlayMode.Classic].GrabFocus();
    }

    /// <summary>Marks the mode in play (the switch on Home changed it, or a column was picked) and redraws the world part.</summary>
    public void Show(PlayMode mode)
    {
        _mode = mode;
        if (_status == null) return;
        foreach (var (m, panel) in _columns)
        {
            bool on = m == mode;
            panel.AddThemeStyleboxOverride("panel", LauncherTheme.Box(on ? LauncherTheme.PanelRaised : new Color(LauncherTheme.Panel, 0.4f), on ? LauncherTheme.Accent : LauncherTheme.Border, on ? 2 : 1, 3, 18));
            panel.Modulate = new Color(1, 1, 1, on ? 1f : 0.7f);
            var b = _choose[m];
            b.Text = on ? "Current mode" : m == PlayMode.Classic ? "Switch to Classic" : "Switch to Cross Mode";
            b.Disabled = on;
        }
        ShowWorld();
    }

    void ShowWorld()
    {
        _files.QueueFreeChildren();
        _worldCaption.Text = $"On this PC  ·  {WorldStyle.For(_world).Title}";
        var g = _guideFor(_world);
        if (g == null)
        {
            _status.Text = "The files for this world could not be read. Check the install and save folders in Options.";
            return;
        }
        _status.Text = g.Status;
        _status.AddThemeColorOverride("font_color", g.Blocked ? LauncherTheme.Danger : LauncherTheme.Text);
        foreach (var f in g.Files)
        {
            var row = Ui.HBox(16);
            var marker = new TextureRect { Texture = LauncherTheme.Diamond(8, f.Blocks ? LauncherTheme.Danger : LauncherTheme.AccentDim), StretchMode = TextureRect.StretchModeEnum.KeepCentered, CustomMinimumSize = new Vector2(12, 24), SizeFlagsVertical = SizeFlags.ShrinkBegin };
            row.AddChild(marker);
            var text = Ui.VBox(0);
            text.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            var name = Ui.Label(f.Name, "BodyLabel");
            if (f.Path.Length > 0) name.TooltipText = f.Path;
            name.MouseFilter = MouseFilterEnum.Pass;
            text.AddChild(name);
            var now = Wrapped("Now: " + f.Now, "DimLabel");
            text.AddChild(now);
            var classic = Wrapped("In Classic: " + f.InClassic, "DimLabel");
            if (f.Blocks) classic.AddThemeColorOverride("font_color", LauncherTheme.Danger);
            text.AddChild(classic);
            row.AddChild(text);
            _files.AddChild(row);
        }
    }

    public void Close()
    {
        if (!Visible) return;
        var t = CreateTween();
        t.TweenProperty(this, "modulate:a", 0f, Accessibility.Seconds(0.15f));
        t.TweenCallback(Callable.From(() => Visible = false));
    }

    public override void _UnhandledInput(InputEvent e)
    {
        if (!Visible || !IsVisibleInTree()) return;
        if (e.IsActionPressed("ui_cancel"))
        {
            Close();
            AcceptEvent();
        }
    }
}
