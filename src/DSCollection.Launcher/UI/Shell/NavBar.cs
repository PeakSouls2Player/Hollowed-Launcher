using Godot;

namespace DSCollection.Launcher.UI.Shell;

/// <summary>
/// The top bar: the Collection's mark on the left, the page groups in the middle with a gold thread that glides under
/// the current one, and the character on the right. A group with several pages (World: Bonfires, Map, Bosses) opens a
/// second row of tabs under the bar. LB / RB (Q / E) step the groups, LT / RT (Z / C) the tabs of the second row.
/// </summary>
public partial class NavBar : Control
{
    public event Action<int>? PageChosen;

    /// <summary>The launcher is up over a running game (the in-game overlay, F1). Set by LauncherRoot.Overlay through <see cref="SetInGame"/>.</summary>
    public bool InGame { get; private set; }

    /// <summary>
    /// Pages that make no sense over a running game: Home (the hub you Travel from) and Online (co-op, private servers,
    /// PvP arenas and matchmaking, the PvP page). Their sections leave the bar while the launcher is up over a game.
    /// </summary>
    public static readonly HashSet<string> HiddenInGame = ["Home", "Multiplayer", "PvP"];

    /// <summary>
    /// Pages put off for now (Michael 2026-11-07: PvP arenas). Their tab stays in the second row, greyed and marked WIP,
    /// but nothing opens them: clicks, LB / RB, LT / RT and <see cref="LauncherRoot"/>'s GoTo all step over them.
    /// </summary>
    public static readonly HashSet<string> Wip = ["PvP"];

    /// <summary>The page can be opened now: it has a place in the bar and is not <see cref="Wip"/>.</summary>
    public bool Enterable(int page) => Shown(page) && !Wip.Contains(_pages[page]);

    // The in-game look of the mark: a live ember and the running game's name, where the edition is on the launcher.
    Control _markLauncher = null!, _markGame = null!;
    Label _gameName = null!;
    LiveDot _liveDot = null!;
    Control _mark = null!;
    // The Back to game chip (LauncherRoot.Overlay hands its button over), right of the character.
    HBoxContainer _backSlot = null!;

    const float BarHeight = 64, SubHeight = 38;

    // How deep the bar's shade is on the launcher, against 1 over a running game.
    const float OutOfGameShade = 0.8f;

    readonly List<Button> _buttons = [];
    readonly List<string> _groups = [];
    readonly Dictionary<string, int> _lastInGroup = new();
    readonly string[] _pages;
    readonly List<Button> _subButtons = [];
    readonly List<Control> _shoulderGlyphs = [];
    ColorRect _thread = null!;
    Tween? _threadTween;
    Control _row = null!;
    Control _whoBox = null!, _bar = null!;
    HBoxContainer _subRow = null!;
    Control _sub = null!;
    Label _who = null!, _whoSub = null!;
    Button _exit = null!;
    ColorRect _exitRule = null!;
    // The play mode, always in sight: the edition under the mark and the bar's bottom edge in the mode's colour.
    Label _edition = null!;
    StyleBoxTexture _barStyle = null!;
    // The bar's bottom edge: a hairline fading out at both ends, in the mode's colour (the game's over a game).
    TextureRect _edge = null!, _subEdge = null!;
    DSCollection.Launcher.Model.Launch.Classic.PlayMode _mode;

    /// <summary>The magnifier was clicked: open Search.</summary>
    public event Action? SearchPressed;
    /// <summary>The Exit button, right of the character: LauncherRoot asks "Quit to desktop?" first.</summary>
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

    /// <summary>The mode badge was clicked: open "How will you play?".</summary>
    public event Action? ModePressed;
    int _current = -1;
    string? _shownGroup;

    public NavBar(params string[] pages) => _pages = pages;

    /// <summary>
    /// The top-level group a page belongs to. Pages not listed are their own group. Other threads add pages to the
    /// flat list in LauncherRoot; this keeps the bar short.
    /// </summary>
    public static string GroupOf(string page) => page switch
    {
        "Bonfires" or "Map" or "Bosses" or "Merchants" => "World",
        "Planner" or "Respec" or "Appearance" or "Inventory" or "Covenants" => "Character",
        "Saves" => "Settings",
        "Multiplayer" or "PvP" => "Online",
        "Gallery" => "Journey",
        _ => page,
    };

    /// <summary>The label a page has in its group's second row.</summary>
    static string SubLabel(string page) => page switch
    {
        "Character" => "Equipment",
        "Settings" => "Options",
        "Multiplayer" => "Co-op",
        "PvP" => "PvP Arena",
        _ => page,
    };

    int[] PagesIn(string group) => Enumerable.Range(0, _pages.Length).Where(i => GroupOf(_pages[i]) == group && Shown(i)).ToArray();

    /// <summary>The page has a place in the bar now: all of them on the launcher, all but <see cref="HiddenInGame"/> over a game.</summary>
    public bool Shown(int page) => page >= 0 && page < _pages.Length && !(InGame && HiddenInGame.Contains(_pages[page]));

    bool GroupShown(string group) => PagesIn(group).Length > 0;

    public NavBar() : this([]) { }

    /// <summary>
    /// A narrow window or a larger text size: the bar tightens its spacing (tabs closer, the character's corner
    /// narrower) before anything can spill past the window's edges.
    /// </summary>
    public override void _Process(double delta)
    {
        if (_bar == null || !IsInstanceValid(_bar) || Engine.GetProcessFrames() % 10 != 0) return;
        float room = GetViewportRect().Size.X - 64;
        bool tight = _row.GetThemeConstant("separation") < 36;
        float need = _bar.GetCombinedMinimumSize().X;
        if (!tight && need > room)
        {
            _row.AddThemeConstantOverride("separation", 20);
            _whoBox.CustomMinimumSize = new Vector2(0, 0);
            _mark.CustomMinimumSize = new Vector2(0, 0);
        }
        else if (tight && need + 16 * Math.Max(1, _buttons.Count) + 400 < room)
        {
            _row.AddThemeConstantOverride("separation", 36);
            _whoBox.CustomMinimumSize = new Vector2(260, 0);
            _mark.CustomMinimumSize = new Vector2(260, 0);
        }
    }

    public override void _Ready()
    {
        // The window's title bar and taskbar entry carry the product name. Not project.godot's config/name: that names
        // Godot's user data folder, which the multiplayer mod root falls back to.
        GetWindow().Title = "Dark Souls Hollowed Collection";
        // Laid over the world like the games' own menu bars: a shade fading down, no box, the world showing through.
        var bg = MenuStyle.Fade(0.86f, 0.42f);
        bg.ModulateColor = new Color(1, 1, 1, OutOfGameShade);
        _barStyle = bg;
        CustomMinimumSize = new Vector2(0, BarHeight);
        var panel = new PanelContainer { AnchorRight = 1, OffsetBottom = BarHeight };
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
        panel.AddChild(Ui.Margin(bar, 32, 0, 32, 0));

        // A container, so the mark is as wide as its words at any text size (a plain Control let a larger wordmark spill
        // past the window's left edge).
        var mark = new MarginContainer { CustomMinimumSize = new Vector2(260, 0) };
        _mark = mark;
        var launcherMark = Ui.VBox(-4);
        launcherMark.Alignment = BoxContainer.AlignmentMode.Center;
        launcherMark.MouseFilter = MouseFilterEnum.Ignore;
        _markLauncher = launcherMark;
        var m1 = Ui.Label("DARK SOULS", "Caption");
        m1.AddThemeColorOverride("font_color", LauncherTheme.Bone);
        m1.AddThemeFontSizeOverride("font_size", 15);
        launcherMark.AddChild(m1);
        // The edition being played is the mark itself: "Hollowed Collection" (Cross Mode, one character) or "Classic
        // Trilogy" (each game as it shipped), in the mode's colour; the tooltip says what it means. Click to change.
        _edition = Ui.Label("", "Caption");
        launcherMark.AddChild(_edition);
        mark.AddChild(launcherMark);

        // Over a game: "NOW PLAYING" with a slow ember pulse (the game is live behind, never paused) and its name.
        var gameMark = Ui.VBox(2);
        gameMark.Alignment = BoxContainer.AlignmentMode.Center;
        gameMark.MouseFilter = MouseFilterEnum.Ignore;
        gameMark.Visible = false;
        _markGame = gameMark;
        var live = Ui.HBox(8);
        _liveDot = new LiveDot { CustomMinimumSize = new Vector2(8, 8), SizeFlagsVertical = SizeFlags.ShrinkCenter };
        live.AddChild(_liveDot);
        var now = Ui.Label("NOW PLAYING  ·  LIVE", "Caption");
        now.AddThemeFontSizeOverride("font_size", 11);
        now.AddThemeColorOverride("font_color", new Color(LauncherTheme.Text, 0.6f));
        live.AddChild(now);
        gameMark.AddChild(live);
        _gameName = Ui.Label("", "Caption");
        _gameName.AddThemeFontSizeOverride("font_size", 16);
        _gameName.ClipText = true;
        _gameName.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        gameMark.AddChild(_gameName);
        mark.AddChild(gameMark);

        mark.MouseFilter = MouseFilterEnum.Stop;
        mark.MouseDefaultCursorShape = CursorShape.PointingHand;
        mark.TooltipText = MarkTip;
        mark.GuiInput += e =>
        {
            // The edition is chosen between games: over a running one the mark only names it.
            if (!InGame && e is InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: true }) ModePressed?.Invoke();
        };
        mark.MouseEntered += () => mark.Modulate = InGame ? Colors.White : new Color(1.15f, 1.15f, 1.15f);
        mark.MouseExited += () => mark.Modulate = Colors.White;
        bar.AddChild(mark);

        bar.AddChild(Ui.Spacer());
        bar.AddChild(Ui.Margin(Shoulder(Pad.PadButton.LB), 0, 0, 22, 0));

        var row = Ui.HBox(36);
        row.Alignment = BoxContainer.AlignmentMode.Center;
        _row = row;
        foreach (var group in _pages.Select(GroupOf).Distinct())
        {
            _groups.Add(group);
            var b = new Button { Text = group.ToUpperInvariant(), ThemeTypeVariation = "NavButton", FocusMode = FocusModeEnum.None, MouseDefaultCursorShape = CursorShape.PointingHand };
            // A group opens on the page last shown in it.
            b.Pressed += () => PageChosen?.Invoke(_lastInGroup.TryGetValue(group, out int last) && Enterable(last) ? last : PagesIn(group).Where(Enterable).DefaultIfEmpty(PagesIn(group)[0]).First());
            _buttons.Add(b);
            // The thread follows its tab whenever the bar lays out again (Home and Online leaving over a game, the chips arriving).
            b.ItemRectChanged += () => { if (_thread != null && _current >= 0 && _buttons.IndexOf(b) == _groups.IndexOf(GroupOf(_pages[_current]))) { _threadTween?.Kill(); PlaceThread(false); } };
            row.AddChild(b);
        }
        bar.AddChild(row);
        // The whole row slides when the bar's sides change width (the Back to game chips): the thread goes with it.
        row.ItemRectChanged += () => { if (_thread != null && _current >= 0) { _threadTween?.Kill(); PlaceThread(false); } };
        bar.AddChild(Ui.Margin(Shoulder(Pad.PadButton.RB), 22, 0, 0, 0));
        bar.AddChild(Ui.Spacer());

        // The right corner, as wide as the mark so the sections sit in the middle: search, then the character, both
        // drawn to the right edge.
        var corner = Ui.HBox(16);
        corner.Alignment = BoxContainer.AlignmentMode.End;
        corner.CustomMinimumSize = new Vector2(260, 0);
        _whoBox = corner;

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
        // Exit, last in the corner behind another rule: the launcher closes from its own bar, not only the window's X.
        // Hidden over a running game, where the bar's way out is Back to game.
        _exitRule = new ColorRect { Color = new Color(LauncherTheme.Accent, 0.28f), CustomMinimumSize = new Vector2(1, 30), SizeFlagsVertical = SizeFlags.ShrinkCenter, MouseFilter = MouseFilterEnum.Ignore };
        corner.AddChild(_exitRule);
        _exit = new Button { Text = "EXIT", ThemeTypeVariation = "NavButton", FocusMode = FocusModeEnum.None, MouseDefaultCursorShape = CursorShape.PointingHand, SizeFlagsVertical = SizeFlags.ShrinkCenter, TooltipText = "Quit the launcher" };
        _exit.AddThemeFontSizeOverride("font_size", 13);
        _exit.Pressed += () => ExitPressed?.Invoke();
        corner.AddChild(_exit);
        bar.AddChild(corner);
        _backSlot = Ui.HBox(0);
        _backSlot.Visible = false;
        bar.AddChild(Ui.Margin(_backSlot, 18, 0, 0, 0));

        // The group's own tabs, in a thin band under the bar; it slides open when the group has more than one page.
        var subBg = MenuStyle.Fade(0.38f, 0.16f);
        var sub = new PanelContainer { AnchorRight = 1, OffsetTop = BarHeight, OffsetBottom = BarHeight + SubHeight, ClipContents = true, Modulate = new Color(1, 1, 1, 0) };
        sub.AddThemeStyleboxOverride("panel", subBg);
        _sub = sub;
        _subRow = Ui.HBox(30);
        _subRow.Alignment = BoxContainer.AlignmentMode.Center;
        sub.AddChild(_subRow);
        AddChild(sub);
        _subEdge = MenuStyle.Hairline();
        _subEdge.AnchorRight = 1;
        _subEdge.OffsetTop = BarHeight + SubHeight - 1;
        _subEdge.OffsetBottom = BarHeight + SubHeight;
        _subEdge.SelfModulate = new Color(LauncherTheme.Border, 0.7f);
        _subEdge.Modulate = new Color(1, 1, 1, 0);
        AddChild(_subEdge);

        _thread = new ColorRect { Color = ModeStyle.Of(_mode), Size = new Vector2(0, 2), MouseFilter = MouseFilterEnum.Ignore };
        SetMode(_mode);
        AddChild(_thread);
        Resized += () => CallDeferred(MethodName.PlaceThread, false);
    }

    public void SetCharacter(string name, string detail)
    {
        // A save read that finishes after the bar was freed (closing, a rebuilt window) has nothing to update.
        if (!IsInstanceValid(this) || !IsInstanceValid(_who) || !IsInstanceValid(_whoSub)) return;
        _who.Text = name;
        // No character: the small line alone, centred in the bar rather than under an empty name.
        _who.Visible = name.Length > 0;
        _whoSub.Text = detail.ToUpperInvariant();
    }

    /// <summary>Shows the play mode: the badge, the bar's bottom edge and the gold (Cross) or steel (Classic) thread.</summary>
    public void SetMode(DSCollection.Launcher.Model.Launch.Classic.PlayMode mode)
    {
        _mode = mode;
        if (_edition == null || !IsInstanceValid(_edition)) return;
        _edition.Text = ModeStyle.Edition(mode).ToUpperInvariant();
        _edition.AddThemeColorOverride("font_color", ModeStyle.Of(mode));
        if (!InGame) _edge.Modulate = new Color(ModeStyle.Of(mode), 0.55f);
        _thread.Color = ModeStyle.Of(mode);
    }

    const string MarkTip = "The version of the trilogy you are playing. Hollowed Collection (Cross Mode): one character across all three games. Classic Trilogy: each game with its own characters. Click to change it.";

    /// <summary>
    /// The bar over a running game: the mark names the game with a live ember, Home and Online leave the bar, the Back to
    /// game chip shows right of the character, and the bar darkens and takes the game's own colour on its edge.
    /// </summary>
    public void SetInGame(bool on, string gameName, Color gameColour)
    {
        InGame = on;
        if (_mark == null || !IsInstanceValid(_mark)) return;
        _markLauncher.Visible = !on;
        _markGame.Visible = on;
        _gameName.Text = gameName.ToUpperInvariant();
        _gameName.AddThemeColorOverride("font_color", gameColour.Lerp(LauncherTheme.Bone, 0.35f));
        _liveDot.Colour = gameColour;
        _liveDot.Pulse(on);
        _mark.MouseDefaultCursorShape = on ? CursorShape.Arrow : CursorShape.PointingHand;
        _mark.TooltipText = on ? $"{gameName} is running behind this, live: it is never paused. F1, Esc or B goes back to it." : MarkTip;
        _backSlot.Visible = on && _backSlot.GetChildCount() > 0;
        // Over a game the bar also carries Photo mode and Back to game: the profile keeps its face and name, the level line goes.
        _whoSub.Visible = !on;
        _exit.Visible = _exitRule.Visible = !on;
        // Over a game the shade is a little deeper: the game behind is busier than Home.
        _barStyle.ModulateColor = new Color(1, 1, 1, on ? 1 : OutOfGameShade);
        _edge.Modulate = on ? new Color(gameColour, 0.6f) : new Color(ModeStyle.Of(_mode), 0.55f);
        for (int i = 0; i < _buttons.Count; i++) _buttons[i].Visible = GroupShown(_groups[i]);
        // The second row is rebuilt without the hidden pages (Saves stays; only Home and Multiplayer go).
        _shownGroup = null;
        if (_current >= 0)
        {
            if (Shown(_current)) SelectNow(_current);
            else ShowSubRow(GroupOf(_pages[_current]));
        }
        CallDeferred(MethodName.PlaceThread, false);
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

    public void Select(int index)
    {
        if (index == _current || index < 0 || index >= _pages.Length) return;
        SelectNow(index);
    }

    void SelectNow(int index)
    {
        _current = index;
        string group = GroupOf(_pages[index]);
        _lastInGroup[group] = index;
        int g = _groups.IndexOf(group);
        for (int i = 0; i < _buttons.Count; i++)
        {
            _buttons[i].ToggleMode = true;
            _buttons[i].SetPressedNoSignal(i == g);
        }
        ShowSubRow(group);
        FadeShoulders();
        CallDeferred(MethodName.PlaceThread, true);
    }

    /// <summary>A bumper or trigger glyph of the bar, faded on a page that keeps those buttons for itself.</summary>
    Pad.PadGlyph Shoulder(Pad.PadButton button)
    {
        var glyph = new Pad.PadGlyph(button);
        _shoulderGlyphs.Add(glyph);
        return glyph;
    }

    /// <summary>Merchants keeps LT / RT (its worlds) for itself (MerchantsPage, IPadOwnTabs): the bar's trigger glyphs fade there.</summary>
    void FadeShoulders()
    {
        bool own = _current >= 0 && _pages[_current] == "Merchants";
        _shoulderGlyphs.RemoveAll(g => !IsInstanceValid(g) || g.IsQueuedForDeletion());
        // Only the triggers: LB / RB always step the sections, Merchants included.
        foreach (var g in _shoulderGlyphs) g.Modulate = new Color(1, 1, 1, own && g is Pad.PadGlyph { Button: Pad.PadButton.LT or Pad.PadButton.RT } ? 0.2f : 1);
    }

    /// <summary>The page LB / RB go to: the next group, on the page last shown in it.</summary>
    public int StepGroup(int dir)
    {
        if (_current < 0) return 0;
        int g = _groups.IndexOf(GroupOf(_pages[_current]));
        // Over a game the hidden sections (Home, Online) are stepped over.
        string next = _groups[g];
        for (int n = 0; n < _groups.Count; n++)
        {
            g = ((g + dir) % _groups.Count + _groups.Count) % _groups.Count;
            if (GroupShown(_groups[g])) { next = _groups[g]; break; }
        }
        return _lastInGroup.TryGetValue(next, out int last) && Enterable(last) ? last : PagesIn(next).Where(Enterable).DefaultIfEmpty(_current).First();
    }

    /// <summary>The page LT / RT go to inside the current group, or -1 when the group has one page.</summary>
    public int StepInGroup(int dir)
    {
        if (_current < 0) return -1;
        var pages = PagesIn(GroupOf(_pages[_current])).Where(Enterable).ToArray();
        if (pages.Length < 2) return -1;
        int i = Array.IndexOf(pages, _current);
        return pages[((i + dir) % pages.Length + pages.Length) % pages.Length];
    }

    void ShowSubRow(string group)
    {
        var pages = PagesIn(group);
        bool open = pages.Length > 1;
        if (group != _shownGroup)
        {
            _shownGroup = group;
            _subRow.QueueFreeChildren();
            _subButtons.Clear();
            if (open) _subRow.AddChild(Shoulder(Pad.PadButton.LT));
            if (open)
                foreach (int i in pages)
                {
                    int index = i;
                    var b = new Button { Text = SubLabel(_pages[i]).ToUpperInvariant(), ThemeTypeVariation = "NavButton", FocusMode = FocusModeEnum.None, MouseDefaultCursorShape = CursorShape.PointingHand, ToggleMode = true };
                    b.AddThemeFontSizeOverride("font_size", 13);
                    if (Wip.Contains(_pages[i]))
                    {
                        // Put off for now: shown so it isn't lost, but it can't be opened.
                        b.Text += "  (WIP)";
                        b.Disabled = true;
                        b.MouseDefaultCursorShape = CursorShape.Arrow;
                        b.TooltipText = "Work in progress: coming later.";
                    }
                    else b.Pressed += () => PageChosen?.Invoke(index);
                    b.SetMeta("page", index);
                    _subButtons.Add(b);
                    _subRow.AddChild(b);
                }
            if (open) _subRow.AddChild(Shoulder(Pad.PadButton.RT));
            var t = CreateTween().SetParallel().SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.Out);
            t.TweenProperty(this, "custom_minimum_size:y", open ? BarHeight + SubHeight : BarHeight, Accessibility.Seconds(0.3f));
            t.TweenProperty(_sub, "modulate:a", open ? 1f : 0f, Accessibility.Seconds(0.3f));
            t.TweenProperty(_subEdge, "modulate:a", open ? 1f : 0f, Accessibility.Seconds(0.3f));
        }
        foreach (var b in _subButtons)
        {
            bool on = (int)b.GetMeta("page") == _current;
            b.SetPressedNoSignal(on);
            b.AddThemeColorOverride("font_color", on ? LauncherTheme.Bone : new Color(LauncherTheme.Text, 0.55f));
            b.AddThemeColorOverride("font_disabled_color", new Color(LauncherTheme.Text, 0.28f));
        }
    }

    void PlaceThread(bool animate)
    {
        int g = _current < 0 ? -1 : _groups.IndexOf(GroupOf(_pages[_current]));
        if (g < 0 || g >= _buttons.Count) return;
        var b = _buttons[g];
        float textW = b.GetThemeFont("font").GetStringSize(b.Text, HorizontalAlignment.Left, -1, b.GetThemeFontSize("font_size")).X;
        var rect = b.GetGlobalRect();
        var pos = new Vector2(rect.Position.X - GetGlobalRect().Position.X + (rect.Size.X - textW) / 2, BarHeight - 2);
        var size = new Vector2(textW, 2);
        if (!animate || _thread.Size.X == 0)
        {
            _thread.Position = pos;
            _thread.Size = size;
            return;
        }
        var t = _threadTween = CreateTween().SetParallel().SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.Out);
        t.TweenProperty(_thread, "position", pos, Accessibility.Seconds(0.35f));
        t.TweenProperty(_thread, "size", size, Accessibility.Seconds(0.35f));
    }
}
