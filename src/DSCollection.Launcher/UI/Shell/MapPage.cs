using DSCollection.Core.Difficulty;
using DSCollection.Core.Maps;
using DSCollection.Core.Model;
using DSCollection.Launcher.Model;
using DSCollection.Launcher.Model.Difficulty;
using DSCollection.Launcher.Model.Map;
using DSCollection.Launcher.Model.Progress;
using Godot;

namespace DSCollection.Launcher.UI.Shell;

/// <summary>
/// The world map. Where the player's own install lets the launcher draw it (Lordran so far), the real top-down map
/// (<see cref="AtlasView"/>: zoom from the whole world to one area, a minimap that follows the player, "you are here" at
/// the last rested bonfire). Otherwise, and on request, each world as a schematic of its areas and the roads between
/// them (data/map/world-map.tsv, hand-drawn, no game art), every area in its tier colour, with the bonfires lit and the
/// lords felled from the saves.
/// The Checklist view (and each area's panel) marks what is left: the lords not felled and the bonfires not lit, per
/// area (<see cref="WorldProgress"/>, the same counts the Journey page shows); the map marks each area's count too.
/// Choosing an area shows its details and Travel. Travel starts the area's game like Home does: the character arrives
/// at the bonfire they last rested at until bonfire boot ("Skip title screen on game launch") can pick the bonfire.
/// </summary>
public partial class MapPage : Control
{
    readonly Roster _roster;
    readonly LauncherSettings _settings;
    readonly WorldMap _map = new();
    WorldSwitch _worldSwitch = null!;
    readonly Dictionary<Game, string> _selected = new();
    Game _game;
    WorldMapView? _view;
    WorldProgress? _progress;
    MapCanvas _canvas = null!;
    Label _realm = null!, _summary = null!, _elsewhere = null!, _atlasStatus = null!;
    Control _mapHost = null!;
    AtlasView? _atlasView;
    Game? _atlasGame;
    Button _realButton = null!, _schematicButton = null!, _minimapButton = null!, _buildButton = null!, _floorUp = null!, _floorDown = null!, _checklistButton = null!, _tiltButton = null!;
    bool _schematic, _building, _checklist;
    VBoxContainer _detail = null!;

    public event Action<Game>? WorldFocused;
    public event Action<Game>? TravelRequested;

    public bool ReduceMotion { get; set; }

    public MapPage(Roster roster, LauncherSettings settings, Game game)
    {
        _roster = roster;
        _settings = settings;
        _game = game;
    }

    public MapPage() : this(null!, new LauncherSettings(), Game.Ds3) { }

    /// <summary>Screenshot hook DSC_MAP_WORLD=dsr|ds2|ds3: this world whatever Home picks.</summary>
    static readonly Game? ScreenshotWorld = DSCollection.Core.Overlay.OverlayProtocol.ParseGame(System.Environment.GetEnvironmentVariable("DSC_MAP_WORLD") ?? "");

    /// <summary>Follows the world chosen on Home, like BossesPage.</summary>
    public void Show(Game game)
    {
        _game = ScreenshotWorld ?? game;
        _editing = null; // a pin being written belongs to the world that was shown
        _worldSwitch?.SelectWorld(_game);
        Rebuild();
    }

    /// <summary>
    /// The saves were read again. Only the page on show redraws now: every showing (LauncherRoot.GoTo, the overlay) calls
    /// Show, which rebuilds from the roster as it is then. Rebuilding the hidden page at start-up cost the second frame
    /// ~3 ms.
    /// </summary>
    void RebuildIfShown() { if (Visible) Rebuild(); }

    public override void _Ready()
    {
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        var col = Ui.VBox(14);
        var margin = Ui.Margin(col, 96, 36, 96, 28);
        margin.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(margin);

        // The world switch every page shares (LT / RT), first on the page as everywhere.
        _worldSwitch = new WorldSwitch();
        _worldSwitch.WorldChosen += g => { if (g is { } game) { Show(game); WorldFocused?.Invoke(game); } };
        col.AddChild(_worldSwitch);
        var head = Ui.HBox(28);
        var titles = Ui.VBox(0);
        titles.AddChild(Ui.Label("THE WORLD", "Caption"));
        _realm = Ui.Label("", "TitleLabel");
        titles.AddChild(_realm);
        _summary = Ui.Label("", "ItalicLabel");
        titles.AddChild(_summary);
        head.AddChild(titles);
        head.AddChild(Ui.Spacer());
        col.AddChild(head);
        col.AddChild(Ui.Rule(1400));

        var body = Ui.HBox(24);
        body.SizeFlagsVertical = SizeFlags.ExpandFill;
        var mapCol = Ui.VBox(8);
        mapCol.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _mapHost = new Control { SizeFlagsVertical = SizeFlags.ExpandFill, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _canvas = new MapCanvas(this);
        _canvas.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _mapHost.AddChild(_canvas);
        // The views and tools sit inside the map's own frame, along its top edge: one option row, not a third row of tabs.
        var tools = new PanelContainer { MouseFilter = MouseFilterEnum.Pass };
        tools.AddThemeStyleboxOverride("panel", MenuStyle.Fade(0.72f, 0f));
        tools.AnchorRight = 1;
        tools.AddChild(Ui.Margin(Toolbar(), 14, 6, 14, 10));
        _mapHost.AddChild(tools);
        // The real map is added to the frame later: the row stays in front of it.
        _mapHost.ChildEnteredTree += _ => Callable.From(() => { if (IsInstanceValid(tools)) _mapHost.MoveChild(tools, -1); }).CallDeferred();
        mapCol.AddChild(_mapHost);
        mapCol.AddChild(Legend());
        _elsewhere = Ui.Label("", "DimLabel");
        mapCol.AddChild(_elsewhere);
        body.AddChild(mapCol);

        var panel = new PanelContainer { ThemeTypeVariation = "Card", CustomMinimumSize = new Vector2(420, 0) };
        _detail = Ui.VBox(8);
        panel.AddChild(Ui.Margin(_detail, 10, 8, 10, 8));
        body.AddChild(panel);
        col.AddChild(body);

        if (_roster != null) _roster.Changed += RebuildIfShown;
        // Screenshot hooks (docs/launcher-ux.md): DSC_MAP_WORLD=dsr|ds2|ds3 picks the world, DSC_MAP_MINIMAP=1 opens the minimap,
        // DSC_MAP_CHECKLIST=1 opens the checklist, DSC_MAP_AREA=<area> picks an area, DSC_MAP_ROUTES=1 shows the schematic,
        // DSC_MAP_TILT=0|1 the flat or the 3D look, DSC_MAP_ZOOM=<pixels per metre> how close.
        if (System.Environment.GetEnvironmentVariable("DSC_MAP_CHECKLIST") == "1") { _checklist = true; _checklistButton.SetPressedNoSignal(true); }
        if (System.Environment.GetEnvironmentVariable("DSC_MAP_ROUTES") == "1") { _schematic = true; _schematicButton.SetPressedNoSignal(true); }
        // Built once while hidden: its first showing then rebuilds a warmed page (a first build costs twice a rebuild).
        Show(_game);
        if (System.Environment.GetEnvironmentVariable("DSC_MAP_AREA") is { Length: > 0 } shotArea)
        {
            Select(shotArea);
            // Again once the page has its size, so the real map glides to the area (the first pick cannot: no size yet).
            GetTree().CreateTimer(1.5).Timeout += () => { if (IsInstanceValid(this)) Select(shotArea); };
        }
        // DSC_MAP_EXPLORE=1 opens Explore on DSC_MAP_AREA's map; DSC_MAP_EXPLORE_CAM="x,y,z,yaw,pitch" places its camera.
        if (System.Environment.GetEnvironmentVariable("DSC_MAP_EXPLORE") == "1")
            GetTree().CreateTimer(3).Timeout += () => { if (IsInstanceValid(this)) _exploreButton.ButtonPressed = true; };
        // DSC_MAP_ZOOM=<screen pixels per metre>: the real map that close, after the area's glide.
        if (float.TryParse(System.Environment.GetEnvironmentVariable("DSC_MAP_ZOOM"), System.Globalization.CultureInfo.InvariantCulture, out float shotZoom))
            GetTree().CreateTimer(2.5).Timeout += () => { if (IsInstanceValid(this)) _atlasView?.SetZoom(shotZoom); };
        if (System.Environment.GetEnvironmentVariable("DSC_MAP_MINIMAP") == "1")
            PressMinimapWhenPlaced(20);
    }

    /// <summary>Screenshot hook: opens the minimap once the save's "you are here" is known (it can load after the page).</summary>
    void PressMinimapWhenPlaced(int tries) => GetTree().CreateTimer(0.5).Timeout += () =>
    {
        if (!IsInstanceValid(this)) return;
        if (_atlasView?.Player != null) _minimapButton.ButtonPressed = true;
        else if (tries > 0) PressMinimapWhenPlaced(tries - 1);
    };

    public override void _ExitTree()
    {
        if (_roster != null) _roster.Changed -= RebuildIfShown;
    }

    void Rebuild()
    {
        if (_canvas == null) return;
        var style = WorldStyle.For(_game);
        _realm.Text = style.Realm;
        if (!_map.HasData)
        {
            _view = null;
            _summary.Text = "Map data is missing from this install. Reinstall the launcher to restore it.";
            _canvas.QueueRedraw();
            ShowDetail(null);
            return;
        }

        var tier = BonfireBrowser.TierOf(g => _roster?.Of(g));
        var bosses = BossList.For(_game).Select(b => new MapBossInput(b.Id, b.Name, b.Area, b.Optional, b.Dlc));
        _view = _map.Build(_game, g => _roster?.Of(g), tier.Tier, _settings.Difficulty, bosses);

        var nodes = _view.Nodes;
        _progress = WorldProgress.From(_view);
        var p = _progress;
        int reached = nodes.Count(n => n.Reached);
        // DSR keeps only its warp-menu bonfires in the save, so those are the ones counted.
        string bonfires = $"{p.BonfiresLit} of {p.Bonfires} {(_game == Game.Dsr ? "warp bonfires" : "bonfires")} lit";
        _summary.Text = _roster?.Of(_game) == null
            ? $"{nodes.Count} areas  ·  no {style.Title} save read yet"
            : $"{reached} of {nodes.Count} areas reached  ·  {bonfires}  ·  {p.BossesFelled} of {p.Bosses} lords felled  ·  {p.Completion:P0} done";
        _elsewhere.Text = _view.Unplaced.Count == 0 ? "" :
            "Beyond the map: " + string.Join(",  ", _view.Unplaced.Select(b => $"{b.Name} ({(b.Felled ? "felled" : "not yet")})"));

        // Keep the chosen area per world; otherwise start at the furthest area reached, or the hub.
        if (!_selected.TryGetValue(_game, out var area) || _view.Node(area) == null)
            area = nodes.Where(n => n.Reached).OrderByDescending(n => n.AreaTier).FirstOrDefault()?.Area
                ?? nodes.FirstOrDefault(n => n.Area is "Firelink Shrine" or "Majula")?.Area ?? nodes.FirstOrDefault()?.Area;
        Select(area, focus: false); // the map view opens on the player, not the area picked for the side panel
        _canvas.QueueRedraw();
        ShowAtlas();
    }

    internal WorldMapView? View => _view;
    internal WorldProgress? Progress => _progress;
    internal bool ChecklistShown => _checklist;
    internal Game World => _game;
    internal string? SelectedArea => _selected.GetValueOrDefault(_game);

    internal void Select(string? area, bool focus = true)
    {
        if (area == null) { ShowDetail(null); return; }
        _selected[_game] = area;
        if (focus && _checklist) SetChecklist(false); // picking an area opens its own panel
        if (focus) _editing = null;
        if (focus && _pinList) SetPinList(false);
        if (_editing != null && !focus) { _canvas.QueueRedraw(); return; } // a pin being written keeps the panel
        if (_pinList) ShowPinList();
        else if (_checklist) ShowChecklist();
        else ShowDetail(_view?.Node(area));
        if (focus && _atlasView is { Visible: true, Minimap: false } av && av.Atlas.Maps.FirstOrDefault(m => m.Areas.Contains(area)) is { } map)
            av.Focus(map);
        _canvas.QueueRedraw();
    }

    internal void Travel() => TravelRequested?.Invoke(_game);

    void ShowDetail(MapNode? node)
    {
        _detail.QueueFreeChildren();
        if (node == null)
        {
            _detail.AddChild(Ui.Label("Choose an area on the map.", "DimLabel"));
            return;
        }
        var colour = new Color(TierStyle.Colour(node.EffectiveTier));
        var top = Ui.HBox(8);
        var realm = Ui.Label(WorldStyle.For(node.Game).Realm, "Caption");
        realm.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        top.AddChild(realm);
        var chip = Ui.Label(node.EffectiveTier == node.AreaTier ? $"Tier {TierStyle.Numeral(node.AreaTier)}"
            : $"Tier {TierStyle.Numeral(node.AreaTier)} → {TierStyle.Numeral(node.EffectiveTier)}", "Caption", HorizontalAlignment.Right);
        chip.AddThemeColorOverride("font_color", colour);
        chip.AddThemeFontOverride("font", LauncherTheme.Display);
        if (node.EffectiveTier != node.AreaTier) { chip.TooltipText = "Raised by the difficulty setting"; chip.MouseFilter = MouseFilterEnum.Pass; }
        top.AddChild(chip);
        _detail.AddChild(top);

        var name = Ui.Label(node.Area, "HeaderMedium");
        name.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        name.AddThemeColorOverride("font_color", LauncherTheme.Bone);
        _detail.AddChild(name);
        _detail.AddChild(Ui.Label(node.Reached ? "You have been here." : "Not reached yet.", "ItalicLabel"));
        if (_progress?.Area(node.Area) is { Total: > 0 } list)
        {
            var left = Ui.Label(list.Done ? "Everything here is done." : list.Summary + " here.", "BodyLabel");
            left.AddThemeColorOverride("font_color", list.Done ? LauncherTheme.Accent : LauncherTheme.Bone);
            _detail.AddChild(left);
        }
        _detail.AddChild(new ColorRect { Color = new Color(colour, 0.6f), CustomMinimumSize = new Vector2(0, 2) });

        _detail.AddChild(Heading("BONFIRES", node.LitCount, node.Bonfires.Count, "lit"));
        if (!node.BonfiresKnown)
            _detail.AddChild(Ui.Label(node.Game == Game.Dsr ? "No warp bonfire here (Lordran's save keeps only those)" : "None listed here", "DimLabel"));
        else
            foreach (var b in node.Bonfires)
                _detail.AddChild(Line(b.Bonfire.Name, b.Lit, b.Lit ? colour : new Color(LauncherTheme.TextDim, 0.5f)));

        if (node.Bosses.Count > 0)
        {
            _detail.AddChild(Heading("LORDS", node.FelledCount, node.Bosses.Count, "felled"));
            foreach (var boss in node.Bosses)
                _detail.AddChild(Line(boss.Name + BossTag(boss), boss.Felled, boss.Felled ? LauncherTheme.Accent : new Color(LauncherTheme.TextDim, 0.5f)));
        }
        AddAreaPins(node);

        _detail.AddChild(Ui.Spacer(horizontal: false));
        var travel = new Button
        {
            Text = _settings.PlayMode == DSCollection.Launcher.Model.Launch.Classic.PlayMode.Classic
                ? $"Play {ModeStyle.Short(node.Game)} Classic" : $"Travel to {WorldStyle.For(node.Game).TravelVerb}",
            ThemeTypeVariation = "PrimaryButton",
            MouseDefaultCursorShape = CursorShape.PointingHand,
            TooltipText = "Starts the game at the bonfire you last rested at",
        };
        ModeStyle.PaintPrimary(travel, _settings.PlayMode);
        travel.Pressed += Travel;
        _detail.AddChild(travel);
        var note = Ui.Label(_settings.PlayMode == DSCollection.Launcher.Model.Launch.Classic.PlayMode.Classic
            ? "Classic Mode: the game starts at its own title screen with its own characters, not at this bonfire."
            : "You arrive at the bonfire you last rested at. Arriving at a bonfire chosen here comes with bonfire boot.", "DimLabel");
        note.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _detail.AddChild(note);
        Ui.EnterPage(_detail, reduceMotion: true);
    }

    // ---- Checklist ----

    void SetChecklist(bool on)
    {
        _checklist = on;
        _checklistButton.SetPressedNoSignal(on);
        ShowViewName();
        if (on) ShowChecklist();
        else ShowDetail(_view?.Node(SelectedArea ?? ""));
    }

    /// <summary>
    /// The world's checklist in the side panel: each area with something left, what is left there (lords first), then the
    /// areas already done. Choosing an area opens its panel and finds it on the map.
    /// </summary>
    void ShowChecklist()
    {
        _detail.QueueFreeChildren();
        var p = _progress;
        var top = Ui.HBox(8);
        var caption = Ui.Label("CHECKLIST", "Caption");
        caption.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        top.AddChild(caption);
        if (p != null && p.Total > 0)
        {
            var pct = Ui.Label($"{p.Completion:P0}", "Caption", HorizontalAlignment.Right);
            pct.AddThemeFontOverride("font", LauncherTheme.Display);
            pct.AddThemeColorOverride("font_color", LauncherTheme.Accent);
            top.AddChild(pct);
        }
        _detail.AddChild(top);
        var title = Ui.Label(p == null || p.Left == 0 && p.Total > 0 ? "Nothing left" : "What is left", "HeaderMedium");
        title.AddThemeColorOverride("font_color", LauncherTheme.Bone);
        _detail.AddChild(title);
        if (p == null) { _detail.AddChild(Ui.Label("No map data.", "DimLabel")); return; }
        var sub = Ui.Label(p.Left == 0 ? $"Every lord of {WorldStyle.For(_game).Realm} is felled and every bonfire lit."
            : WorldProgress.LeftText(p.Bosses - p.BossesFelled, p.Bonfires - p.BonfiresLit) + $" across {p.AreasWithList - p.AreasDone} areas.", "ItalicLabel");
        sub.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _detail.AddChild(sub);
        if (_game == Game.Dsr)
        {
            var note = Ui.Label("Lordran's save keeps only the bonfires you can warp to, so those are the ones listed.", "DimLabel");
            note.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            _detail.AddChild(note);
        }
        _detail.AddChild(new ColorRect { Color = new Color(WorldStyle.For(_game).Glow, 0.5f), CustomMinimumSize = new Vector2(0, 2) });

        var scroll = new ScrollContainer { SizeFlagsVertical = SizeFlags.ExpandFill, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        var list = Ui.VBox(4);
        list.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        scroll.AddChild(list);
        _detail.AddChild(scroll);

        Button? first = null;
        foreach (var area in p.Areas.Where(a => a.Left > 0))
        {
            var node = _view?.Node(area.Area);
            var colour = node == null ? LauncherTheme.TextDim : new Color(TierStyle.Colour(node.EffectiveTier));
            var row = AreaButton(area, colour);
            first ??= row;
            list.AddChild(row);
            // A lord and a bonfire can share a name (DS3's "Vordt of the Boreal Valley"), so each line says which it is.
            foreach (var boss in area.Bosses.Where(b => !b.Felled))
                list.AddChild(Indent(Line(boss.Name + BossTag(boss), false, new Color(LauncherTheme.Accent, 0.75f), hollow: true, kind: "LORD")));
            foreach (var b in area.Bonfires.Where(b => !b.Lit))
                list.AddChild(Indent(Line(b.Bonfire.Name, false, new Color("ffad55", 0.75f), hollow: true, kind: "BONFIRE")));
        }
        var done = p.Areas.Where(a => a.Done).ToList();
        if (done.Count > 0)
        {
            list.AddChild(new Control { CustomMinimumSize = new Vector2(0, 6) });
            list.AddChild(Ui.Label($"DONE  ·  {done.Count}", "Caption"));
            foreach (var area in done)
            {
                var node = _view?.Node(area.Area);
                var row = AreaButton(area, node == null ? LauncherTheme.TextDim : new Color(TierStyle.Colour(node.EffectiveTier)));
                first ??= row;
                list.AddChild(row);
            }
        }
        Ui.EnterPage(_detail, reduceMotion: true);
    }

    /// <summary>One area's row in the checklist: its name in tier colour and how much is left; pressing it opens the area.</summary>
    Button AreaButton(AreaChecklist area, Color colour)
    {
        var b = new Button
        {
            Flat = true,
            Alignment = HorizontalAlignment.Left,
            MouseDefaultCursorShape = CursorShape.PointingHand,
            FocusMode = FocusModeEnum.All,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(0, 30),
            TooltipText = area.OnMap ? $"Show {area.Area} on the map" : "",
        };
        var row = Ui.HBox(8);
        row.MouseFilter = MouseFilterEnum.Ignore;
        row.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        row.AddChild(new TextureRect { Texture = LauncherTheme.Diamond(10, area.Done ? LauncherTheme.Accent : colour), StretchMode = TextureRect.StretchModeEnum.KeepCentered, MouseFilter = MouseFilterEnum.Ignore });
        var name = Ui.Label(area.Area, "BodyLabel");
        name.AddThemeColorOverride("font_color", area.Done ? new Color(LauncherTheme.Text, 0.7f) : LauncherTheme.Bone);
        name.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        name.ClipText = true;
        name.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        name.MouseFilter = MouseFilterEnum.Ignore;
        row.AddChild(name);
        var count = Ui.Label(area.Done ? "Done" : $"{area.Left} left", "Caption", HorizontalAlignment.Right);
        count.AddThemeFontOverride("font", LauncherTheme.Display);
        count.AddThemeColorOverride("font_color", area.Done ? LauncherTheme.Accent : LauncherTheme.TextDim);
        count.MouseFilter = MouseFilterEnum.Ignore;
        row.AddChild(count);
        b.AddChild(row);
        if (area.OnMap) b.Pressed += () => Select(area.Area);
        return b;
    }

    static Control Indent(Control c) => Ui.Margin(c, 22, 0, 0, 0);

    static string BossTag(MapBoss boss) => boss.Dlc ? "  · DLC" : boss.Optional ? "  · optional" : "";

    /// <summary>A section caption with its count: "BONFIRES  2 / 5 lit".</summary>
    static Control Heading(string caption, int done, int total, string verb)
    {
        var row = Ui.HBox(8);
        var c = Ui.Label(caption, "Caption");
        c.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        row.AddChild(c);
        if (total > 0)
        {
            var n = Ui.Label($"{done} / {total} {verb}", "Caption", HorizontalAlignment.Right);
            n.AddThemeColorOverride("font_color", done == total ? LauncherTheme.Accent : LauncherTheme.TextDim);
            row.AddChild(n);
        }
        return row;
    }

    /// <summary>Remaining counts on the real map's area names ("UNDEAD BURG · 2 LEFT"), for the areas the map piece holds.</summary>
    string? AtlasNote(AtlasMap m)
    {
        if (_progress == null) return null;
        var areas = _progress.Areas.Where(a => a.OnMap && m.Areas.Contains(a.Area) && a.Total > 0).ToList();
        if (areas.Count == 0) return null;
        int left = areas.Sum(a => a.Left);
        return left == 0 ? "Done" : $"{left} left";
    }

    /// <summary>Lit or not for a bonfire marker on the real map, when the checklist knows that bonfire (DSR's ids match).</summary>
    bool? AtlasBonfireLit(int id) =>
        _view?.Nodes.SelectMany(n => n.Bonfires).FirstOrDefault(b => b.Bonfire.Id == id) is { } row ? row.Lit : null;

    // ---- Real map ----

    /// <summary>Every world can be drawn (when its level files are found); see <see cref="LauncherSettings.ResolveMapData"/>.</summary>
    static bool CanDraw(Game game) => game is Game.Dsr or Game.Ds2 or Game.Ds3;

    /// <summary>The 3D look, as last left (on at first); the screenshot hook DSC_MAP_TILT=0|1 wins and is not saved.</summary>
    bool Tilted => System.Environment.GetEnvironmentVariable("DSC_MAP_TILT") switch { "1" => true, "0" => false, _ => _settings.MapTilted };

    static string AtlasDir(Game game) => Path.Combine(LauncherSettings.DefaultDirectory, "maps", game.ToString().ToLowerInvariant());

    Control Toolbar()
    {
        var row = Ui.HBox(18);
        // View: Map, Routes or Checklist, one value that steps (click, or X on a pad), as an option in the games' menus.
        _viewCycle = new Button { ThemeTypeVariation = "NavButton", MouseDefaultCursorShape = CursorShape.PointingHand, TooltipText = "Map: the real map from your installed game. Routes: every area and the roads between them. Checklist: the lords and bonfires left in each area." };
        _viewCycle.AddThemeColorOverride("font_color", LauncherTheme.Bone);
        _viewCycle.Pressed += () => CycleView(1);
        row.AddChild(_viewCycle);
        var group = new ButtonGroup();
        _realButton = new Button { Text = "Map", ThemeTypeVariation = "NavButton", ToggleMode = true, ButtonGroup = group, ButtonPressed = true, MouseDefaultCursorShape = CursorShape.PointingHand, TooltipText = "The real map, drawn from your installed game" };
        _realButton.Pressed += () => { _schematic = false; ShowAtlas(); };
        _schematicButton = new Button { Text = "Routes", ThemeTypeVariation = "NavButton", ToggleMode = true, ButtonGroup = group, MouseDefaultCursorShape = CursorShape.PointingHand, TooltipText = "Every area and the roads between them, by tier" };
        _schematicButton.Pressed += () => { _schematic = true; ShowAtlas(); };
        _realButton.Visible = _schematicButton.Visible = false;
        row.AddChild(_realButton);
        row.AddChild(_schematicButton);
        _minimapButton = new Button { Text = "Minimap", ThemeTypeVariation = "NavButton", ToggleMode = true, MouseDefaultCursorShape = CursorShape.PointingHand, TooltipText = "Close up around you, with everything above your head cut away" };
        _minimapButton.Toggled += on => _atlasView?.SetMinimap(on);
        row.AddChild(_minimapButton);
        _tiltButton = new Button { Text = "3D", ThemeTypeVariation = "NavButton", ToggleMode = true, ButtonPressed = Tilted, MouseDefaultCursorShape = CursorShape.PointingHand, TooltipText = "The map leaned back, its heights standing up; off for flat from above" };
        _tiltButton.Toggled += on =>
        {
            _atlasView?.SetTilted(on);
            if (_settings.MapTilted == on) return;
            _settings.MapTilted = on;
            try { _settings.Save(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { GD.PushWarning(ex.Message); }
        };
        row.AddChild(_tiltButton);
        AddExploreToolbar(row);
        _checklistButton = new Button { Text = "Checklist", ThemeTypeVariation = "NavButton", ToggleMode = true, ButtonPressed = _checklist, MouseDefaultCursorShape = CursorShape.PointingHand, TooltipText = "The lords and bonfires left in each area" };
        _checklistButton.Toggled += SetChecklist;
        row.AddChild(_checklistButton);
        _checklistButton.Visible = false;
        AddPinsToolbar(row);
        _floorDown = new Button { Text = "▼", ThemeTypeVariation = "NavButton", MouseDefaultCursorShape = CursorShape.PointingHand, TooltipText = "One level down (Page Down)" };
        _floorDown.Pressed += () => _atlasView?.StepFloor(-1);
        _floorUp = new Button { Text = "▲", ThemeTypeVariation = "NavButton", MouseDefaultCursorShape = CursorShape.PointingHand, TooltipText = "One level up (Page Up)" };
        _floorUp.Pressed += () => _atlasView?.StepFloor(1);
        row.AddChild(_floorDown);
        row.AddChild(_floorUp);
        _atlasStatus = Ui.Label("", "DimLabel");
        _atlasStatus.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _atlasStatus.ClipText = true;
        _atlasStatus.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        row.AddChild(_atlasStatus);
        _buildButton = new Button { Text = "Draw the map", ThemeTypeVariation = "NavButton", MouseDefaultCursorShape = CursorShape.PointingHand, TooltipText = "Reads the level files of your installed game and draws the map from above (about a minute)" };
        _buildButton.Pressed += BuildAtlas;
        row.AddChild(_buildButton);
        ShowViewName();
        return row;
    }

    Button _viewCycle = null!;

    /// <summary>The view in the frame: 0 Map, 1 Routes, 2 Checklist.</summary>
    int ViewIndex => _checklist ? 2 : _schematic ? 1 : 0;

    /// <summary>Steps Map, Routes, Checklist (the option row's click, X on a pad).</summary>
    void CycleView(int dir)
    {
        int next = ((ViewIndex + dir) % 3 + 3) % 3;
        // No real map drawn for this world yet: the choice is Routes or Checklist.
        if (next == 0 && _atlasView == null) next = dir > 0 ? 1 : 2;
        if (next == 2) SetChecklist(true);
        else
        {
            if (_checklist) SetChecklist(false);
            _schematic = next == 1;
            (_schematic ? _schematicButton : _realButton).SetPressedNoSignal(true);
            (_schematic ? _realButton : _schematicButton).SetPressedNoSignal(false);
            ShowAtlas();
        }
        ShowViewName();
    }

    void ShowViewName()
    {
        if (_viewCycle != null) _viewCycle.Text = $"View   ‹  {(ViewIndex switch { 2 => "Checklist", 1 => "Routes", _ => _atlasView == null ? "Routes" : "Map" })}  ›";
    }

    /// <summary>Shows the real map for the current world when it is built, else the schematic with a way to build it.</summary>
    void ShowAtlas()
    {
        if (_mapHost == null) return;
        ShowViewName();
        bool can = CanDraw(_game);
        if (_atlasGame != _game)
        {
            _atlasView?.QueueFree();
            _atlasView = null;
            _atlasGame = _game;
            if (can && MapAtlas.Load(AtlasDir(_game)) is { } atlas)
            {
                _atlasView = new AtlasView(AtlasDir(_game), atlas) { ReduceMotion = ReduceMotion, LabelNote = AtlasNote, BonfireLit = AtlasBonfireLit };
                _atlasView.SetTilted(_tiltButton.ButtonPressed);
                _atlasView.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
                _atlasView.FloorChanged += UpdateFloorLabel;
                _atlasView.MapClicked += m =>
                {
                    if (_view?.Nodes.FirstOrDefault(n => m.Areas.Contains(n.Area)) is { } node) Select(node.Area);
                };
                WireAtlasPins(_atlasView);
                _mapHost.AddChild(_atlasView);
                var g = _game;
                if (EnemiesChecked.Add(g) && !File.Exists(Path.Combine(AtlasDir(g), EnemyPlacements.FileName)))
                    Task.Run(() => WriteEnemies(g));
            }
        }
        UpdateAtlasPins();
        bool real = _atlasView != null && !_schematic;
        if (_atlasView != null)
        {
            _atlasView.Visible = real;
            if (!real && _atlasView.Minimap) _minimapButton.ButtonPressed = false;
            _atlasView.ReduceMotion = ReduceMotion;
            UpdatePlayer();
        }
        _canvas.Visible = !real;
        _atlasView?.QueueRedraw(); // the checklist counts on its labels follow the save
        // (Map and Routes are one option now, the View row: CycleView leaves Map out while there is no real map.)
        _minimapButton.Visible = real && _atlasView!.Player != null;
        _tiltButton.Visible = real;
        UpdateExploreButton();
        _buildButton.Visible = can && !_building;
        _buildButton.Text = _atlasView == null ? "Draw the map" : "Redraw";
        _floorUp.Visible = _floorDown.Visible = false;
        if (!_building)
            _atlasStatus.Text = !can ? $"The real map of {WorldStyle.For(_game).Realm} is coming; this shows its areas and roads."
                : _atlasView == null ? $"Draw {WorldStyle.For(_game).Realm} from above using your installed game's level files."
                : real ? _atlasView.PlayerNote : "";
    }

    /// <summary>The level arrows show while the map in view has more than one level.</summary>
    void UpdateFloorLabel()
    {
        if (_atlasView is not { Visible: true } av || _building) return;
        string label = av.FloorLabel();
        _floorUp.Visible = _floorDown.Visible = label.Length > 0;
        string text = label.Length == 0 ? av.PlayerNote : av.PlayerNote.Length == 0 ? label : $"{label}  ·  {av.PlayerNote}";
        if (text != _atlasStatus.Text) _atlasStatus.Text = text;
    }

    public override void _Process(double delta)
    {
        UpdateFloorLabel();
        UpdateExploreButton();
    }

    /// <summary>"You are here": the bonfire the save says the character last rested at.</summary>
    void UpdatePlayer()
    {
        if (_atlasView == null) return;
        var c = _roster?.Of(_game)?.Character;
        // The map follows the active (home) character: another character in this world's save is not "you".
        if (_roster?.Home?.Character is { } home && c != null && _game != Game.Ds3 && !string.Equals(c.Name, home.Name, StringComparison.Ordinal))
        {
            _atlasView.SetPlayer(null, $"{home.Name} has not rested in {WorldStyle.For(_game).Realm} yet.");
            return;
        }
        // An id the atlas lacks falls back to the nearest one in its map block (same thousand, within 20).
        if (c?.LastBonfire is int id && (_atlasView.Atlas.Bonfire(id) ?? _atlasView.Atlas.Bonfires
                .Where(x => x.Id / 1000 == id / 1000 && Math.Abs(x.Id - id) <= 20).MinBy(x => Math.Abs(x.Id - id))) is { } b)
        {
            string map = _atlasView.Atlas.Maps.FirstOrDefault(m => m.Id == b.Map)?.Name ?? "";
            _atlasView.SetPlayer(new System.Numerics.Vector3(b.X, b.Y, b.Z), $"{c.Name} last rested {(b.Id == id ? "at" : "near")} a bonfire in {map}.");
        }
        else _atlasView.SetPlayer(null, c == null ? "" : c.LastBonfire is not int unknown ? "Where you last rested is not known for this save."
            : _game == Game.Ds2 && unknown >= 40000 ? $"{c.Name} last rested at Bonfire Collection's Lordran (bonfire {unknown}), which is not on Drangleic's map."
            : $"{c.Name} last rested at bonfire {unknown}, which is not on this map; redraw the map if the game was updated.");
    }

    void BuildAtlas()
    {
        if (_building || !CanDraw(_game)) return;
        var game = _game;
        string? dataDir = _settings.ResolveMapData(game);
        string name = game.ToString().ToLowerInvariant();
        string? tsv = DataFiles.FindUp(Path.Combine("data", "map", $"{name}-maps.tsv"));
        if (dataDir == null || tsv == null)
        {
            _atlasStatus.Text = tsv == null ? "This world's map data is missing from this install. Reinstall the launcher to restore it."
                : game == Game.Dsr ? $"No map folder in {_settings.ExeDirOf(game)}. Check the game folder in Settings."
                : $"{WorldStyle.For(game).Realm}'s level files are packed in the game's archives; unpack them once with UXM to draw the map.";
            return;
        }
        _building = true;
        _buildButton.Visible = false;
        _atlasStatus.Text = "Reading the level files…";
        void Post(string line) => Callable.From(() => { if (IsInstanceValid(this)) _atlasStatus.Text = line; }).CallDeferred();
        Task.Run(() =>
        {
            var atlas = game switch
            {
                Game.Ds2 => MapAtlas.BuildDs2(dataDir, tsv, AtlasDir(game), Post),
                Game.Ds3 => MapAtlas.BuildDs3(dataDir, tsv, AtlasDir(game), Post),
                _ => MapAtlas.BuildDsr(dataDir, tsv, AtlasDir(game), Post),
            };
            WriteEnemies(game, dataDir, tsv);
            return atlas;
        }).ContinueWith(t => Callable.From(() =>
        {
            if (!IsInstanceValid(this)) return;
            _building = false;
            _atlasGame = null; // reload
            ShowAtlas();
            if (t.IsFaulted) _atlasStatus.Text = $"Could not draw the map: {t.Exception?.GetBaseException().Message}";
        }).CallDeferred());
    }

    /// <summary>
    /// The in-game death recap's enemies.txt next to the minimap files (EnemyPlacements). Written with every atlas build,
    /// and once in the background for an atlas drawn before the recap existed. Failures only cost the recap its names.
    /// </summary>
    void WriteEnemies(Game game, string? dataDir = null, string? tsv = null)
    {
        string name = game.ToString().ToLowerInvariant();
        dataDir ??= _settings.ResolveMapData(game);
        tsv ??= DataFiles.FindUp(Path.Combine("data", "map", $"{name}-maps.tsv"));
        string? names = DataFiles.FindUp(Path.Combine("data", "codex", "enemy-names.tsv"));
        if (dataDir == null || tsv == null || names == null) return;
        try { EnemyPlacements.Write(game, dataDir, tsv, names, AtlasDir(game)); }
        catch (Exception e) { GD.PushWarning($"death recap enemies for {name}: {e.Message}"); }
    }

    static readonly HashSet<Game> EnemiesChecked = [];

    static Control Line(string text, bool on, Color mark, bool hollow = false, string? kind = null)
    {
        var line = Ui.HBox(8);
        line.AddChild(hollow ? new HollowDiamond { Colour = mark, CustomMinimumSize = new Vector2(10, 10), SizeFlagsVertical = SizeFlags.ShrinkCenter }
            : new TextureRect { Texture = LauncherTheme.Diamond(8, mark), StretchMode = TextureRect.StretchModeEnum.KeepCentered });
        var label = Ui.Label(text, on ? "ItalicLabel" : "DimLabel");
        label.ClipText = true;
        label.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        label.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        line.AddChild(label);
        if (kind != null)
        {
            var tag = Ui.Label(kind, "Caption", HorizontalAlignment.Right);
            tag.AddThemeColorOverride("font_color", new Color(mark, 0.8f));
            line.AddChild(tag);
        }
        return line;
    }

    static Control Legend()
    {
        var row = Ui.HBox(6);
        // The key in the serif (not Cinzel capitals): in capitals the row was wider than the map and pushed the page past the window.
        row.AddChild(Ui.Label("TIER", "Caption"));
        row.AddChild(new Control { CustomMinimumSize = new Vector2(8, 0) });
        for (int t = TierStyle.Min; t <= TierStyle.Max; t++)
        {
            // Fixed, centred cells: VIII is three times as wide as I, and the row should read as an even scale.
            var l = Ui.Label(TierStyle.Numeral(t), "Caption", HorizontalAlignment.Center);
            l.AddThemeColorOverride("font_color", new Color(TierStyle.Colour(t)));
            l.AddThemeFontOverride("font", LauncherTheme.Display);
            l.CustomMinimumSize = new Vector2(40, 0);
            row.AddChild(l);
        }
        row.AddChild(Ui.Spacer());
        row.AddChild(new TextureRect { Texture = LauncherTheme.Diamond(8, new Color("ffad55")), StretchMode = TextureRect.StretchModeEnum.KeepCentered });
        row.AddChild(Ui.Label("bonfire lit", "DimLabel"));
        row.AddChild(new Control { CustomMinimumSize = new Vector2(14, 0) });
        row.AddChild(new TextureRect { Texture = LauncherTheme.Diamond(8, LauncherTheme.Accent), StretchMode = TextureRect.StretchModeEnum.KeepCentered });
        row.AddChild(Ui.Label("lord felled", "DimLabel"));
        row.AddChild(new Control { CustomMinimumSize = new Vector2(14, 0) });
        row.AddChild(Ui.Label("dim = not reached", "DimLabel"));
        return row;
    }

    /// <summary>An outlined diamond: a checklist item still to do.</summary>
    sealed partial class HollowDiamond : Control
    {
        public Color Colour { get; set; }

        public override void _Draw()
        {
            var c = Size / 2;
            float r = Mathf.Min(Size.X, Size.Y) / 2 - 1;
            DrawPolyline([c + new Vector2(0, -r), c + new Vector2(r, 0), c + new Vector2(0, r), c + new Vector2(-r, 0), c + new Vector2(0, -r)], Colour, 1.2f, true);
        }
    }

    /// <summary>Draws one world: roads, area nodes in tier colours, bonfire and lord marks, names. Mouse, keys and pad pick areas.</summary>
    sealed partial class MapCanvas : Control
    {
        const float Pad = 28, LabelRoom = 190, Radius = 9;
        static readonly Color Ember = new("ffad55");
        readonly MapPage _page;
        string? _hover;
        float _time;

        public MapCanvas(MapPage page)
        {
            _page = page;
            FocusMode = FocusModeEnum.All;
            MouseFilter = MouseFilterEnum.Stop;
            ClipContents = true;
        }

        public override void _Process(double delta)
        {
            if (!IsVisibleInTree() || _page.ReduceMotion) return;
            _time += (float)delta;
            QueueRedraw();
        }

        /// <summary>
        /// Where an area sits: the table's 0-100 layout stretched to fill the canvas (the worlds use only part of that
        /// range, which packed Drangleic's 36 areas into two thirds of the height, names on top of each other).
        /// </summary>
        Vector2 At(MapNode n)
        {
            var nodes = _page.View?.Nodes;
            float minX = 0, maxX = 100, minY = 0, maxY = 100;
            if (nodes is { Count: > 1 })
            {
                minX = nodes.Min(m => m.X); maxX = nodes.Max(m => m.X);
                minY = nodes.Min(m => m.Y); maxY = nodes.Max(m => m.Y);
            }
            float fx = maxX > minX ? (n.X - minX) / (maxX - minX) : 0.5f, fy = maxY > minY ? (n.Y - minY) / (maxY - minY) : 0.5f;
            return new(Pad + fx * (Size.X - Pad * 2 - LabelRoom), PadTop + fy * (Size.Y - PadTop - PadBottom));
        }

        const float PadTop = 36, PadBottom = 44;

        /// <summary>
        /// Which areas carry their name on the left of the node: those whose name on the right would run into another
        /// node or a name already placed, when the left side is free. Placed in table order, so the result is stable.
        /// </summary>
        HashSet<string> LeftLabels(IReadOnlyList<MapNode> nodes, Font font)
        {
            var left = new HashSet<string>();
            var taken = nodes.Select(n => new Rect2(At(n) - new Vector2(Radius + 6, Radius + 4), new Vector2(Radius * 2 + 12, Radius * 2 + 16))).ToList();
            Rect2 Right(int k) { var q = At(nodes[k]); return new Rect2(q.X + Radius + 6, q.Y - 12, font.GetStringSize(nodes[k].Area, fontSize: 16).X + 26, 36); }
            for (int i = 0; i < nodes.Count; i++)
            {
                var p = At(nodes[i]);
                float w = font.GetStringSize(nodes[i].Area, fontSize: 16).X + 26;
                var right = Right(i);
                var other = new Rect2(p.X - Radius - 6 - w, p.Y - 12, w, 36);
                bool Hits(Rect2 r) => taken.Where((_, k) => k != i).Any(t => t.Intersects(r));
                // The left side must also be clear of the names still to be placed (on their right, as most stay).
                bool goLeft = Hits(right) && other.Position.X > 4 && !Hits(other) && !Enumerable.Range(i + 1, nodes.Count - i - 1).Any(k => Right(k).Intersects(other));
                if (goLeft) left.Add(nodes[i].Area);
                taken.Add(goLeft ? other : right);
            }
            return left;
        }

        MapNode? NodeAt(Vector2 p) =>
            _page.View?.Nodes.Select(n => (n, d: At(n).DistanceTo(p))).Where(x => x.d < 22).OrderBy(x => x.d).Select(x => x.n).FirstOrDefault();

        public override void _GuiInput(InputEvent e)
        {
            if (e is InputEventMouseMotion m)
            {
                var hover = NodeAt(m.Position)?.Area;
                if (hover != _hover) { _hover = hover; QueueRedraw(); }
                MouseDefaultCursorShape = hover != null ? CursorShape.PointingHand : CursorShape.Arrow;
            }
            else if (e is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } b && NodeAt(b.Position) is { } hit)
            {
                GrabFocus();
                if (b.DoubleClick && hit.Area == _page.SelectedArea) _page.Travel();
                else _page.Select(hit.Area);
                AcceptEvent();
            }
            else if (e.IsActionPressed("ui_accept") && _page.SelectedArea != null) { _page.Travel(); AcceptEvent(); }
            else if (Step(e) is Vector2 dir) { MoveSelection(dir); AcceptEvent(); }
        }

        static Vector2? Step(InputEvent e) =>
            e.IsActionPressed("ui_left") ? Vector2.Left : e.IsActionPressed("ui_right") ? Vector2.Right
            : e.IsActionPressed("ui_up") ? Vector2.Up : e.IsActionPressed("ui_down") ? Vector2.Down : null;

        /// <summary>The nearest area roughly in that direction (within 60 degrees), favouring ones straight ahead.</summary>
        void MoveSelection(Vector2 dir)
        {
            var view = _page.View;
            if (view?.Node(_page.SelectedArea ?? "") is not { } from) return;
            var origin = At(from);
            var next = view.Nodes.Where(n => n != from)
                .Select(n => (n, v: At(n) - origin))
                .Where(x => x.v.Normalized().Dot(dir) > 0.5f)
                .OrderBy(x => x.v.Length() * (2 - x.v.Normalized().Dot(dir)))
                .Select(x => x.n).FirstOrDefault();
            if (next != null) _page.Select(next.Area);
        }

        public override void _Draw()
        {
            var view = _page.View;
            var style = WorldStyle.For(_page.World);
            DrawRect(new Rect2(Vector2.Zero, Size), new Color(LauncherTheme.Background, 0.45f));
            // A faint survey grid, tinted by the world's glow.
            var grid = new Color(style.Glow, 0.035f);
            for (float x = Pad; x < Size.X; x += 64) DrawLine(new Vector2(x, 0), new Vector2(x, Size.Y), grid, 1);
            for (float y = Pad; y < Size.Y; y += 64) DrawLine(new Vector2(0, y), new Vector2(Size.X, y), grid, 1);
            DrawRect(new Rect2(Vector2.Zero, Size), LauncherTheme.Border, filled: false, width: 1);
            if (view == null) return;

            var byArea = view.Nodes.ToDictionary(n => n.Area);
            foreach (var r in view.Routes)
            {
                var a = byArea[r.From];
                var b = byArea[r.To];
                bool walked = a.Reached && b.Reached;
                if (walked) DrawLine(At(a), At(b), new Color(LauncherTheme.Accent, 0.7f), 2, antialiased: true);
                else DrawDashedLine(At(a), At(b), new Color(LauncherTheme.AccentDim, 0.6f), 1.5f, 6, antialiased: true);
            }

            var font = LauncherTheme.Serif;
            var leftLabels = LeftLabels(view.Nodes, font);
            var display = LauncherTheme.Display;
            foreach (var n in view.Nodes)
            {
                var p = At(n);
                var colour = new Color(TierStyle.Colour(n.EffectiveTier));
                bool selected = n.Area == _page.SelectedArea, hovered = n.Area == _hover;
                if (selected)
                {
                    float pulse = _page.ReduceMotion ? 0.5f : 0.5f + 0.5f * Mathf.Sin(_time * 2.4f);
                    DrawCircle(p, Radius + 10 + 3 * pulse, new Color(colour, 0.10f + 0.08f * pulse));
                    DrawArc(p, Radius + 6, 0, Mathf.Tau, 40, LauncherTheme.Accent, 1.5f, true);
                }
                if (n.Reached) DrawCircle(p, Radius + 4, new Color(colour, 0.18f));
                DrawCircle(p, Radius, n.Reached ? colour : new Color(colour, 0.32f));
                DrawArc(p, Radius, 0, Mathf.Tau, 32, hovered ? LauncherTheme.Bone : new Color(colour, n.Reached ? 1f : 0.7f), 1.5f, true);

                // Lit bonfires: an ember diamond above the node with the count; lords: diamonds under it.
                if (n.LitCount > 0)
                {
                    Diamond(p + new Vector2(0, -Radius - 9), 5, Ember);
                    if (n.LitCount > 1) DrawString(font, p + new Vector2(8, -Radius - 4), n.LitCount.ToString(), fontSize: 13, modulate: Ember);
                }
                for (int i = 0; i < n.Bosses.Count; i++)
                {
                    var c = p + new Vector2((i - (n.Bosses.Count - 1) / 2f) * 11, Radius + 9);
                    if (n.Bosses[i].Felled) Diamond(c, 4, LauncherTheme.Accent);
                    else DiamondOutline(c, 4, new Color(LauncherTheme.TextDim, 0.7f));
                }
                _page.DrawAreaPins(this, n, p, Radius);

                var nameColour = selected || hovered ? LauncherTheme.Bone : n.Reached ? LauncherTheme.Text : new Color(LauncherTheme.TextDim, 0.85f);
                float w = font.GetStringSize(n.Area, fontSize: 16).X;
                string numeral = TierStyle.Numeral(n.EffectiveTier);
                bool onLeft = leftLabels.Contains(n.Area);
                float nameX = onLeft ? -(Radius + 8) - display.GetStringSize(numeral, fontSize: 11).X - 6 - w : Radius + 8;
                DrawString(font, p + new Vector2(nameX, 5), n.Area, fontSize: 16, modulate: nameColour);
                DrawString(display, p + new Vector2(nameX + w + 6, 5), numeral, fontSize: 14, modulate: new Color(colour, 0.9f));
                // The checklist: what is left here, or done, on a dark tab so routes and marks under it do not cross it.
                int left = n.BossesLeft + n.BonfiresLeft;
                if (n.Done || left > 0)
                {
                    string tag = n.Done ? "Done" : $"{left} left";
                    var tsz = display.GetStringSize(tag, fontSize: 11);
                    var at = p + new Vector2(onLeft ? -(Radius + 8) - tsz.X : Radius + 8, 21);
                    DrawRect(new Rect2(at + new Vector2(-4, -tsz.Y + 2), tsz + new Vector2(8, 3)), new Color(LauncherTheme.Background, 0.85f));
                    DrawString(display, at, tag, fontSize: 14,
                        modulate: n.Done ? LauncherTheme.Accent : new Color(LauncherTheme.Bone, n.Reached ? 0.85f : 0.6f));
                }
            }
        }

        void Diamond(Vector2 c, float r, Color colour) =>
            DrawColoredPolygon([c + new Vector2(0, -r), c + new Vector2(r, 0), c + new Vector2(0, r), c + new Vector2(-r, 0)], colour);

        void DiamondOutline(Vector2 c, float r, Color colour) =>
            DrawPolyline([c + new Vector2(0, -r), c + new Vector2(r, 0), c + new Vector2(0, r), c + new Vector2(-r, 0), c + new Vector2(0, -r)], colour, 1, true);
    }
}
