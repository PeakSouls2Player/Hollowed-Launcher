using DSCollection.Core.Model;
using DSCollection.Launcher.Model;
using DSCollection.Launcher.Model.Journey;
using DSCollection.Launcher.UI.Shell;
using Godot;

namespace DSCollection.Launcher.UI.Journey;

/// <summary>
/// "Welcome back": the card over the launcher after a trip into a world, with what the trip did (time, souls, levels,
/// lords felled, deaths, bonfires lit, achievements). Several trips in a row (travel from game to game) show one block
/// each, newest first. A or Continue closes it, Y or View journey opens the Journey page. Modal while it is up: it takes
/// the pad and keys itself, so nothing on the page underneath reacts.
/// </summary>
public partial class SessionRecapCard : Control
{
    /// <summary>The player closed the card (either button, B or Esc).</summary>
    public event Action? Closed;
    /// <summary>The player chose View journey (raised after <see cref="Closed"/>).</summary>
    public event Action? JourneyRequested;

    public bool ReduceMotion { get; set; }

    Control _panel = null!;
    VBoxContainer _trips = null!;
    Label _heading = null!;
    Label _subline = null!;
    Button _continue = null!;
    Button _journey = null!;
    bool _closing;

    public override void _Ready()
    {
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        MouseFilter = MouseFilterEnum.Stop;
        Visible = false;

        AddChild(new ColorRect { Color = new Color(0.01f, 0.008f, 0.006f, 0.78f), AnchorRight = 1, AnchorBottom = 1, MouseFilter = MouseFilterEnum.Ignore });

        var center = new CenterContainer { AnchorRight = 1, AnchorBottom = 1, MouseFilter = MouseFilterEnum.Ignore };
        AddChild(center);
        var card = new PanelContainer { ThemeTypeVariation = "Card", CustomMinimumSize = new Vector2(820, 0) };
        _panel = card;
        center.AddChild(card);
        var col = Ui.VBox(8);
        card.AddChild(Ui.Margin(col, 18, 14, 18, 10));

        col.AddChild(Ui.Label("WELCOME BACK", "Caption", HorizontalAlignment.Center));
        _heading = new Label { HorizontalAlignment = HorizontalAlignment.Center };
        _heading.AddThemeFontOverride("font", LauncherTheme.DisplayWide);
        _heading.AddThemeFontSizeOverride("font_size", 30);
        _heading.AddThemeColorOverride("font_color", LauncherTheme.Bone);
        col.AddChild(_heading);
        _subline = Ui.Label("", "ItalicLabel", HorizontalAlignment.Center);
        col.AddChild(_subline);
        var rule = new CenterContainer();
        rule.AddChild(Ui.Rule(520, jewel: true));
        col.AddChild(rule);

        // Long trip chains scroll; one or two trips fit as they are.
        var scroll = new ScrollContainer { HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, CustomMinimumSize = new Vector2(0, 0) };
        scroll.SizeFlagsVertical = SizeFlags.ExpandFill;
        _trips = Ui.VBox(18);
        _trips.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        scroll.AddChild(_trips);
        col.AddChild(scroll);

        var foot = Ui.HBox(16);
        foot.Alignment = BoxContainer.AlignmentMode.Center;
        _journey = new Button { Text = "VIEW JOURNEY", ThemeTypeVariation = "NavButton", MouseDefaultCursorShape = CursorShape.PointingHand };
        _journey.Pressed += () => Close(journey: true);
        foot.AddChild(_journey);
        _continue = new Button { Text = "CONTINUE", ThemeTypeVariation = "PrimaryButton", CustomMinimumSize = new Vector2(220, 0), MouseDefaultCursorShape = CursorShape.PointingHand };
        _continue.Pressed += () => Close(journey: false);
        foot.AddChild(_continue);
        _journey.FocusNeighborRight = _continue.GetPath();
        _continue.FocusNeighborLeft = _journey.GetPath();
        col.AddChild(Ui.Margin(foot, 0, 10, 0, 0));
    }

    /// <summary>Shows the trips (oldest first, as <see cref="SessionRecaps.Unseen"/> gives them).</summary>
    public void Open(IReadOnlyList<SessionRecap> trips)
    {
        if (trips.Count == 0) return;
        _closing = false;
        foreach (var child in _trips.GetChildren()) child.QueueFree();

        var newest = trips[^1];
        var worlds = trips.Select(t => t.Game).Distinct().ToList();
        _heading.Text = worlds.Count == 1
            ? $"RETURNED FROM {WorldStyle.For(newest.Game).Realm.ToUpperInvariant()}"
            : $"RETURNED FROM {worlds.Count} WORLDS";
        long total = trips.Sum(t => t.PlaySeconds);
        _subline.Text = trips.Count == 1
            ? $"{newest.Name}, {JourneyBook.Clock(total)} in {GameInfo.Of(newest.Game).Name}"
            : $"{newest.Name}, {trips.Count} trips, {JourneyBook.Clock(total)} in all";

        // The trilogy total first when there were several trips, then each trip, newest first.
        if (trips.Count > 1) _trips.AddChild(Totals(trips));
        foreach (var t in trips.Reverse()) _trips.AddChild(Trip(t, showHeader: trips.Count > 1));

        // The card grows with the content, up to most of the window; past that the trips scroll.
        var scroll = (ScrollContainer)_trips.GetParent();
        Callable.From(() =>
        {
            float want = _trips.GetCombinedMinimumSize().Y;
            scroll.CustomMinimumSize = new Vector2(0, Mathf.Min(want, GetViewportRect().Size.Y * 0.62f));
        }).CallDeferred();

        Visible = true;
        Modulate = new Color(1, 1, 1, 0);
        var tween = CreateTween().SetParallel();
        tween.TweenProperty(this, "modulate:a", 1f, ReduceMotion ? 0.15f : 0.45f).SetTrans(Tween.TransitionType.Sine);
        if (!ReduceMotion)
        {
            _panel.PivotOffset = _panel.Size / 2;
            _panel.Scale = new Vector2(0.97f, 0.97f);
            tween.TweenProperty(_panel, "scale", Vector2.One, 0.5f).SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.Out);
        }
        _continue.CallDeferred(Control.MethodName.GrabFocus);
    }

    Control Totals(IReadOnlyList<SessionRecap> trips)
    {
        bool est = trips.Any(t => t.SoulsEstimated);
        var row = Ui.HBox(10);
        row.AddChild(Stat("TIME PLAYED", 0, JourneyBook.Clock(trips.Sum(t => t.PlaySeconds))));
        row.AddChild(Stat("SOULS GAINED", trips.Sum(t => t.Souls), prefix: est ? "~" : ""));
        row.AddChild(Stat("LEVELS", trips.Sum(t => t.Levels), prefix: "+"));
        row.AddChild(Stat("LORDS FELLED", trips.Sum(t => t.Bosses.Count)));
        row.AddChild(Stat("DEATHS", trips.Sum(t => t.Deaths)));
        return row;
    }

    Control Trip(SessionRecap t, bool showHeader)
    {
        var style = WorldStyle.For(t.Game);
        var col = Ui.VBox(8);
        if (showHeader)
        {
            var head = Ui.HBox(10);
            head.AddChild(new TextureRect { Texture = LauncherTheme.Diamond(12, style.Glow), StretchMode = TextureRect.StretchModeEnum.KeepCentered });
            var name = Ui.Label(style.Realm.ToUpperInvariant(), "HeaderSmall");
            name.AddThemeColorOverride("font_color", style.Glow.Lerp(LauncherTheme.Bone, 0.45f));
            head.AddChild(name);
            head.AddChild(Ui.Label($"{style.Title}  ·  {JourneyBook.Clock(t.PlaySeconds)}  ·  back at {t.Returned.LocalDateTime:HH:mm}", "DimLabel"));
            col.AddChild(head);
        }

        var stats = Ui.HBox(10);
        if (!showHeader) stats.AddChild(Stat("TIME PLAYED", 0, JourneyBook.Clock(t.PlaySeconds)));
        stats.AddChild(Stat("SOULS GAINED", t.Souls, prefix: t.SoulsEstimated ? "~" : "",
            tooltip: t.SoulsEstimated ? "Dark Souls keeps no soul memory: souls held plus what the new levels cost." : null));
        stats.AddChild(Stat("LEVELS", t.Levels, prefix: "+", caption: t.Levels > 0 ? $"SL {t.LevelFrom} → {t.LevelTo}" : $"SL {t.LevelTo}"));
        stats.AddChild(Stat("LORDS FELLED", t.Bosses.Count));
        stats.AddChild(Stat("DEATHS", t.Deaths));
        col.AddChild(stats);

        var lists = Ui.HBox(24);
        if (t.Bosses.Count > 0) lists.AddChild(List("LORDS FELLED", t.Bosses, LauncherTheme.Bone));
        if (t.BonfiresLit > 0)
        {
            var names = t.Bonfires.ToList();
            if (t.BonfiresLit > names.Count) names.Add(names.Count == 0 ? Plural(t.BonfiresLit, "bonfire") : $"and {t.BonfiresLit - names.Count} more");
            lists.AddChild(List("BONFIRES LIT", names, LauncherTheme.Text));
        }
        if (t.Achievements.Count > 0) lists.AddChild(List("ACHIEVEMENTS", t.Achievements, LauncherTheme.Accent));
        if (lists.GetChildCount() > 0) col.AddChild(Ui.Margin(lists, 4, 2, 4, 0));
        else if (t.Deaths == 0 && t.Souls == 0 && t.Levels == 0)
            col.AddChild(Ui.Label("A quiet trip: nothing felled, nothing lost.", "ItalicLabel"));
        return col;
    }

    static Control List(string caption, IEnumerable<string> items, Color colour)
    {
        var col = Ui.VBox(3);
        col.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        col.AddChild(Ui.Label(caption, "Caption"));
        foreach (var item in items.Take(8))
        {
            var row = Ui.HBox(8);
            row.AddChild(new TextureRect { Texture = LauncherTheme.Diamond(8, LauncherTheme.AccentDim), StretchMode = TextureRect.StretchModeEnum.KeepCentered });
            var l = Ui.Label(item, "BodyLabel");
            l.AddThemeFontSizeOverride("font_size", 17);
            l.AddThemeColorOverride("font_color", colour);
            row.AddChild(l);
            col.AddChild(row);
        }
        return col;
    }

    /// <summary>A figure tile. The number counts up as the card comes in; <paramref name="text"/> replaces it (play time).</summary>
    Control Stat(string title, long value, string? text = null, string prefix = "", string? caption = null, string? tooltip = null)
    {
        var card = new PanelContainer { ThemeTypeVariation = value > 0 || text != null ? "CardFelled" : "CardDim", SizeFlagsHorizontal = SizeFlags.ExpandFill, TooltipText = tooltip ?? "" };
        var col = Ui.VBox(0);
        card.AddChild(col);
        col.AddChild(Ui.Label(title, "Caption"));
        var v = Ui.Label(text ?? prefix + value.ToString("N0"), "HeaderMedium");
        v.AddThemeFontSizeOverride("font_size", 28);
        v.AddThemeColorOverride("font_color", value > 0 || text != null ? LauncherTheme.Bone : LauncherTheme.TextDim);
        col.AddChild(v);
        if (caption != null) col.AddChild(Ui.Label(caption, "DimLabel"));
        if (text == null && value > 0 && !ReduceMotion)
        {
            v.Text = prefix + "0";
            var t = v.CreateTween();
            t.TweenInterval(0.25);
            t.TweenMethod(Callable.From<double>(x => v.Text = prefix + ((long)Math.Round(x)).ToString("N0")), 0.0, (double)value, 0.9)
                .SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.Out);
        }
        return card;
    }

    void Close(bool journey)
    {
        if (_closing || !Visible) return;
        _closing = true;
        var t = CreateTween();
        t.TweenProperty(this, "modulate:a", 0f, ReduceMotion ? 0.1f : 0.25f);
        t.TweenCallback(Callable.From(() =>
        {
            Visible = false;
            Closed?.Invoke();
            if (journey) JourneyRequested?.Invoke();
        }));
    }

    public override void _Input(InputEvent e)
    {
        if (!Visible || _closing || e is InputEventMouse) return;
        // Modal: keys and the pad act on the card only. A and Enter press the focused button (the GUI does that),
        // left/right move between the two, B and Esc close, Y opens the journey.
        if (e.IsActionPressed("ui_cancel")) Close(journey: false);
        else if (e.IsActionPressed("pad_y")) Close(journey: true);
        else if (e.IsActionPressed("ui_left")) _journey.GrabFocus();
        else if (e.IsActionPressed("ui_right")) _continue.GrabFocus();
        else if (e.IsActionPressed("ui_accept"))
        {
            if (GetViewport().GuiGetFocusOwner() is not Button { } b || !IsAncestorOf(b)) _continue.GrabFocus();
            return;
        }
        else if (!e.IsPressed()) return;
        GetViewport().SetInputAsHandled();
    }

    public override void _Process(double delta)
    {
        // The section and tab bumpers and Menu are read by the pad every frame: pressing one leaves the card.
        if (Visible && !_closing && (Input.IsActionJustPressed("nav_sub_prev") || Input.IsActionJustPressed("nav_sub_next") || Input.IsActionJustPressed("pad_menu")))
            Close(journey: false);
    }

    static string Plural(int n, string word) => n == 1 ? $"1 {word}" : $"{n:N0} {word}s";
}
