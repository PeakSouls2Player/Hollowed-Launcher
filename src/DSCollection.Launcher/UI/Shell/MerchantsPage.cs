using DSCollection.Core.Model;
using DSCollection.Launcher.Model;
using DSCollection.Launcher.Model.Models;
using DSCollection.Launcher.Model.Npcs;
using DSCollection.Launcher.UI.Codex;
using DSCollection.Launcher.UI.Inventory;
using DSCollection.Launcher.UI.Render;
using DSCollection.Launcher.UI.Shell.Pad;
using Godot;

namespace DSCollection.Launcher.UI.Shell;

/// <summary>
/// The merchants of each world and everything they sell, in three calm zones: the world tabs over a list of merchants
/// grouped by the area you first meet them in (game order), a filter drawer that slides open on the left of it, and a
/// showcase on the right where the focused merchant stands idle in 3D over a short preview of their wares. A click (A)
/// opens the merchant's own page: a large figure and the full shop, tier by tier (from the start, boss soul trades,
/// then each unlock), with prices, stock and what is still locked for this character (lords not yet felled), over the
/// NPC's services (reinforcing, infusing, levelling: data/npcs/services.tsv). The filter's wares and services may each
/// match (any of them); a matching row shows why. Every button on the page wears one focus look (a gold bar, a raised
/// ground, a slight lift), and hovering focuses, so mouse, keys and pad see the same. Stock, prices and unlocks come
/// from <see cref="Merchants"/> (the games' ShopLineupParam); item names and icons from the player's own games.
/// </summary>
public partial class MerchantsPage : Control
{
    const float RowHeight = 64, HeaderHeight = 46, DrawerWidth = 290, FocusTime = 0.12f;

    /// <summary>The service filters (soul trades share the wares filter "Boss soul trades").</summary>
    static readonly ServiceKind[] ServiceFilters =
        [ServiceKind.Reinforce, ServiceKind.Infuse, ServiceKind.Armor, ServiceKind.Repair, ServiceKind.Level, ServiceKind.Estus, ServiceKind.Cleanse];

    readonly Roster _roster;
    readonly LauncherSettings _settings;
    Game _game;
    readonly Dictionary<Game, Button> _tabs = new();
    Label _summary = null!;
    VBoxContainer _ledger = null!;
    readonly Dictionary<string, Button> _rows = new();
    readonly Dictionary<string, HBoxContainer> _badges = new();
    readonly Dictionary<string, Label> _counts = new();
    readonly List<(Control Header, List<Merchant> Merchants)> _areas = [];
    readonly Dictionary<Control, Tween> _rowTweens = new();

    // Filters: wares and services (any may match), locked stock in or out; all in the drawer.
    readonly HashSet<GoodsGroup> _goods = [];
    readonly HashSet<ServiceKind> _services = [];
    bool _includeLocked = true;
    readonly Dictionary<GoodsGroup, FilterRow> _goodsRows = new();
    readonly Dictionary<ServiceKind, FilterRow> _serviceRows = new();
    FilterRow _lockedRow = null!;
    Button _filterButton = null!, _clear = null!, _clearAll = null!;
    Label _filterText = null!, _shownCount = null!;
    Control _drawer = null!;
    PanelContainer _drawerPanel = null!;
    ScrollContainer _drawerScroll = null!;
    GroupHead _goodsHead = null!, _servicesHead = null!;
    bool _drawerOpen;
    Tween? _drawerTween;
    Control _empty = null!;
    Tween? _emptyFade;
    bool _reduceMotion;

    // Showcase (right).
    CharacterView _stage = null!;
    Control _showInfo = null!;
    Label _showWhere = null!, _showName = null!, _showPlace = null!, _showKinds = null!, _showStatus = null!, _showNote = null!;
    HBoxContainer _quickStats = null!, _glimpse = null!;
    Label _glimpseTitle = null!;
    Button _openShop = null!;
    Merchant? _shown;
    Merchant? _pendingPreview;
    int _previewGeneration;
    Tween? _showFade;

    // Merchant page (over everything, on click).
    Control _detail = null!, _main = null!;
    CharacterView _detailStage = null!;
    VBoxContainer _shop = null!;
    ScrollContainer _shopScroll = null!;
    Label _detailWhere = null!, _detailName = null!, _detailStatus = null!, _detailNote = null!;
    Merchant? _detailMerchant;
    int _detailGeneration;
    Tween? _detailFade;
    bool _closing;
    Control? _firstShopRow;

    // Item names from the player's games (the Codex's game text), by game, category and id.
    static Dictionary<(Game, ItemCategory, int), string>? _names;
    static Dictionary<(Game, int), string>? _anyNames;

    public event Action<Game>? WorldFocused;

    public MerchantsPage(Roster roster, LauncherSettings settings, Game game)
    {
        _roster = roster;
        _settings = settings;
        _game = game;
    }

    public MerchantsPage() : this(null!, null!, Game.Ds3) { }

    public override void _Ready()
    {
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        try { _reduceMotion = UiSettings.Load().ReduceMotion; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        var page = Ui.VBox(18);
        var margin = Ui.Margin(page, 64, 26, 56, 20);
        margin.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(margin);
        _main = margin;

        page.AddChild(BuildHeader());
        var body = Ui.HBox(32);
        body.SizeFlagsVertical = SizeFlags.ExpandFill;
        body.AddChild(BuildDrawer());
        body.AddChild(BuildLedger());
        body.AddChild(BuildShowcase());
        page.AddChild(body);
        AddChild(BuildDetail());

        VisibilityChanged += () =>
        {
            if (IsVisibleInTree() && _pendingPreview is { } pending) { _pendingPreview = null; Preview(pending); }
            if (!IsVisibleInTree()) CloseDrawer(refocus: false, animate: false);
        };
        _roster.Changed += RebuildIfShown;
        InventoryData.Configure(_settings);
        InventoryData.Loaded += OnItemDataLoaded;
        LoadNames();
        // DSC_NPC_FILTER=rings,spells,reinforce[,locked=0] starts with those filters on; DSC_NPC_DRAWER=1 opens the
        // filter drawer (screenshots).
        if (System.Environment.GetEnvironmentVariable("DSC_NPC_FILTER") is { Length: > 0 } preset)
        {
            var f = MerchantFilter.Parse(preset);
            _goods.UnionWith(f.Goods);
            _services.UnionWith(f.Services);
            _includeLocked = f.IncludeLocked;
        }
        PaintFilterRows();
        // Built once while hidden: its first showing then rebuilds a warmed page (a first build costs twice a rebuild).
        Show(_game);
        if (System.Environment.GetEnvironmentVariable("DSC_NPC_DRAWER") == "1")
            GetTree().CreateTimer(1.5).Timeout += () => OpenDrawer();
        // DSC_NPC=<merchant id> opens that merchant's page at start (screenshots, with DSC_PAGE=Merchants). The world
        // from ui.json may be applied after _Ready, so the merchant is looked up in every game and its world shown.
        if (System.Environment.GetEnvironmentVariable("DSC_NPC") is { Length: > 0 } open
            && new[] { Game.Ds3, Game.Ds2, Game.Dsr }.SelectMany(Merchants.For).FirstOrDefault(m => m.Id == open || $"{Merchants.Key(m.Game)}-{m.Id}" == open) is { } start)
        {
            _startMerchant = start;
            Callable.From(() => { Show(start.Game); OpenDetail(start); }).CallDeferred();
            GetTree().CreateTimer(4.0).Timeout += () => _startMerchant = null;
        }
        if (System.Environment.GetEnvironmentVariable("DSC_NPC_SHEET") is { Length: > 0 } sheet) SheetRun(sheet);
    }

    Merchant? _startMerchant;

    /// <summary>
    /// DSC_NPC_SHEET=&lt;folder&gt;: opens every merchant's page in turn (DSR, DS2, DS3), saves each as
    /// &lt;game&gt;-&lt;id&gt;.png at half size, then quits. For checking every figure, pose and shop in one run.
    /// </summary>
    async void SheetRun(string dir)
    {
        Directory.CreateDirectory(dir);
        await ToSignal(GetTree().CreateTimer(5.0), SceneTreeTimer.SignalName.Timeout);
        double wait = double.TryParse(System.Environment.GetEnvironmentVariable("DSC_NPC_SHEET_WAIT"), out var w) ? w : 3.0;
        foreach (var game in new[] { Game.Dsr, Game.Ds2, Game.Ds3 })
            foreach (var merchant in Merchants.For(game))
            {
                bool switched = _game != game;
                Show(game);
                OpenDetail(merchant);
                await ToSignal(GetTree().CreateTimer(switched ? wait + 2 : wait), SceneTreeTimer.SignalName.Timeout);
                _detailStage.FaceYaw(0);
                await ToSignal(GetTree().CreateTimer(0.1), SceneTreeTimer.SignalName.Timeout);
                var image = GetViewport().GetTexture().GetImage();
                image.Resize(image.GetWidth() / 2, image.GetHeight() / 2, Image.Interpolation.Bilinear);
                string name = $"{Merchants.Key(game)}-{merchant.Id}.png";
                image.SavePng(Path.Combine(dir, name));
                GD.Print($"merchant sheet: {name}");
            }
        GetTree().Quit();
    }

    public override void _ExitTree()
    {
        _roster.Changed -= RebuildIfShown;
        InventoryData.Loaded -= OnItemDataLoaded;
    }

    /// <summary>
    /// Keys and pad buttons the page keeps for itself: B/Esc close the drawer or the merchant's page; F opens the
    /// drawer; LB/RB (Q/E) jump between areas in the list, or step merchants in a merchant's page.
    /// </summary>
    public override void _UnhandledInput(InputEvent e)
    {
        if (!IsVisibleInTree()) return;
        if (GetViewport().GuiGetFocusOwner() is LineEdit or TextEdit) return;
        bool prev = e.IsActionPressed("nav_prev"), next = e.IsActionPressed("nav_next");
        if (_detail.Visible)
        {
            if (e.IsActionPressed("ui_cancel")) CloseDetail();
            else if (next || e.IsActionPressed("ui_page_down") || e is InputEventKey { Pressed: true, Keycode: Key.Right }) StepDetail(1);
            else if (prev || e.IsActionPressed("ui_page_up") || e is InputEventKey { Pressed: true, Keycode: Key.Left }) StepDetail(-1);
            else return;
        }
        else if (_drawerOpen && e.IsActionPressed("ui_cancel")) CloseDrawer();
        else if (e is InputEventKey { Pressed: true, Echo: false, Keycode: Key.F }) ToggleDrawer();
        // LB / RB stay the top bar's sections (a pad must never be stuck on a page); PgUp / PgDn jump areas.
        else if (e.IsActionPressed("ui_page_down") || e.IsActionPressed("ui_page_up")) StepArea(e.IsActionPressed("ui_page_down") ? 1 : -1);
        else return;
        GetViewport().SetInputAsHandled();
    }

    /// <summary>Item kinds and icons arrive with the inventory's catalogs: refresh what is on screen.</summary>
    /// <summary>
    /// The saves were read again. Only the page on show redraws now: every showing (LauncherRoot.GoTo, the overlay) calls
    /// Show, which rebuilds from the roster as it is then. Rebuilding the hidden page at start-up cost the second frame
    /// ~7 ms.
    /// </summary>
    void RebuildIfShown() { if (Visible) Rebuild(); }

    void OnItemDataLoaded()
    {
        if (_shown is { } shown) FillGlimpse(shown);
        if (_detail.Visible && _detailMerchant is { } m) FillShop(m);
    }

    // ---- Item names ---------------------------------------------------------------------------------------------

    async void LoadNames()
    {
        if (_names != null) return;
        CodexData? data = null;
        try { data = await CodexData.Shared(_settings); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { }
        if (data == null || !IsInstanceValid(this)) return;
        // Tens of thousands of names: indexed on a worker (it took 14-17 ms of a start-up frame).
        var (names, any) = await Task.Run(() =>
        {
            var names = new Dictionary<(Game, ItemCategory, int), string>();
            var any = new Dictionary<(Game, int), string>();
            foreach (var e in data.GameText)
                foreach (int id in e.Ids.Append(e.Id))
                {
                    names.TryAdd((e.Game, e.Category, id), e.Name);
                    any.TryAdd((e.Game, id), e.Name);
                }
            return (names, any);
        });
        if (!IsInstanceValid(this)) return;
        _names = names;
        _anyNames = any;
        if (!IsInsideTree()) return;
        RebuildIfShown();
        if (_shown is { } shown) { FillGlimpse(shown); FillQuickStats(shown); }
        if (_detail.Visible && _detailMerchant is { } m) FillShop(m);
    }

    /// <summary>The item's name in the player's own game, or null while the game text loads (or lacks it).</summary>
    static string? NameOf(Game game, ItemCategory category, int id) =>
        _names?.GetValueOrDefault((game, category, id)) ?? _anyNames?.GetValueOrDefault((game, id));

    static string Kind(ItemCategory c) => c switch
    {
        ItemCategory.Weapon => "Weapon",
        ItemCategory.Ammo => "Ammunition",
        ItemCategory.Armor => "Armor",
        ItemCategory.Ring => "Ring",
        ItemCategory.Spell => "Spell",
        _ => "Item",
    };

    // ---- The focus look -----------------------------------------------------------------------------------------

    /// <summary>
    /// The page's one focus look, for list rows, filter rows, tabs and buttons alike: a gold bar on the left over a
    /// raised ground, and (with <paramref name="lift"/>) a slight lift, eased in 120 ms. Hovering focuses, so the mouse
    /// shows the same; the launcher's pad frame stays off these (meta own_focus).
    /// </summary>
    static void Focusable(Button b, bool lift = true, int margin = 0)
    {
        b.FocusMode = FocusModeEnum.All;
        b.SetMeta("own_focus", true);
        var clear = new StyleBoxEmpty();
        clear.SetContentMarginAll(margin);
        foreach (var state in new[] { "normal", "pressed", "disabled" }) b.AddThemeStyleboxOverride(state, clear);
        var on = FocusBox(margin);
        foreach (var state in new[] { "hover", "hover_pressed", "focus" }) b.AddThemeStyleboxOverride(state, on);
        b.MouseEntered += () => { if (b.FocusMode != FocusModeEnum.None && b.IsVisibleInTree() && !b.Disabled && !b.HasFocus()) b.GrabFocus(); };
        if (!lift) return;
        Tween? tween = null;
        void To(float s)
        {
            tween?.Kill();
            b.PivotOffset = new Vector2(0, b.Size.Y / 2);
            tween = b.CreateTween();
            tween.TweenProperty(b, "scale", new Vector2(s, s), FocusTime).SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.Out);
        }
        b.FocusEntered += () => To(1.012f);
        b.FocusExited += () => To(1f);
    }

    static StyleBoxFlat FocusBox(int margin = 0)
    {
        var box = LauncherTheme.Box(new Color(0.22f, 0.165f, 0.09f, 0.62f), LauncherTheme.Accent, 0, 2, margin);
        box.BorderWidthLeft = 3;
        return box;
    }

    /// <summary>The shown merchant's row while focus is elsewhere (the drawer, the tabs): the bar alone, quieter.</summary>
    static StyleBoxFlat ShownBox()
    {
        var box = LauncherTheme.Box(new Color(1, 1, 1, 0.025f), new Color(LauncherTheme.Accent, 0.55f), 0, 2, 0);
        box.BorderWidthLeft = 3;
        return box;
    }

    static Label Text(string text, int size, Color color, bool italic = false)
    {
        var label = Ui.Label(text, italic ? "ItalicLabel" : "ValueLabel");
        label.AddThemeFontSizeOverride("font_size", size);
        label.AddThemeColorOverride("font_color", color);
        label.VerticalAlignment = VerticalAlignment.Center;
        label.MouseFilter = MouseFilterEnum.Ignore;
        return label;
    }

    static Label Clipped(Label label)
    {
        label.ClipText = true;
        label.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        return label;
    }

    static PadGlyph Glyph(PadButton button) => new(button) { MouseFilter = MouseFilterEnum.Ignore, SizeFlagsVertical = SizeFlags.ShrinkCenter };

    // ---- Header -------------------------------------------------------------------------------------------------

    /// <summary>The world tabs between their LT / RT glyphs, and a quiet one-line count on the right.</summary>
    Control BuildHeader()
    {
        var row = Ui.HBox(14);
        row.AddChild(Glyph(PadButton.LT));
        var group = new ButtonGroup();
        foreach (var style in WorldStyle.All)
        {
            var g = style.Game;
            var b = new Button { Text = style.Title, ThemeTypeVariation = "NavButton", ToggleMode = true, ButtonGroup = group, MouseDefaultCursorShape = CursorShape.PointingHand };
            Focusable(b, lift: false, margin: 10);
            b.AddThemeColorOverride("font_focus_color", LauncherTheme.Bone);
            b.Pressed += () => { Show(g); WorldFocused?.Invoke(g); };
            _tabs[g] = b;
            row.AddChild(b);
        }
        row.AddChild(Glyph(PadButton.RT));
        _summary = Clipped(Text("", 16, LauncherTheme.TextDim, italic: true));
        _summary.HorizontalAlignment = HorizontalAlignment.Right;
        _summary.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        row.AddChild(_summary);
        return row;
    }

    // ---- Ledger -------------------------------------------------------------------------------------------------

    Control BuildLedger()
    {
        var col = Ui.VBox(10);
        col.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        col.CustomMinimumSize = new Vector2(340, 0);
        col.AddChild(BuildFilterBar());
        col.AddChild(new ColorRect { Color = new Color(LauncherTheme.Accent, 0.28f), CustomMinimumSize = new Vector2(0, 1), MouseFilter = MouseFilterEnum.Ignore });

        // The list, with its empty state laid over it when the filter leaves no one.
        var area = new Control { SizeFlagsVertical = SizeFlags.ExpandFill, MouseFilter = MouseFilterEnum.Pass };
        var scroll = new ScrollContainer { HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, FollowFocus = true };
        scroll.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _ledger = Ui.VBox(2);
        _ledger.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        scroll.AddChild(Ui.Margin(_ledger, 0, 0, 12, 12));
        _ledger.GetParent<Control>().SizeFlagsHorizontal = SizeFlags.ExpandFill;
        area.AddChild(scroll);
        area.AddChild(BuildEmpty());
        col.AddChild(area);
        return col;
    }

    /// <summary>
    /// The one filter control over the list: [Y] Filter and what it holds ("All merchants", "Rings · Reinforce"),
    /// a clear button while anything is on ([X] Clear), and how many merchants it leaves.
    /// </summary>
    Control BuildFilterBar()
    {
        var bar = Ui.HBox(8);
        var button = _filterButton = new Button { MouseDefaultCursorShape = CursorShape.PointingHand, SizeFlagsHorizontal = SizeFlags.ExpandFill, CustomMinimumSize = new Vector2(0, 44), TooltipText = "Filter by wares and services (Y on a pad, F on keys)" };
        Focusable(button, lift: false);
        var line = Ui.HBox(10);
        line.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        line.OffsetLeft = 12;
        line.OffsetRight = -8;
        line.MouseFilter = MouseFilterEnum.Ignore;
        line.AddChild(Glyph(PadButton.Y));
        var title = Text("Filter", 17, LauncherTheme.Bone);
        title.AddThemeFontOverride("font", LauncherTheme.Display);
        line.AddChild(title);
        line.AddChild(new ColorRect { Color = new Color(LauncherTheme.Accent, 0.35f), CustomMinimumSize = new Vector2(1, 16), SizeFlagsVertical = SizeFlags.ShrinkCenter, MouseFilter = MouseFilterEnum.Ignore });
        _filterText = Clipped(Text("All merchants", 17, LauncherTheme.TextDim));
        _filterText.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        line.AddChild(_filterText);
        button.AddChild(line);
        button.Pressed += ToggleDrawer;
        bar.AddChild(button);

        var clear = _clear = new Button { MouseDefaultCursorShape = CursorShape.PointingHand, CustomMinimumSize = new Vector2(92, 44), TooltipText = "Clear the filter (X on a pad)" };
        Focusable(clear, lift: false);
        var cl = Ui.HBox(8);
        cl.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        cl.OffsetLeft = 12;
        cl.MouseFilter = MouseFilterEnum.Ignore;
        cl.AddChild(Glyph(PadButton.X));
        cl.AddChild(Text("Clear", 16, LauncherTheme.Text));
        clear.AddChild(cl);
        clear.Pressed += ClearFilters;
        bar.AddChild(clear);

        _shownCount = Text("", 15, LauncherTheme.TextDim);
        _shownCount.HorizontalAlignment = HorizontalAlignment.Right;
        _shownCount.CustomMinimumSize = new Vector2(0, 0);
        bar.AddChild(_shownCount);
        return bar;
    }

    Control BuildEmpty()
    {
        var box = Ui.VBox(10);
        box.SetAnchorsAndOffsetsPreset(LayoutPreset.Center);
        box.GrowHorizontal = GrowDirection.Both;
        box.GrowVertical = GrowDirection.Both;
        box.Alignment = BoxContainer.AlignmentMode.Center;
        box.MouseFilter = MouseFilterEnum.Ignore;
        var mark = new TextureRect { Texture = LauncherTheme.Diamond(14, new Color(LauncherTheme.Accent, 0.6f)), StretchMode = TextureRect.StretchModeEnum.KeepCentered, CustomMinimumSize = new Vector2(0, 18) };
        box.AddChild(mark);
        var title = Ui.Label("No merchant here offers that", "ItalicLabel", HorizontalAlignment.Center);
        title.AddThemeFontSizeOverride("font_size", 22);
        title.AddThemeColorOverride("font_color", LauncherTheme.Bone);
        box.AddChild(title);
        var hint = Text("Change the filter, or clear it.", 16, LauncherTheme.TextDim);
        hint.HorizontalAlignment = HorizontalAlignment.Center;
        box.AddChild(hint);
        box.Visible = false;
        _empty = box;
        return box;
    }

    // ---- Filter drawer ------------------------------------------------------------------------------------------

    /// <summary>One filter in the drawer: a lit diamond, its name, how many merchants here it would show, a check.</summary>
    sealed class FilterRow
    {
        public Button Button = null!;
        public Label Name = null!, Count = null!, Check = null!;
        public TextureRect Dot = null!;

        public void Paint(bool on)
        {
            Button.SetPressedNoSignal(on);
            Name.AddThemeColorOverride("font_color", on ? LauncherTheme.Bone : new Color(LauncherTheme.Text, 0.85f));
            Count.AddThemeColorOverride("font_color", on ? LauncherTheme.Accent : LauncherTheme.TextDim);
            Dot.Texture = LauncherTheme.Diamond(8, on ? LauncherTheme.Accent : new Color(LauncherTheme.TextDim, 0.45f));
            Check.Text = on ? "✓" : "";
        }
    }

    static FilterRow MakeFilterRow(string name, Action pressed)
    {
        var row = new FilterRow();
        var button = row.Button = new Button { ToggleMode = true, MouseDefaultCursorShape = CursorShape.PointingHand, CustomMinimumSize = new Vector2(0, 38), SizeFlagsHorizontal = SizeFlags.ExpandFill };
        Focusable(button);
        var line = Ui.HBox(10);
        line.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        line.OffsetLeft = 14;
        line.OffsetRight = -10;
        line.MouseFilter = MouseFilterEnum.Ignore;
        row.Dot = new TextureRect { StretchMode = TextureRect.StretchModeEnum.KeepCentered, CustomMinimumSize = new Vector2(10, 0), MouseFilter = MouseFilterEnum.Ignore };
        line.AddChild(row.Dot);
        row.Name = Clipped(Text(name, 16, LauncherTheme.Text));
        row.Name.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        line.AddChild(row.Name);
        row.Count = Text("", 15, LauncherTheme.TextDim);
        row.Count.HorizontalAlignment = HorizontalAlignment.Right;
        line.AddChild(row.Count);
        row.Check = Text("", 16, LauncherTheme.Accent);
        row.Check.CustomMinimumSize = new Vector2(16, 0);
        row.Check.HorizontalAlignment = HorizontalAlignment.Center;
        line.AddChild(row.Check);
        button.AddChild(line);
        button.Pressed += pressed;
        return row;
    }

    /// <summary>A collapsible group's heading in the drawer: "▾ Wares", and how many of it are on.</summary>
    sealed class GroupHead
    {
        public Button Button = null!;
        public Label Chevron = null!, On = null!;
        public VBoxContainer List = null!;
        public bool Open = true;

        public void Paint() => Chevron.Text = Open ? "▾" : "▸";
    }

    static GroupHead MakeGroup(string title, VBoxContainer into)
    {
        var head = new GroupHead();
        var button = head.Button = new Button { MouseDefaultCursorShape = CursorShape.PointingHand, CustomMinimumSize = new Vector2(0, 36), SizeFlagsHorizontal = SizeFlags.ExpandFill };
        Focusable(button, lift: false);
        var line = Ui.HBox(8);
        line.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        line.OffsetLeft = 12;
        line.OffsetRight = -10;
        line.MouseFilter = MouseFilterEnum.Ignore;
        head.Chevron = Text("▾", 14, LauncherTheme.Accent);
        head.Chevron.CustomMinimumSize = new Vector2(12, 0);
        line.AddChild(head.Chevron);
        var name = Text(title, 16, LauncherTheme.Accent);
        name.AddThemeFontOverride("font", LauncherTheme.Display);
        name.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        line.AddChild(name);
        head.On = Text("", 14, LauncherTheme.Accent, italic: true);
        line.AddChild(head.On);
        button.AddChild(line);
        into.AddChild(button);
        head.List = Ui.VBox(1);
        into.AddChild(head.List);
        button.Pressed += () =>
        {
            head.Open = !head.Open;
            head.List.Visible = head.Open;
            head.Paint();
        };
        return head;
    }

    /// <summary>
    /// The filter drawer, left of the list: two collapsible groups (Wares, Services) of toggle rows, then locked
    /// stock in or out and Clear all. Closed it takes no room; it slides open to <see cref="DrawerWidth"/>.
    /// </summary>
    Control BuildDrawer()
    {
        _drawer = new Control { Visible = false, ClipContents = true, SizeFlagsVertical = SizeFlags.ExpandFill, MouseFilter = MouseFilterEnum.Stop };
        var panel = _drawerPanel = new PanelContainer();
        panel.SetAnchorsAndOffsetsPreset(LayoutPreset.LeftWide);
        panel.OffsetRight = DrawerWidth;
        var bg = LauncherTheme.Box(new Color(0.085f, 0.075f, 0.06f, 0.94f), new Color(LauncherTheme.Accent, 0.3f), 0, 3, 0);
        bg.BorderWidthRight = 1;
        panel.AddThemeStyleboxOverride("panel", bg);
        _drawer.AddChild(panel);

        var scroll = _drawerScroll = new ScrollContainer { HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, FollowFocus = true };
        panel.AddChild(scroll);
        var col = Ui.VBox(2);
        col.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        scroll.AddChild(Ui.Margin(col, 10, 16, 14, 16));
        col.GetParent<Control>().SizeFlagsHorizontal = SizeFlags.ExpandFill;

        var title = Text("Filter", 22, LauncherTheme.Bone);
        title.AddThemeFontOverride("font", LauncherTheme.Display);
        col.AddChild(Ui.Margin(title, 12, 0, 0, 0));
        var hint = Text("Shows merchants offering any of these", 15, LauncherTheme.TextDim, italic: true);
        hint.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        col.AddChild(Ui.Margin(hint, 12, 0, 0, 10));

        _goodsHead = MakeGroup("Wares", col);
        foreach (var g in Enum.GetValues<GoodsGroup>())
        {
            var row = MakeFilterRow(MerchantFilter.Title(g), () => { if (!_goods.Remove(g)) _goods.Add(g); FilterChanged(); });
            _goodsRows[g] = row;
            _goodsHead.List.AddChild(row.Button);
        }
        col.AddChild(new Control { CustomMinimumSize = new Vector2(0, 8) });
        _servicesHead = MakeGroup("Services", col);
        foreach (var s in ServiceFilters)
        {
            var row = MakeFilterRow(MerchantFilter.Title(s), () => { if (!_services.Remove(s)) _services.Add(s); FilterChanged(); });
            _serviceRows[s] = row;
            _servicesHead.List.AddChild(row.Button);
        }

        col.AddChild(Ui.Margin(new ColorRect { Color = new Color(LauncherTheme.Accent, 0.22f), CustomMinimumSize = new Vector2(0, 1), MouseFilter = MouseFilterEnum.Ignore }, 12, 12, 0, 8));
        _lockedRow = MakeFilterRow("Include locked stock", () => { _includeLocked = !_includeLocked; FilterChanged(); });
        _lockedRow.Button.TooltipText = "Count wares and services still waiting on a lord this character has not felled.";
        col.AddChild(_lockedRow.Button);
        var clearAll = _clearAll = new Button { MouseDefaultCursorShape = CursorShape.PointingHand, CustomMinimumSize = new Vector2(0, 38), SizeFlagsHorizontal = SizeFlags.ExpandFill };
        Focusable(clearAll);
        var cl = Ui.HBox(10);
        cl.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        cl.OffsetLeft = 14;
        cl.MouseFilter = MouseFilterEnum.Ignore;
        cl.AddChild(Glyph(PadButton.X));
        cl.AddChild(Text("Clear all", 16, LauncherTheme.Text));
        clearAll.AddChild(cl);
        clearAll.Pressed += ClearFilters;
        col.AddChild(clearAll);
        return _drawer;
    }

    void PaintFilterRows()
    {
        foreach (var (g, row) in _goodsRows) row.Paint(_goods.Contains(g));
        foreach (var (s, row) in _serviceRows) row.Paint(_services.Contains(s));
        _lockedRow.Paint(_includeLocked);
        _goodsHead.On.Text = _goods.Count > 0 ? $"{_goods.Count} on" : "";
        _servicesHead.On.Text = _services.Count > 0 ? $"{_services.Count} on" : "";
    }

    void FilterChanged()
    {
        PaintFilterRows();
        ApplyFilter();
    }

    void ToggleDrawer()
    {
        if (_drawerOpen) CloseDrawer();
        else OpenDrawer();
    }

    void OpenDrawer()
    {
        if (_drawerOpen || _detail.Visible || !IsVisibleInTree()) return;
        _drawerOpen = true;
        _clear.Visible = false;
        _drawerTween?.Kill();
        _drawer.Visible = true;
        if (_reduceMotion) _drawer.CustomMinimumSize = new Vector2(DrawerWidth, 0);
        else
        {
            _drawerTween = CreateTween().SetParallel();
            _drawerTween.TweenProperty(_drawer, "custom_minimum_size:x", DrawerWidth, 0.2f).SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.Out);
            _drawerPanel.Modulate = new Color(1, 1, 1, 0);
            _drawerTween.TweenProperty(_drawerPanel, "modulate:a", 1f, 0.2f);
        }
        // Focus lands once the drawer has its size, so the scroll box opens at its top, not wherever a zero-height layout put it.
        _drawerScroll.ScrollVertical = 0;
        GetTree().CreateTimer(0.05).Timeout += () => { if (!_drawerOpen) return; _drawerScroll.ScrollVertical = 0; FirstDrawerRow()?.GrabFocus(); };
    }

    void CloseDrawer(bool refocus = true, bool animate = true)
    {
        if (!_drawerOpen) return;
        _drawerOpen = false;
        _clear.Visible = FiltersActive;
        _drawerTween?.Kill();
        bool focusInside = GetViewport()?.GuiGetFocusOwner() is { } f && _drawer.IsAncestorOf(f);
        if (!animate || _reduceMotion)
        {
            _drawer.CustomMinimumSize = Vector2.Zero;
            _drawer.Visible = false;
        }
        else
        {
            _drawerTween = CreateTween();
            _drawerTween.TweenProperty(_drawer, "custom_minimum_size:x", 0f, 0.16f).SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.In);
            _drawerTween.TweenCallback(Callable.From(() => _drawer.Visible = false));
        }
        if (refocus && focusInside) ListFocus()?.GrabFocus();
    }

    Control? FirstDrawerRow() =>
        _goodsRows.Values.Concat(_serviceRows.Values).Select(r => r.Button).FirstOrDefault(b => b.Visible && b.IsVisibleInTree()) ?? _goodsHead.Button;

    /// <summary>The row of the merchant on the stage, or the filter button when the list is empty.</summary>
    Control? ListFocus() =>
        _shown != null && _rows.TryGetValue(_shown.Id, out var row) && row.Visible && row.GetMeta("on", true).AsBool() ? row : _filterButton;

    // ---- Filtering ----------------------------------------------------------------------------------------------

    MerchantFilter CurrentFilter => new(_goods.ToHashSet(), _services.ToHashSet(), _includeLocked);

    void ClearFilters()
    {
        if (_goods.Count == 0 && _services.Count == 0 && _includeLocked) return;
        _goods.Clear();
        _services.Clear();
        _includeLocked = true;
        FilterChanged();
    }

    bool FiltersActive => _goods.Count > 0 || _services.Count > 0 || !_includeLocked;

    /// <summary>The merchants the filter leaves, in list order.</summary>
    List<Merchant> Shown()
    {
        var filter = CurrentFilter;
        var felled = Felled;
        return List.Where(m => filter.Matches(m, l => Open(l, felled))).ToList();
    }

    /// <summary>
    /// Narrows (or widens) the list to what the filter asks for: rows and empty areas fold away or open up rather than
    /// jump, each surviving row shows why it matched, the drawer its counts, and the stage moves to the first match if
    /// the merchant it showed is gone.
    /// </summary>
    void ApplyFilter(bool animate = true)
    {
        if (_ledger == null) return;
        var filter = CurrentFilter;
        var felled = Felled;
        bool open(ShopLine l) => Open(l, felled);
        var list = List;
        var matches = new List<Merchant>();
        bool motion = animate && !_reduceMotion;
        int appear = 0;
        foreach (var (header, merchants) in _areas)
        {
            bool any = false;
            foreach (var m in merchants)
            {
                if (!_rows.TryGetValue(m.Id, out var row)) continue;
                bool match = filter.Matches(m, open);
                FillBadges(m, filter, open);
                if (match) { matches.Add(m); any = true; }
                bool was = row.Visible && row.GetMeta("on", true).AsBool();
                SetShown(row, RowHeight, match, motion, match && !was ? appear++ : 0);
            }
            SetShown(header, HeaderHeight, any, motion, 0);
        }

        // Drawer rows: how many merchants each would show here; none at all hides it (unless it is on).
        foreach (var (g, row) in _goodsRows)
        {
            int n = list.Count(m => MerchantFilter.Offers(m, g, open, _includeLocked));
            row.Count.Text = n.ToString();
            row.Button.Visible = n > 0 || _goods.Contains(g);
            row.Button.TooltipText = g == GoodsGroup.Spells
                ? string.Join("  ·  ", MerchantFilter.Schools(list, open, _includeLocked).Select(x => $"{MerchantFilter.Title(x.School)} {x.Count}")) + $"\n{n} merchants teach spells here"
                : $"{n} merchants here sell {MerchantFilter.Title(g).ToLowerInvariant()}";
        }
        foreach (var (s, row) in _serviceRows)
        {
            int n = list.Count(m => MerchantFilter.Offers(m, s, open, _includeLocked));
            row.Count.Text = n.ToString();
            row.Button.Visible = n > 0 || _services.Contains(s);
            row.Button.TooltipText = string.Join("\n", list.SelectMany(m => m.Services.Where(x => x.Kind == s)
                .Select(x => $"{m.Name}: {x.Name}{(x.Max.Length > 0 ? $" ({x.Max})" : "")}")));
        }
        _servicesHead.Button.Visible = _serviceRows.Values.Any(r => r.Button.Visible);
        _servicesHead.List.Visible = _servicesHead.Button.Visible && _servicesHead.Open;
        _clearAll.Disabled = !FiltersActive;
        _clearAll.Modulate = new Color(1, 1, 1, FiltersActive ? 1 : 0.4f);

        // The filter button: what it holds; spells by school when spells are asked for.
        string text = filter.Summary;
        if (filter.Goods.Contains(GoodsGroup.Spells))
            text += "  (" + string.Join(", ", MerchantFilter.Schools(matches, open, _includeLocked).Select(x => $"{MerchantFilter.Title(x.School)} {x.Count}")) + ")";
        _filterText.Text = text;
        _filterText.AddThemeColorOverride("font_color", FiltersActive ? LauncherTheme.Accent : LauncherTheme.TextDim);
        _clear.Visible = FiltersActive && !_drawerOpen;  // the open drawer has its own Clear all
        _shownCount.Text = FiltersActive ? $"{matches.Count} of {list.Count}" : "";

        ShowEmpty(matches.Count == 0 && list.Count > 0, motion);
        if (matches.Count > 0 && (_shown == null || _shown.Game != _game || matches.All(m => m.Id != _shown.Id))) Preview(matches[0]);
        Highlight();
        // Focus on a row that folded away moves to the first match (or to the filter button when nothing matches).
        if (GetViewport()?.GuiGetFocusOwner() is Button focused && _rows.ContainsValue(focused) && !focused.GetMeta("on", true).AsBool())
        {
            if (matches.Count > 0 && _rows.TryGetValue(matches[0].Id, out var first)) first.GrabFocus();
            else _filterButton.GrabFocus();
        }
    }

    void SetShown(Control row, float height, bool on, bool animate, int order)
    {
        if (_rowTweens.Remove(row, out var old) && old.IsValid()) old.Kill();
        row.SetMeta("on", on);
        if (row is Button b) b.FocusMode = on ? FocusModeEnum.All : FocusModeEnum.None;
        if (!animate)
        {
            row.Visible = on;
            row.CustomMinimumSize = new Vector2(0, on ? height : 0);
            row.Modulate = Colors.White;
            return;
        }
        if (on && row.Visible && row.CustomMinimumSize.Y >= height && row.Modulate.A >= 1) return;
        if (!on && !row.Visible) return;
        if (on && !row.Visible)
        {
            row.CustomMinimumSize = new Vector2(0, 0);
            row.Modulate = new Color(1, 1, 1, 0);
            row.Visible = true;
        }
        var t = row.CreateTween().SetParallel();
        double delay = on ? Math.Min(order, 10) * 0.025 : 0;
        t.TweenProperty(row, "custom_minimum_size:y", on ? height : 0f, on ? 0.24f : 0.2f)
            .SetTrans(Tween.TransitionType.Cubic).SetEase(on ? Tween.EaseType.Out : Tween.EaseType.InOut).SetDelay(delay);
        t.TweenProperty(row, "modulate:a", on ? 1f : 0f, on ? 0.28f : 0.14f).SetDelay(on ? delay + 0.06 : 0);
        if (!on) t.Chain().TweenCallback(Callable.From(() => row.Visible = false));
        _rowTweens[row] = t;
    }

    void ShowEmpty(bool show, bool animate)
    {
        if (_empty.Visible == show && (!show || _empty.Modulate.A > 0.99f)) return;
        _emptyFade?.Kill();
        if (!animate) { _empty.Visible = show; _empty.Modulate = Colors.White; return; }
        if (show)
        {
            _empty.Visible = true;
            _empty.Modulate = new Color(1, 1, 1, 0);
            _emptyFade = CreateTween();
            _emptyFade.TweenProperty(_empty, "modulate:a", 1f, 0.35f).SetDelay(0.15).SetTrans(Tween.TransitionType.Sine);
        }
        else
        {
            _emptyFade = CreateTween();
            _emptyFade.TweenProperty(_empty, "modulate:a", 0f, 0.12f);
            _emptyFade.TweenCallback(Callable.From(() => _empty.Visible = false));
        }
    }

    /// <summary>
    /// The right side of a row: with a filter on, why it matched ("Rings 2", "Reinforce +10"); otherwise how many
    /// wares (or services) they have.
    /// </summary>
    void FillBadges(Merchant merchant, MerchantFilter filter, Func<ShopLine, bool> open)
    {
        if (!_badges.TryGetValue(merchant.Id, out var box)) return;
        box.QueueFreeChildren();
        var reasons = filter.Active ? filter.Reasons(merchant, open).ToList() : [];
        foreach (var (label, count) in reasons.Take(3))
            box.AddChild(Badge(count > 0 ? $"{label} {count}" : label));
        if (reasons.Count > 3) box.AddChild(Badge($"+{reasons.Count - 3}"));
        box.Visible = reasons.Count > 0;
        if (_counts.TryGetValue(merchant.Id, out var total)) total.Visible = reasons.Count == 0;
    }

    static Control Badge(string text)
    {
        var pill = new PanelContainer { MouseFilter = MouseFilterEnum.Ignore, SizeFlagsVertical = SizeFlags.ShrinkCenter };
        var box = LauncherTheme.Box(new Color(LauncherTheme.Accent, 0.12f), new Color(LauncherTheme.Accent, 0.4f), 1, 10, 0);
        box.ContentMarginLeft = box.ContentMarginRight = 9;
        box.ContentMarginTop = 1;
        box.ContentMarginBottom = 2;
        pill.AddThemeStyleboxOverride("panel", box);
        pill.AddChild(Text(text, 14, LauncherTheme.Accent));
        return pill;
    }

    /// <summary>Follows the world chosen on Home.</summary>
    public void Show(Game game)
    {
        if (_startMerchant is { } start) game = start.Game;
        if (_game != game) CloseDetail();
        _game = game;
        foreach (var (g, tab) in _tabs) tab.SetPressedNoSignal(g == game);  // no signal, so the group does not unpress the others itself
        Rebuild();
        if (_startMerchant is { } again && !_detail.Visible) Callable.From(() => OpenDetail(again)).CallDeferred();
    }

    /// <summary>LT / RT: the next or previous world, as its tab would.</summary>
    void StepWorld(int dir)
    {
        var games = WorldStyle.All.Select(s => s.Game).ToList();
        int i = games.IndexOf(_game);
        var next = games[((i < 0 ? 0 : i) + dir + games.Count) % games.Count];
        CloseDrawer(refocus: false, animate: false);
        Show(next);
        WorldFocused?.Invoke(next);
    }

    /// <summary>LB / RB: the first merchant of the next or previous area the filter leaves.</summary>
    void StepArea(int dir)
    {
        var shown = Shown();
        if (shown.Count == 0) return;
        var current = GetViewport().GuiGetFocusOwner() is Button b && _rows.FirstOrDefault(r => r.Value == b).Key is { } id
            ? shown.FirstOrDefault(m => m.Id == id) : _shown;
        var areas = shown.Select(m => Merchants.PlaceOf(m).Area).Distinct().ToList();
        int i = current == null ? -1 : areas.IndexOf(Merchants.PlaceOf(current).Area);
        string area = areas[i < 0 ? 0 : (i + dir + areas.Count) % areas.Count];
        var target = shown.First(m => Merchants.PlaceOf(m).Area == area);
        CloseDrawer(refocus: false);
        if (_rows.TryGetValue(target.Id, out var row)) row.GrabFocus();
    }

    /// <summary>This world's merchants, area by area in the order of play (and in the file's order within an area).</summary>
    IReadOnlyList<Merchant> List => Merchants.For(_game).OrderBy(m => Merchants.PlaceOf(m).Order).ToList();
    HashSet<string> Felled => _roster.Of(_game)?.Character.BossesDefeated.ToHashSet() ?? [];

    /// <summary>A line is on sale for this character: no lord stands in its way (other conditions the save can't tell).</summary>
    static bool Open(ShopLine line, HashSet<string> felled) => line.Bosses.All(felled.Contains);

    void Rebuild()
    {
        if (_ledger == null) return;
        foreach (var t in _rowTweens.Values) if (t.IsValid()) t.Kill();
        _rowTweens.Clear();
        _ledger.QueueFreeChildren();
        _rows.Clear();
        _badges.Clear();
        _counts.Clear();
        _areas.Clear();
        var list = List;
        var felled = Felled;
        int wares = list.Sum(m => m.Stock.Count);
        int locked = list.Sum(m => m.Stock.Count(l => !Open(l, felled)));
        _summary.Text = $"{list.Count} merchants  ·  {wares:N0} wares  ·  "
                        + (locked == 0 ? "none locked" : $"{locked} locked");

        if (list.Count == 0)
        {
            _ledger.AddChild(Ui.Label("No merchants listed. Reinstall the launcher to restore them.", "DimLabel"));
            return;
        }
        foreach (var area in list.GroupBy(m => Merchants.PlaceOf(m).Area))
        {
            var header = AreaHeader(area.Key);
            _ledger.AddChild(header);
            _areas.Add((header, area.ToList()));
            foreach (var m in area)
            {
                var row = Row(m);
                _rows[m.Id] = row;
                _ledger.AddChild(row);
            }
        }
        Ui.EnterPage(_ledger, reduceMotion: true);
        ApplyFilter(animate: false);
        if (_shown != null && _shown.Game == _game && list.Any(m => m.Id == _shown.Id)) ShowStatus(_shown);
        else if (Shown() is { Count: > 0 } shown) Preview(shown[0]);
    }

    /// <summary>An area's heading in the list: its name in the display face, and a hairline to the edge.</summary>
    static Control AreaHeader(string area)
    {
        var box = new Control { CustomMinimumSize = new Vector2(0, HeaderHeight), ClipContents = true, MouseFilter = MouseFilterEnum.Ignore };
        var line = Ui.HBox(12);
        line.SetAnchorsAndOffsetsPreset(LayoutPreset.BottomWide);
        line.OffsetTop = -30;
        line.OffsetBottom = -4;
        line.OffsetLeft = 14;
        line.MouseFilter = MouseFilterEnum.Ignore;
        var name = Text(area, 16, LauncherTheme.Accent);
        name.AddThemeFontOverride("font", LauncherTheme.Display);
        line.AddChild(name);
        var rule = new ColorRect { Color = new Color(LauncherTheme.Accent, 0.18f), CustomMinimumSize = new Vector2(0, 1), SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ShrinkCenter, MouseFilter = MouseFilterEnum.Ignore };
        line.AddChild(rule);
        box.AddChild(line);
        return box;
    }

    /// <summary>
    /// One list row: the name, one short line (the rest of the place and where they move on to, or their note), and on
    /// the right why it matched the filter, or how many wares they have. A button, for mouse, keys and pad.
    /// </summary>
    Button Row(Merchant merchant)
    {
        var row = new Button
        {
            CustomMinimumSize = new Vector2(0, RowHeight), SizeFlagsHorizontal = SizeFlags.ExpandFill, ClipContents = true,
            MouseDefaultCursorShape = CursorShape.PointingHand, TooltipText = "",
        };
        Focusable(row);
        // Keep left / right in the list: A opens the shop, so the showcase's button is for the mouse.
        row.FocusNeighborRight = row.FocusNeighborLeft = new NodePath(".");

        var line = Ui.HBox(14);
        line.SetAnchorsAndOffsetsPreset(LayoutPreset.TopWide);
        line.OffsetLeft = 18;
        line.OffsetRight = -14;
        line.OffsetBottom = RowHeight;  // laid out at full height; a folding row clips it
        line.MouseFilter = MouseFilterEnum.Ignore;
        row.AddChild(line);

        var text = Ui.VBox(0);
        text.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        text.Alignment = BoxContainer.AlignmentMode.Center;
        text.AddChild(Clipped(Text(merchant.Name, 20, LauncherTheme.Bone)));
        var place = Merchants.PlaceOf(merchant);
        string second = string.Join("  ·  ", new[] { place.Detail, place.MovesTo.Length > 0 ? $"moves to {place.MovesTo}" : "" }.Where(s => s.Length > 0));
        if (second.Length > 0) second = char.ToUpperInvariant(second[0]) + second[1..];
        else second = merchant.Note;
        if (second.Length > 0) text.AddChild(Clipped(Text(second, 15, LauncherTheme.TextDim, italic: true)));
        line.AddChild(text);

        var badges = Ui.HBox(6);
        badges.Visible = false;
        badges.Alignment = BoxContainer.AlignmentMode.End;
        _badges[merchant.Id] = badges;
        line.AddChild(badges);

        var count = Text(merchant.Stock.Count > 0 ? Plural(merchant.Stock.Count, "ware") : Plural(merchant.Services.Count, "service"), 15,
            merchant.Stock.Count > 0 ? LauncherTheme.TextDim : new Color(LauncherTheme.Accent, 0.8f));
        count.HorizontalAlignment = HorizontalAlignment.Right;
        count.CustomMinimumSize = new Vector2(80, 0);
        _counts[merchant.Id] = count;
        line.AddChild(count);
        foreach (var child in line.GetChildren().OfType<Control>()) child.MouseFilter = MouseFilterEnum.Ignore;

        row.FocusEntered += () => Preview(merchant);
        row.Pressed += () => OpenDetail(merchant);
        return row;
    }

    /// <summary>"1 ware", "67 wares".</summary>
    static string Plural(int n, string noun) => $"{n} {noun}{(n == 1 ? "" : "s")}";

    /// <summary>"1 SERVICE", "4 SERVICES": a caption count with its noun.</summary>
    static string Count(int n, string noun) => $"{n} {noun}{(n == 1 ? "" : "S")}";

    /// <summary>The shown merchant's row keeps a quiet bar while focus is elsewhere.</summary>
    void Highlight()
    {
        foreach (var (id, row) in _rows)
            row.AddThemeStyleboxOverride("normal", _shown?.Id == id ? ShownBox() : new StyleBoxEmpty());
    }

    // ---- Showcase -----------------------------------------------------------------------------------------------

    Control BuildShowcase()
    {
        var root = new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ExpandFill, MouseFilter = MouseFilterEnum.Pass };
        root.SizeFlagsStretchRatio = 1.05f;
        _stage = new CharacterView { Showcase = true };
        _stage.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        // The merchant stands right of the words about them, never under them.
        _stage.AnchorLeft = 0.3f;
        root.AddChild(_stage);

        // Top left: who, where, what they sell; it crossfades as focus moves.
        var title = Ui.VBox(4);
        title.SetAnchorsAndOffsetsPreset(LayoutPreset.TopWide);
        title.OffsetLeft = 8;
        title.OffsetTop = 34;  // under the stage's "drag to turn" hint
        title.AnchorRight = 0.62f;
        title.MouseFilter = MouseFilterEnum.Ignore;
        _showInfo = title;
        _showWhere = Ui.Label("", "Caption");
        title.AddChild(_showWhere);
        _showName = Ui.Label("", "HeaderLarge");
        _showName.AddThemeFontSizeOverride("font_size", 34);
        _showName.AddThemeColorOverride("font_color", LauncherTheme.Bone);
        _showName.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        title.AddChild(_showName);
        _showPlace = Text("", 17, LauncherTheme.TextDim, italic: true);
        _showPlace.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        title.AddChild(_showPlace);
        _showKinds = Text("", 17, LauncherTheme.Text);
        _showKinds.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        title.AddChild(Ui.Margin(_showKinds, 0, 8, 0, 0));
        _showStatus = Text("", 15, LauncherTheme.TextDim);
        title.AddChild(_showStatus);
        _quickStats = Ui.HBox(28);
        _quickStats.MouseFilter = MouseFilterEnum.Ignore;
        var stats = Ui.Margin(_quickStats, 0, 6, 0, 0);
        title.AddChild(stats);
        _showNote = Ui.Label("", "ItalicLabel");
        _showNote.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _showNote.CustomMinimumSize = new Vector2(300, 0);
        _showNote.SizeFlagsHorizontal = SizeFlags.ShrinkBegin;
        _showNote.AddThemeFontSizeOverride("font_size", 16);
        _showNote.AddThemeColorOverride("font_color", new Color(LauncherTheme.Text, 0.75f));
        var note = Ui.Margin(_showNote, 0, 6, 0, 0);
        title.AddChild(note);
        root.AddChild(title);

        // Bottom left: a glimpse of the stock (its first icons), over the button that opens the shop.
        var foot = Ui.VBox(10);
        foot.SetAnchorsAndOffsetsPreset(LayoutPreset.BottomLeft);
        foot.GrowVertical = GrowDirection.Begin;
        foot.OffsetLeft = 8;
        foot.OffsetBottom = -8;
        foot.MouseFilter = MouseFilterEnum.Ignore;
        var glimpseTitle = _glimpseTitle = Ui.Label("FROM THE SHELVES", "Caption");
        glimpseTitle.AddThemeFontSizeOverride("font_size", 10);
        var shelves = Ui.VBox(10);
        shelves.MouseFilter = MouseFilterEnum.Ignore;
        shelves.AddChild(glimpseTitle);
        _glimpse = Ui.HBox(6);
        _glimpse.MouseFilter = MouseFilterEnum.Ignore;
        shelves.AddChild(_glimpse);
        foot.AddChild(shelves);
        var open = _openShop = new Button { Text = "BROWSE THE SHOP", ThemeTypeVariation = "PrimaryButton", MouseDefaultCursorShape = CursorShape.PointingHand, SizeFlagsHorizontal = SizeFlags.ShrinkBegin };
        open.AddThemeFontSizeOverride("font_size", 15);
        open.Pressed += () => { if (_shown != null) OpenDetail(_shown); };
        foot.AddChild(open);
        root.AddChild(foot);

        // Wide, the words stand beside the figure; narrow (a small window), the figure stands under a shorter preview
        // (no stats, note or shelves), above the button.
        void Fit()
        {
            bool narrow = root.Size.X < 640;
            title.AnchorRight = narrow ? 1 : 0.5f;
            stats.Visible = note.Visible = shelves.Visible = !narrow;
            _showName.AddThemeFontSizeOverride("font_size", narrow ? 32 : 40);
            title.OffsetRight = 0;
            title.OffsetTop = narrow ? 0 : 34;  // wide, under the stage's "drag to turn" hint
            _stage.OffsetTop = narrow ? title.Size.Y + 6 : 0;
            _stage.OffsetBottom = narrow ? -(foot.Size.Y + 8) : 0;
            _stage.StatusLift = narrow ? 0 : foot.Size.Y + 8;   // the stage's caption sits above the shelves and button
        }
        root.Resized += Fit;
        title.Resized += Fit;
        foot.Resized += Fit;
        return root;
    }

    /// <summary>Puts a merchant on the showcase stage; a newer hover wins over a figure still loading.</summary>
    async void Preview(Merchant merchant)
    {
        if (_shown?.Id == merchant.Id && _shown.Game == merchant.Game && _pendingPreview == null) return;
        if (!IsVisibleInTree()) { _pendingPreview = merchant; return; }
        bool swap = _shown != null;
        _shown = merchant;
        Highlight();
        int generation = ++_previewGeneration;
        var place = Merchants.PlaceOf(merchant);
        _showWhere.Text = place.Area.ToUpperInvariant();
        _showName.Text = merchant.Name;
        string where = string.Join("  ·  ", new[] { place.Detail, place.MovesTo.Length > 0 ? $"moves to {place.MovesTo}" : "" }.Where(s => s.Length > 0));
        _showPlace.Text = where.Length > 0 ? char.ToUpperInvariant(where[0]) + where[1..] : "";
        _showPlace.Visible = where.Length > 0;
        _showNote.Text = merchant.Note;
        _showNote.Visible = merchant.Note.Length > 0;
        FillKinds(merchant);
        ShowStatus(merchant);
        FillQuickStats(merchant);
        FillGlimpse(merchant);
        // A short crossfade, so moving down the list reads as one merchant giving way to the next.
        if (swap && !_reduceMotion)
        {
            _showFade?.Kill();
            _showInfo.Modulate = new Color(1, 1, 1, 0.15f);
            _showFade = CreateTween();
            _showFade.TweenProperty(_showInfo, "modulate:a", 1f, 0.18f).SetTrans(Tween.TransitionType.Sine).SetEase(Tween.EaseType.Out);
        }
        await ToSignal(GetTree().CreateTimer(0.12), SceneTreeTimer.SignalName.Timeout);
        if (generation != _previewGeneration || !IsInsideTree()) return;
        await ShowFigure(_stage, merchant, () => generation == _previewGeneration);
    }

    /// <summary>What they deal in, biggest first: "Armor 30 · Weapons 12 · Rings 2", then their services ("Reinforce +15").</summary>
    void FillKinds(Merchant merchant)
    {
        var parts = merchant.Stock.SelectMany(MerchantFilter.GroupsOf).GroupBy(g => g).OrderByDescending(g => g.Count()).ThenBy(g => g.Key)
            .Take(4).Select(g => $"{MerchantFilter.Title(g.Key)} {g.Count()}").ToList();
        // Soul trades already read as the wares "Boss soul trades".
        parts.AddRange(merchant.Services.Where(s => s.Kind != ServiceKind.Souls || !merchant.Stock.Any(l => l.Trade)).DistinctBy(s => s.Kind).Take(3)
            .Select(s => s.Max.StartsWith('+') ? $"{MerchantFilter.Title(s.Kind)} {s.Max}" : MerchantFilter.Title(s.Kind)));
        _showKinds.Text = string.Join("  ·  ", parts);
        _showKinds.Visible = parts.Count > 0;
    }

    void ShowStatus(Merchant merchant)
    {
        var felled = Felled;
        int locked = merchant.Stock.Count(l => !Open(l, felled));
        bool waits = merchant.Stock.Any(l => l.Bosses.Count > 0);
        _showStatus.Text = merchant.Stock.Count == 0 ? ""
            : !waits ? "Nothing here waits on a lord"
            : locked == 0 ? "Every lord-bound ware unlocked" : locked == 1 ? "1 ware waits on a lord" : $"{locked} wares wait on a lord";
        _showStatus.Visible = _showStatus.Text.Length > 0;
        _showStatus.AddThemeColorOverride("font_color", waits && locked == 0 ? LauncherTheme.Accent : LauncherTheme.TextDim);
    }

    void FillQuickStats(Merchant merchant)
    {
        _quickStats.QueueFreeChildren();
        var tiers = merchant.Tiers().ToList();
        var stats = new List<(string, string)>();
        if (merchant.Stock.Count > 0) stats.Add(("WARES", merchant.Stock.Count.ToString()));
        int unlocks = tiers.Count(t => t.Title.Length > 0 && !t.Lines.Any(l => l.Trade));
        if (unlocks > 0) stats.Add(("UNLOCKS", unlocks.ToString()));
        var prices = merchant.Stock.Where(l => !l.Trade && l.Price > 0).Select(l => l.Price).ToList();
        if (prices.Count > 0) stats.Add(("PRICES", prices.Min() == prices.Max() ? $"{prices.Min():N0}" : $"{prices.Min():N0} – {prices.Max():N0}"));
        foreach (var (label, value) in stats)
        {
            var cell = Ui.VBox(0);
            cell.MouseFilter = MouseFilterEnum.Ignore;
            cell.AddChild(Ui.Label(label, "Caption"));
            var v = Ui.Label(value, "ValueLabel");
            v.AddThemeColorOverride("font_color", LauncherTheme.Bone);
            cell.AddChild(v);
            _quickStats.AddChild(cell);
        }
    }

    /// <summary>The first few wares as icons, from the start's stock first: what this merchant is about at a glance.</summary>
    void FillGlimpse(Merchant merchant)
    {
        _glimpse.QueueFreeChildren();
        _glimpseTitle.Visible = _glimpse.Visible = merchant.Stock.Count > 0;
        _openShop.Text = merchant.Stock.Count > 0 ? "BROWSE THE SHOP" : "SEE THEIR SERVICES";
        foreach (var line in merchant.Stock.OrderBy(l => l.Trade || l.Unlock.Length > 0 ? 1 : 0).DistinctBy(l => (l.Category, l.Item)).Take(9))
        {
            var frame = new PanelContainer { CustomMinimumSize = new Vector2(52, 52), MouseFilter = MouseFilterEnum.Ignore };
            frame.AddThemeStyleboxOverride("panel", LauncherTheme.Box(new Color(0, 0, 0, 0.45f), LauncherTheme.Border, 1, 3, 3));
            var icon = new TextureRect
            {
                ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
                CustomMinimumSize = new Vector2(44, 44), MouseFilter = MouseFilterEnum.Ignore,
            };
            frame.AddChild(icon);
            _glimpse.AddChild(frame);
            Icon(merchant.Game, line.Category, line.Item, icon);
        }
    }

    static void Icon(Game game, ItemCategory category, int id, TextureRect target)
    {
        InventoryData.Icon(game, new InventoryItem(category, id, 1), tex =>
        {
            if (!IsInstanceValid(target)) return;
            target.Texture = tex;
        });
    }

    // ---- The figure ---------------------------------------------------------------------------------------------

    /// <summary>
    /// The merchant's model row: a data/codex/models.tsv title, or "chr cXXXX" / "human &lt;id&gt;" from merchants.tsv.
    /// Always posed idle; null when the game has no figure of their own.
    /// </summary>
    static CodexModelEntry? ModelOf(Merchant m)
    {
        if (m.Model.Length == 0) return null;
        if (m.Model.StartsWith("chr ")) return new CodexModelEntry(m.Game, m.Name, m.Model[4..].Trim(), CodexPose.Idle, null, "");
        if (m.Model.StartsWith("human ") && int.TryParse(m.Model[6..].Trim(), out int init)) return new CodexModelEntry(m.Game, m.Name, null, CodexPose.Idle, init, "");
        return CodexModelAssets.Models.Find(m.Model, m.Game);
    }

    /// <summary>Loads a merchant's figure onto a stage, standing idle: a creature from its chr, or a human in their own gear.</summary>
    static async Task ShowFigure(CharacterView stage, Merchant merchant, Func<bool> current)
    {
        var row = ModelOf(merchant);
        if (row == null)
        {
            stage.ShowMannequin($"{merchant.Name} has no figure of their own in the game's files.");
            return;
        }
        stage.ShowPending();
        CodexModelSource source = row.Chr != null ? new CodexModelSource.Creature(merchant.Game, merchant.Name, row) : new CodexModelSource.Human(merchant.Game, merchant.Name, row);
        object? model = null;
        try { model = await CodexModelAssets.LoadAsync(source); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { GD.PushWarning($"Merchant model for {merchant.Name}: {ex.Message}"); }
        if (!current() || !stage.IsInsideTree()) return;
        switch (model)
        {
            case BossModel creature:
                float span = Math.Max(creature.Size.X, creature.Size.Z);
                string size = creature.Size.Y >= span * 0.5f ? $"{creature.Size.Y:0.#} m tall" : $"{span:0.#} m long";
                // A showcase pulls in to fill the stage; framed a size up, a raised hand or a kneeling skirt stays inside it.
                stage.ShowItem(creature.Part, size, CodexModelAssets.ViewYaw(row), Largest(creature.Part) * 1.14f);
                break;
            case AssembledCharacter { Parts.Count: > 0 } figure:
                stage.ShowFigures(figure, $"{merchant.Name}, in their own gear");
                break;
            default:
                stage.ShowMannequin("No model in this game's files.");
                break;
        }
    }

    /// <summary>The longest side of a part as loaded (in the stage's units: a creature comes scaled to fit a person's stage).</summary>
    static float Largest(PartModel part)
    {
        Span<float> lo = [float.MaxValue, float.MaxValue, float.MaxValue], hi = [float.MinValue, float.MinValue, float.MinValue];
        foreach (var m in part.Meshes)
            for (int i = 0; i + 2 < m.Positions.Length; i += 3)
                for (int k = 0; k < 3; k++) { lo[k] = Math.Min(lo[k], m.Positions[i + k]); hi[k] = Math.Max(hi[k], m.Positions[i + k]); }
        return lo[0] > hi[0] ? 0 : Math.Max(hi[0] - lo[0], Math.Max(hi[1] - lo[1], hi[2] - lo[2]));
    }

    // ---- Merchant page ------------------------------------------------------------------------------------------

    Control BuildDetail()
    {
        _detail = new Control { Visible = false, MouseFilter = MouseFilterEnum.Stop };
        _detail.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        var shade = new ColorRect { Color = new Color(0.03f, 0.025f, 0.02f, 0.97f), MouseFilter = MouseFilterEnum.Ignore };
        shade.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _detail.AddChild(shade);

        var body = Ui.HBox(48);
        var margin = Ui.Margin(body, 72, 26, 72, 24);
        margin.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _detail.AddChild(margin);

        // Left: the merchant, large.
        var left = Ui.VBox(8);
        left.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        left.SizeFlagsStretchRatio = 0.9f;
        var nav = Ui.HBox(14);
        var back = new Button { Text = "‹  ALL MERCHANTS", ThemeTypeVariation = "NavButton", MouseDefaultCursorShape = CursorShape.PointingHand };
        back.Pressed += CloseDetail;
        nav.AddChild(Glyph(PadButton.B));
        nav.AddChild(back);
        nav.AddChild(Ui.Spacer());
        var prev = new Button { Text = "‹ PREVIOUS", ThemeTypeVariation = "NavButton", MouseDefaultCursorShape = CursorShape.PointingHand };
        prev.Pressed += () => StepDetail(-1);
        var next = new Button { Text = "NEXT ›", ThemeTypeVariation = "NavButton", MouseDefaultCursorShape = CursorShape.PointingHand };
        next.Pressed += () => StepDetail(1);
        nav.AddChild(Glyph(PadButton.LB));
        nav.AddChild(prev);
        nav.AddChild(next);
        nav.AddChild(Glyph(PadButton.RB));
        left.AddChild(nav);
        _detailStage = new CharacterView { SizeFlagsVertical = SizeFlags.ExpandFill, Showcase = true };
        left.AddChild(_detailStage);
        body.AddChild(left);

        // Right: who they are, then the shop.
        var right = Ui.VBox(6);
        right.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _detailWhere = Ui.Label("", "Caption");
        right.AddChild(_detailWhere);
        _detailName = Ui.Label("", "HeaderLarge");
        _detailName.AddThemeFontSizeOverride("font_size", 40);
        _detailName.AddThemeColorOverride("font_color", LauncherTheme.Bone);
        _detailName.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        right.AddChild(_detailName);
        _detailStatus = Ui.Label("", "Caption");
        right.AddChild(_detailStatus);
        _detailNote = Ui.Label("", "ItalicLabel");
        _detailNote.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _detailNote.AddThemeColorOverride("font_color", new Color(LauncherTheme.Text, 0.82f));
        right.AddChild(_detailNote);
        var rule = Ui.Rule(0, jewel: true);
        rule.SizeFlagsHorizontal = SizeFlags.ExpandFill;  // as wide as the column, so a small window does not push the prices off screen
        right.AddChild(rule);
        _shopScroll = new ScrollContainer { SizeFlagsVertical = SizeFlags.ExpandFill, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, FollowFocus = true };
        _shop = Ui.VBox(4);
        _shop.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        var shopMargin = Ui.Margin(_shop, 0, 0, 14, 12);
        shopMargin.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _shopScroll.AddChild(shopMargin);
        right.AddChild(_shopScroll);
        body.AddChild(right);
        return _detail;
    }

    void OpenDetail(Merchant merchant)
    {
        _detailMerchant = merchant;
        int generation = ++_detailGeneration;
        _detailWhere.Text = merchant.Where.ToUpperInvariant();
        _detailName.Text = merchant.Name;
        _detailNote.Text = merchant.Note;
        _detailNote.Visible = merchant.Note.Length > 0;
        var felled = Felled;
        int locked = merchant.Stock.Count(l => !Open(l, felled));
        _detailStatus.Text = string.Join("  ·  ", new[]
        {
            merchant.Stock.Count > 0 ? Count(merchant.Stock.Count, "WARE") : "",
            merchant.Services.Count > 0 ? Count(merchant.Services.Count, "SERVICE") : "",
            merchant.Stock.Any(l => l.Trade) ? Count(merchant.Stock.Count(l => l.Trade), "SOUL TRADE") : "",
            locked > 0 ? $"{locked} WAIT ON A LORD" : "",
        }.Where(s => s.Length > 0));
        _detailStatus.AddThemeColorOverride("font_color", LauncherTheme.TextDim);
        FillShop(merchant);
        _shopScroll.ScrollVertical = 0;
        bool closing = _detailFade is { } running && running.IsRunning() && _closing;
        if (closing) _detailFade!.Kill();
        if (!_detail.Visible || closing)
        {
            _detail.Visible = true;
            if (!closing) _detail.Modulate = new Color(1, 1, 1, 0);
            _closing = false;
            var t = _detailFade = CreateTween();
            t.TweenProperty(_detail, "modulate:a", 1f, 0.25f).SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.Out);
            t.TweenCallback(Callable.From(() => { if (_detail.Visible) _main.Visible = false; }));
        }
        // The pad lands in the shop, on its first ware.
        Callable.From(() => { if (_detail.Visible && IsInstanceValid(_firstShopRow) && _firstShopRow!.IsVisibleInTree()) _firstShopRow.GrabFocus(); }).CallDeferred();
        // And the shop opens at its top, once the new rows are laid out.
        // (Rows still settling their size can scroll it on their own, so it is set again until the shop has laid out.)
        foreach (double at in new[] { 0.05, 0.4, 1.2 })
            GetTree().CreateTimer(at).Timeout += () =>
            {
                if (generation != _detailGeneration || !IsInstanceValid(_shopScroll)) return;
                var focus = GetViewport().GuiGetFocusOwner();
                if (focus == null || focus == _firstShopRow || !_shop.IsAncestorOf(focus)) _shopScroll.ScrollVertical = 0;
            };
        _ = ShowFigure(_detailStage, merchant, () => generation == _detailGeneration);
    }

    void CloseDetail()
    {
        if (_detail == null || !_detail.Visible) return;
        _detailGeneration++;
        _main.Visible = true;
        _detailFade?.Kill();
        _closing = true;
        var t = _detailFade = CreateTween();
        t.TweenProperty(_detail, "modulate:a", 0f, 0.18f);
        t.TweenCallback(Callable.From(() => { _detail.Visible = false; _closing = false; }));
        if (_detailMerchant != null && _rows.TryGetValue(_detailMerchant.Id, out var row)) row.GrabFocus();
    }

    void StepDetail(int delta)
    {
        if (_detailMerchant == null) return;
        // Through the merchants the filter leaves, as the list shows them.
        var list = Shown();
        if (list.All(m => m.Id != _detailMerchant.Id)) list = List.ToList();
        int i = list.FindIndex(m => m.Id == _detailMerchant.Id);
        if (i < 0 || list.Count == 0) return;
        OpenDetail(list[(i + delta + list.Count) % list.Count]);
    }

    /// <summary>The whole shop, tier by tier: a heading per tier (with its lock state), then one line per ware.</summary>
    void FillShop(Merchant merchant)
    {
        bool hadFocus = _shop.GetViewport()?.GuiGetFocusOwner() is { } owner && _shop.IsAncestorOf(owner);
        _shop.QueueFreeChildren();
        _firstShopRow = null;
        var felled = Felled;
        var bossNames = BossList.For(merchant.Game).ToDictionary(b => b.Id, b => b.Name);
        bool first = true;
        if (merchant.Services.Count > 0)
        {
            var head = Ui.HBox(12);
            var label = Ui.Label("SERVICES", "Caption");
            label.AddThemeColorOverride("font_color", LauncherTheme.Accent);
            label.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            head.AddChild(label);
            _shop.AddChild(Ui.Margin(head, 0, 4, 0, 2));
            first = false;
            _shop.AddChild(new ColorRect { Color = new Color(LauncherTheme.Accent, 0.22f), CustomMinimumSize = new Vector2(0, 1), MouseFilter = MouseFilterEnum.Ignore });
            var bag = _roster.Of(merchant.Game)?.Character.Inventory
                .Where(i => i.Category is not (ItemCategory.Weapon or ItemCategory.Armor or ItemCategory.Ring or ItemCategory.Ammo))
                .Select(i => i.Id).ToHashSet() ?? [];
            foreach (var service in merchant.Services)
            {
                var row = ServiceRow(merchant, service, felled, bag, bossNames);
                _firstShopRow ??= row;
                _shop.AddChild(row);
            }
        }
        foreach (var (title, lines) in merchant.Tiers())
        {
            bool trades = lines.Any(l => l.Trade);
            var bosses = lines.SelectMany(l => l.Bosses).Distinct().ToList();
            bool open = bosses.All(felled.Contains);
            var head = Ui.HBox(12);
            var label = Ui.Label(title.Length == 0 ? "ON THE SHELF FROM THE START" : title.ToUpperInvariant(), "Caption");
            label.AddThemeColorOverride("font_color", LauncherTheme.Accent);
            label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            label.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            head.AddChild(label);
            // Lock state, where the save can tell: the lords this tier waits on.
            if (bosses.Count > 0 && !trades)
            {
                var state = Ui.Label(open ? "UNLOCKED" : "LOCKED", "Caption", HorizontalAlignment.Right);
                state.AddThemeColorOverride("font_color", open ? LauncherTheme.Accent : LauncherTheme.Danger);
                state.SizeFlagsVertical = SizeFlags.ShrinkBegin;
                head.AddChild(state);
            }
            _shop.AddChild(Ui.Margin(head, 0, first ? 4 : 18, 0, 2));
            first = false;
            if (trades)
            {
                var hint = Ui.Label(merchant.Id == "ludleth"
                    ? "Bring a lord's soul and Ludleth makes it into one of these, once he has the Transposing Kiln."
                    : "Each costs the boss soul shown, and souls.", "DimLabel");
                hint.AutowrapMode = TextServer.AutowrapMode.WordSmart;
                hint.AddThemeFontSizeOverride("font_size", 14);
                _shop.AddChild(hint);
            }
            var rule = new ColorRect { Color = new Color(LauncherTheme.Accent, 0.22f), CustomMinimumSize = new Vector2(0, 1), MouseFilter = MouseFilterEnum.Ignore };
            _shop.AddChild(rule);
            foreach (var line in lines)
            {
                var row = ShopRow(merchant, line, Open(line, felled), bossNames);
                _firstShopRow ??= row;
                _shop.AddChild(row);
            }
        }
        if (hadFocus && _firstShopRow != null) Callable.From(() => { if (IsInstanceValid(_firstShopRow)) _firstShopRow!.GrabFocus(); }).CallDeferred();
    }

    /// <summary>
    /// One service: its limit in a framed seal ("+15", or a diamond), name over what it does and what it costs, and on
    /// the right whether it is open: LOCKED while a lord stands in its way, IN YOUR BAG when the save carries the ember
    /// or coal it waits on (one already handed over leaves no trace in the save, so that stays a plain label).
    /// </summary>
    Control ServiceRow(Merchant merchant, NpcService service, HashSet<string> felled, HashSet<int> bag, Dictionary<string, string> bossNames)
    {
        var row = new Button { SizeFlagsHorizontal = SizeFlags.ExpandFill, FocusMode = FocusModeEnum.All, MouseDefaultCursorShape = CursorShape.Arrow };
        Focusable(row);

        var hbox = Ui.HBox(14);
        hbox.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        hbox.OffsetLeft = 6;
        hbox.OffsetRight = -6;
        hbox.OffsetTop = 8;
        hbox.OffsetBottom = -8;
        hbox.MouseFilter = MouseFilterEnum.Ignore;
        row.AddChild(hbox);

        // The seal: the level it reaches, or a diamond.
        var seal = new PanelContainer { CustomMinimumSize = new Vector2(52, 52), SizeFlagsVertical = SizeFlags.ShrinkBegin };
        seal.AddThemeStyleboxOverride("panel", LauncherTheme.Box(new Color(0.2f, 0.15f, 0.08f, 0.35f), new Color(LauncherTheme.Accent, 0.55f), 1, 3, 0));
        if (service.Max.StartsWith('+'))
        {
            var max = Ui.Label(service.Max, "ValueLabel", HorizontalAlignment.Center);
            max.AddThemeFontOverride("font", LauncherTheme.Display);
            max.AddThemeFontSizeOverride("font_size", 19);
            max.AddThemeColorOverride("font_color", LauncherTheme.Accent);
            max.VerticalAlignment = VerticalAlignment.Center;
            seal.AddChild(max);
        }
        else seal.AddChild(new TextureRect { Texture = LauncherTheme.Diamond(12, LauncherTheme.Accent), StretchMode = TextureRect.StretchModeEnum.KeepCentered });
        hbox.AddChild(seal);

        var text = Ui.VBox(2);
        text.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        text.CustomMinimumSize = new Vector2(120, 0);
        var name = Ui.Label(service.Max.Length > 0 && !service.Max.StartsWith('+') ? $"{service.Name}  ·  {service.Max}" : service.Name, "ValueLabel");
        name.AddThemeFontSizeOverride("font_size", 18);
        name.AddThemeColorOverride("font_color", LauncherTheme.Bone);
        text.AddChild(name);
        var options = Ui.Label(service.Options, "DimLabel");
        options.AddThemeFontSizeOverride("font_size", 14);
        options.AddThemeColorOverride("font_color", new Color(LauncherTheme.Text, 0.82f));
        options.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        text.AddChild(options);
        var cost = Ui.Label(service.Cost.ToUpperInvariant(), "Caption");
        cost.AddThemeFontSizeOverride("font_size", 10);
        cost.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        text.AddChild(cost);
        hbox.AddChild(text);

        // State: locked by a lord, an ember in the bag, or the plain unlock line.
        var state = Ui.VBox(2);
        state.CustomMinimumSize = new Vector2(190, 0);
        state.SizeFlagsVertical = SizeFlags.ShrinkBegin;
        var missing = service.Bosses.Where(b => !felled.Contains(b)).ToList();
        var carried = service.Needs.Where(bag.Contains).ToList();
        string tag = missing.Count > 0 ? "LOCKED" : carried.Count > 0 ? "IN YOUR BAG" : service.Unlock.Length > 0 || service.Needs.Count > 0 ? "" : "AVAILABLE";
        if (tag.Length > 0)
        {
            var tagLabel = Ui.Label(tag, "Caption", HorizontalAlignment.Right);
            tagLabel.AddThemeColorOverride("font_color", missing.Count > 0 ? LauncherTheme.Danger : LauncherTheme.Accent);
            state.AddChild(tagLabel);
        }
        string detail = missing.Count > 0 ? $"Fell {string.Join(", ", missing.Select(b => bossNames.GetValueOrDefault(b, b)))} first"
            : carried.Count > 0 ? $"Bring the {string.Join(", ", carried.Select(id => NameOf(merchant.Game, ItemCategory.Goods, id) ?? "ember"))} to them"
            : service.Unlock;
        if (detail.Length > 0)
        {
            var d = Ui.Label(detail, "ItalicLabel", HorizontalAlignment.Right);
            d.AddThemeFontSizeOverride("font_size", 14);
            d.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            d.AddThemeColorOverride("font_color", missing.Count > 0 ? new Color(LauncherTheme.Danger, 0.85f) : new Color(LauncherTheme.TextDim, 0.95f));
            state.AddChild(d);
        }
        hbox.AddChild(state);
        foreach (var child in hbox.GetChildren().OfType<Control>()) child.MouseFilter = MouseFilterEnum.Ignore;
        if (missing.Count > 0) hbox.Modulate = new Color(1, 1, 1, 0.6f);
        // The button is no container: its height follows the wrapped text inside.
        void Fit() => row.CustomMinimumSize = new Vector2(0, hbox.GetCombinedMinimumSize().Y + 16);
        hbox.MinimumSizeChanged += Fit;
        row.Ready += Fit;
        return row;
    }

    /// <summary>One ware: icon, name over its kind and stock, the price on the right (souls, or the soul it costs).</summary>
    Control ShopRow(Merchant merchant, ShopLine line, bool open, Dictionary<string, string> bossNames)
    {
        var row = new Button
        {
            CustomMinimumSize = new Vector2(0, 62), SizeFlagsHorizontal = SizeFlags.ExpandFill, FocusMode = FocusModeEnum.All,
            MouseDefaultCursorShape = CursorShape.Arrow,
        };
        Focusable(row);

        var hbox = Ui.HBox(14);
        hbox.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        hbox.OffsetLeft = 6;
        hbox.OffsetRight = -6;
        hbox.MouseFilter = MouseFilterEnum.Ignore;
        row.AddChild(hbox);

        var frame = new PanelContainer { CustomMinimumSize = new Vector2(52, 52), SizeFlagsVertical = SizeFlags.ShrinkCenter };
        frame.AddThemeStyleboxOverride("panel", LauncherTheme.Box(new Color(0, 0, 0, 0.4f), LauncherTheme.Border, 1, 3, 3));
        var icon = new TextureRect { ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered, CustomMinimumSize = new Vector2(44, 44) };
        frame.AddChild(icon);
        hbox.AddChild(frame);
        Icon(merchant.Game, line.Category, line.Item, icon);

        var text = Ui.VBox(0);
        text.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        text.CustomMinimumSize = new Vector2(120, 0);
        text.Alignment = BoxContainer.AlignmentMode.Center;
        string name = NameOf(merchant.Game, line.Category, line.Item) ?? "…";
        var nameLabel = Ui.Label(name, "ValueLabel");
        nameLabel.AddThemeFontSizeOverride("font_size", 18);
        nameLabel.AddThemeColorOverride("font_color", LauncherTheme.Bone);
        nameLabel.ClipText = true;
        nameLabel.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        text.AddChild(nameLabel);
        string kind = InventoryData.Details(merchant.Game, new InventoryItem(line.Category, line.Item, 1))?.Kind is { Length: > 0 } k ? k : Kind(line.Category);
        if (MerchantFilter.IsSpell(line.Kind)) kind = line.Kind switch { WareKind.Miracle => "Miracle", WareKind.Pyromancy => "Pyromancy", WareKind.Hex => "Hex", _ => "Sorcery" };
        string stock = line.Unlimited ? "Unlimited" : line.Stock == 1 ? "Only one" : $"{line.Stock} in stock";
        var sub = Ui.Label($"{kind.ToUpperInvariant()}  ·  {stock.ToUpperInvariant()}", "Caption");
        sub.ClipText = true;
        sub.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        sub.AddThemeFontSizeOverride("font_size", 10);
        text.AddChild(sub);
        // A ware waiting on a lord the character has not felled says who.
        if (!open && line.Bosses.Count > 0)
        {
            var who = string.Join(", ", line.Bosses.Where(b => bossNames.ContainsKey(b)).Select(b => bossNames[b]));
            var wait = Ui.Label(line.Trade ? $"Fell {who} first" : $"Waits on {who}", "Caption");
            wait.ClipText = true;
            wait.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
            wait.AddThemeFontSizeOverride("font_size", 10);
            wait.AddThemeColorOverride("font_color", new Color(LauncherTheme.Danger, 0.85f));
            text.AddChild(wait);
        }
        hbox.AddChild(text);

        // Price: right-aligned in a fixed column, so every row's numbers line up.
        var price = Ui.VBox(0);
        price.CustomMinimumSize = new Vector2(line.Trade ? 300 : 120, 0);
        price.Alignment = BoxContainer.AlignmentMode.Center;
        if (line.Trade && line.CostItem is int soul)
        {
            var cost = Ui.HBox(8);
            cost.Alignment = BoxContainer.AlignmentMode.End;
            var soulIcon = new TextureRect { ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered, CustomMinimumSize = new Vector2(26, 26) };
            Icon(merchant.Game, ItemCategory.Goods, soul, soulIcon);
            var soulName = Ui.Label(NameOf(merchant.Game, ItemCategory.Goods, soul) ?? "A boss soul", "ValueLabel", HorizontalAlignment.Right);
            soulName.AddThemeFontSizeOverride("font_size", 14);
            soulName.AddThemeColorOverride("font_color", LauncherTheme.Accent);
            soulName.ClipText = true;
            soulName.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
            soulName.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            cost.AddChild(soulName);
            cost.AddChild(soulIcon);  // beside the name, at the column's right edge
            price.AddChild(cost);
            var souls = Ui.Label(line.Price > 0 ? $"+ {line.Price:N0} SOULS" : "NO SOULS", "Caption", HorizontalAlignment.Right);
            souls.AddThemeFontSizeOverride("font_size", 10);
            price.AddChild(souls);
        }
        else
        {
            var amount = Ui.Label(line.Price > 0 ? line.Price.ToString("N0") : "Free", "ValueLabel", HorizontalAlignment.Right);
            amount.AddThemeFontOverride("font", LauncherTheme.Display);
            amount.AddThemeFontSizeOverride("font_size", 19);
            amount.AddThemeColorOverride("font_color", LauncherTheme.Bone);
            price.AddChild(amount);
            var unit = Ui.Label(line.Price > 0 ? "SOULS" : "", "Caption", HorizontalAlignment.Right);
            unit.AddThemeFontSizeOverride("font_size", 10);
            price.AddChild(unit);
        }
        hbox.AddChild(price);
        foreach (var child in hbox.GetChildren().OfType<Control>()) child.MouseFilter = MouseFilterEnum.Ignore;
        if (!open) hbox.Modulate = new Color(1, 1, 1, 0.5f);
        return row;
    }
}
