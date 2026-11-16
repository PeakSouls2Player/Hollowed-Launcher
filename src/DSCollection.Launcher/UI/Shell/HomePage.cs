using DSCollection.Core.Model;
using DSCollection.Launcher.Model;
using DSCollection.Launcher.Model.Saves;
using Godot;

namespace DSCollection.Launcher.UI.Shell;

/// <summary>
/// Home: one character (the Collection's, kept in DS3, the home game) in the middle and on the card, and the three
/// worlds as a title-screen menu on the left, each with how far that world has got. Hovering or focusing a world turns the
/// backdrop, music and light to it; Travel (or Enter) starts it.
/// </summary>
public partial class HomePage : Control
{
    public event Action<Game>? WorldFocused;
    public event Action<Game>? TravelRequested;
    public event Action? EquipmentRequested;
    /// <summary>The player picked Cross Mode or Classic in Home's guide.</summary>
    public event Action<DSCollection.Launcher.Model.Launch.Classic.PlayMode>? PlayModeChosen;
    /// <summary>The play mode chip under Travel was pressed: open "How will you play?".</summary>
    public event Action? PlayModeChooserRequested;

    /// <summary>The music switch or slider moved (already saved to <see cref="Sound"/>).</summary>
    public event Action? SoundChanged;

    /// <summary>The shell's preferences, for the music switch and slider at the top right. Set by LauncherRoot.</summary>
    public UiSettings Sound { get; set; } = new();

    /// <summary>The launcher is up over a running game (the in-game overlay, F1). Set by LauncherRoot.Overlay.</summary>
    public bool InGame { get; set; }

    DSCollection.Launcher.Model.Launch.Classic.PlayMode _mode;
    PlayModeChip? _modeChip;
    PlayModeGuidePanel _guide = null!;

    /// <summary>What a Classic launch of a world moves on this PC, for the guide. Set by LauncherRoot.</summary>
    public Func<Game, DSCollection.Launcher.Model.Launch.Classic.PlayModeGuide.GameGuide?> GuideFor { get; set; } = _ => null;

    readonly Roster _roster;
    Game _world;
    readonly Dictionary<Game, Button> _worldButtons = new();
    readonly Dictionary<Game, Control> _markers = new();
    readonly Dictionary<Game, Label> _progress = new();
    readonly Dictionary<Game, Label> _realm = new();
    Control _online = null!;
    Label _onlineText = null!;
    Button _travel = null!;
    Control _statsRule = null!, _foot = null!;
    Label _cardCaption = null!, _name = null!, _line = null!, _souls = null!, _time = null!, _problem = null!;
    HumanityBadge _humanity = null!;
    GridContainer _stats = null!;
    Control _card = null!;
    // The bonfire scene; null in Simple (Settings, Home background), where the world's key art on the backdrop shows instead.
    CharacterView? _view;

    /// <summary>The bonfire scene's view, when Home shows it (not on a Simple Home).</summary>
    public CharacterView? View => _view;
    LoadedCharacter? _shown;

    /// <summary>Simple Home: no 3D scene. Set before the page is added; <see cref="SetSimple"/> switches it later.</summary>
    public bool Simple { get; set; }

    /// <summary>The gap between the menu and the card, where the bonfire scene shows.</summary>
    public Control CharacterSlot { get; private set; } = null!;

    public HomePage(Roster roster, Game world)
    {
        _roster = roster;
        _world = world;
    }

    public HomePage() : this(null!, Game.Ds3) { }

    public override void _Ready()
    {
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        // The bonfire scene fills the whole page behind the menu and the card, so the fire's glow is never cut off;
        // the gap between them lets the mouse through to it.
        if (!Simple) MakeView();
        AddChild(Scrim());

        var row = Ui.HBox(0);
        row.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        row.MouseFilter = MouseFilterEnum.Ignore;
        AddChild(row);

        row.AddChild(BuildMenu());
        CharacterSlot = new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill, MouseFilter = MouseFilterEnum.Ignore };
        row.AddChild(CharacterSlot);
        row.AddChild(BuildCard());

        // Music on or off (a speaker, top right); its volume slider shows while the pointer is on it.
        var music = new MusicToggle(Sound);
        music.Changed += () => SoundChanged?.Invoke();
        AddChild(music);
        music.SetAnchorsAndOffsetsPreset(LayoutPreset.TopRight);
        music.GrowHorizontal = GrowDirection.Begin;
        music.OffsetRight = -40;
        music.OffsetTop = 16;

        // Over everything else on the page.
        _guide = new PlayModeGuidePanel(g => GuideFor(g));
        _guide.ModeChosen += mode => PlayModeChosen?.Invoke(mode);
        AddChild(_guide);
        ShowPlayMode(_mode);

        _roster.Changed += Refresh;
        Refresh();
        Highlight(_world, announce: false);
        CallDeferred(MethodName.FocusWorld);
        Resized += () => PlaceCover(instant: true);
    }

    // The bonfire scene behind the whole page (the gap between menu and card lets the mouse through to it).
    void MakeView()
    {
        _view = new CharacterView();
        AddChild(_view);
        MoveChild(_view, 0);
        _view.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _view.UseBonfireScene();
    }

    /// <summary>
    /// Switches between the bonfire scene and Simple (the backdrop's key art, no 3D). Simple frees the scene and its
    /// hub, so nothing 3D is drawn or held in memory; switching back builds it again and shows the character.
    /// </summary>
    public void SetSimple(bool simple)
    {
        if (Simple == simple) return;
        Simple = simple;
        if (simple)
        {
            _hubWanted = null;
            _view?.QueueFree();
            _view = null;
        }
        else
        {
            MakeView();
            _hubWanted = null;
            if (_shown != null) _view!.ShowCharacter(_shown);
            ShowHub(_world);
        }
        PlaceCover(instant: true);
    }

    // A shade from the left edge and the bottom under the world list, so its lines read on a bright hub (Majula's sand).
    static Control Scrim()
    {
        static GradientTexture2D Fade(Vector2 from, Vector2 to, float strength) => new()
        {
            Gradient = new Gradient { Colors = [new Color(0, 0, 0, strength), new Color(0, 0, 0, strength * 0.55f), new Color(0, 0, 0, 0)], Offsets = [0f, 0.45f, 1f] },
            FillFrom = from, FillTo = to, Width = 64, Height = 64,
        };
        var scrim = new Control { MouseFilter = MouseFilterEnum.Ignore };
        scrim.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        var left = new TextureRect { Texture = Fade(Vector2.Zero, Vector2.Right, 0.62f), StretchMode = TextureRect.StretchModeEnum.Scale, ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, MouseFilter = MouseFilterEnum.Ignore };
        left.SetAnchorsAndOffsetsPreset(LayoutPreset.LeftWide);
        left.AnchorRight = 0.42f;
        left.OffsetRight = 0;
        scrim.AddChild(left);
        var bottom = new TextureRect { Texture = Fade(Vector2.Down, Vector2.Zero, 0.45f), StretchMode = TextureRect.StretchModeEnum.Scale, ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, MouseFilter = MouseFilterEnum.Ignore };
        bottom.SetAnchorsAndOffsetsPreset(LayoutPreset.BottomWide);
        bottom.OffsetTop = -320;
        scrim.AddChild(bottom);
        return scrim;
    }

    public override void _ExitTree() => _roster.Changed -= Refresh;

    void FocusWorld()
    {
        // Up/down move between worlds; the Travel button sits below the last. Paths exist only once in the tree.
        var buttons = WorldStyle.All.Select(s => _worldButtons[s.Game]).ToList();
        for (int i = 0; i < buttons.Count; i++)
        {
            buttons[i].FocusNeighborTop = buttons[(i + buttons.Count - 1) % buttons.Count].GetPath();
            buttons[i].FocusNeighborBottom = (i == buttons.Count - 1 ? (Control)_travel : buttons[i + 1]).GetPath();
        }
        _travel.FocusNeighborTop = buttons[^1].GetPath();
        _worldButtons[_world].GrabFocus();
        WireContinueFocus(buttons);
    }

    // The chosen world's cover, flat beside the world list and level with its title (box art from the themes folder).
    // Not in Simple, where the world's key art fills the page.
    CoverPoster? _cover;
    Control _menu = null!;

    void PlaceCover(bool instant = false)
    {
        if (!IsInsideTree() || !_worldButtons.TryGetValue(_world, out var chosen)) return;
        if (Simple || InGame) { _cover?.Fade(); return; }
        if (_cover == null)
        {
            _cover = new CoverPoster();
            AddChild(_cover);
        }
        // Clear of the widest title at its chosen size, centred on the chosen world's title and lines, inside the list.
        float x = _worldButtons.Values.Max(b => b.GetGlobalRect().End.X) + 44;
        var entry = (Control)chosen.GetParent().GetParent();
        var rect = entry.GetGlobalRect();
        float top = _worldButtons.Values.Min(b => b.GetGlobalRect().Position.Y) - 8;
        // Above the Travel button: at a larger UI scale it is wider than the titles and would run under the cover.
        float bottom = _travel.GetGlobalRect().Position.Y - 16;
        float height = CoverPoster.HeightFor(_world);
        float y = Math.Clamp(rect.GetCenter().Y - height / 2, top, Math.Max(top, bottom - height));
        var at = new Vector2(x, y) - GlobalPosition;
        if (instant && _cover.Modulate.A > 0.05f) _cover.Position = at;
        _cover.ShowAt(_world, at);
    }

    /// <summary>A cover arrived in the themes folder (GameArtImporter): show it.</summary>
    public void RefreshCover() => PlaceCover(instant: true);

    public override void _Process(double delta)
    {
        // The titles ease to their new sizes for 0.35 s after a choice; the cover follows them once they settle.
        if (_coverAfter < 0) return;
        _coverAfter -= delta;
        if (_coverAfter < 0) PlaceCover();
    }

    double _coverAfter = -1;

    Control BuildMenu()
    {
        var col = Ui.VBox(0);
        _menu = col;
        col.Alignment = BoxContainer.AlignmentMode.End;
        col.CustomMinimumSize = new Vector2(620, 0);
        col.AddChild(BuildOnline());
        col.AddChild(BuildContinue());
        col.AddChild(Ui.Label("CHOOSE YOUR WORLD", "Caption"));
        col.AddChild(Ui.Margin(Ui.Rule(300), 0, 6, 0, 18));

        foreach (var style in WorldStyle.All)
        {
            var game = style.Game;
            var entry = Ui.VBox(0);

            var titleRow = Ui.HBox(14);
            var marker = new TextureRect { Texture = LauncherTheme.Diamond(12, LauncherTheme.Accent), StretchMode = TextureRect.StretchModeEnum.KeepCentered, CustomMinimumSize = new Vector2(16, 0), Modulate = new Color(1, 1, 1, 0) };
            _markers[game] = marker;
            titleRow.AddChild(marker);
            var b = new Button { Text = style.Title, ThemeTypeVariation = "WorldButton", Alignment = HorizontalAlignment.Left, MouseDefaultCursorShape = CursorShape.PointingHand };
            b.AddThemeFontOverride("font", LauncherTheme.Display);
            b.FocusEntered += () => Highlight(game);
            // Picking a world only chooses it (its hub, light and music); only the Travel button launches.
            b.Pressed += () => Highlight(game);
            _worldButtons[game] = b;
            titleRow.AddChild(b);
            entry.AddChild(titleRow);

            var sub = Ui.Label(RealmLine(game, 0), "Caption");
            _realm[game] = sub;
            var progress = Ui.Label("", "ItalicLabel");
            _progress[game] = progress;
            var subs = Ui.VBox(0);
            subs.AddChild(sub);
            subs.AddChild(progress);
            entry.AddChild(Ui.Margin(subs, 30, 2, 0, 0));
            col.AddChild(Ui.Margin(entry, 0, 0, 0, 22));
        }

        _travel = new Button { ThemeTypeVariation = "PrimaryButton", CustomMinimumSize = new Vector2(340, 0), MouseDefaultCursorShape = CursorShape.PointingHand };
        _travel.Pressed += () => TravelRequested?.Invoke(_world);
        var travelRow = Ui.HBox(16);
        travelRow.AddChild(_travel);
        var hint = new Pad.PadGlyph(Pad.PadButton.A);
        travelRow.AddChild(hint);
        col.AddChild(Ui.Margin(travelRow, 30, 10, 0, 0));

        // How to play: one character across the worlds (Cross Mode) or each game normally with its own characters
        // (Classic). The chip opens the chooser; How it works opens both side by side with this PC's files.
        var modeRow = Ui.HBox(18);
        _modeChip = new PlayModeChip();
        _modeChip.AddThemeFontSizeOverride("font_size", 13);
        _modeChip.SetMode(_mode);
        _modeChip.Pressed += () => PlayModeChooserRequested?.Invoke();
        modeRow.AddChild(_modeChip);
        var how = new Button { Text = "HOW IT WORKS  ›", ThemeTypeVariation = "NavButton", MouseDefaultCursorShape = CursorShape.PointingHand };
        how.AddThemeFontSizeOverride("font_size", 13);
        how.AddThemeColorOverride("font_color", LauncherTheme.Accent);
        how.Pressed += OpenGuide;
        modeRow.AddChild(how);
        col.AddChild(Ui.Margin(modeRow, 30, 12, 0, 0));

        return Ui.Margin(col, 96, 40, 40, 96);
    }

    // "12 online now · 3 at the bonfire" over the world list, with a slow ember pulse. Hidden until the server answers.
    Control BuildOnline()
    {
        var row = Ui.HBox(10);
        row.Modulate = new Color(1, 1, 1, 0);
        row.Visible = false;
        var ember = Ui.Label("●", "Caption");
        ember.AddThemeColorOverride("font_color", LauncherTheme.Accent);
        ember.AddThemeFontSizeOverride("font_size", 10);
        var pulse = ember.CreateTween().SetLoops();
        pulse.TweenProperty(ember, "modulate:a", 0.35f, 1.1f).SetTrans(Tween.TransitionType.Sine);
        pulse.TweenProperty(ember, "modulate:a", 1f, 1.1f).SetTrans(Tween.TransitionType.Sine);
        row.AddChild(ember);
        _onlineText = Ui.Label("", "Caption");
        _onlineText.AddThemeColorOverride("font_color", LauncherTheme.Bone);
        row.AddChild(_onlineText);
        _online = Ui.Margin(row, 0, 0, 0, 14);
        _online.Visible = false;
        return _online;
    }

    static string RealmLine(Game game, int playing) =>
        (WorldStyle.For(game).Realm + (game == Game.Ds3 ? "  ·  home game" : "") + (playing > 0 ? $"  ·  {playing} here now" : "")).ToUpperInvariant();

    /// <summary>The live player count (null: server unreachable or the count is off). Set by LauncherRoot.Players.</summary>
    public void ShowPlayerCount(DSCollection.Core.Online.PlayerCount? count)
    {
        if (_onlineText == null) return;
        foreach (var (game, label) in _realm)
            label.Text = RealmLine(game, count?.Playing(game.ToString()) ?? 0);
        var row = (Control)_online.GetChild(0);
        if (count is not { Online: > 0 } c)
        {
            _online.Visible = row.Visible = false;
            row.Modulate = new Color(1, 1, 1, 0);
            return;
        }
        _onlineText.Text = (c.InLauncher > 0 && c.InLauncher < c.Online
            ? $"{c.Online} online now  ·  {c.InLauncher} at the bonfire"
            : $"{c.Online} online now").ToUpperInvariant();
        if (row.Visible) return;
        _online.Visible = row.Visible = true;
        row.CreateTween().TweenProperty(row, "modulate:a", 1f, Accessibility.Seconds(0.6f)).SetTrans(Tween.TransitionType.Sine);
    }

    /// <summary>Shows which way the worlds will be played; Classic swaps the card for the games' own characters.</summary>
    public void ShowPlayMode(DSCollection.Launcher.Model.Launch.Classic.PlayMode mode)
    {
        _mode = mode;
        if (_modeChip == null) return;
        _modeChip.SetMode(mode);
        _guide?.Show(mode);
        ShowTravel();
        ShowCard(_world, animate: true);
    }

    /// <summary>Travel names the mode: "TRAVEL TO LOTHRIC" (Cross) or "PLAY DARK SOULS III · CLASSIC", tinted to match.</summary>
    void ShowTravel()
    {
        if (_travel == null) return;
        _travel.Text = ModeStyle.TravelText(_mode, _world);
        ModeStyle.PaintPrimary(_travel, _mode);
        _modeChip?.AddThemeColorOverride("font_color", ModeStyle.Of(_mode));
    }

    /// <summary>Opens Cross and Classic side by side, with what a Classic launch of the chosen world moves on this PC.</summary>
    public void OpenGuide()
    {
        if (!_guide.Visible) _guide.Open(_mode, _world);
    }

    Control BuildCard()
    {
        var card = new PanelContainer { ThemeTypeVariation = "Card", CustomMinimumSize = new Vector2(430, 0), SizeFlagsVertical = SizeFlags.ShrinkEnd };
        _card = card;
        var col = Ui.VBox(4);
        card.AddChild(col);
        _cardCaption = Ui.Label("", "Caption");
        col.AddChild(_cardCaption);
        _name = Ui.Label("—", "TitleLabel");
        // Long titles ("Your own characters") wrap inside the card instead of running off its edge.
        _name.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        col.AddChild(_name);
        _line = Ui.Label("", "ItalicLabel");
        col.AddChild(_line);
        _humanity = HumanityBadge.After(_line);
        col.AddChild(Ui.Margin(Ui.Rule(390), 0, 8, 0, 8));
        _stats = new GridContainer { Columns = 4 };
        _stats.AddThemeConstantOverride("h_separation", 18);
        _stats.AddThemeConstantOverride("v_separation", 2);
        col.AddChild(_stats);
        _statsRule = Ui.Margin(Ui.Rule(390), 0, 8, 0, 8);
        col.AddChild(_statsRule);
        var foot = Ui.HBox(24);
        _foot = foot;
        _souls = Ui.Label("", "BodyLabel");
        _time = Ui.Label("", "BodyLabel");
        foot.AddChild(_souls);
        foot.AddChild(Ui.Spacer());
        foot.AddChild(_time);
        col.AddChild(foot);
        _problem = Ui.Label("", "DimLabel");
        _problem.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _problem.Visible = false;
        col.AddChild(_problem);
        var equip = new Button { Text = "Equipment  ›", ThemeTypeVariation = "NavButton", Alignment = HorizontalAlignment.Right, MouseDefaultCursorShape = CursorShape.PointingHand };
        equip.Pressed += () => EquipmentRequested?.Invoke();
        col.AddChild(Ui.Margin(equip, 0, 10, 0, 0));
        return Ui.Margin(card, 20, 40, 72, 96);
    }

    void Highlight(Game game, bool announce = true)
    {
        bool changed = game != _world;
        _world = game;
        foreach (var (g, marker) in _markers)
        {
            marker.CreateTween().TweenProperty(marker, "modulate:a", g == game ? 1f : 0f, Accessibility.Seconds(0.25f));
            var b = _worldButtons[g];
            b.AddThemeColorOverride("font_color", g == game ? LauncherTheme.Bone : new Color(LauncherTheme.Text, 0.45f));
        }
        ShowTravel();
        ShowCard(game, animate: changed);
        ShowHub(game);
        SizeWorlds(game);
        _coverAfter = 0.38;
        if (announce && changed) WorldFocused?.Invoke(game);
        else if (announce && !changed) WorldFocused?.Invoke(game);
    }

    Game? _hubWanted;
    bool _othersStarted;

    /// <summary>
    /// Moves the bonfire to the world's hub (Firelink Shrine, Majula ...): read in the background, then a short fade
    /// while the scene swaps. The drawn bonfire stays until the hub is ready.
    /// </summary>
    async void ShowHub(Game game)
    {
        if (_view?.Bonfire is not { } scene || _hubWanted == game) return;
        var view = _view;
        _hubWanted = game;
        // The cached scene (or, the first time, the map) is read off the main thread before the view fades.
        await BonfireScene.Prepare(game);
        if (_hubWanted != game || !IsInsideTree()) return;
        // The first start builds the hub (half a minute or more); the drawn bonfire and the character stay on the
        // stage meanwhile, and the swap waits until the hub is whole.
        await scene.ReadyHubAsync(game);
        if (_hubWanted != game || !IsInsideTree() || view != _view) return;
        var fade = view.CreateTween();
        fade.TweenProperty(view, "modulate:a", 0f, Accessibility.Seconds(0.25f)).SetTrans(Tween.TransitionType.Sine);
        await ToSignal(fade, Tween.SignalName.Finished);
        if (view != _view || !IsInstanceValid(view)) return;
        await scene.ShowHubAsync(game);
        if (_hubWanted != game || !IsInsideTree() || view != _view) return;
        view.CreateTween().TweenProperty(view, "modulate:a", 1f, Accessibility.Seconds(0.5f)).SetTrans(Tween.TransitionType.Sine);
        // Then the other worlds, so a switch shows them at once.
        if (!_othersStarted) { _othersStarted = true; _ = scene.PrepareOtherHubsAsync(game); }
    }

    void Refresh()
    {
        foreach (var style in WorldStyle.All)
        {
            // The world's own progress; the character itself is the one on the card.
            var c = _roster.Of(style.Game);
            int total = BossList.For(style.Game).Count;
            _progress[style.Game].Text = c == null
                ? (_roster.Loaded ? "Not yet visited" : "Reading save…")
                : $"{c.Character.BossesDefeated.Count} of {total} lords felled  ·  {Deaths(c.Character)}";
        }
        ShowCard(_world, animate: false);
    }

    static string Deaths(GameCharacter c) => c.Deaths is int d ? $"{d} deaths" : "deaths unknown";

    void ShowCard(Game game, bool animate)
    {
        if (_name == null) return;
        var c = _roster.Home;
        _cardCaption.Text = "CROSS MODE  ·  YOUR SHARED CHARACTER";
        _cardCaption.RemoveThemeColorOverride("font_color");
        _stats.QueueFreeChildren();
        if (_mode == DSCollection.Launcher.Model.Launch.Classic.PlayMode.Classic)
        {
            // Classic: no shared character; this game's own save, whose title screen picks one of its characters.
            _cardCaption.Text = $"CLASSIC MODE  ·  {ModeStyle.Short(game)}'S OWN CHARACTER";
            _cardCaption.AddThemeColorOverride("font_color", ModeStyle.ClassicColor);
            // No stats in Classic: one rule under the title, not an empty block between two.
            _stats.Visible = _statsRule.Visible = _foot.Visible = false;
            var own = _roster.Of(game);
            if (own != null && own != _shown)
            {
                _shown = own;
                _view?.ShowCharacter(own);
            }
            _name.Text = own?.Character.Name ?? (_roster.Loaded ? "No character yet" : "…");
            _humanity.Show(own?.Humanity);
            _line.Text = own != null
                ? $"Soul Level {own.Character.SoulLevel}  ·  {ModeStyle.Short(game)} as it ships"
                : $"{ModeStyle.Short(game)} as it ships";
            _souls.Text = "";
            _time.Text = "";
            var guide = GuideFor(game);
            _problem.Text = guide is { Blocked: true }
                ? guide.Status + " Open How it works for the file and what to do."
                : $"Classic Mode covers all three games, each with its own characters. {ModeStyle.Short(game)} opens at its own title screen through Steam: no shared character, no mods, no save sync. Your Cross Mode character waits until you switch back.";
            _problem.AddThemeColorOverride("font_color", guide is { Blocked: true } ? LauncherTheme.Danger : LauncherTheme.TextDim);
            _problem.Visible = true;
            if (animate)
            {
                _card.Modulate = new Color(1, 1, 1, 0.3f);
                _card.CreateTween().TweenProperty(_card, "modulate:a", 1f, Accessibility.Seconds(0.35f)).SetTrans(Tween.TransitionType.Sine);
            }
            return;
        }
        _stats.Visible = _statsRule.Visible = _foot.Visible = true;
        if (c != null && c != _shown)
        {
            _shown = c;
            _view?.ShowCharacter(c);
        }
        if (c == null)
        {
            _name.Text = _roster.Loaded ? "No character" : "…";
            _humanity.Show(null);
            _line.Text = _roster.Loaded ? "Made on your first journey to Lothric" : "";
            _souls.Text = _time.Text = "";
            // No stats yet: one rule under the title, not an empty block between two.
            _stats.Visible = _statsRule.Visible = _foot.Visible = false;
            // First run: the character is made in Lothric on the first Travel, then chosen here when the player is back.
            _problem.Text = !_roster.Loaded ? "" : _roster.ProblemOf(DSCollection.Core.Model.Game.Ds3) is { } why && !why.StartsWith("No ", StringComparison.Ordinal) ? why : "Your journey begins in Lothric. Travel there and create your character; when you return, choose them here and they carry over to Drangleic and Lordran.";
            _problem.Visible = _problem.Text.Length > 0;
        }
        else
        {
            var ch = c.Character;
            _name.Text = ch.Name;
            var bits = new List<string>();
            if (c.StartingClass is { Length: > 0 } cls) bits.Add(cls);
            bits.Add($"Soul Level {ch.SoulLevel}");
            if (ch.NewGamePlus is int ng and > 0) bits.Add($"NG+{ng}");
            _line.Text = string.Join("  ·  ", bits);
            _humanity.Show(c.Humanity);
            foreach (var (stat, value) in ch.Stats)
            {
                _stats.AddChild(Ui.Label(stat.ToUpperInvariant(), "Caption"));
                var v = Ui.Label(value.ToString(), "ValueLabel", HorizontalAlignment.Right);
                v.CustomMinimumSize = new Vector2(44, 0);
                _stats.AddChild(v);
            }
            _souls.Text = $"{ch.Souls:N0} souls";
            _time.Text = Roster.PlayTime(ch.PlayTimeSeconds);
            _problem.Visible = false;
        }
        if (animate)
        {
            _card.Modulate = new Color(1, 1, 1, 0.3f);
            _card.CreateTween().TweenProperty(_card, "modulate:a", 1f, Accessibility.Seconds(0.35f)).SetTrans(Tween.TransitionType.Sine);
        }
    }

    public override void _UnhandledInput(InputEvent e)
    {
        if (!IsVisibleInTree() || _guide.Visible) return;
        if (e.IsActionPressed("ui_accept") && GetViewport().GuiGetFocusOwner() == null)
        {
            TravelRequested?.Invoke(_world);
            AcceptEvent();
        }
    }
}

static class NodeExtensions
{
    public static void QueueFreeChildren(this Node node)
    {
        foreach (var child in node.GetChildren())
        {
            node.RemoveChild(child);
            child.QueueFree();
        }
    }
}
