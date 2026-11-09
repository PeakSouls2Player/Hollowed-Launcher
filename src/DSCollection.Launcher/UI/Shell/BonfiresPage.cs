using DSCollection.Core.Difficulty;
using DSCollection.Core.Model;
using DSCollection.Launcher.Model;
using DSCollection.Launcher.Model.Difficulty;
using DSCollection.Launcher.Model.Hubs;
using Godot;

namespace DSCollection.Launcher.UI.Shell;

/// <summary>
/// Travel by bonfire, laid out like the Bosses page and the games' own warp menus: a ledger on the left (the world's
/// bonfires in tier order, grouped by area, each one a row) and a showcase on the right, where the bonfire under the
/// pointer (or the focused row) shows large with its warp-menu picture, tier and whether it is kindled. Pressing a
/// kindled bonfire travels there (<see cref="TravelRequested"/>; the boot DLL warps to it). The ledger shows kindled
/// bonfires by default; "All bonfires" adds the unlit ones and the areas with no warp bonfire (most of Lordran's). A
/// world with nothing kindled offers the realm itself, arriving at the bonfire the character last rested at.
/// </summary>
public partial class BonfiresPage : Control
{
    /// <summary>One ledger row: a bonfire, or the realm itself (Area and Bonfire null: arrive at the last bonfire rested at).</summary>
    sealed record Entry(Game Game, AreaRow? Area, BonfireRow? Bonfire)
    {
        public string Key => Bonfire != null ? $"{Game}:{Bonfire.Bonfire.Id}" : $"{Game}:{Area?.Area}";
        public bool Lit => Bonfire?.Lit ?? false;
        /// <summary>A kindled bonfire, or the realm (travel arrives at the last bonfire rested at).</summary>
        public bool CanTravel => Bonfire == null || Bonfire.Lit && (Game != Game.Ds3 || Bonfire.Bonfire.LitFlag != null);
        public string Name => Bonfire?.Bonfire.Name ?? Area?.Area ?? WorldStyle.For(Game).Realm;
    }

    const Game AllWorlds = (Game)(-1);

    readonly Roster _roster;
    readonly LauncherSettings _settings;
    readonly BonfireBrowser _browser = new();
    Game? _game;
    bool _litOnly = true;
    static readonly string? ShotBonfire = System.Environment.GetEnvironmentVariable("DSC_BONFIRE");

    // Ledger (left).
    readonly Dictionary<Game, Button> _worldTabs = new();
    Button _chipLit = null!, _chipAll = null!;
    Label _tally = null!, _tierNumeral = null!, _who = null!;
    ProgressBar _progress = null!;
    ScrollContainer _scroll = null!;
    VBoxContainer _ledger = null!;
    readonly Dictionary<string, Button> _rows = new();
    readonly Dictionary<string, Entry> _entries = new();

    // Showcase (right).
    Control _frame = null!, _standIn = null!;
    TextureRect _picture = null!;
    Label _standInName = null!, _showRealm = null!, _showName = null!, _showArea = null!, _showTier = null!, _showStatus = null!, _showNote = null!;
    TextureRect _statusGem = null!;
    Button _travel = null!;
    Entry? _shown;
    string? _pictureKey;
    int _pictureGeneration; // the latest preview that wants the picture of _pictureKey
    int _previewGeneration;
    int _characterTier = 1;

    public event Action<Game>? WorldFocused;

    /// <summary>Travel to a world, to this bonfire when there is one (null = the bonfire last rested at).</summary>
    public event Action<Game, BonfireTier?>? TravelRequested;

    public BonfiresPage(Roster roster, LauncherSettings settings)
    {
        _roster = roster;
        _settings = settings;
    }

    public BonfiresPage() : this(null!, new LauncherSettings()) { }

    /// <summary>Follows the world chosen on Home, like BossesPage (null = all worlds).</summary>
    public void Show(Game? game)
    {
        if (_game == game && _ledger != null && _ledger.GetChildCount() > 0 && !_rosterStale) return;
        _game = game;
        MarkWorldTab();
        Rebuild();
    }

    /// <summary>SetPressedNoSignal does not release the group's other buttons, so each tab is set.</summary>
    void MarkWorldTab()
    {
        foreach (var (g, tab) in _worldTabs) tab.SetPressedNoSignal(g == (_game ?? AllWorlds));
    }

    public override void _Ready()
    {
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        var body = Ui.HBox(48);
        var margin = Ui.Margin(body, 96, 30, 96, 24);
        margin.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(margin);
        body.AddChild(BuildLedger());
        body.AddChild(BuildShowcase());

        if (_roster != null) _roster.Changed += OnRosterChanged;
        // Changed while out of view: rebuilt as it comes into view.
        VisibilityChanged += () =>
        {
            if (_rosterStale && IsVisibleInTree()) Rebuild();
        };
        Rebuild();
    }

    // The roster changed while the page was out of view. It reads again whenever the window comes back (the game behind
    // wrote its save): rebuilding a hidden ledger then landed while the pages were coming up over the game.
    bool _rosterStale;

    void OnRosterChanged()
    {
        if (IsVisibleInTree()) Rebuild();
        else _rosterStale = true;
    }

    public override void _ExitTree()
    {
        if (_roster != null) _roster.Changed -= OnRosterChanged;
    }

    DSCollection.Launcher.Model.Saves.LoadedCharacter? Character(Game g) => _roster?.Of(g);

    // ---- Ledger -------------------------------------------------------------------------------------------------

    Control BuildLedger()
    {
        var col = Ui.VBox(14);
        col.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        col.SizeFlagsStretchRatio = 0.72f;

        var tabs = Ui.HBox(26);
        var group = new ButtonGroup();
        foreach (var (label, game) in new (string, Game?)[] { ("All worlds", null), ("Lordran", Game.Dsr), ("Drangleic", Game.Ds2), ("Lothric", Game.Ds3) })
        {
            var b = new Button { Text = label, ThemeTypeVariation = "NavButton", ToggleMode = true, ButtonGroup = group, ButtonPressed = game == _game, MouseDefaultCursorShape = CursorShape.PointingHand };
            b.Pressed += () => PickWorld(game);
            _worldTabs[game ?? AllWorlds] = b;
            tabs.AddChild(b);
        }
        col.AddChild(tabs);

        var head = Ui.HBox(24);
        var titles = Ui.VBox(0);
        titles.AddChild(Ui.Label("BONFIRES KINDLED", "Caption"));
        _tally = Ui.Label("", "TitleLabel");
        titles.AddChild(_tally);
        head.AddChild(titles);
        head.AddChild(Ui.Spacer());
        var tierBox = Ui.VBox(0);
        tierBox.AddChild(Ui.Label("YOUR TIER", "Caption", HorizontalAlignment.Right));
        _tierNumeral = Ui.Label("—", "TitleLabel", HorizontalAlignment.Right);
        _tierNumeral.AddThemeFontOverride("font", LauncherTheme.Display);
        tierBox.AddChild(_tierNumeral);
        head.AddChild(tierBox);
        col.AddChild(head);

        // A thin gold line: how many of the shown world's bonfires are kindled.
        _progress = new ProgressBar { ShowPercentage = false, CustomMinimumSize = new Vector2(0, 3), MaxValue = 1 };
        _progress.AddThemeStyleboxOverride("background", LauncherTheme.Box(new Color(1, 1, 1, 0.06f), null, 0, 0, 0));
        _progress.AddThemeStyleboxOverride("fill", LauncherTheme.Box(LauncherTheme.Accent, null, 0, 0, 0));
        col.AddChild(_progress);
        _who = Ui.Label("", "ItalicLabel");
        _who.ClipText = true;
        _who.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        col.AddChild(_who);

        var chips = Ui.HBox(6);
        var chipGroup = new ButtonGroup();
        _chipLit = Chip("KINDLED", chipGroup, true);
        _chipAll = Chip("ALL BONFIRES", chipGroup, false);
        chips.AddChild(_chipLit);
        chips.AddChild(_chipAll);
        col.AddChild(chips);

        _scroll = new ScrollContainer { SizeFlagsVertical = SizeFlags.ExpandFill, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, FollowFocus = true };
        _ledger = Ui.VBox(2);
        _ledger.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        var inset = Ui.Margin(_ledger, 0, 0, 14, 0);
        inset.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _scroll.AddChild(inset);
        col.AddChild(_scroll);
        return col;
    }

    Button Chip(string text, ButtonGroup group, bool litOnly)
    {
        var chip = new Button { Text = text, ToggleMode = true, ButtonGroup = group, ButtonPressed = _litOnly == litOnly, MouseDefaultCursorShape = CursorShape.PointingHand, FocusMode = FocusModeEnum.None };
        chip.AddThemeFontOverride("font", LauncherTheme.DisplayWide);
        chip.AddThemeFontSizeOverride("font_size", 11);
        chip.AddThemeColorOverride("font_color", LauncherTheme.TextDim);
        chip.AddThemeColorOverride("font_hover_color", LauncherTheme.Text);
        chip.AddThemeColorOverride("font_pressed_color", LauncherTheme.Bone);
        chip.AddThemeColorOverride("font_hover_pressed_color", LauncherTheme.Bone);
        chip.AddThemeStyleboxOverride("normal", LauncherTheme.Box(new Color(0, 0, 0, 0), LauncherTheme.Border, 1, 10, 7));
        chip.AddThemeStyleboxOverride("hover", LauncherTheme.Box(new Color(1, 1, 1, 0.04f), LauncherTheme.AccentDim, 1, 10, 7));
        chip.AddThemeStyleboxOverride("pressed", LauncherTheme.Box(new Color(0.2f, 0.15f, 0.08f, 0.85f), LauncherTheme.Accent, 1, 10, 7));
        chip.AddThemeStyleboxOverride("hover_pressed", LauncherTheme.Box(new Color(0.24f, 0.17f, 0.09f, 0.9f), LauncherTheme.Accent, 1, 10, 7));
        chip.Pressed += () => SetLitOnly(litOnly);
        return chip;
    }

    void PickWorld(Game? game)
    {
        if (_game == game) return;
        _game = game;
        MarkWorldTab();
        Rebuild();
        if (game is Game g) WorldFocused?.Invoke(g);
    }

    void SetLitOnly(bool on)
    {
        if (_litOnly == on) return;
        _litOnly = on;
        _chipLit.SetPressedNoSignal(on);
        _chipAll.SetPressedNoSignal(!on);
        Rebuild();
    }

    void Rebuild()
    {
        if (_ledger == null) return;
        _rosterStale = false;
        bool hadFocus = _rows.Values.Any(r => IsInstanceValid(r) && r.HasFocus());
        _ledger.QueueFreeChildren();
        _rows.Clear();
        _entries.Clear();
        if (!_browser.HasData)
        {
            _ledger.AddChild(Ui.Label("Bonfire data is missing from this install. Reinstall the launcher to restore it.", "DimLabel"));
            return;
        }

        // DSC_BONFIRE=<Game>:<bonfire id> (Ds2:2650) shows that bonfire, kindled or not, in its world (screenshots).
        if (ShotBonfire is { Length: > 0 } shot && Enum.TryParse<Game>(shot.Split(':')[0], true, out var shotGame))
        {
            _litOnly = false;
            _chipLit.SetPressedNoSignal(false);
            _chipAll.SetPressedNoSignal(true);
            if (_game != null && _game != shotGame) { _game = shotGame; MarkWorldTab(); }
        }

        var info = BonfireBrowser.TierOf(Character);
        _characterTier = info.Tier;
        _tierNumeral.Text = TierStyle.Numeral(info.Tier);
        _tierNumeral.AddThemeColorOverride("font_color", new Color(TierStyle.Colour(info.Tier)));
        _tierNumeral.TooltipText = $"{(info.Level is int lv ? $"Level {lv}" : "Level unknown")}, best weapon {info.BestUpgradeShare * 100:0}% upgraded";
        _tierNumeral.MouseFilter = MouseFilterEnum.Pass;

        var rows = _browser.Rows(Character, info.Tier, _settings.Difficulty, null, _game, false);
        var known = rows.SelectMany(r => r.Bonfires).ToList();
        int lit = known.Count(b => b.Lit);
        _tally.Text = known.Count > 0 ? $"{lit} / {known.Count}" : "—";
        _progress.Value = known.Count == 0 ? 0 : (double)lit / known.Count;
        string where = _game is Game only ? $" in {WorldStyle.For(only).Realm}" : "";
        _who.Text = $"{_roster?.Home?.Character.Name ?? "Your character"}{where}  ·  {(info.Level is int l ? $"level {l}" : "level unknown")}  ·  difficulty {Preset(_settings.Difficulty)}";

        var entries = new List<Entry>();
        foreach (var byTier in rows.GroupBy(r => r.EffectiveTier))
        {
            var shown = byTier.Where(a => !_litOnly || a.LitCount > 0).ToList();
            if (shown.Count == 0) continue;
            _ledger.AddChild(TierDivider(byTier.Key, byTier.Key == info.Tier));
            foreach (var area in shown)
            {
                _ledger.AddChild(AreaHeading(area));
                foreach (var b in area.Bonfires.Where(b => !_litOnly || b.Lit))
                    AddRow(new Entry(area.Game, area, b), entries);
            }
        }

        // Nothing kindled to list: the realm itself is offered, arriving where the character last rested, so the page
        // never ends in a dead end.
        if (_litOnly && entries.Count == 0 && _game is Game g)
        {
            var note = Ui.Label("No bonfire kindled here yet. Light one in the game and it appears here.", "DimLabel");
            note.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            _ledger.AddChild(Ui.Margin(note, 14, 18, 14, 10));
            AddRow(new Entry(g, null, null), entries);
        }
        if (entries.Count == 0)
            _ledger.AddChild(Ui.Margin(Ui.Label(_litOnly ? "No bonfire kindled yet. Light one in the game and it appears here." : "No areas found.", "DimLabel"), 14, 18, 14, 10));

        Ui.EnterPage(_ledger, reduceMotion: true);

        // Keep the bonfire shown when it is still listed; else the first kindled one at the character's tier (the place
        // they are most likely heading), else the first kindled one, else the first row.
        var pick = (ShotBonfire != null ? entries.FirstOrDefault(e => e.Key.Equals(ShotBonfire, StringComparison.OrdinalIgnoreCase)) : null)
            ?? (_shown != null ? entries.FirstOrDefault(e => e.Key == _shown.Key) : null)
            ?? entries.FirstOrDefault(e => e.CanTravel && e.Area?.EffectiveTier == info.Tier)
            ?? entries.FirstOrDefault(e => e.CanTravel)
            ?? entries.FirstOrDefault();
        if (pick != null) Preview(pick, force: true);
        else ClearShowcase();
        if (pick != null && _rows.TryGetValue(pick.Key, out var pickRow))
            Callable.From(() =>
            {
                if (!IsInstanceValid(pickRow)) return;
                if (hadFocus) pickRow.GrabFocus();
                else _scroll.EnsureControlVisible(pickRow);
            }).CallDeferred();
    }

    void AddRow(Entry e, List<Entry> entries)
    {
        var row = Row(e);
        _rows[e.Key] = row;
        _entries[e.Key] = e;
        entries.Add(e);
        _ledger.AddChild(row);
    }

    Control TierDivider(int tier, bool yours)
    {
        var box = Ui.HBox(12);
        var name = Ui.Label($"TIER {TierStyle.Numeral(tier)}", "Caption");
        name.AddThemeFontOverride("font", LauncherTheme.DisplayWide);
        name.AddThemeFontSizeOverride("font_size", 13);
        name.AddThemeColorOverride("font_color", new Color(TierStyle.Colour(tier)));
        box.AddChild(name);
        var band = Ui.Label(Bands[tier - 1], "Caption");
        band.AddThemeFontSizeOverride("font_size", 10);
        box.AddChild(band);
        // A hairline through the middle of the words, in the tier's colour.
        box.AddChild(new ColorRect { Color = new Color(TierStyle.Colour(tier)) { A = 0.22f }, CustomMinimumSize = new Vector2(0, 1), SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ShrinkCenter });
        if (yours)
        {
            var mark = Ui.Label("YOUR TIER", "Caption");
            mark.AddThemeFontSizeOverride("font_size", 10);
            mark.AddThemeColorOverride("font_color", LauncherTheme.Accent);
            box.AddChild(mark);
        }
        return Ui.Margin(box, 0, 20, 0, 4);
    }

    Control AreaHeading(AreaRow area)
    {
        var line = Ui.HBox(10);
        line.CustomMinimumSize = new Vector2(0, 30);
        var margin = Ui.Margin(line, 14, 6, 14, 0);
        var name = Ui.Label(area.Area.ToUpperInvariant(), "Caption");
        name.AddThemeFontSizeOverride("font_size", 11);
        name.AddThemeColorOverride("font_color", area.LitCount > 0 ? LauncherTheme.Accent : new Color(LauncherTheme.TextDim, 0.8f));
        name.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        name.ClipText = true;
        line.AddChild(name);
        if (_game == null)
        {
            var realm = Ui.Label(WorldStyle.For(area.Game).Realm.ToUpperInvariant(), "Caption");
            realm.AddThemeFontSizeOverride("font_size", 10);
            realm.AddThemeColorOverride("font_color", new Color(LauncherTheme.TextDim, 0.7f));
            line.AddChild(realm);
        }
        var count = Ui.Label(area.BonfiresKnown ? $"{area.LitCount}/{area.Bonfires.Count}" : "NO WARP BONFIRE", "Caption");
        count.AddThemeFontSizeOverride("font_size", 10);
        if (!area.BonfiresKnown) count.AddThemeColorOverride("font_color", new Color(LauncherTheme.TextDim, 0.55f));
        line.AddChild(count);
        if (area.EffectiveTier != area.AreaTier)
        {
            var raised = Ui.Label($"{TierStyle.Numeral(area.AreaTier)} → {TierStyle.Numeral(area.EffectiveTier)}", "Caption");
            raised.AddThemeFontSizeOverride("font_size", 10);
            raised.AddThemeColorOverride("font_color", new Color(TierStyle.Colour(area.EffectiveTier)));
            raised.TooltipText = $"Tier {area.AreaTier} area, raised to tier {area.EffectiveTier} by the difficulty setting";
            raised.MouseFilter = MouseFilterEnum.Pass;
            line.AddChild(raised);
        }
        return margin;
    }

    /// <summary>One bonfire: a gem in its tier's colour when kindled, a hollow one when not, and its name. A button, so mouse, keys and pad all work.</summary>
    Button Row(Entry e)
    {
        var row = new Button
        {
            CustomMinimumSize = new Vector2(0, 48), SizeFlagsHorizontal = SizeFlags.ExpandFill,
            MouseDefaultCursorShape = e.CanTravel ? CursorShape.PointingHand : CursorShape.Arrow, FocusMode = FocusModeEnum.All,
        };
        row.AddThemeStyleboxOverride("normal", new StyleBoxEmpty());
        row.AddThemeStyleboxOverride("pressed", new StyleBoxEmpty());
        row.AddThemeStyleboxOverride("hover", MenuStyle.RowGlow(0.4f));
        row.AddThemeStyleboxOverride("focus", MenuStyle.RowGlow(0.65f));

        var line = Ui.HBox(14);
        line.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        line.OffsetLeft = 22;
        line.OffsetRight = -14;
        row.AddChild(line);

        var tierColour = new Color(TierStyle.Colour(e.Area?.EffectiveTier ?? _characterTier));
        var gem = new TextureRect
        {
            Texture = e.Lit ? LauncherTheme.Diamond(11, tierColour) : Hollow(11, e.Bonfire == null ? new Color(LauncherTheme.Accent, 0.5f) : new Color(LauncherTheme.TextDim, 0.45f)),
            StretchMode = TextureRect.StretchModeEnum.KeepCentered, CustomMinimumSize = new Vector2(12, 0),
        };
        line.AddChild(gem);

        var name = Ui.Label(e.Bonfire != null ? e.Name : $"Travel to {WorldStyle.For(e.Game).Realm}", "ValueLabel");
        name.AddThemeFontSizeOverride("font_size", 20);
        name.AddThemeColorOverride("font_color", e.Lit ? LauncherTheme.Bone : e.Bonfire == null ? new Color(LauncherTheme.Text, 0.8f) : new Color(LauncherTheme.Text, 0.42f));
        if (e.Bonfire == null) name.AddThemeFontOverride("font", LauncherTheme.SerifItalic);
        name.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        name.ClipText = true;
        name.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        line.AddChild(name);

        if (e.Bonfire is { Lit: false })
        {
            var unlit = Ui.Label("UNLIT", "Caption");
            unlit.AddThemeFontSizeOverride("font_size", 10);
            unlit.AddThemeColorOverride("font_color", new Color(LauncherTheme.TextDim, 0.55f));
            line.AddChild(unlit);
        }
        foreach (var child in line.GetChildren().OfType<Control>()) child.MouseFilter = MouseFilterEnum.Ignore;
        line.MouseFilter = MouseFilterEnum.Ignore;

        row.MouseEntered += () => Preview(e);
        row.FocusEntered += () => Preview(e);
        row.Pressed += () => Travel(e);
        return row;
    }

    /// <summary>An outlined diamond: a bonfire not kindled yet.</summary>
    static ImageTexture Hollow(int size, Color color)
    {
        var img = Image.CreateEmpty(size, size, false, Image.Format.Rgba8);
        float c = (size - 1) / 2f;
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                float d = Mathf.Abs(x - c) + Mathf.Abs(y - c);
                float a = Mathf.Clamp(1.2f - Mathf.Abs(d - (c - 0.8f)), 0, 1);
                img.SetPixel(x, y, new Color(color, color.A * a));
            }
        return ImageTexture.CreateFromImage(img);
    }

    /// <summary>The shown bonfire's row glows like the games' own menu cursor, so the ledger says what the showcase shows.</summary>
    void Highlight()
    {
        foreach (var (key, row) in _rows)
        {
            if (!IsInstanceValid(row)) continue;
            bool on = _shown?.Key == key;
            row.AddThemeStyleboxOverride("normal", on ? MenuStyle.RowGlow(0.9f) : new StyleBoxEmpty());
            row.AddThemeStyleboxOverride("hover", on ? MenuStyle.RowGlow(1f) : MenuStyle.RowGlow(0.4f));
        }
    }


    static readonly string[] Bands = ["levels 1-15", "levels 16-25", "levels 26-35", "levels 36-45", "levels 46-55", "levels 56-65", "levels 66-80", "levels 81-100", "levels 101-125", "levels 126 and up"];

    static string Preset(DifficultyPreset p) => p switch
    {
        DifficultyPreset.Off => "off",
        DifficultyPreset.Tiered => "tiered",
        DifficultyPreset.Scaled => "scaled",
        _ => "hard",
    };

    // ---- Showcase -----------------------------------------------------------------------------------------------

    Control BuildShowcase()
    {
        var col = Ui.VBox(18);
        col.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        col.SizeFlagsVertical = SizeFlags.ExpandFill;

        // The picture, 16:9, with the place's name over a dark fall at its foot.
        _frame = new PanelContainer { ClipContents = true, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _frame.AddThemeStyleboxOverride("panel", LauncherTheme.Box(new Color(0.03f, 0.028f, 0.024f, 0.9f), LauncherTheme.Border, 1, 1, 0));
        col.AddChild(_frame);
        // 16:9 to the column's width, leaving room under it for the facts and Travel.
        col.Resized += () => _frame.CustomMinimumSize = new Vector2(0, Mathf.Max(240, Mathf.Min(col.Size.X * 9 / 16, col.Size.Y - 170)));

        var layers = new Control { ClipContents = true };
        _frame.AddChild(layers);

        _standIn = new Control();
        _standIn.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _standIn.AddChild(new TextureRect { Name = "Sky", AnchorRight = 1, AnchorBottom = 1, ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.Scale });
        _standInName = Ui.Label("", "Caption", HorizontalAlignment.Center);
        _standInName.AddThemeFontOverride("font", LauncherTheme.DisplayWide);
        _standInName.AddThemeFontSizeOverride("font_size", 30);
        _standInName.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _standInName.OffsetBottom = -60;
        _standIn.AddChild(_standInName);
        layers.AddChild(_standIn);

        _picture = new TextureRect { ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCovered, Visible = false };
        _picture.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _picture.Resized += () => _picture.PivotOffset = _picture.Size / 2;
        layers.AddChild(_picture);

        // Dark fall over the lower third, so the name reads on any picture.
        var fall = new Gradient();
        fall.SetColor(0, new Color(0, 0, 0, 0));
        fall.SetColor(1, new Color(0.02f, 0.016f, 0.012f, 0.92f));
        var scrim = new TextureRect
        {
            AnchorTop = 0.45f, AnchorRight = 1, AnchorBottom = 1, ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.Scale,
            Texture = new GradientTexture2D { Gradient = fall, FillFrom = new Vector2(0.5f, 0), FillTo = new Vector2(0.5f, 1), Width = 8, Height = 64 },
            MouseFilter = MouseFilterEnum.Ignore,
        };
        layers.AddChild(scrim);

        var title = Ui.VBox(2);
        title.SetAnchorsAndOffsetsPreset(LayoutPreset.BottomWide);
        title.GrowVertical = GrowDirection.Begin;
        title.OffsetLeft = 32;
        title.OffsetRight = -32;
        title.OffsetBottom = -26;
        title.MouseFilter = MouseFilterEnum.Ignore;
        _showRealm = Ui.Label("", "Caption");
        _showRealm.AddThemeColorOverride("font_color", LauncherTheme.Accent);
        title.AddChild(_showRealm);
        _showName = Ui.Label("", "HeaderLarge");
        _showName.AddThemeFontSizeOverride("font_size", 46);
        _showName.AddThemeColorOverride("font_color", LauncherTheme.Bone);
        _showName.AddThemeColorOverride("font_shadow_color", new Color(0, 0, 0, 0.7f));
        _showName.AddThemeConstantOverride("shadow_offset_y", 2);
        _showName.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        title.AddChild(_showName);
        _showArea = Ui.Label("", "ItalicLabel");
        _showArea.AddThemeFontSizeOverride("font_size", 20);
        title.AddChild(_showArea);
        layers.AddChild(title);

        // Under the picture: tier, kindled or not, and the one call to action.
        var facts = Ui.HBox(18);
        var text = Ui.VBox(6);
        text.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _showTier = Ui.Label("", "Caption");
        _showTier.AddThemeFontOverride("font", LauncherTheme.DisplayWide);
        _showTier.AddThemeFontSizeOverride("font_size", 13);
        text.AddChild(_showTier);
        var status = Ui.HBox(10);
        _statusGem = new TextureRect { StretchMode = TextureRect.StretchModeEnum.KeepCentered, CustomMinimumSize = new Vector2(12, 0) };
        status.AddChild(_statusGem);
        _showStatus = Ui.Label("", "Caption");
        _showStatus.AddThemeFontSizeOverride("font_size", 12);
        status.AddChild(_showStatus);
        text.AddChild(status);
        _showNote = Ui.Label("", "ItalicLabel");
        _showNote.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _showNote.AddThemeColorOverride("font_color", LauncherTheme.TextDim);
        text.AddChild(_showNote);
        facts.AddChild(text);

        _travel = new Button { Text = "TRAVEL", ThemeTypeVariation = "PrimaryButton", MouseDefaultCursorShape = CursorShape.PointingHand, CustomMinimumSize = new Vector2(240, 60), SizeFlagsVertical = SizeFlags.ShrinkBegin, FocusMode = FocusModeEnum.None };
        _travel.Pressed += () => { if (_shown != null) Travel(_shown); };
        facts.AddChild(_travel);
        col.AddChild(facts);
        return col;
    }

    void ClearShowcase()
    {
        _shown = null;
        _pictureKey = null;
        _picture.Visible = false;
        _standIn.Visible = true;
        _standInName.Text = "";
        _showRealm.Text = _game is Game g ? WorldStyle.For(g).Realm.ToUpperInvariant() : "";
        _showName.Text = "No bonfire";
        _showArea.Text = "";
        _showTier.Text = "";
        _showStatus.Text = "";
        _statusGem.Texture = null;
        _showNote.Text = "";
        _travel.Disabled = true;
        _travel.Visible = false;
        Highlight();
    }

    /// <summary>Puts a bonfire on the showcase: its words at once, its picture once the pointer settles.</summary>
    async void Preview(Entry e, bool force = false)
    {
        if (!force && _shown?.Key == e.Key) return;
        _shown = e;
        Highlight();
        var style = WorldStyle.For(e.Game);
        int tier = e.Area?.EffectiveTier ?? _characterTier;
        var tierColour = new Color(TierStyle.Colour(tier));

        _showRealm.Text = style.Realm.ToUpperInvariant();
        _showName.Text = e.Name;
        _showArea.Text = e.Area?.Area ?? "";
        _showTier.Text = e.Area == null ? "" : e.Area.EffectiveTier == e.Area.AreaTier
            ? $"TIER {TierStyle.Numeral(tier)}   ·   {Bands[tier - 1].ToUpperInvariant()}"
            : $"TIER {TierStyle.Numeral(tier)}   ·   RAISED FROM {TierStyle.Numeral(e.Area.AreaTier)} BY DIFFICULTY";
        _showTier.AddThemeColorOverride("font_color", tierColour);

        if (e.Bonfire == null)
        {
            _statusGem.Texture = Hollow(11, new Color(LauncherTheme.Accent, 0.6f));
            _showStatus.Text = "LAST BONFIRE";
            _showNote.Text = "You arrive at the bonfire you last rested at.";
        }
        else if (e.Lit)
        {
            _statusGem.Texture = LauncherTheme.Diamond(11, tierColour);
            _showStatus.Text = "KINDLED";
            _showNote.Text = e.CanTravel ? (tier > _characterTier + 1 ? "A harder place than your tier. Tread carefully." : "") : "This bonfire cannot be travelled to yet.";
        }
        else
        {
            _statusGem.Texture = Hollow(11, new Color(LauncherTheme.TextDim, 0.6f));
            _showStatus.Text = "NOT YET KINDLED";
            _showNote.Text = "Find and light this bonfire in the game to travel here.";
        }
        _showStatus.AddThemeColorOverride("font_color", e.Lit ? LauncherTheme.Bone : LauncherTheme.TextDim);
        _travel.Visible = true;
        _travel.Disabled = !e.CanTravel;
        _travel.Text = e.CanTravel ? "TRAVEL" : "UNLIT";

        int generation = ++_previewGeneration;
        // A sweep of the pointer over the ledger only loads the picture of the row it settles on.
        if (!force) await ToSignal(GetTree().CreateTimer(0.09), SceneTreeTimer.SignalName.Timeout);
        if (generation != _previewGeneration || !IsInsideTree()) return;
        ShowPicture(e, generation);
    }

    /// <summary>
    /// The place's picture: the one shipped with the launcher for this bonfire (data/bonfire-art, every bonfire has one), else
    /// the wikis' for DSR and DS2, else the game's own warp-menu picture (DS3, DS2). A wiki picture that does not come (not
    /// cached and offline, or none) falls through to the game's. Until one arrives the world's sky stands in, with the name.
    /// </summary>
    async void ShowPicture(Entry e, int generation)
    {
        string key = e.Area != null ? $"{e.Game}:{e.Area.Area}:{e.Bonfire?.Bonfire.Id}" : $"{e.Game}";
        // The same place again (a rebuild while its picture loads): the load under way shows it for this preview.
        _pictureGeneration = generation;
        if (_pictureKey == key) return;
        _pictureKey = key;

        var style = WorldStyle.For(e.Game);
        var sky = new Gradient();
        sky.SetColor(0, style.SkyTop.Lerp(style.Glow, 0.14f));
        sky.SetColor(1, style.SkyBottom.Darkened(0.45f));
        _standIn.GetNode<TextureRect>("Sky").Texture = new GradientTexture2D { Gradient = sky, FillFrom = new Vector2(0.5f, 0), FillTo = new Vector2(0.5f, 1), Width = 8, Height = 64 };
        _standInName.Text = (e.Area?.Area ?? style.Realm).ToUpperInvariant();
        _standInName.AddThemeColorOverride("font_color", new Color(style.Glow, 0.3f));

        var shipped = await ShippedPicture(e);
        if (!StillWanted(key)) return;
        generation = _pictureGeneration;
        if (shipped != null)
        {
            Reveal(shipped, e.Lit || e.Bonfire == null);
            return;
        }

        // The wikis' picture lands in a hidden stand-in rect (they load in the background); it is taken from there.
        if (e.Area != null && e.Game is Game.Dsr or Game.Ds2 && WikiPicture != null)
        {
            var proxy = new TextureRect { Visible = false };
            AddChild(proxy);
            bool done = false;
            proxy.VisibilityChanged += () =>
            {
                if (done || !proxy.Visible || proxy.Texture == null) return;
                done = true;
                if (generation == _previewGeneration) Reveal(proxy.Texture, e.Lit || e.Bonfire == null);
                proxy.QueueFree();
            };
            if (WikiPicture(e.Area.Area, e.Game, proxy))
            {
                // No wiki picture after a few seconds (not cached and offline, or the wikis turned out to have none):
                // the game's own picture instead of the stand-in for good.
                GetTree().CreateTimer(3).Timeout += async () =>
                {
                    if (IsInstanceValid(proxy)) proxy.QueueFree();
                    if (done) return;
                    done = true;
                    var fallback = await GamePicture(e);
                    if (fallback != null && generation == _previewGeneration && IsInsideTree()) Reveal(fallback, e.Lit || e.Bonfire == null);
                };
                FadeToStandIn();
                return;
            }
            proxy.QueueFree();
        }

        var tex = await GamePicture(e);
        if (!StillWanted(key)) return;
        if (tex != null) Reveal(tex, e.Lit || e.Bonfire == null);
        else FadeToStandIn();
    }

    /// <summary>Whether the picture of this key is still the one to show (no other place picked since, the page still up).</summary>
    bool StillWanted(string key) => _pictureKey == key && _pictureGeneration == _previewGeneration && IsInsideTree();

    void FadeToStandIn()
    {
        _standIn.Visible = true;
        if (!_picture.Visible) return;
        var t = _picture.CreateTween();
        t.TweenProperty(_picture, "modulate:a", 0f, 0.18f);
        t.TweenCallback(Callable.From(() => _picture.Visible = false));
    }

    /// <summary>Fades the picture in with a slow settle, the way the games' loading art comes up. Unlit places stay dim.</summary>
    void Reveal(Texture2D tex, bool bright)
    {
        _picture.Texture = tex;
        _picture.Visible = true;
        _picture.Modulate = new Color(1, 1, 1, 0);
        _picture.Scale = new Vector2(1.06f, 1.06f);
        _picture.SelfModulate = bright ? Colors.White : new Color(0.55f, 0.55f, 0.6f);
        var t = _picture.CreateTween().SetParallel();
        t.TweenProperty(_picture, "modulate:a", 1f, 0.35f).SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.Out);
        t.TweenProperty(_picture, "scale", Vector2.One, 1.4f).SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.Out);
        t.Chain().TweenCallback(Callable.From(() => { if (_picture.Texture == tex) _standIn.Visible = false; }));
    }

    /// <summary>The picture shipped for this bonfire; for a place with no bonfire picked, its first kindled bonfire's.</summary>
    static async Task<Texture2D?> ShippedPicture(Entry e)
    {
        if (e.Area == null) return null;
        var ids = e.Bonfire != null ? [e.Bonfire.Bonfire.Id] : e.Area.Bonfires.OrderByDescending(b => b.Lit).Select(b => b.Bonfire.Id);
        if (ids.Select(id => BonfireArt.PathOf(e.Game, id)).FirstOrDefault(p => p != null) is not { } path) return null;
        if (Shipped.TryGetValue(path, out var tex)) return tex;
        // The Image is made here on the main thread and only filled on a pool thread (see CodexPage.LoadWikiTexture).
        var image = new Image();
        bool ok = await Task.Run(() => FillJpg(image, path));
        if (!Shipped.TryGetValue(path, out tex)) Shipped[path] = tex = ok ? ImageTexture.CreateFromImage(image) : null;
        return tex;
    }

    static readonly Dictionary<string, Texture2D?> Shipped = new();

    static bool FillJpg(Image image, string path)
    {
        try { return image.LoadJpgFromBuffer(File.ReadAllBytes(path)) == Error.Ok; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>The shipped picture of a bonfire, read now (one small JPEG) for the loading screen; null when there is none.</summary>
    static Texture2D? ShippedPicture(Game game, int bonfireId)
    {
        if (BonfireArt.PathOf(game, bonfireId) is not { } path) return null;
        if (Shipped.TryGetValue(path, out var tex)) return tex;
        var image = new Image();
        return Shipped[path] = FillJpg(image, path) ? ImageTexture.CreateFromImage(image) : null;
    }

    async Task<Texture2D?> GamePicture(Entry e)
    {
        if (e.Game is not (Game.Ds3 or Game.Ds2) || e.Area == null) return null;
        var images = await (e.Game == Game.Ds3 ? Images() : Ds2Images(_settings));
        if (images == null) return null;
        // This bonfire's own picture; for a place with no bonfire picked, its first kindled bonfire's.
        var ids = e.Bonfire != null ? [e.Bonfire.Bonfire.Id] : e.Area.Bonfires.OrderByDescending(b => b.Lit).Select(b => b.Bonfire.Id);
        if (ids.Select(images.ImageOf).FirstOrDefault(i => i != null) is not int id)
            if (e.Area.Bonfires.Select(b => images.ImageOf(b.Bonfire.Id)).FirstOrDefault(i => i != null) is not int fallback) return null;
            else id = fallback;
        // DS2 bonfire ids and DS3 picture ids overlap (10650 is both), so DS2's are kept apart in the cache.
        int key = e.Game == Game.Ds2 ? -id : id;
        if (Pictures.TryGetValue(key, out var tex)) return tex;
        var dds = await Task.Run(() => images.Dds(id));
        if (!Pictures.TryGetValue(key, out tex))
        {
            tex = dds != null ? FromDds(dds) : null;
            Pictures[key] = tex;
        }
        return tex;
    }

    void Travel(Entry e)
    {
        if (_shown?.Key != e.Key) Preview(e);
        if (!e.CanTravel)
        {
            // Not kindled: the status line answers instead of a dead click.
            _showStatus.Modulate = new Color(1, 1, 1, 0.2f);
            _showStatus.CreateTween().TweenProperty(_showStatus, "modulate:a", 1f, 0.35f);
            return;
        }
        TravelRequested?.Invoke(e.Game, e.Bonfire?.Bonfire);
    }

    // The games' own warp-menu pictures (DS3, DS2), read once in the background and decoded as the showcase needs them.
    static Task<BonfireImages?>? _images, _ds2Images;
    static readonly Dictionary<int, Texture2D?> Pictures = new();

    Task<BonfireImages?> Images() => Images(_settings);

    /// <summary>DS3's bonfire table and warp pictures, loaded once for every page (the loading screen uses them too).</summary>
    internal static Task<BonfireImages?> Images(LauncherSettings settings) => _images ??= Task.Run(() =>
    {
        try { return BonfireImages.LoadDs3(settings.ResolveDs3Regulation(), settings.ResolveDs3DataDirs()); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { return null; }
    });

    internal static Task<BonfireImages?> Ds2Images(LauncherSettings settings) => _ds2Images ??= Task.Run(() =>
    {
        try { return BonfireImages.LoadDs2(settings.ResolveDs2MenuDirs()); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    });

    /// <summary>A warp picture as a texture (cached), or null when the menu files are not there.</summary>
    internal static Texture2D? Picture(BonfireImages images, int imageId)
    {
        if (Pictures.TryGetValue(imageId, out var cached)) return cached;
        Texture2D? tex = null;
        if (images.Dds(imageId) is { } dds) tex = FromDds(dds);
        return Pictures[imageId] = tex;
    }

    /// <summary>
    /// The picture of a bonfire (DS3 BonfireWarpParam row, DS2 bonfire id, DSR entity id) for the loading screen: the
    /// shipped one, else the game's warp picture if its table is read.
    /// </summary>
    internal static Texture2D? PictureOfBonfire(LauncherSettings settings, Game game, int bonfireId)
    {
        if (ShippedPicture(game, bonfireId) is { } shipped) return shipped;
        var task = game switch { Game.Ds3 => Images(settings), Game.Ds2 => Ds2Images(settings), _ => null };
        if (task is not { IsCompletedSuccessfully: true } || task.Result is not { } images || images.ImageOf(bonfireId) is not int id) return null;
        int key = game == Game.Ds2 ? -id : id;
        if (Pictures.TryGetValue(key, out var cached)) return cached;
        return Pictures[key] = images.Dds(id) is { } dds ? FromDds(dds) : null;
    }

    /// <summary>
    /// A picture from its DDS. DS2's sit in the corner of a larger transparent texture, so the picture is cut to the
    /// part that is drawn.
    /// </summary>
    static Texture2D? FromDds(byte[] dds)
    {
        var image = new Image();
        if (image.LoadDdsFromBuffer(dds) != Error.Ok) return null;
        if (image.IsCompressed()) image.Decompress();
        var used = image.GetUsedRect();
        if (used.Size.X > 16 && used.Size.Y > 16 && used.Size != image.GetSize()) image = image.GetRegion(used);
        return ImageTexture.CreateFromImage(image);
    }

    /// <summary>
    /// The wikis' picture of a place (the Codex's local cache): DSR has no warp pictures in the game, and DS2's are
    /// small, so these come first for them. Returns false when the wikis have none. Set by LauncherRoot.
    /// </summary>
    public Func<string, Game, TextureRect, bool>? WikiPicture { get; set; }
}
