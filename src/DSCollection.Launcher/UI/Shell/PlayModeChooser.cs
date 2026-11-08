using DSCollection.Launcher.Model.Launch.Classic;
using Godot;

namespace DSCollection.Launcher.UI.Shell;

/// <summary>
/// "How will you play?": Cross Mode (the one character carried between the three games) or Classic (each game as it
/// shipped, with its own characters), side by side, each saying in plain words what happens to the character, the game
/// files, the saves, online play and the start-up. Shown the first time the player travels, and from
/// <see cref="PlayModeChip"/> and Settings any time after. The launcher root saves the choice
/// (LauncherSettings.PlayMode) and, when the chooser was opened by Travel, carries on with the journey.
/// </summary>
public partial class PlayModeChooser : Control
{
    /// <summary>The mode picked. Not raised on Back.</summary>
    public event Action<PlayMode>? Chosen;
    public event Action? Cancelled;

    public static string Title(PlayMode mode) => mode == PlayMode.Classic ? "Classic" : "Cross Mode";

    public static string Tagline(PlayMode mode) => mode == PlayMode.Classic
        ? "Each game as it shipped, with its own characters"
        : "One character across all three worlds";

    /// <summary>What Cross Mode means, point by point (the chooser and Home's How it works say the same).</summary>
    internal static readonly (string Head, string Body)[] CrossPoints =
    [
        ("Your character", "One hero, carried between Dark Souls, Dark Souls II and Dark Souls III. Level, stats, weapons, armour, spells and souls go with you."),
        ("The games", "The Collection's changes are on: shared items, gear ported between games, the difficulty tiers and the bonfire travel menu."),
        ("Your saves", "Before each journey the launcher writes your hero into that game's save, and reads it back when you quit. A backup is kept every time."),
        ("Starting", "Straight into the world: no logos, no title screen."),
        ("Online", "Only with other Collection players, from the Online tab."),
    ];

    internal static readonly (string Head, string Body)[] ClassicPoints =
    [
        ("Your characters", "Each game keeps its own. Pick or create one on the game's title screen, as usual."),
        ("The games", "Untouched: no mods, nothing added, started through Steam like normal."),
        ("Your saves", "Kept apart from Cross Mode. The first time, Classic starts from your save as it was before the launcher, so your own characters are all there."),
        ("Starting", "The game's own logos and title screen."),
        ("Online", "The official servers, as normal."),
    ];

    PlayMode _current;
    bool _forTravel;
    readonly Dictionary<PlayMode, Button> _buttons = new();
    readonly Dictionary<PlayMode, PanelContainer> _cards = new();
    readonly Dictionary<PlayMode, StyleBoxFlat> _cardStyles = new();
    readonly Dictionary<PlayMode, Label> _badges = new();
    Label _footer = null!;
    Control _sheet = null!;
    Tween? _intro;

    public override void _Ready()
    {
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        MouseFilter = MouseFilterEnum.Stop;
        Visible = false;

        // Over the whole window, nav bar included: the choice is the only thing on screen.
        AddChild(new Scrim(0.86f));

        // Placed by hand (Layout), not in a CenterContainer: containers reset a child's scale, and the sheet scales
        // down to fit a small window.
        var col = Ui.VBox(8);
        _sheet = col;
        AddChild(col);

        col.AddChild(Ui.Label("THE COLLECTION", "Caption", HorizontalAlignment.Center));
        var heading = new Label { Text = "HOW WILL YOU PLAY?", HorizontalAlignment = HorizontalAlignment.Center };
        heading.AddThemeFontOverride("font", LauncherTheme.DisplayWide);
        heading.AddThemeFontSizeOverride("font_size", 32);
        heading.AddThemeColorOverride("font_color", LauncherTheme.Bone);
        col.AddChild(heading);
        var rule = new CenterContainer();
        rule.AddChild(Ui.Rule(420, jewel: true));
        col.AddChild(rule);
        col.AddChild(Ui.Label("Both keep your progress. Switching never touches the other mode's characters.", "ItalicLabel", HorizontalAlignment.Center));

        var cards = Ui.HBox(24);
        cards.Alignment = BoxContainer.AlignmentMode.Center;
        cards.AddChild(BuildCard(PlayMode.Collection, CrossPoints));
        cards.AddChild(BuildCard(PlayMode.Classic, ClassicPoints));
        col.AddChild(Ui.Margin(cards, 0, 16, 0, 10));
        _buttons[PlayMode.Collection].FocusNeighborRight = _buttons[PlayMode.Classic].GetPath();
        _buttons[PlayMode.Classic].FocusNeighborLeft = _buttons[PlayMode.Collection].GetPath();

        var foot = Ui.HBox(28);
        foot.Alignment = BoxContainer.AlignmentMode.Center;
        _footer = Ui.Label("", "ItalicLabel", HorizontalAlignment.Center);
        _footer.AddThemeFontSizeOverride("font_size", 16);
        _footer.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        foot.AddChild(_footer);
        var back = new Button { Text = "Back", ThemeTypeVariation = "NavButton", MouseDefaultCursorShape = CursorShape.PointingHand, SizeFlagsVertical = SizeFlags.ShrinkCenter };
        back.Pressed += Close;
        foot.AddChild(back);
        // Clear of the prompt bar along the window's bottom edge.
        col.AddChild(Ui.Margin(foot, 0, 0, 0, 36));
    }

    Control BuildCard(PlayMode mode, (string Head, string Body)[] points)
    {
        var style = (StyleBoxFlat)LauncherTheme.Box(new Color(0.055f, 0.048f, 0.038f, 0.94f), LauncherTheme.Border, 1, 2, 0);
        style.ContentMarginLeft = style.ContentMarginRight = 26;
        style.ContentMarginTop = 22;
        style.ContentMarginBottom = 22;
        style.ShadowColor = new Color(0, 0, 0, 0.55f);
        style.ShadowSize = 24;
        var card = new PanelContainer { CustomMinimumSize = new Vector2(512, 0), SizeFlagsVertical = SizeFlags.Fill, MouseDefaultCursorShape = CursorShape.PointingHand };
        card.AddThemeStyleboxOverride("panel", style);
        _cards[mode] = card;
        _cardStyles[mode] = style;
        var col = Ui.VBox(4);
        card.AddChild(col);

        // Head: the three emblems (joined for Cross, apart for Classic), the name, the CURRENT mark at the right.
        var top = Ui.HBox(10);
        var emblems = Ui.HBox(mode == PlayMode.Classic ? 14 : 0);
        foreach (var g in new[] { DSCollection.Core.Model.Game.Dsr, DSCollection.Core.Model.Game.Ds2, DSCollection.Core.Model.Game.Ds3 })
        {
            if (mode != PlayMode.Classic && emblems.GetChildCount() > 0)
                emblems.AddChild(new ColorRect { Color = LauncherTheme.AccentDim, CustomMinimumSize = new Vector2(14, 1), SizeFlagsVertical = SizeFlags.ShrinkCenter, MouseFilter = MouseFilterEnum.Ignore });
            emblems.AddChild(GameEmblem.Rect(g, 30));
        }
        top.AddChild(emblems);
        top.AddChild(new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill, MouseFilter = MouseFilterEnum.Ignore });
        var badge = Ui.Label("CURRENT", "Caption");
        badge.AddThemeColorOverride("font_color", LauncherTheme.Accent);
        badge.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        _badges[mode] = badge;
        top.AddChild(badge);
        col.AddChild(Ui.Margin(top, 0, 0, 0, 10));

        var title = Ui.Label(Title(mode).ToUpperInvariant(), "TitleLabel");
        title.AddThemeFontSizeOverride("font_size", 32);
        col.AddChild(title);
        col.AddChild(Ui.Label(Tagline(mode), "ItalicLabel"));
        col.AddChild(Ui.Margin(Ui.Rule(460), 0, 8, 0, 8));

        foreach (var (head, body) in points)
        {
            col.AddChild(Ui.Label(head.ToUpperInvariant(), "Caption"));
            var text = Ui.Label(body, "BodyLabel");
            text.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            text.CustomMinimumSize = new Vector2(460, 0);
            text.AddThemeFontSizeOverride("font_size", 17);
            col.AddChild(Ui.Margin(text, 0, 0, 0, 8));
        }

        // The buttons sit on the same line in both cards, whatever the text above them.
        col.AddChild(new Control { SizeFlagsVertical = SizeFlags.ExpandFill, MouseFilter = MouseFilterEnum.Ignore });
        var choose = new Button { ThemeTypeVariation = "PrimaryButton", SizeFlagsHorizontal = SizeFlags.Fill, MouseDefaultCursorShape = CursorShape.PointingHand, CustomMinimumSize = new Vector2(0, 52) };
        choose.Pressed += () => Choose(mode);
        choose.FocusEntered += () => Light(mode, true);
        choose.FocusExited += () => Light(mode, false);
        _buttons[mode] = choose;
        col.AddChild(Ui.Margin(choose, 0, 10, 0, 0));

        // The whole card is the choice: hover lights it, a click picks it.
        card.MouseEntered += () => Light(mode, true);
        card.MouseExited += () => Light(mode, choose.HasFocus());
        card.GuiInput += e =>
        {
            if (e is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left }) { Choose(mode); card.AcceptEvent(); }
        };
        return card;
    }

    void Light(PlayMode mode, bool on)
    {
        if (!_cardStyles.TryGetValue(mode, out var style)) return;
        var to = on ? LauncherTheme.Accent : mode == _current ? LauncherTheme.AccentDim : LauncherTheme.Border;
        var bg = on ? new Color(0.085f, 0.07f, 0.05f, 0.96f) : new Color(0.055f, 0.048f, 0.038f, 0.94f);
        var t = CreateTween().SetParallel();
        t.TweenProperty(style, "border_color", to, Accessibility.Seconds(0.15f));
        t.TweenProperty(style, "bg_color", bg, Accessibility.Seconds(0.15f));
    }

    /// <summary>Shows the chooser with <paramref name="current"/> marked. <paramref name="forTravel"/>: the buttons read "Play …".</summary>
    public void Open(PlayMode current, bool forTravel)
    {
        _current = current;
        _forTravel = forTravel;
        foreach (var (mode, b) in _buttons)
        {
            b.Text = (forTravel ? $"Play {Title(mode)}" : mode == current ? $"Stay in {Title(mode)}" : $"Switch to {Title(mode)}").ToUpperInvariant();
            _badges[mode].Visible = mode == current;
            _cardStyles[mode].BorderColor = mode == current ? LauncherTheme.AccentDim : LauncherTheme.Border;
        }
        _footer.Text = forTravel
            ? "Choose once. You can change it any time from Home or Settings."
            : "Change it any time. It applies from your next journey.";
        Visible = true;
        Modulate = new Color(1, 1, 1, 0);
        Layout(0.98f);
        var t = _intro = CreateTween();
        t.TweenProperty(this, "modulate:a", 1f, Accessibility.Seconds(0.3f)).SetTrans(Tween.TransitionType.Sine);
        t.Parallel().TweenMethod(Callable.From<float>(Layout), 0.98f, 1f, Accessibility.Seconds(0.35f)).SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.Out);
        _buttons[current].CallDeferred(Control.MethodName.GrabFocus);
    }

    /// <summary>
    /// Centres the sheet at its natural size, shrunk (never grown) to fit the window whole when a small window or a
    /// larger text size leaves too little room. <paramref name="zoom"/>: the opening ease.
    /// </summary>
    void Layout(float zoom)
    {
        if (_sheet == null) return;
        var need = _sheet.GetCombinedMinimumSize();
        _sheet.Size = need;
        var room = Size - new Vector2(32, 24);
        float fit = need.X > 0 && need.Y > 0 ? Mathf.Clamp(Mathf.Min(room.X / need.X, room.Y / need.Y), 0.5f, 1f) : 1f;
        float k = fit * zoom;
        _sheet.Scale = new Vector2(k, k);
        _sheet.Position = ((Size - need * k) / 2).Floor();
    }

    public override void _Process(double delta)
    {
        if (Visible && (_intro == null || !_intro.IsRunning())) Layout(1f);
    }

    void Choose(PlayMode mode)
    {
        FadeOut(() => Chosen?.Invoke(mode));
    }

    void Close() => FadeOut(() => Cancelled?.Invoke());

    void FadeOut(Action then)
    {
        var t = CreateTween();
        t.TweenProperty(this, "modulate:a", 0f, Accessibility.Seconds(0.2f));
        t.TweenCallback(Callable.From(() => { Visible = false; then(); }));
    }

    public override void _UnhandledInput(InputEvent e)
    {
        if (!Visible) return;
        if (e.IsActionPressed("ui_cancel")) { Close(); AcceptEvent(); }
    }

    public bool ForTravel => _forTravel;
}

/// <summary>
/// The current play mode in one line ("CROSS MODE · one character across all three worlds  ›"); pressing it opens the
/// chooser. For Home (under Travel) and Settings.
/// </summary>
public partial class PlayModeChip : Button
{
    public PlayModeChip()
    {
        ThemeTypeVariation = "NavButton";
        Alignment = HorizontalAlignment.Left;
        MouseDefaultCursorShape = CursorShape.PointingHand;
        TooltipText = "Cross Mode: one character across all three games. Classic: each game as it shipped, with its own characters.";
    }

    public void SetMode(PlayMode mode) => Text = $"{PlayModeChooser.Title(mode).ToUpperInvariant()}  ·  {PlayModeChooser.Tagline(mode).ToLowerInvariant()}  ›";
}
