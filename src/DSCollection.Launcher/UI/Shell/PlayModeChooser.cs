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

    static readonly (string Head, string Body)[] CrossPoints =
    [
        ("Your character", "One hero, carried between Dark Souls, Dark Souls II and Dark Souls III. Level, stats, weapons, armour, spells and souls go with you."),
        ("The games", "The Collection's changes are on: shared items, gear ported between games, the difficulty tiers and the bonfire travel menu."),
        ("Your saves", "Before each journey the launcher writes your hero into that game's save, and reads it back when you quit. A backup is kept every time."),
        ("Starting", "Straight into the world: no logos, no title screen."),
        ("Online", "Only with other Collection players, from the Online tab."),
    ];

    static readonly (string Head, string Body)[] ClassicPoints =
    [
        ("Your characters", "Each game keeps its own. Pick or create one on the game's title screen, as usual."),
        ("The games", "Untouched: no mods, nothing added, started through Steam like normal."),
        ("Your saves", "Kept apart from Cross Mode. The launcher puts Classic's own save in place for the session and puts Cross Mode's back when you quit. The first time, Classic starts from your save as it was before the launcher first wrote to it, so your own characters are there and the Cross one isn't."),
        ("Starting", "The game's own logos and title screen."),
        ("Online", "The official servers, as normal."),
    ];

    PlayMode _current;
    bool _forTravel;
    readonly Dictionary<PlayMode, Button> _buttons = new();
    Label _footer = null!;

    public override void _Ready()
    {
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        MouseFilter = MouseFilterEnum.Stop;
        Visible = false;

        AddChild(new ColorRect { Color = new Color(0.01f, 0.008f, 0.006f, 0.86f), AnchorRight = 1, AnchorBottom = 1, MouseFilter = MouseFilterEnum.Ignore });

        var center = new CenterContainer { AnchorRight = 1, AnchorBottom = 1, MouseFilter = MouseFilterEnum.Ignore };
        AddChild(center);
        var col = Ui.VBox(10);
        center.AddChild(col);

        var heading = new Label { Text = "HOW WILL YOU PLAY?", HorizontalAlignment = HorizontalAlignment.Center };
        heading.AddThemeFontOverride("font", LauncherTheme.DisplayWide);
        heading.AddThemeFontSizeOverride("font_size", 30);
        heading.AddThemeColorOverride("font_color", LauncherTheme.Bone);
        col.AddChild(heading);
        var rule = new CenterContainer();
        rule.AddChild(Ui.Rule(420, jewel: true));
        col.AddChild(rule);
        col.AddChild(Ui.Label("Both keep your progress. Switching never touches the other mode's characters.", "ItalicLabel", HorizontalAlignment.Center));

        var cards = Ui.HBox(28);
        cards.Alignment = BoxContainer.AlignmentMode.Center;
        cards.AddChild(BuildCard(PlayMode.Collection, CrossPoints));
        cards.AddChild(BuildCard(PlayMode.Classic, ClassicPoints));
        col.AddChild(Ui.Margin(cards, 0, 18, 0, 8));

        var foot = Ui.HBox(20);
        foot.Alignment = BoxContainer.AlignmentMode.Center;
        _footer = Ui.Label("", "DimLabel", HorizontalAlignment.Center);
        foot.AddChild(_footer);
        var back = new Button { Text = "Back", ThemeTypeVariation = "NavButton", MouseDefaultCursorShape = CursorShape.PointingHand };
        back.Pressed += Close;
        foot.AddChild(back);
        col.AddChild(foot);
    }

    Control BuildCard(PlayMode mode, (string Head, string Body)[] points)
    {
        var card = new PanelContainer { ThemeTypeVariation = "Card", CustomMinimumSize = new Vector2(540, 0) };
        var col = Ui.VBox(6);
        card.AddChild(col);

        var title = Ui.Label(Title(mode).ToUpperInvariant(), "TitleLabel");
        title.AddThemeFontSizeOverride("font_size", 34);
        col.AddChild(title);
        col.AddChild(Ui.Label(Tagline(mode), "ItalicLabel"));
        col.AddChild(Ui.Margin(Ui.Rule(500), 0, 6, 0, 6));

        foreach (var (head, body) in points)
        {
            col.AddChild(Ui.Label(head.ToUpperInvariant(), "Caption"));
            var text = Ui.Label(body, "BodyLabel");
            text.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            text.CustomMinimumSize = new Vector2(500, 0);
            text.AddThemeFontSizeOverride("font_size", 17);
            col.AddChild(Ui.Margin(text, 0, 0, 0, 8));
        }

        var choose = new Button { ThemeTypeVariation = "PrimaryButton", SizeFlagsHorizontal = SizeFlags.Fill, MouseDefaultCursorShape = CursorShape.PointingHand };
        choose.Pressed += () => Choose(mode);
        _buttons[mode] = choose;
        col.AddChild(Ui.Margin(choose, 0, 8, 0, 0));
        return card;
    }

    /// <summary>Shows the chooser with <paramref name="current"/> marked. <paramref name="forTravel"/>: the buttons read "Play …".</summary>
    public void Open(PlayMode current, bool forTravel)
    {
        _current = current;
        _forTravel = forTravel;
        foreach (var (mode, b) in _buttons)
            b.Text = (forTravel ? $"PLAY {Title(mode)}" : mode == current ? $"{Title(mode)}  ·  CURRENT" : $"USE {Title(mode)}").ToUpperInvariant();
        _footer.Text = forTravel
            ? "Choose once; change it any time from the mode under Travel or in Settings."
            : $"Now: {Title(current)}. Change it any time; it applies from the next journey.";
        Visible = true;
        Modulate = new Color(1, 1, 1, 0);
        CreateTween().TweenProperty(this, "modulate:a", 1f, Accessibility.Seconds(0.3f)).SetTrans(Tween.TransitionType.Sine);
        _buttons[current].CallDeferred(Control.MethodName.GrabFocus);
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
