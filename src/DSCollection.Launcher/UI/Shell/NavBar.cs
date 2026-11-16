using Godot;

namespace DSCollection.Launcher.UI.Shell;

/// <summary>
/// The one slim header of a section's window (the overhaul of 2026-11-16; before it this was a permanent bar of seven
/// sections with a second row under it): the sun emblem that opens the quick menu, the section's name, that section's
/// pages as the only row of tabs (LB / RB, Q / E step them), search, and the player's profile on the right. On Home
/// (the bonfire) there is no section: only the emblem and the profile float over the scene. See <see cref="Sections"/>.
/// </summary>
public partial class NavBar : Control
{
    /// <summary>A tab of the header was chosen (clicked, or stepped to with LB / RB).</summary>
    public event Action<SectionTab>? TabChosen;

    /// <summary>The sun emblem was clicked: open the quick menu.</summary>
    public event Action? QuickPressed;

    /// <summary>The launcher is up over a running game (the in-game overlay, F1). Set by LauncherRoot.Overlay through <see cref="SetInGame"/>.</summary>
    public bool InGame { get; private set; }

    /// <summary>
    /// Pages that make no sense over a running game: Home (the hub you Travel from) and Multiplayer (co-op, private
    /// servers, PvP arenas and matchmaking). They are not offered while the launcher is up over a game.
    /// </summary>
    public static readonly HashSet<string> HiddenInGame = ["Home", "Multiplayer", "PvP"];

    /// <summary>
    /// Pages put off for now (Michael 2026-11-07: PvP arenas). Their tab stays in the row, greyed and marked WIP,
    /// but nothing opens them: clicks, LB / RB and <see cref="LauncherRoot"/>'s GoTo all step over them.
    /// </summary>
    public static readonly HashSet<string> Wip = ["PvP"];

    /// <summary>The page can be opened now: it is offered here and is not <see cref="Wip"/>.</summary>
    public bool Enterable(int page) => Shown(page) && !Wip.Contains(_pages[page]);

    // Over a game: a live ember and the running game's name under the section's.
    Control _markGame = null!;
    Label _gameName = null!;
    LiveDot _liveDot = null!;
    // The Back to game chip (LauncherRoot.Overlay hands its button over), right of the character.
    HBoxContainer _backSlot = null!;

    public const float BarHeight = 58;

    // How deep the bar's shade is on the launcher, against 1 over a running game.
    const float OutOfGameShade = 0.8f;

    readonly string[] _pages;
    readonly List<(Button Button, SectionTab Tab)> _tabs = [];
    readonly Dictionary<string, (string Page, int View)> _lastInSection = new();
    HBoxContainer _tabRow = null!;
    Control _sectionBox = null!, _tabBox = null!;
    Label _sectionName = null!;
    Control _bar = null!;
    Label _who = null!, _whoSub = null!;
    Button _emblem = null!;
    StyleBoxTexture _barStyle = null!, _homeStyle = null!;
    PanelContainer _panel = null!;
    TextureRect _homeShade = null!;
    ColorRect? _dim;
    // The bar's bottom edge: a hairline fading out at both ends, in the mode's colour (the game's over a game).
    TextureRect _edge = null!;
    DSCollection.Launcher.Model.Launch.Classic.PlayMode _mode;

    /// <summary>The magnifier was clicked: open Search.</summary>
    public event Action? SearchPressed;
    /// <summary>System's Quit was chosen: LauncherRoot asks "Quit to desktop?" first.</summary>
    public event Action? ExitPressed;

    /// <summary>The profile (face, name and level, top right) was clicked: the root opens the character list under it.</summary>
    public event Action? ProfilePressed;

    Button _profile = null!;
    PanelContainer _portraitFrame = null!;
    TextureRect _portrait = null!;

    /// <summary>The profile's rectangle on screen, for the list that opens under it.</summary>
    public Rect2 ProfileRect => _profile.GetGlobalRect();

    /// <summary>The character's face beside the name (<see cref="ProfilePortrait"/>); null takes the frame away.</summary>
    public void SetPortrait(Texture2D? picture)
    {
        if (!IsInstanceValid(this) || !IsInstanceValid(_portrait)) return;
        _portrait.Texture = picture;
        _portraitFrame.Visible = picture != null;
    }

    int _current = -1, _view = -1;
    Section? _section;
    bool _sectionBuiltInGame;

    public NavBar(params string[] pages) => _pages = pages;

    /// <summary>The section a page belongs to (its own name for Home).</summary>
    public static string GroupOf(string page) => Sections.Of(page)?.Name ?? page;

    /// <summary>The page is offered now: all of them on the launcher, all but <see cref="HiddenInGame"/> over a game.</summary>
    public bool Shown(int page) => page >= 0 && page < _pages.Length && !(InGame && HiddenInGame.Contains(_pages[page]));

    int IndexOf(string page) => Array.IndexOf(_pages, page);

    bool TabShown(SectionTab tab) => tab.Quit ? !InGame : Shown(IndexOf(tab.Page));

    bool TabEnterable(SectionTab tab) => tab.Quit ? !InGame : Enterable(IndexOf(tab.Page));

    public NavBar() : this([]) { }

    // How far the header has tightened to fit the window: 0 as designed, 1 without the bumper glyphs, 2 with the tabs
    // closer, 3 without the profile's second line. Over a game the Back to game chips take a fifth of the bar.
    int _fit;
    bool _many;

    /// <summary>
    /// A narrow window, a larger text size or the chips over a game: the header gives up its least needed parts one by
    /// one before anything can run past the window's edge, and takes them back when there is room again.
    /// </summary>
    public override void _Process(double delta)
    {
        if (_bar == null || !IsInstanceValid(_bar) || Engine.GetProcessFrames() % 10 != 0) return;
        float room = GetViewportRect().Size.X - 56;
        float need = _bar.GetCombinedMinimumSize().X;
        if (need > room && _fit < 3) { _fit++; ApplyFit(); }
        else if (_fit > 0 && need + 260 < room) { _fit--; ApplyFit(); }
    }

    void ApplyFit()
    {
        foreach (var glyph in _tabBox.FindChildren("*", nameof(Pad.PadGlyph), true, false).OfType<Control>()) glyph.GetParent<Control>().Visible = _many && _fit < 1;
        _tabRow.AddThemeConstantOverride("separation", _fit >= 2 ? 16 : 30);
        // Over a game the bar also carries Photo mode and Back to game: the profile keeps its face and name, the level line goes.
        _whoSub.Visible = _fit < 3 && !InGame;
    }

    public override void _Ready()
    {
        // The window's title bar and taskbar entry carry the product name. Not project.godot's config/name: that names
        // Godot's user data folder, which the multiplayer mod root falls back to.
        GetWindow().Title = "Dark Souls Hollowed Collection";
        // Laid over the world like the games' own menu headers: a shade fading down, no box, the world showing through.
        var bg = MenuStyle.Fade(0.86f, 0.42f);
        bg.ModulateColor = new Color(1, 1, 1, OutOfGameShade);
        _barStyle = bg;
        CustomMinimumSize = new Vector2(0, BarHeight);
        // On the bonfire: only a soft shade from the window's top edge that is gone by the bar's foot (no band over the scene).
        _homeStyle = MenuStyle.Fade(0.28f, 0f);
        // Home shades its left side under the menu (HomePage.Scrim): the same shade runs on under the header, so no
        // seam crosses the sky where the page begins.
        _homeShade = new TextureRect
        {
            Texture = new GradientTexture2D
            {
                Gradient = new Gradient { Colors = [new Color(0, 0, 0, 0.62f), new Color(0, 0, 0, 0.62f * 0.55f), new Color(0, 0, 0, 0)], Offsets = [0f, 0.45f, 1f] },
                FillFrom = Vector2.Zero, FillTo = Vector2.Right, Width = 64, Height = 64,
            },
            StretchMode = TextureRect.StretchModeEnum.Scale, ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, MouseFilter = MouseFilterEnum.Ignore,
            AnchorRight = 0.42f, OffsetBottom = BarHeight, Visible = false,
        };
        AddChild(_homeShade);
        var panel = new PanelContainer { AnchorRight = 1, OffsetBottom = BarHeight };
        _panel = panel;
        panel.AddThemeStyleboxOverride("panel", bg);
        AddChild(panel);
        _edge = MenuStyle.Hairline();
        _edge.AnchorRight = 1;
        _edge.OffsetTop = BarHeight - 1;
        _edge.OffsetBottom = BarHeight;
        _edge.Modulate = new Color(ModeStyle.Of(_mode), 0.55f);
        AddChild(_edge);

        var bar = Ui.HBox(0);
        _bar = bar;
        panel.AddChild(Ui.Margin(bar, 24, 0, 32, 0));

        // The sun emblem (the launcher's own icon): the mouse's way into the quick menu, top left on every page.
        _emblem = new Button { Flat = true, FocusMode = FocusModeEnum.None, MouseDefaultCursorShape = CursorShape.PointingHand, CustomMinimumSize = new Vector2(40, 40), SizeFlagsVertical = SizeFlags.ShrinkCenter, TooltipText = "Menu (Tab, or Start on a pad)" };
        foreach (var state in new[] { "normal", "hover", "pressed", "hover_pressed", "focus", "disabled" })
            _emblem.AddThemeStyleboxOverride(state, new StyleBoxEmpty());
        // In worn gold with a trace of its own red and yellow; its full colours under the pointer (SunEmblem).
        var sun = new SunEmblem { Colour = 0.45f };
        sun.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _emblem.AddChild(sun);
        _emblem.MouseEntered += () => sun.Colour = 1f;
        _emblem.MouseExited += () => sun.Colour = 0.45f;
        _emblem.Pressed += () => QuickPressed?.Invoke();
        bar.AddChild(_emblem);

        // The section's name, as the games title a menu window: mixed-case serif, nothing else on the line.
        var names = Ui.VBox(-5);
        names.Alignment = BoxContainer.AlignmentMode.Center;
        names.MouseFilter = MouseFilterEnum.Ignore;
        _sectionName = new Label { VerticalAlignment = VerticalAlignment.Center, MouseFilter = MouseFilterEnum.Ignore };
        _sectionName.AddThemeFontOverride("font", LauncherTheme.Serif);
        _sectionName.AddThemeFontSizeOverride("font_size", 28);
        _sectionName.AddThemeColorOverride("font_color", LauncherTheme.Bone);
        names.AddChild(_sectionName);

        // Over a game: a slow ember pulse (the game is live behind, never paused) and its name, under the section's.
        var live = Ui.HBox(7);
        live.MouseFilter = MouseFilterEnum.Stop;
        live.Visible = false;
        _markGame = live;
        _liveDot = new LiveDot { CustomMinimumSize = new Vector2(8, 8), SizeFlagsVertical = SizeFlags.ShrinkCenter };
        live.AddChild(_liveDot);
        _gameName = new Label { MouseFilter = MouseFilterEnum.Ignore };
        _gameName.AddThemeFontOverride("font", LauncherTheme.SerifItalic);
        _gameName.AddThemeFontSizeOverride("font_size", 14);
        live.AddChild(_gameName);
        names.AddChild(live);
        _sectionBox = Ui.Margin(names, 14, 0, 0, 0);
        bar.AddChild(_sectionBox);

        // The section's pages: the window's only row of tabs.
        var tabBox = Ui.HBox(0);
        _tabBox = tabBox;
        var divider = new ColorRect { Color = new Color(LauncherTheme.Accent, 0.28f), CustomMinimumSize = new Vector2(1, 28), SizeFlagsVertical = SizeFlags.ShrinkCenter, MouseFilter = MouseFilterEnum.Ignore };
        tabBox.AddChild(Ui.Margin(divider, 26, 0, 22, 0));
        tabBox.AddChild(Ui.Margin(new Pad.PadGlyph(Pad.PadButton.LB), 0, 0, 20, 0));
        _tabRow = Ui.HBox(30);
        tabBox.AddChild(_tabRow);
        tabBox.AddChild(Ui.Margin(new Pad.PadGlyph(Pad.PadButton.RB), 20, 0, 0, 0));
        bar.AddChild(tabBox);

        bar.AddChild(Ui.Spacer());

        // The right corner: search, then the character, both drawn to the right edge.
        var corner = Ui.HBox(16);
        corner.Alignment = BoxContainer.AlignmentMode.End;

        // Search, beside the character: a drawn magnifier (UI/Search/SearchPanel.cs), the size of a line of text.
        var search = new Button { Flat = true, FocusMode = FocusModeEnum.None, MouseDefaultCursorShape = CursorShape.PointingHand, CustomMinimumSize = new Vector2(30, 30), SizeFlagsVertical = SizeFlags.ShrinkCenter, TooltipText = "Search everything (Ctrl+K)" };
        var glass = new DSCollection.Launcher.UI.Search.SearchPanel.Magnifier { Colour = new Color(LauncherTheme.Bone, 0.6f) };
        glass.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        glass.OffsetLeft = glass.OffsetTop = 3;
        glass.OffsetRight = glass.OffsetBottom = -3;
        search.AddChild(glass);
        search.MouseEntered += () => { glass.Colour = LauncherTheme.Accent; glass.QueueRedraw(); };
        search.MouseExited += () => { glass.Colour = new Color(LauncherTheme.Bone, 0.6f); glass.QueueRedraw(); };
        search.Pressed += () => SearchPressed?.Invoke();
        corner.AddChild(search);
        // A thin upright rule between the two, like the dividers in the games' status bars.
        var rule = new ColorRect { Color = new Color(LauncherTheme.Accent, 0.28f), CustomMinimumSize = new Vector2(1, 30), SizeFlagsVertical = SizeFlags.ShrinkCenter, MouseFilter = MouseFilterEnum.Ignore };
        corner.AddChild(rule);

        // The character: name over a small line (the world and soul level), both flush right.
        var who = Ui.VBox(0);
        who.Alignment = BoxContainer.AlignmentMode.Center;
        _who = Ui.Label("", "HeaderMedium", HorizontalAlignment.Right);
        _who.AddThemeFontSizeOverride("font_size", 20);
        _who.AddThemeColorOverride("font_color", LauncherTheme.Bone);
        _whoSub = Ui.Label("", "Caption", HorizontalAlignment.Right);
        _whoSub.AddThemeFontSizeOverride("font_size", 11);
        _whoSub.AddThemeColorOverride("font_color", new Color(LauncherTheme.Text, 0.6f));
        who.AddChild(_who);
        who.AddChild(_whoSub);
        // The profile: the name and level with the character's face beside them (LauncherRoot.Profile.cs), one button
        // that opens the list of characters under it. Michael, 2026-11-15: "the player's profile image from their last
        // played game ... clicking there gives a drop down to select another character".
        _profile = new Button { Flat = true, FocusMode = FocusModeEnum.None, MouseDefaultCursorShape = CursorShape.PointingHand, SizeFlagsVertical = SizeFlags.ShrinkCenter, TooltipText = "Your character. Click to choose another." };
        foreach (var state in new[] { "normal", "hover", "pressed", "hover_pressed", "focus", "disabled" })
            _profile.AddThemeStyleboxOverride(state, new StyleBoxEmpty());
        var chip = Ui.HBox(12);
        chip.MouseFilter = MouseFilterEnum.Ignore;
        who.MouseFilter = MouseFilterEnum.Ignore;
        _who.MouseFilter = _whoSub.MouseFilter = MouseFilterEnum.Ignore;
        chip.AddChild(who);
        // The face in a small frame, as the games frame a portrait: dark ground, a thin bronze line.
        _portraitFrame = new PanelContainer { CustomMinimumSize = new Vector2(50, 50), SizeFlagsVertical = SizeFlags.ShrinkCenter, MouseFilter = MouseFilterEnum.Ignore, Visible = false };
        var frame = LauncherTheme.Box(new Color(0.05f, 0.042f, 0.035f, 0.95f), new Color(LauncherTheme.Accent, 0.55f), 1, 2, 0);
        frame.SetContentMarginAll(2);
        _portraitFrame.AddThemeStyleboxOverride("panel", frame);
        _portrait = new TextureRect { ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCovered, TextureFilter = TextureFilterEnum.LinearWithMipmaps, MouseFilter = MouseFilterEnum.Ignore };
        _portraitFrame.AddChild(_portrait);
        chip.AddChild(_portraitFrame);
        _profile.AddChild(chip);
        chip.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        // The button is as large as what it holds (a Button sizes to its own text only).
        void Fit() => _profile.CustomMinimumSize = chip.GetCombinedMinimumSize();
        chip.MinimumSizeChanged += Fit;
        Fit();
        _profile.MouseEntered += () => { _who.AddThemeColorOverride("font_color", LauncherTheme.Accent.Lightened(0.25f)); frame.BorderColor = LauncherTheme.Accent; };
        _profile.MouseExited += () => { _who.AddThemeColorOverride("font_color", LauncherTheme.Bone); frame.BorderColor = new Color(LauncherTheme.Accent, 0.55f); };
        _profile.Pressed += () => ProfilePressed?.Invoke();
        corner.AddChild(_profile);
        bar.AddChild(corner);
        _backSlot = Ui.HBox(0);
        _backSlot.Visible = false;
        bar.AddChild(Ui.Margin(_backSlot, 18, 0, 0, 0));

        SetMode(_mode);
        ShowSection();
    }

    public void SetCharacter(string name, string detail)
    {
        // A save read that finishes after the bar was freed (closing, a rebuilt window) has nothing to update.
        if (!IsInstanceValid(this) || !IsInstanceValid(_who) || !IsInstanceValid(_whoSub)) return;
        _who.Text = name;
        // No character: the small line alone, centred in the bar rather than under an empty name.
        _who.Visible = name.Length > 0;
        _whoSub.Text = detail;
    }

    DSCollection.Core.Model.Game? _tintWorld;

    /// <summary>The world in view: the header's rule takes a trace of its colour (WorldStyle.TintOf), so each game feels at home.</summary>
    public void SetWorld(DSCollection.Core.Model.Game game)
    {
        _tintWorld = game;
        if (_edge != null && IsInstanceValid(_edge) && !InGame) _edge.Modulate = EdgeColour();
    }

    Color EdgeColour() => new(_tintWorld is { } g ? ModeStyle.Of(_mode).Lerp(WorldStyle.TintOf(g), 0.5f) : ModeStyle.Of(_mode), 0.6f);

    /// <summary>Shows the play mode: the header's bottom edge in the mode's gold (Cross) or steel (Classic).</summary>
    public void SetMode(DSCollection.Launcher.Model.Launch.Classic.PlayMode mode)
    {
        _mode = mode;
        if (_edge == null || !IsInstanceValid(_edge)) return;
        if (!InGame) _edge.Modulate = EdgeColour();
    }

    /// <summary>
    /// The header over a running game: a live ember and the game's name under the section's, the Back to game chip right
    /// of the character, and the bar darkens and takes the game's own colour on its edge. Multiplayer's pages and Quit
    /// are not offered there.
    /// </summary>
    public void SetInGame(bool on, string gameName, Color gameColour)
    {
        InGame = on;
        if (_bar == null || !IsInstanceValid(_bar)) return;
        _markGame.Visible = on;
        _gameName.Text = gameName;
        _gameName.AddThemeColorOverride("font_color", gameColour.Lerp(LauncherTheme.Bone, 0.35f));
        _liveDot.Colour = gameColour;
        _liveDot.Pulse(on);
        _markGame.TooltipText = on ? $"{gameName} is running behind this, live: it is never paused. F1, Esc or B goes back to it." : "";
        _sectionName.AddThemeFontSizeOverride("font_size", on ? 23 : 28);
        _backSlot.Visible = on && _backSlot.GetChildCount() > 0;
        // Over a game the shade is a little deeper: the game behind is busier than Home.
        _edge.Modulate = on ? new Color(gameColour, 0.6f) : EdgeColour();
        ShowSection(rebuild: true);
    }

    /// <summary>LauncherRoot.Overlay's Back to game button, shown in the bar over a game.</summary>
    public void AttachBackToGame(Control chip)
    {
        chip.GetParent()?.RemoveChild(chip);
        _backSlot.AddChild(chip);
        _backSlot.Visible = InGame;
    }

    /// <summary>A small ember that breathes while the game runs behind the launcher.</summary>
    sealed partial class LiveDot : Control
    {
        public Color Colour = LauncherTheme.Accent;
        Tween? _pulse;

        public void Pulse(bool on)
        {
            _pulse?.Kill();
            Modulate = Colors.White;
            QueueRedraw();
            if (!on || Accessibility.ReduceMotion) return;
            _pulse = CreateTween().SetLoops().SetTrans(Tween.TransitionType.Sine).SetEase(Tween.EaseType.InOut);
            _pulse.TweenProperty(this, "modulate:a", 0.35f, 1.1f);
            _pulse.TweenProperty(this, "modulate:a", 1f, 1.1f);
        }

        public override void _Draw()
        {
            var c = Size / 2;
            DrawCircle(c, 7, new Color(Colour, 0.18f));
            DrawCircle(c, 4, Colour);
        }
    }

    /// <summary>The page shown now, with the view it is on when it has views (<see cref="ISectionViews"/>).</summary>
    public void Select(int index, int view = -1)
    {
        if (index < 0 || index >= _pages.Length) return;
        _current = index;
        _view = view;
        if (Sections.Of(_pages[index]) is { } s) _lastInSection[s.Name] = (_pages[index], view);
        if (_bar != null && IsInstanceValid(_bar)) ShowSection();
    }

    /// <summary>The page changed its view by itself: the lit tab follows.</summary>
    public void SetView(int view)
    {
        if (_current >= 0) Select(_current, view);
    }

    /// <summary>A modal covers the page under the header: the header dims with it and takes no clicks.</summary>
    public void Dim(bool on)
    {
        // A shade over the whole bar: Home's scene shows through the header (StageBleed), so fading the bar's own
        // parts would leave a bright strip above the dimmed page.
        if (_dim == null)
        {
            _dim = new ColorRect { Color = new Color(0.02f, 0.016f, 0.012f, 0), AnchorRight = 1, OffsetBottom = BarHeight, MouseFilter = MouseFilterEnum.Ignore };
            AddChild(_dim);
        }
        _dim.MouseFilter = on ? MouseFilterEnum.Stop : MouseFilterEnum.Ignore;
        CreateTween().TweenProperty(_dim, "color:a", on ? 0.86f : 0f, Accessibility.Seconds(0.18f));
    }

    /// <summary>The section of the page shown now; null on Home.</summary>
    public Section? Current => _current >= 0 ? Sections.Of(_pages[_current]) : null;

    /// <summary>Where a section opens: the page (and view) last shown in it, else its first tab that can be entered.</summary>
    public SectionTab? Entry(Section section)
    {
        if (_lastInSection.TryGetValue(section.Name, out var last) && Enterable(IndexOf(last.Page)))
            return new SectionTab("", last.Page, last.View);
        return section.Tabs.FirstOrDefault(t => !t.Quit && TabEnterable(t));
    }

    /// <summary>The section can be opened now (over a game Multiplayer has no page left).</summary>
    public bool SectionShown(Section section) => section.Tabs.Any(t => !t.Quit && TabEnterable(t));

    /// <summary>
    /// The tab LB / RB go to, or null when the section has one page (or this is Home). The row wraps; Quit is only
    /// stepped onto forwards from the last page, never by wrapping back from the first.
    /// </summary>
    public SectionTab? StepTab(int dir)
    {
        if (Current is not { } section) return null;
        var tabs = section.Tabs.Where(TabEnterable).ToList();
        int at = tabs.FindIndex(t => t == section.Tabs[Math.Max(0, Sections.TabOf(section, _pages[_current], _view))]);
        if (at < 0 || tabs.Count < 2) return null;
        var pages = tabs.Where(t => !t.Quit).ToList();
        if (dir > 0 && at == tabs.Count - 1) return pages[0];
        if (dir < 0 && at == 0) return pages[^1];
        return tabs[at + dir];
    }

    /// <summary>Builds the header for the current page's section: its name and its tabs; on Home, neither.</summary>
    void ShowSection(bool rebuild = false)
    {
        var section = Current;
        bool home = section == null;
        _sectionBox.Visible = _tabBox.Visible = !home;
        // On the bonfire the emblem and the profile float over the scene: a lighter shade, no edge.
        _barStyle.ModulateColor = new Color(1, 1, 1, InGame ? 1 : OutOfGameShade);
        _panel.AddThemeStyleboxOverride("panel", home ? _homeStyle : _barStyle);
        _homeShade.Visible = home;
        _edge.Visible = !home;
        if (home) { _section = null; return; }

        if (section != _section || rebuild || _sectionBuiltInGame != InGame)
        {
            _section = section;
            _sectionBuiltInGame = InGame;
            _sectionName.Text = section!.Name;
            _tabRow.QueueFreeChildren();
            _tabs.Clear();
            foreach (var tab in section.Tabs.Where(TabShown))
            {
                var t = tab;
                var b = new Button { Text = tab.Label, FocusMode = FocusModeEnum.None, MouseDefaultCursorShape = CursorShape.PointingHand, ToggleMode = !tab.Quit, SizeFlagsVertical = SizeFlags.ShrinkCenter };
                StyleTab(b);
                if (!tab.Quit && Wip.Contains(tab.Page))
                {
                    // Put off for now: shown so it isn't lost, but it can't be opened.
                    b.Text += " (soon)";
                    b.Disabled = true;
                    b.MouseDefaultCursorShape = CursorShape.Arrow;
                    b.TooltipText = "Work in progress: coming later.";
                }
                else b.Pressed += () =>
                {
                    // A toggle that was clicked while lit stays lit.
                    PaintTabs();
                    if (t.Quit) ExitPressed?.Invoke();
                    else TabChosen?.Invoke(t);
                };
                _tabs.Add((b, tab));
                _tabRow.AddChild(b);
            }
            // One page and nothing to step: the row is only its name, without the bumpers.
            _many = _tabs.Count > 1;
            ApplyFit();
        }
        PaintTabs();
    }

    void PaintTabs()
    {
        if (_section == null || _current < 0) return;
        int lit = Sections.TabOf(_section, _pages[_current], _view);
        var on = lit >= 0 ? _section.Tabs[lit] : null;
        foreach (var (b, tab) in _tabs)
            if (b.ToggleMode) b.SetPressedNoSignal(tab == on);
    }

    /// <summary>
    /// A tab as the games draw a menu's tabs: mixed-case serif, dim at rest, bone-white with the ember glow under it when
    /// it is the page shown. No box.
    /// </summary>
    static void StyleTab(Button b)
    {
        static StyleBox Glow(float strength)
        {
            var sb = MenuStyle.RowGlow(strength);
            sb.ExpandMarginLeft = sb.ExpandMarginRight = 16;
            sb.ExpandMarginTop = 2;
            sb.ExpandMarginBottom = 5;
            return sb;
        }
        var empty = new StyleBoxEmpty();
        b.AddThemeStyleboxOverride("normal", empty);
        b.AddThemeStyleboxOverride("disabled", empty);
        b.AddThemeStyleboxOverride("focus", empty);
        b.AddThemeStyleboxOverride("hover", Glow(0.4f));
        b.AddThemeStyleboxOverride("pressed", Glow(0.95f));
        b.AddThemeStyleboxOverride("hover_pressed", Glow(1f));
        b.AddThemeFontOverride("font", LauncherTheme.Serif);
        b.AddThemeFontSizeOverride("font_size", 20);
        b.AddThemeColorOverride("font_color", new Color(LauncherTheme.Text, 0.55f));
        b.AddThemeColorOverride("font_hover_color", LauncherTheme.Bone);
        b.AddThemeColorOverride("font_pressed_color", LauncherTheme.Bone);
        b.AddThemeColorOverride("font_hover_pressed_color", LauncherTheme.Bone);
        b.AddThemeColorOverride("font_disabled_color", new Color(LauncherTheme.Text, 0.28f));
    }
}
