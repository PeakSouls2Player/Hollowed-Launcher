using DSCollection.Core.Difficulty;
using DSCollection.Core.Maps;
using DSCollection.Core.Model;
using DSCollection.Launcher.Model;
using DSCollection.Launcher.Model.Difficulty;
using DSCollection.Launcher.Model.Map;
using Godot;

namespace DSCollection.Launcher.UI.Shell;

/// <summary>
/// The world map. Where the player's own install lets the launcher draw it (Lordran so far), the real top-down map
/// (<see cref="AtlasView"/>: zoom from the whole world to one area, a minimap that follows the player, "you are here" at
/// the last rested bonfire). Otherwise, and on request, each world as a schematic of its areas and the roads between
/// them (data/map/world-map.tsv, hand-drawn, no game art), every area in its tier colour, with the bonfires lit and the
/// lords felled from the saves.
/// Choosing an area shows its details and Travel. Travel starts the area's game like Home does: the character arrives
/// at the bonfire they last rested at until bonfire boot ("Skip title screen on game launch") can pick the bonfire.
/// </summary>
public partial class MapPage : Control
{
    readonly Roster _roster;
    readonly LauncherSettings _settings;
    readonly WorldMap _map = new();
    readonly Dictionary<Game, Button> _tabs = new();
    readonly Dictionary<Game, string> _selected = new();
    Game _game;
    WorldMapView? _view;
    MapCanvas _canvas = null!;
    Label _realm = null!, _summary = null!, _elsewhere = null!, _atlasStatus = null!;
    Control _mapHost = null!;
    AtlasView? _atlasView;
    Game? _atlasGame;
    Button _realButton = null!, _schematicButton = null!, _minimapButton = null!, _buildButton = null!, _floorUp = null!, _floorDown = null!;
    bool _schematic, _building;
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
        if (_tabs.TryGetValue(game, out var tab)) tab.SetPressedNoSignal(true);
        Rebuild();
    }

    public override void _Ready()
    {
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        var col = Ui.VBox(14);
        var margin = Ui.Margin(col, 96, 36, 96, 28);
        margin.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(margin);

        var head = Ui.HBox(28);
        var titles = Ui.VBox(0);
        titles.AddChild(Ui.Label("THE WORLD", "Caption"));
        _realm = Ui.Label("", "TitleLabel");
        titles.AddChild(_realm);
        _summary = Ui.Label("", "ItalicLabel");
        titles.AddChild(_summary);
        head.AddChild(titles);
        head.AddChild(Ui.Spacer());
        var tabs = Ui.HBox(28);
        tabs.SizeFlagsVertical = SizeFlags.ShrinkEnd;
        var group = new ButtonGroup();
        // Play order, like the Bonfires page's world filter.
        foreach (var style in new[] { WorldStyle.Dsr, WorldStyle.Ds2, WorldStyle.Ds3 })
        {
            var g = style.Game;
            var b = new Button { Text = style.Realm, ThemeTypeVariation = "NavButton", ToggleMode = true, ButtonGroup = group, MouseDefaultCursorShape = CursorShape.PointingHand };
            b.Pressed += () => { Show(g); WorldFocused?.Invoke(g); };
            _tabs[g] = b;
            tabs.AddChild(b);
        }
        head.AddChild(tabs);
        col.AddChild(head);
        col.AddChild(Ui.Rule(1400));

        var body = Ui.HBox(24);
        body.SizeFlagsVertical = SizeFlags.ExpandFill;
        var mapCol = Ui.VBox(8);
        mapCol.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        mapCol.AddChild(Toolbar());
        _mapHost = new Control { SizeFlagsVertical = SizeFlags.ExpandFill, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _canvas = new MapCanvas(this);
        _canvas.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _mapHost.AddChild(_canvas);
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

        if (_roster != null) _roster.Changed += Rebuild;
        // Screenshot hooks (docs/launcher-ux.md): DSC_MAP_WORLD=dsr|ds2|ds3 picks the world, DSC_MAP_MINIMAP=1 opens the minimap.
        Show(_game);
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
        if (_roster != null) _roster.Changed -= Rebuild;
    }

    void Rebuild()
    {
        if (_canvas == null) return;
        var style = WorldStyle.For(_game);
        _realm.Text = style.Realm;
        if (!_map.HasData)
        {
            _view = null;
            _summary.Text = "No map or tier table found (data/map/world-map.tsv, data/difficulty/area-tiers.tsv).";
            _canvas.QueueRedraw();
            ShowDetail(null);
            return;
        }

        var tier = BonfireBrowser.TierOf(g => _roster?.Of(g));
        var bosses = BossList.For(_game).Select(b => new MapBossInput(b.Id, b.Name, b.Area, b.Optional, b.Dlc));
        _view = _map.Build(_game, g => _roster?.Of(g), tier.Tier, _settings.Difficulty, bosses);

        var nodes = _view.Nodes;
        int reached = nodes.Count(n => n.Reached), felled = nodes.Sum(n => n.FelledCount) + _view.Unplaced.Count(b => b.Felled);
        int lords = nodes.Sum(n => n.Bosses.Count) + _view.Unplaced.Count;
        string bonfires = nodes.Any(n => n.BonfiresKnown)
            ? $"{nodes.Sum(n => n.LitCount)} of {nodes.Sum(n => n.Bonfires.Count)} bonfires lit"
            : "bonfires not read from this save yet";
        _summary.Text = _roster?.Of(_game) == null
            ? $"{nodes.Count} areas  ·  no {style.Title} save read yet"
            : $"{reached} of {nodes.Count} areas reached  ·  {bonfires}  ·  {felled} of {lords} lords felled";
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
    internal Game World => _game;
    internal string? SelectedArea => _selected.GetValueOrDefault(_game);

    internal void Select(string? area, bool focus = true)
    {
        if (area == null) { ShowDetail(null); return; }
        _selected[_game] = area;
        ShowDetail(_view?.Node(area));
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
        var realm = Ui.Label(WorldStyle.For(node.Game).Realm.ToUpperInvariant(), "Caption");
        realm.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        top.AddChild(realm);
        var chip = Ui.Label(node.EffectiveTier == node.AreaTier ? $"TIER {TierStyle.Numeral(node.AreaTier)}"
            : $"TIER {TierStyle.Numeral(node.AreaTier)} → {TierStyle.Numeral(node.EffectiveTier)}", "Caption", HorizontalAlignment.Right);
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
        _detail.AddChild(new ColorRect { Color = new Color(colour, 0.6f), CustomMinimumSize = new Vector2(0, 2) });

        _detail.AddChild(Ui.Label("BONFIRES", "Caption"));
        if (!node.BonfiresKnown)
            _detail.AddChild(Ui.Label("Not read from this save yet", "DimLabel"));
        else
            foreach (var b in node.Bonfires)
                _detail.AddChild(Line(b.Bonfire.Name, b.Lit, b.Lit ? colour : new Color(LauncherTheme.TextDim, 0.5f)));

        if (node.Bosses.Count > 0)
        {
            _detail.AddChild(Ui.Label("LORDS", "Caption"));
            foreach (var boss in node.Bosses)
            {
                string tag = boss.Dlc ? "  · DLC" : boss.Optional ? "  · optional" : "";
                _detail.AddChild(Line(boss.Name + tag, boss.Felled, boss.Felled ? LauncherTheme.Accent : new Color(LauncherTheme.TextDim, 0.5f)));
            }
        }

        _detail.AddChild(Ui.Spacer(horizontal: false));
        var travel = new Button
        {
            Text = $"Travel to {WorldStyle.For(node.Game).TravelVerb}",
            ThemeTypeVariation = "PrimaryButton",
            MouseDefaultCursorShape = CursorShape.PointingHand,
            TooltipText = "Starts the game at the bonfire you last rested at",
        };
        travel.Pressed += Travel;
        _detail.AddChild(travel);
        var note = Ui.Label("You arrive at the bonfire you last rested at. Arriving at a bonfire chosen here comes with bonfire boot.", "DimLabel");
        note.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _detail.AddChild(note);
        Ui.EnterPage(_detail, reduceMotion: true);
    }

    // ---- Real map ----

    /// <summary>Every world can be drawn (when its level files are found); see <see cref="LauncherSettings.ResolveMapData"/>.</summary>
    static bool CanDraw(Game game) => game is Game.Dsr or Game.Ds2 or Game.Ds3;

    static string AtlasDir(Game game) => Path.Combine(LauncherSettings.DefaultDirectory, "maps", game.ToString().ToLowerInvariant());

    Control Toolbar()
    {
        var row = Ui.HBox(18);
        var group = new ButtonGroup();
        _realButton = new Button { Text = "Map", ThemeTypeVariation = "NavButton", ToggleMode = true, ButtonGroup = group, ButtonPressed = true, MouseDefaultCursorShape = CursorShape.PointingHand, TooltipText = "The real map, drawn from your installed game" };
        _realButton.Pressed += () => { _schematic = false; ShowAtlas(); };
        _schematicButton = new Button { Text = "Routes", ThemeTypeVariation = "NavButton", ToggleMode = true, ButtonGroup = group, MouseDefaultCursorShape = CursorShape.PointingHand, TooltipText = "Every area and the roads between them, by tier" };
        _schematicButton.Pressed += () => { _schematic = true; ShowAtlas(); };
        row.AddChild(_realButton);
        row.AddChild(_schematicButton);
        _minimapButton = new Button { Text = "Minimap", ThemeTypeVariation = "NavButton", ToggleMode = true, MouseDefaultCursorShape = CursorShape.PointingHand, TooltipText = "Close up around you, with everything above your head cut away" };
        _minimapButton.Toggled += on => _atlasView?.SetMinimap(on);
        row.AddChild(_minimapButton);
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
        return row;
    }

    /// <summary>Shows the real map for the current world when it is built, else the schematic with a way to build it.</summary>
    void ShowAtlas()
    {
        if (_mapHost == null) return;
        bool can = CanDraw(_game);
        if (_atlasGame != _game)
        {
            _atlasView?.QueueFree();
            _atlasView = null;
            _atlasGame = _game;
            if (can && MapAtlas.Load(AtlasDir(_game)) is { } atlas)
            {
                _atlasView = new AtlasView(AtlasDir(_game), atlas) { ReduceMotion = ReduceMotion };
                _atlasView.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
                _atlasView.FloorChanged += UpdateFloorLabel;
                _atlasView.MapClicked += m =>
                {
                    if (_view?.Nodes.FirstOrDefault(n => m.Areas.Contains(n.Area)) is { } node) Select(node.Area);
                };
                _mapHost.AddChild(_atlasView);
            }
        }
        bool real = _atlasView != null && !_schematic;
        if (_atlasView != null)
        {
            _atlasView.Visible = real;
            if (!real && _atlasView.Minimap) _minimapButton.ButtonPressed = false;
            _atlasView.ReduceMotion = ReduceMotion;
            UpdatePlayer();
        }
        _canvas.Visible = !real;
        _realButton.Visible = _schematicButton.Visible = _atlasView != null;
        _minimapButton.Visible = real && _atlasView!.Player != null;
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

    public override void _Process(double delta) => UpdateFloorLabel();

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
            _atlasStatus.Text = tsv == null ? $"data/map/{name}-maps.tsv not found."
                : game == Game.Dsr ? $"No map folder in {_settings.ExeDirOf(game)}. Check the game folder in Settings."
                : $"{WorldStyle.For(game).Realm}'s level files are packed in the game's archives; unpack them once with UXM to draw the map.";
            return;
        }
        _building = true;
        _buildButton.Visible = false;
        _atlasStatus.Text = "Reading the level files…";
        void Post(string line) => Callable.From(() => { if (IsInstanceValid(this)) _atlasStatus.Text = line; }).CallDeferred();
        Task.Run(() => game switch
        {
            Game.Ds2 => MapAtlas.BuildDs2(dataDir, tsv, AtlasDir(game), Post),
            Game.Ds3 => MapAtlas.BuildDs3(dataDir, tsv, AtlasDir(game), Post),
            _ => MapAtlas.BuildDsr(dataDir, tsv, AtlasDir(game), Post),
        }).ContinueWith(t => Callable.From(() =>
        {
            if (!IsInstanceValid(this)) return;
            _building = false;
            _atlasGame = null; // reload
            ShowAtlas();
            if (t.IsFaulted) _atlasStatus.Text = $"Could not draw the map: {t.Exception?.GetBaseException().Message}";
        }).CallDeferred());
    }

    static Control Line(string text, bool on, Color mark)
    {
        var line = Ui.HBox(8);
        line.AddChild(new TextureRect { Texture = LauncherTheme.Diamond(8, mark), StretchMode = TextureRect.StretchModeEnum.KeepCentered });
        var label = Ui.Label(text, on ? "ItalicLabel" : "DimLabel");
        label.ClipText = true;
        label.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        label.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        line.AddChild(label);
        return line;
    }

    static Control Legend()
    {
        var row = Ui.HBox(6);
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
        row.AddChild(Ui.Label("bonfire lit", "Caption"));
        row.AddChild(new Control { CustomMinimumSize = new Vector2(14, 0) });
        row.AddChild(new TextureRect { Texture = LauncherTheme.Diamond(8, LauncherTheme.Accent), StretchMode = TextureRect.StretchModeEnum.KeepCentered });
        row.AddChild(Ui.Label("lord felled", "Caption"));
        row.AddChild(new Control { CustomMinimumSize = new Vector2(14, 0) });
        row.AddChild(Ui.Label("dim = not reached", "Caption"));
        return row;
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

        Vector2 At(MapNode n) => new(Pad + n.X / 100f * (Size.X - Pad * 2 - LabelRoom), Pad + n.Y / 100f * (Size.Y - Pad * 2));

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

                var nameColour = selected || hovered ? LauncherTheme.Bone : n.Reached ? LauncherTheme.Text : new Color(LauncherTheme.TextDim, 0.85f);
                DrawString(font, p + new Vector2(Radius + 8, 5), n.Area, fontSize: 16, modulate: nameColour);
                float w = font.GetStringSize(n.Area, fontSize: 16).X;
                DrawString(display, p + new Vector2(Radius + 14 + w, 5), TierStyle.Numeral(n.EffectiveTier), fontSize: 11, modulate: new Color(colour, 0.9f));
            }
        }

        void Diamond(Vector2 c, float r, Color colour) =>
            DrawColoredPolygon([c + new Vector2(0, -r), c + new Vector2(r, 0), c + new Vector2(0, r), c + new Vector2(-r, 0)], colour);

        void DiamondOutline(Vector2 c, float r, Color colour) =>
            DrawPolyline([c + new Vector2(0, -r), c + new Vector2(r, 0), c + new Vector2(0, r), c + new Vector2(-r, 0), c + new Vector2(0, -r)], colour, 1, true);
    }
}
