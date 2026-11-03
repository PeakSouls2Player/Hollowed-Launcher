using DSCollection.Core.Model;
using DSCollection.Launcher.Model;
using DSCollection.Launcher.Model.Models;
using DSCollection.Launcher.Model.Npcs;
using DSCollection.Launcher.UI.Codex;
using DSCollection.Launcher.UI.Inventory;
using DSCollection.Launcher.UI.Render;
using Godot;

namespace DSCollection.Launcher.UI.Shell;

/// <summary>
/// The merchants of each world and everything they sell, built like the Bosses page: a ledger on the left (one row
/// per merchant: name over where you meet them, how many wares), a showcase on the right where the merchant under the
/// pointer (or the focused row) stands idle in 3D with a glimpse of the stock, and on click the merchant's own page: a
/// large figure and the full shop, tier by tier (from the start, boss soul trades, then each unlock), with prices,
/// stock and what is still locked for this character (lords not yet felled), over the NPC's services (reinforcing,
/// infusing, levelling: data/npcs/services.tsv). Above the ledger, filter chips narrow it to who sells a kind of ware or
/// offers a service; any chip may match, and each row shows why it matched. Stock, prices and unlocks come from
/// <see cref="Merchants"/> (the games' ShopLineupParam); item names and icons from the player's own games.
/// </summary>
public partial class MerchantsPage : Control
{
    const float RowHeight = 58;

    /// <summary>The service chips (soul trades share the goods chip "Boss soul trades").</summary>
    static readonly ServiceKind[] ServiceChips =
        [ServiceKind.Reinforce, ServiceKind.Infuse, ServiceKind.Armor, ServiceKind.Repair, ServiceKind.Level, ServiceKind.Estus, ServiceKind.Cleanse];

    readonly Roster _roster;
    readonly LauncherSettings _settings;
    Game _game;
    readonly Dictionary<Game, Button> _tabs = new();
    Label _tally = null!, _wares = null!, _who = null!;
    VBoxContainer _ledger = null!;
    readonly Dictionary<string, Button> _rows = new();
    readonly Dictionary<string, HBoxContainer> _badges = new();
    readonly Dictionary<Button, Tween> _rowTweens = new();

    // Filters: goods and service chips (any may match), locked stock in or out.
    readonly HashSet<GoodsGroup> _goods = [];
    readonly HashSet<ServiceKind> _services = [];
    bool _includeLocked = true;
    readonly Dictionary<GoodsGroup, FilterChip> _goodsChips = new();
    readonly Dictionary<ServiceKind, FilterChip> _serviceChips = new();
    FilterChip _lockedChip = null!;
    Button _clear = null!;
    Label _filterSummary = null!, _goodsCaption = null!, _servicesCaption = null!;
    Control _empty = null!;
    Tween? _emptyFade;
    bool _reduceMotion;

    // Showcase (right half).
    CharacterView _stage = null!;
    Label _showWhere = null!, _showName = null!, _showStatus = null!, _showNote = null!;
    HBoxContainer _quickStats = null!, _glimpse = null!;
    Label _glimpseTitle = null!;
    Button _openShop = null!;
    Merchant? _shown;
    Merchant? _pendingPreview;
    int _previewGeneration;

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
        var body = Ui.HBox(40);
        var margin = Ui.Margin(body, 96, 30, 72, 24);
        margin.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(margin);
        _main = margin;

        body.AddChild(BuildLedger());
        body.AddChild(BuildShowcase());
        AddChild(BuildDetail());

        VisibilityChanged += () =>
        {
            if (IsVisibleInTree() && _pendingPreview is { } pending) { _pendingPreview = null; Preview(pending); }
        };
        _roster.Changed += Rebuild;
        InventoryData.Configure(_settings);
        InventoryData.Loaded += OnItemDataLoaded;
        LoadNames();
        // DSC_NPC_FILTER=rings,spells,reinforce[,locked=0] starts with those chips on (screenshots).
        if (System.Environment.GetEnvironmentVariable("DSC_NPC_FILTER") is { Length: > 0 } preset)
        {
            var f = MerchantFilter.Parse(preset);
            _goods.UnionWith(f.Goods);
            _services.UnionWith(f.Services);
            _includeLocked = f.IncludeLocked;
            _lockedChip.Button.SetPressedNoSignal(_includeLocked);
            _lockedChip.Paint();
            foreach (var (g, chip) in _goodsChips) { chip.Button.SetPressedNoSignal(_goods.Contains(g)); chip.Paint(); }
            foreach (var (k, chip) in _serviceChips) { chip.Button.SetPressedNoSignal(_services.Contains(k)); chip.Paint(); }
        }
        Show(_game);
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
        _roster.Changed -= Rebuild;
        InventoryData.Loaded -= OnItemDataLoaded;
    }

    public override void _UnhandledInput(InputEvent e)
    {
        if (!_detail.Visible || !IsVisibleInTree()) return;
        if (e.IsActionPressed("ui_cancel")) { CloseDetail(); GetViewport().SetInputAsHandled(); }
        else if (e.IsActionPressed("ui_page_down") || e is InputEventKey { Pressed: true, Keycode: Key.Right }) { StepDetail(1); GetViewport().SetInputAsHandled(); }
        else if (e.IsActionPressed("ui_page_up") || e is InputEventKey { Pressed: true, Keycode: Key.Left }) { StepDetail(-1); GetViewport().SetInputAsHandled(); }
    }

    /// <summary>Item kinds and icons arrive with the inventory's catalogs: refresh what is on screen.</summary>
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
        var names = new Dictionary<(Game, ItemCategory, int), string>();
        var any = new Dictionary<(Game, int), string>();
        foreach (var e in data.GameText)
            foreach (int id in e.Ids.Append(e.Id))
            {
                names.TryAdd((e.Game, e.Category, id), e.Name);
                any.TryAdd((e.Game, id), e.Name);
            }
        _names = names;
        _anyNames = any;
        if (!IsInsideTree()) return;
        Rebuild();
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

    // ---- Ledger -------------------------------------------------------------------------------------------------

    Control BuildLedger()
    {
        var col = Ui.VBox(14);
        col.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        col.SizeFlagsStretchRatio = 0.82f;

        var tabs = Ui.HBox(28);
        var group = new ButtonGroup();
        foreach (var style in WorldStyle.All)
        {
            var g = style.Game;
            var b = new Button { Text = style.Title, ThemeTypeVariation = "NavButton", ToggleMode = true, ButtonGroup = group, MouseDefaultCursorShape = CursorShape.PointingHand };
            b.Pressed += () => { Show(g); WorldFocused?.Invoke(g); };
            _tabs[g] = b;
            tabs.AddChild(b);
        }
        col.AddChild(tabs);

        var head = Ui.HBox(24);
        var titles = Ui.VBox(0);
        titles.AddChild(Ui.Label("MERCHANTS", "Caption"));
        _tally = Ui.Label("", "TitleLabel");
        titles.AddChild(_tally);
        head.AddChild(titles);
        head.AddChild(Ui.Spacer());
        var waresBox = Ui.VBox(0);
        waresBox.AddChild(Ui.Label("WARES", "Caption", HorizontalAlignment.Right));
        _wares = Ui.Label("", "TitleLabel", HorizontalAlignment.Right);
        waresBox.AddChild(_wares);
        head.AddChild(waresBox);
        col.AddChild(head);

        var line = new ColorRect { Color = new Color(LauncherTheme.Accent, 0.55f), CustomMinimumSize = new Vector2(0, 2), MouseFilter = MouseFilterEnum.Ignore };
        col.AddChild(line);
        _who = Ui.Label("", "ItalicLabel");
        col.AddChild(_who);

        col.AddChild(BuildFilters());

        // The ledger, with its empty state laid over it when the chips leave no one.
        var area = new Control { SizeFlagsVertical = SizeFlags.ExpandFill, MouseFilter = MouseFilterEnum.Pass };
        var scroll = new ScrollContainer { HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, FollowFocus = true };
        scroll.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _ledger = Ui.VBox(2);
        _ledger.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        scroll.AddChild(_ledger);
        area.AddChild(scroll);
        area.AddChild(BuildEmpty());
        col.AddChild(area);
        return col;
    }

    static void Chip(Button chip)
    {
        chip.AddThemeFontOverride("font", LauncherTheme.DisplayWide);
        chip.AddThemeFontSizeOverride("font_size", 11);
        chip.AddThemeColorOverride("font_color", LauncherTheme.TextDim);
        chip.AddThemeColorOverride("font_hover_color", LauncherTheme.Text);
        chip.AddThemeColorOverride("font_pressed_color", LauncherTheme.Bone);
        chip.AddThemeColorOverride("font_hover_pressed_color", LauncherTheme.Bone);
        chip.AddThemeColorOverride("font_focus_color", LauncherTheme.Bone);
        chip.AddThemeStyleboxOverride("normal", LauncherTheme.Box(new Color(0, 0, 0, 0), LauncherTheme.Border, 1, 10, 7));
        chip.AddThemeStyleboxOverride("hover", LauncherTheme.Box(new Color(1, 1, 1, 0.04f), LauncherTheme.AccentDim, 1, 10, 7));
        chip.AddThemeStyleboxOverride("pressed", LauncherTheme.Box(new Color(0.2f, 0.15f, 0.08f, 0.85f), LauncherTheme.Accent, 1, 10, 7));
        chip.AddThemeStyleboxOverride("hover_pressed", LauncherTheme.Box(new Color(0.24f, 0.17f, 0.09f, 0.9f), LauncherTheme.Accent, 1, 10, 7));
        var focus = LauncherTheme.Box(new Color(0, 0, 0, 0), LauncherTheme.Bone, 1, 10, 7);
        focus.ExpandMarginLeft = focus.ExpandMarginRight = focus.ExpandMarginTop = focus.ExpandMarginBottom = 2;
        chip.AddThemeStyleboxOverride("focus", focus);
    }

    // ---- Filters ------------------------------------------------------------------------------------------------

    /// <summary>
    /// One filter chip: a lit diamond, its name and how many in this world it would show. A toggle button, so mouse,
    /// keys (Enter, Space) and the pad's A all flip it.
    /// </summary>
    sealed class FilterChip
    {
        public Button Button = null!;
        public Label Name = null!, Count = null!;
        public TextureRect Dot = null!;
        public ColorRect Rule = null!;

        public void Paint()
        {
            bool on = Button.ButtonPressed;
            Name.AddThemeColorOverride("font_color", on ? LauncherTheme.Bone : LauncherTheme.Text with { A = 0.78f });
            Count.AddThemeColorOverride("font_color", on ? LauncherTheme.Accent : LauncherTheme.TextDim with { A = 0.8f });
            Dot.Texture = LauncherTheme.Diamond(7, on ? LauncherTheme.Accent : LauncherTheme.TextDim with { A = 0.45f });
        }
    }

    static FilterChip MakeChip(string name, bool on, Action<bool> toggled)
    {
        var chip = new FilterChip();
        var button = chip.Button = new Button
        {
            ToggleMode = true, ButtonPressed = on, FocusMode = FocusModeEnum.All, MouseDefaultCursorShape = CursorShape.PointingHand,
            CustomMinimumSize = new Vector2(0, 30),
        };
        Chip(button);
        var line = Ui.HBox(7);
        line.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        line.OffsetLeft = 11;
        line.OffsetRight = -11;
        line.Alignment = BoxContainer.AlignmentMode.Center;
        line.MouseFilter = MouseFilterEnum.Ignore;
        chip.Dot = new TextureRect { StretchMode = TextureRect.StretchModeEnum.KeepCentered, CustomMinimumSize = new Vector2(8, 0), MouseFilter = MouseFilterEnum.Ignore };
        chip.Name = Ui.Label(name.ToUpperInvariant(), "Caption");
        chip.Name.AddThemeFontOverride("font", LauncherTheme.Display);
        chip.Name.AddThemeFontSizeOverride("font_size", 12);
        chip.Name.VerticalAlignment = VerticalAlignment.Center;
        chip.Count = Ui.Label("", "Caption");
        // The name's face, so the figures stand on the caps' baseline (the serif's old-style figures sank below it).
        chip.Count.AddThemeFontOverride("font", LauncherTheme.Display);
        chip.Count.AddThemeFontSizeOverride("font_size", 12);
        chip.Count.VerticalAlignment = VerticalAlignment.Center;
        // A hairline between the name and its count, so "RINGS 4" never reads as one word.
        var rule = chip.Rule = new ColorRect { Color = new Color(LauncherTheme.Accent, 0.3f), CustomMinimumSize = new Vector2(1, 12), SizeFlagsVertical = SizeFlags.ShrinkCenter };
        foreach (var c in new Control[] { chip.Dot, chip.Name, rule, chip.Count }) { c.MouseFilter = MouseFilterEnum.Ignore; line.AddChild(c); }
        button.AddChild(line);
        // The button is no container: it takes its width from the line inside it.
        void Fit() => button.CustomMinimumSize = new Vector2(line.GetCombinedMinimumSize().X + 22, 30);
        line.MinimumSizeChanged += Fit;
        button.Ready += Fit;
        button.Toggled += pressed => { chip.Paint(); toggled(pressed); };
        chip.Paint();
        return chip;
    }

    /// <summary>"1 SERVICE", "4 SERVICES": a caption count with its noun.</summary>
    static string Count(int n, string noun) => $"{n} {noun}{(n == 1 ? "" : "S")}";

    static Label GroupCaption(string text)
    {
        var label = Ui.Label(text, "Caption");
        label.AddThemeFontSizeOverride("font_size", 10);
        label.AddThemeColorOverride("font_color", new Color(LauncherTheme.Accent, 0.75f));
        label.VerticalAlignment = VerticalAlignment.Center;
        label.CustomMinimumSize = new Vector2(0, 30);
        return label;
    }

    Control BuildFilters()
    {
        var box = Ui.VBox(6);
        // Two rows of chips, each under its own caption in a fixed column: what they sell, what they do.
        HFlowContainer Group(string caption, out Label label)
        {
            var row = Ui.HBox(10);
            label = GroupCaption(caption);
            label.CustomMinimumSize = new Vector2(64, 30);
            label.SizeFlagsVertical = SizeFlags.ShrinkBegin;
            row.AddChild(label);
            var flow = new HFlowContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            flow.AddThemeConstantOverride("h_separation", 6);
            flow.AddThemeConstantOverride("v_separation", 6);
            row.AddChild(flow);
            box.AddChild(row);
            return flow;
        }
        var flow = Group("SELLS", out _goodsCaption);
        foreach (var g in Enum.GetValues<GoodsGroup>())
        {
            var chip = MakeChip(MerchantFilter.Title(g), _goods.Contains(g), on => { if (on) _goods.Add(g); else _goods.Remove(g); ApplyFilter(); });
            _goodsChips[g] = chip;
            flow.AddChild(chip.Button);
        }
        var serves = Group("SERVES", out _servicesCaption);
        foreach (var s in ServiceChips)
        {
            var chip = MakeChip(MerchantFilter.Title(s), _services.Contains(s), on => { if (on) _services.Add(s); else _services.Remove(s); ApplyFilter(); });
            _serviceChips[s] = chip;
            serves.AddChild(chip.Button);
        }

        var foot = Ui.HBox(10);
        _filterSummary = Ui.Label("", "Caption");
        _filterSummary.AddThemeFontSizeOverride("font_size", 10);
        _filterSummary.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _filterSummary.VerticalAlignment = VerticalAlignment.Center;
        _filterSummary.ClipText = true;
        _filterSummary.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        foot.AddChild(_filterSummary);
        _lockedChip = MakeChip("Include locked stock", _includeLocked, on => { _includeLocked = on; ApplyFilter(); });
        _lockedChip.Rule.Visible = false;  // a toggle, not a filter: no count, so it ends at its name
        _lockedChip.Button.TooltipText = "Count wares and services still waiting on a lord this character has not felled (Y on a pad).";
        foot.AddChild(_lockedChip.Button);
        _clear = new Button { Text = "CLEAR", MouseDefaultCursorShape = CursorShape.PointingHand, FocusMode = FocusModeEnum.All, TooltipText = "Clear every filter (X on a pad)" };
        Chip(_clear);
        _clear.CustomMinimumSize = new Vector2(0, 30);
        _clear.Pressed += ClearFilters;
        foot.AddChild(_clear);
        box.AddChild(foot);
        return box;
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
        box.AddChild(Ui.Label("Try another chip, or clear the filters.", "Caption", HorizontalAlignment.Center));
        box.Visible = false;
        _empty = box;
        return box;
    }

    MerchantFilter CurrentFilter => new(_goods.ToHashSet(), _services.ToHashSet(), _includeLocked);

    void ClearFilters()
    {
        _goods.Clear();
        _services.Clear();
        foreach (var chip in _goodsChips.Values.Concat(_serviceChips.Values))
        {
            chip.Button.SetPressedNoSignal(false);
            chip.Paint();
        }
        ApplyFilter();
    }

    void ToggleLocked()
    {
        _lockedChip.Button.ButtonPressed = !_lockedChip.Button.ButtonPressed;  // Toggled paints it and applies
    }

    bool FiltersActive => _goods.Count > 0 || _services.Count > 0;

    /// <summary>The merchants the chips leave, in ledger order.</summary>
    List<Merchant> Shown()
    {
        var filter = CurrentFilter;
        var felled = Felled;
        return List.Where(m => filter.Matches(m, l => Open(l, felled))).ToList();
    }

    /// <summary>
    /// Narrows (or widens) the ledger to what the chips ask for: rows fold away or open up rather than jump, each
    /// surviving row shows why it matched, the chips their counts, and the stage moves to the first match if the
    /// merchant it showed is gone.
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
        foreach (var m in list)
        {
            if (!_rows.TryGetValue(m.Id, out var row)) continue;
            bool match = filter.Matches(m, open);
            FillBadges(m, filter, open);
            if (match) matches.Add(m);
            bool was = row.Visible && row.GetMeta("on", true).AsBool();
            SetRowShown(row, match, motion, match && !was ? appear++ : 0);
        }

        // Chips: how many merchants each would show here; none at all hides it.
        foreach (var (g, chip) in _goodsChips)
        {
            int n = list.Count(m => MerchantFilter.Offers(m, g, open, _includeLocked));
            chip.Count.Text = n.ToString();
            chip.Button.Visible = n > 0 || chip.Button.ButtonPressed;
            chip.Button.TooltipText = g == GoodsGroup.Spells
                ? string.Join("  ·  ", MerchantFilter.Schools(list, open, _includeLocked).Select(x => $"{MerchantFilter.Title(x.School)} {x.Count}")) + $"\n{n} merchants teach spells here"
                : $"{n} merchants here sell {MerchantFilter.Title(g).ToLowerInvariant()}";
        }
        foreach (var (s, chip) in _serviceChips)
        {
            int n = list.Count(m => MerchantFilter.Offers(m, s, open, _includeLocked));
            chip.Count.Text = n.ToString();
            chip.Button.Visible = n > 0 || chip.Button.ButtonPressed;
            chip.Button.TooltipText = string.Join("\n", list.SelectMany(m => m.Services.Where(x => x.Kind == s)
                .Select(x => $"{m.Name}: {x.Name}{(x.Max.Length > 0 ? $" ({x.Max})" : "")}")));
        }
        _servicesCaption.GetParent<Control>().Visible = _serviceChips.Values.Any(c => c.Button.Visible);
        _clear.Disabled = !filter.Active;
        _clear.Modulate = new Color(1, 1, 1, filter.Active ? 1 : 0.35f);
        _clear.FocusMode = filter.Active ? FocusModeEnum.All : FocusModeEnum.None;

        // The line under the chips: what is shown, and the spell schools when spells are asked for.
        if (!filter.Active) _filterSummary.Text = "CHOOSE WHAT YOU ARE LOOKING FOR  ·  ANY CHIP MAY MATCH";
        else
        {
            var asked = filter.Goods.Order().Select(MerchantFilter.Title).Concat(filter.Services.Order().Select(MerchantFilter.Title));
            string text = $"{matches.Count} OF {list.Count}  ·  {string.Join(" OR ", asked).ToUpperInvariant()}";
            if (filter.Goods.Contains(GoodsGroup.Spells))
                text += "  ·  " + string.Join("  ", MerchantFilter.Schools(matches, open, _includeLocked).Select(x => $"{MerchantFilter.Title(x.School).ToUpperInvariant()} {x.Count}"));
            _filterSummary.Text = text;
        }
        _filterSummary.AddThemeColorOverride("font_color", filter.Active ? LauncherTheme.Accent : LauncherTheme.TextDim);

        ShowEmpty(matches.Count == 0 && list.Count > 0, motion);
        if (matches.Count > 0 && (_shown == null || _shown.Game != _game || matches.All(m => m.Id != _shown.Id))) Preview(matches[0]);
        Highlight();
        // Focus on a row that folded away moves to the first match (or to the chips when nothing matches).
        if (GetViewport()?.GuiGetFocusOwner() is Button focused && _rows.ContainsValue(focused) && !focused.GetMeta("on", true).AsBool())
        {
            if (matches.Count > 0 && _rows.TryGetValue(matches[0].Id, out var first)) first.GrabFocus();
            else FirstChip()?.GrabFocus();
        }
    }

    Control? FirstChip() => _goodsChips.Values.Concat(_serviceChips.Values).Select(c => c.Button).FirstOrDefault(b => b.Visible);

    void SetRowShown(Button row, bool on, bool animate, int order)
    {
        if (_rowTweens.Remove(row, out var old) && old.IsValid()) old.Kill();
        row.SetMeta("on", on);
        row.FocusMode = on ? FocusModeEnum.All : FocusModeEnum.None;
        if (!animate)
        {
            row.Visible = on;
            row.CustomMinimumSize = new Vector2(0, on ? RowHeight : 0);
            row.Modulate = Colors.White;
            return;
        }
        if (on && row.Visible && row.CustomMinimumSize.Y >= RowHeight && row.Modulate.A >= 1) return;
        if (!on && !row.Visible) return;
        if (on && !row.Visible)
        {
            row.CustomMinimumSize = new Vector2(0, 0);
            row.Modulate = new Color(1, 1, 1, 0);
            row.Visible = true;
        }
        var t = row.CreateTween().SetParallel();
        double delay = on ? Math.Min(order, 10) * 0.025 : 0;
        t.TweenProperty(row, "custom_minimum_size:y", on ? RowHeight : 0f, on ? 0.26f : 0.22f)
            .SetTrans(Tween.TransitionType.Cubic).SetEase(on ? Tween.EaseType.Out : Tween.EaseType.InOut).SetDelay(delay);
        t.TweenProperty(row, "modulate:a", on ? 1f : 0f, on ? 0.3f : 0.14f).SetDelay(on ? delay + 0.06 : 0);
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

    /// <summary>Small pills on a row saying why it matched: "RINGS 3", "SPELLS 12", "REINFORCE +15".</summary>
    void FillBadges(Merchant merchant, MerchantFilter filter, Func<ShopLine, bool> open)
    {
        if (!_badges.TryGetValue(merchant.Id, out var box)) return;
        box.QueueFreeChildren();
        var reasons = filter.Active ? filter.Reasons(merchant, open).ToList() : [];
        foreach (var (label, count) in reasons.Take(3))
            box.AddChild(Badge(count > 0 ? $"{label} {count}" : label));
        if (reasons.Count > 3) box.AddChild(Badge($"+{reasons.Count - 3}"));
        box.Visible = reasons.Count > 0;
    }

    static Control Badge(string text)
    {
        var pill = new PanelContainer { MouseFilter = MouseFilterEnum.Ignore, SizeFlagsVertical = SizeFlags.ShrinkCenter };
        var box = LauncherTheme.Box(new Color(LauncherTheme.Accent, 0.1f), new Color(LauncherTheme.Accent, 0.45f), 1, 9, 0);
        box.ContentMarginLeft = box.ContentMarginRight = 8;
        box.ContentMarginTop = 2;
        box.ContentMarginBottom = 1;
        pill.AddThemeStyleboxOverride("panel", box);
        var label = Ui.Label(text.ToUpperInvariant(), "Caption");
        label.AddThemeFontOverride("font", LauncherTheme.DisplayWide);
        label.AddThemeFontSizeOverride("font_size", 9);
        label.AddThemeColorOverride("font_color", LauncherTheme.Accent);
        label.MouseFilter = MouseFilterEnum.Ignore;
        pill.AddChild(label);
        return pill;
    }

    /// <summary>Follows the world chosen on Home.</summary>
    public void Show(Game game)
    {
        if (_startMerchant is { } start) game = start.Game;
        if (_game != game) CloseDetail();
        _game = game;
        if (_tabs.TryGetValue(game, out var tab)) tab.SetPressedNoSignal(true);
        Rebuild();
        if (_startMerchant is { } again && !_detail.Visible) Callable.From(() => OpenDetail(again)).CallDeferred();
    }

    IReadOnlyList<Merchant> List => Merchants.For(_game);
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
        var list = List;
        var felled = Felled;
        int wares = list.Sum(m => m.Stock.Count);
        int locked = list.Sum(m => m.Stock.Count(l => !Open(l, felled)));
        _tally.Text = list.Count.ToString();
        _wares.Text = wares.ToString("N0");
        _who.Text = $"{_roster.Home?.Character.Name ?? "Your character"} in {WorldStyle.For(_game).Realm}  ·  "
                    + (locked == 0 ? "every lord-bound ware unlocked" : $"{locked} wares still wait on a lord");

        if (list.Count == 0)
        {
            _ledger.AddChild(Ui.Label("No merchants listed. Reinstall the launcher to restore them.", "DimLabel"));
            return;
        }
        for (int i = 0; i < list.Count; i++)
        {
            var row = Row(list[i], i + 1);
            _rows[list[i].Id] = row;
            _ledger.AddChild(row);
        }
        Ui.EnterPage(_ledger, reduceMotion: true);
        ApplyFilter(animate: false);
        if (_shown != null && _shown.Game == _game && list.Any(m => m.Id == _shown.Id)) ShowStatus(_shown);
        else if (Shown() is { Count: > 0 } shown) Preview(shown[0]);
    }

    /// <summary>One ledger line: number, sigil, name over where you meet them, why it matched, the count of wares. A button, for mouse, keys and pad.</summary>
    Button Row(Merchant merchant, int number)
    {
        var row = new Button
        {
            CustomMinimumSize = new Vector2(0, RowHeight), SizeFlagsHorizontal = SizeFlags.ExpandFill, ClipContents = true,
            MouseDefaultCursorShape = CursorShape.PointingHand, FocusMode = FocusModeEnum.All, TooltipText = "",
        };
        var clear = new StyleBoxEmpty();
        row.AddThemeStyleboxOverride("normal", clear);
        row.AddThemeStyleboxOverride("pressed", clear);
        row.AddThemeStyleboxOverride("hover", LauncherTheme.Box(new Color(1, 1, 1, 0.035f), null, 0, 1, 0));
        row.AddThemeStyleboxOverride("focus", LauncherTheme.Box(new Color(0, 0, 0, 0), LauncherTheme.AccentDim, 1, 1, 0));

        var line = Ui.HBox(16);
        line.SetAnchorsAndOffsetsPreset(LayoutPreset.TopWide);
        line.OffsetLeft = 14;
        line.OffsetRight = -14;
        line.OffsetBottom = RowHeight;  // laid out at full height; a folding row clips it
        line.MouseFilter = MouseFilterEnum.Ignore;
        row.AddChild(line);

        var num = Ui.Label(number.ToString("00"), "Caption");
        num.CustomMinimumSize = new Vector2(26, 0);
        num.VerticalAlignment = VerticalAlignment.Center;
        num.AddThemeColorOverride("font_color", new Color(LauncherTheme.TextDim, 0.7f));
        line.AddChild(num);

        bool trades = merchant.Stock.Any(l => l.Trade);
        var sigil = new TextureRect
        {
            Texture = LauncherTheme.Diamond(10, trades ? LauncherTheme.Accent
                : merchant.Stock.Count == 0 ? new Color(LauncherTheme.Accent, 0.5f) : new Color(LauncherTheme.Bone, 0.45f)),
            StretchMode = TextureRect.StretchModeEnum.KeepCentered, CustomMinimumSize = new Vector2(12, 0),
        };
        line.AddChild(sigil);

        var text = Ui.VBox(0);
        text.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        text.Alignment = BoxContainer.AlignmentMode.Center;
        var name = Ui.Label(merchant.Name, "ValueLabel");
        name.AddThemeFontSizeOverride("font_size", 20);
        name.AddThemeColorOverride("font_color", LauncherTheme.Bone);
        name.ClipText = true;
        name.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        text.AddChild(name);
        var where = Ui.Label(merchant.Where.ToUpperInvariant(), "Caption");
        where.AddThemeFontSizeOverride("font_size", 10);
        where.ClipText = true;
        where.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        text.AddChild(where);
        line.AddChild(text);

        var badges = Ui.HBox(4);
        badges.Visible = false;
        badges.Alignment = BoxContainer.AlignmentMode.End;
        _badges[merchant.Id] = badges;
        line.AddChild(badges);

        var count = Ui.Label(merchant.Stock.Count > 0 ? Count(merchant.Stock.Count, "WARE") : Count(merchant.Services.Count, "SERVICE"), "Caption");
        count.VerticalAlignment = VerticalAlignment.Center;
        count.HorizontalAlignment = HorizontalAlignment.Right;
        count.CustomMinimumSize = new Vector2(74, 0);
        count.AddThemeFontSizeOverride("font_size", 10);
        count.AddThemeColorOverride("font_color", new Color(merchant.Stock.Count > 0 ? LauncherTheme.TextDim : LauncherTheme.Accent, 0.75f));
        line.AddChild(count);
        foreach (var child in line.GetChildren().OfType<Control>()) child.MouseFilter = MouseFilterEnum.Ignore;

        row.MouseEntered += () => Preview(merchant);
        row.FocusEntered += () => Preview(merchant);
        row.Pressed += () => OpenDetail(merchant);
        return row;
    }

    void Highlight()
    {
        foreach (var (id, row) in _rows)
        {
            bool on = _shown?.Id == id;
            row.AddThemeStyleboxOverride("normal", on ? EdgeBox(new Color(0.2f, 0.15f, 0.08f, 0.55f)) : new StyleBoxEmpty());
            row.AddThemeStyleboxOverride("hover", on ? EdgeBox(new Color(0.24f, 0.17f, 0.09f, 0.65f)) : LauncherTheme.Box(new Color(1, 1, 1, 0.035f), null, 0, 1, 0));
        }
    }

    static StyleBoxFlat EdgeBox(Color bg)
    {
        var box = LauncherTheme.Box(bg, LauncherTheme.Accent, 0, 1, 0);
        box.BorderWidthLeft = 2;
        return box;
    }

    // ---- Showcase -----------------------------------------------------------------------------------------------

    Control BuildShowcase()
    {
        var root = new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ExpandFill, MouseFilter = MouseFilterEnum.Pass };
        _stage = new CharacterView { Showcase = true };
        _stage.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        root.AddChild(_stage);

        var title = Ui.VBox(4);
        title.SetAnchorsAndOffsetsPreset(LayoutPreset.TopWide);
        title.OffsetLeft = 8;
        title.OffsetTop = 34;  // under the stage's "drag to turn" hint
        title.MouseFilter = MouseFilterEnum.Ignore;
        _showWhere = Ui.Label("", "Caption");
        title.AddChild(_showWhere);
        _showName = Ui.Label("", "HeaderLarge");
        _showName.AddThemeFontSizeOverride("font_size", 44);
        _showName.AddThemeColorOverride("font_color", LauncherTheme.Bone);
        _showName.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        title.AddChild(_showName);
        _showStatus = Ui.Label("", "Caption");
        title.AddChild(_showStatus);
        _quickStats = Ui.HBox(28);
        _quickStats.MouseFilter = MouseFilterEnum.Ignore;
        title.AddChild(_quickStats);
        _showNote = Ui.Label("", "ItalicLabel");
        _showNote.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _showNote.CustomMinimumSize = new Vector2(460, 0);
        _showNote.SizeFlagsHorizontal = SizeFlags.ShrinkBegin;
        _showNote.AddThemeColorOverride("font_color", new Color(LauncherTheme.Text, 0.8f));
        title.AddChild(Ui.Margin(_showNote, 0, 4, 0, 0));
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
        foot.AddChild(glimpseTitle);
        _glimpse = Ui.HBox(6);
        _glimpse.MouseFilter = MouseFilterEnum.Ignore;
        foot.AddChild(_glimpse);
        var open = _openShop = new Button { Text = "BROWSE THE SHOP", ThemeTypeVariation = "PrimaryButton", MouseDefaultCursorShape = CursorShape.PointingHand, SizeFlagsHorizontal = SizeFlags.ShrinkBegin };
        open.AddThemeFontSizeOverride("font_size", 15);
        open.Pressed += () => { if (_shown != null) OpenDetail(_shown); };
        foot.AddChild(open);
        foot.Resized += () => _stage.StatusLift = foot.Size.Y + 8;   // the stage's caption sits above the shelves and button
        root.AddChild(foot);
        return root;
    }

    /// <summary>Puts a merchant on the showcase stage; a newer hover wins over a figure still loading.</summary>
    async void Preview(Merchant merchant)
    {
        if (_shown?.Id == merchant.Id && _shown.Game == merchant.Game && _pendingPreview == null) return;
        if (!IsVisibleInTree()) { _pendingPreview = merchant; return; }
        _shown = merchant;
        Highlight();
        int generation = ++_previewGeneration;
        _showWhere.Text = merchant.Where.ToUpperInvariant();
        _showName.Text = merchant.Name;
        _showNote.Text = merchant.Note;
        _showNote.Visible = merchant.Note.Length > 0;
        ShowStatus(merchant);
        FillQuickStats(merchant);
        FillGlimpse(merchant);
        await ToSignal(GetTree().CreateTimer(0.12), SceneTreeTimer.SignalName.Timeout);
        if (generation != _previewGeneration || !IsInsideTree()) return;
        await ShowFigure(_stage, merchant, () => generation == _previewGeneration);
    }

    void ShowStatus(Merchant merchant)
    {
        var felled = Felled;
        int locked = merchant.Stock.Count(l => !Open(l, felled));
        bool waits = merchant.Stock.Any(l => l.Bosses.Count > 0);
        _showStatus.Text = merchant.Stock.Count == 0 ? string.Join("  ·  ", merchant.Services.Select(s => s.Name.ToUpperInvariant()))
            : !waits ? "EVERY WARE ON THE SHELF FROM THE START OR BY THEIR OWN TERMS"
            : locked == 0 ? "ALL LORD-BOUND WARES UNLOCKED" : locked == 1 ? "1 WARE WAITS ON A LORD" : $"{locked} WARES WAIT ON A LORD";
        _showStatus.AddThemeColorOverride("font_color", waits && locked == 0 ? LauncherTheme.Accent : LauncherTheme.TextDim);
    }

    void FillQuickStats(Merchant merchant)
    {
        _quickStats.QueueFreeChildren();
        var tiers = merchant.Tiers().ToList();
        var stats = new List<(string, string)>();
        if (merchant.Stock.Count > 0) stats.Add(("WARES", merchant.Stock.Count.ToString()));
        if (merchant.Services.FirstOrDefault(s => s.Kind == ServiceKind.Reinforce && s.Max.StartsWith('+')) is { } smith) stats.Add(("REINFORCES TO", smith.Max));
        if (merchant.Services.Count > 0) stats.Add(("SERVICES", merchant.Services.Count.ToString()));
        int unlocks = tiers.Count(t => t.Title.Length > 0 && !t.Lines.Any(l => l.Trade));
        if (unlocks > 0) stats.Add(("UNLOCKS", unlocks.ToString()));
        int trades = merchant.Stock.Count(l => l.Trade);
        if (trades > 0) stats.Add(("SOUL TRADES", trades.ToString()));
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
        nav.AddChild(back);
        nav.AddChild(Ui.Spacer());
        var prev = new Button { Text = "‹ PREVIOUS", ThemeTypeVariation = "NavButton", MouseDefaultCursorShape = CursorShape.PointingHand };
        prev.Pressed += () => StepDetail(-1);
        var next = new Button { Text = "NEXT ›", ThemeTypeVariation = "NavButton", MouseDefaultCursorShape = CursorShape.PointingHand };
        next.Pressed += () => StepDetail(1);
        nav.AddChild(prev);
        nav.AddChild(next);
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
        right.AddChild(Ui.Rule(560, jewel: true));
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
        // Through the merchants the chips leave, as the ledger shows them.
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
        var clear = new StyleBoxEmpty();
        row.AddThemeStyleboxOverride("normal", clear);
        row.AddThemeStyleboxOverride("pressed", clear);
        row.AddThemeStyleboxOverride("hover", LauncherTheme.Box(new Color(1, 1, 1, 0.03f), null, 0, 1, 0));
        row.AddThemeStyleboxOverride("focus", EdgeBox(new Color(0.2f, 0.15f, 0.08f, 0.45f)));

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
        var clear = new StyleBoxEmpty();
        row.AddThemeStyleboxOverride("normal", clear);
        row.AddThemeStyleboxOverride("pressed", clear);
        row.AddThemeStyleboxOverride("hover", LauncherTheme.Box(new Color(1, 1, 1, 0.03f), null, 0, 1, 0));
        row.AddThemeStyleboxOverride("focus", EdgeBox(new Color(0.2f, 0.15f, 0.08f, 0.45f)));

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
