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
/// stock and what is still locked for this character (lords not yet felled). Stock, prices and unlocks come from
/// <see cref="Merchants"/> (the games' ShopLineupParam); item names and icons from the player's own games.
/// </summary>
public partial class MerchantsPage : Control
{
    enum Filter { All, Arms, Magic, Trades }

    readonly Roster _roster;
    readonly LauncherSettings _settings;
    Game _game;
    Filter _filter = Filter.All;
    readonly Dictionary<Game, Button> _tabs = new();
    Label _tally = null!, _wares = null!, _who = null!;
    VBoxContainer _ledger = null!;
    readonly Dictionary<string, Button> _rows = new();

    // Showcase (right half).
    CharacterView _stage = null!;
    Label _showWhere = null!, _showName = null!, _showStatus = null!, _showNote = null!;
    HBoxContainer _quickStats = null!, _glimpse = null!;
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

        var chips = Ui.HBox(6);
        var chipGroup = new ButtonGroup();
        foreach (var (f, label) in new[] { (Filter.All, "ALL"), (Filter.Arms, "ARMS & ARMOR"), (Filter.Magic, "MAGIC"), (Filter.Trades, "SOUL TRADES") })
        {
            var chip = new Button { Text = label, ToggleMode = true, ButtonGroup = chipGroup, ButtonPressed = f == _filter, MouseDefaultCursorShape = CursorShape.PointingHand, FocusMode = FocusModeEnum.None };
            Chip(chip);
            chip.Pressed += () => { _filter = f; Rebuild(); };
            chips.AddChild(chip);
        }
        col.AddChild(chips);

        var scroll = new ScrollContainer { SizeFlagsVertical = SizeFlags.ExpandFill, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, FollowFocus = true };
        _ledger = Ui.VBox(2);
        _ledger.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        scroll.AddChild(_ledger);
        col.AddChild(scroll);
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
        chip.AddThemeStyleboxOverride("normal", LauncherTheme.Box(new Color(0, 0, 0, 0), LauncherTheme.Border, 1, 10, 7));
        chip.AddThemeStyleboxOverride("hover", LauncherTheme.Box(new Color(1, 1, 1, 0.04f), LauncherTheme.AccentDim, 1, 10, 7));
        chip.AddThemeStyleboxOverride("pressed", LauncherTheme.Box(new Color(0.2f, 0.15f, 0.08f, 0.85f), LauncherTheme.Accent, 1, 10, 7));
        chip.AddThemeStyleboxOverride("hover_pressed", LauncherTheme.Box(new Color(0.24f, 0.17f, 0.09f, 0.9f), LauncherTheme.Accent, 1, 10, 7));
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

    static bool Sells(Merchant m, Filter f) => f switch
    {
        Filter.Arms => m.Stock.Any(l => l.Category is ItemCategory.Weapon or ItemCategory.Armor or ItemCategory.Ammo),
        Filter.Magic => m.Stock.Any(l => l.Category == ItemCategory.Spell || l.Category == ItemCategory.Goods && IsSpell(m.Game, l.Item)),
        Filter.Trades => m.Stock.Any(l => l.Trade),
        _ => true,
    };

    /// <summary>DSR and DS3 sell spells as goods: DSR's are ids 3000-5999, DS3's 1,200,000 and up.</summary>
    static bool IsSpell(Game game, int id) => game switch
    {
        Game.Dsr => id is >= 3000 and < 6000,
        Game.Ds3 => id >= 1_200_000,
        _ => false,
    };

    void Rebuild()
    {
        if (_ledger == null) return;
        _ledger.QueueFreeChildren();
        _rows.Clear();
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
            _ledger.AddChild(Ui.Label("No merchants listed (data/npcs).", "DimLabel"));
            return;
        }
        var shown = list.Select((m, i) => (Merchant: m, Number: i + 1)).Where(x => Sells(x.Merchant, _filter)).ToList();
        if (shown.Count == 0) _ledger.AddChild(Ui.Label("No merchant here sells that.", "DimLabel"));
        foreach (var (merchant, number) in shown)
        {
            var row = Row(merchant, number);
            _rows[merchant.Id] = row;
            _ledger.AddChild(row);
        }
        Ui.EnterPage(_ledger, reduceMotion: true);
        Highlight();
        if (_shown == null || _shown.Game != _game || list.All(m => m.Id != _shown.Id)) Preview(list[0]);
        else ShowStatus(_shown);
    }

    /// <summary>One ledger line: number, sigil, name over where you meet them, the count of wares. A button, for mouse, keys and pad.</summary>
    Button Row(Merchant merchant, int number)
    {
        var row = new Button
        {
            CustomMinimumSize = new Vector2(0, 58), SizeFlagsHorizontal = SizeFlags.ExpandFill,
            MouseDefaultCursorShape = CursorShape.PointingHand, FocusMode = FocusModeEnum.All, TooltipText = "",
        };
        var clear = new StyleBoxEmpty();
        row.AddThemeStyleboxOverride("normal", clear);
        row.AddThemeStyleboxOverride("pressed", clear);
        row.AddThemeStyleboxOverride("hover", LauncherTheme.Box(new Color(1, 1, 1, 0.035f), null, 0, 1, 0));
        row.AddThemeStyleboxOverride("focus", LauncherTheme.Box(new Color(0, 0, 0, 0), LauncherTheme.AccentDim, 1, 1, 0));

        var line = Ui.HBox(16);
        line.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        line.OffsetLeft = 14;
        line.OffsetRight = -14;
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
            Texture = LauncherTheme.Diamond(10, trades ? LauncherTheme.Accent : new Color(LauncherTheme.Bone, 0.45f)),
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

        var count = Ui.Label($"{merchant.Stock.Count} WARES", "Caption");
        count.VerticalAlignment = VerticalAlignment.Center;
        count.AddThemeFontSizeOverride("font_size", 10);
        count.AddThemeColorOverride("font_color", new Color(LauncherTheme.TextDim, 0.75f));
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
        var glimpseTitle = Ui.Label("FROM THE SHELVES", "Caption");
        glimpseTitle.AddThemeFontSizeOverride("font_size", 10);
        foot.AddChild(glimpseTitle);
        _glimpse = Ui.HBox(6);
        _glimpse.MouseFilter = MouseFilterEnum.Ignore;
        foot.AddChild(_glimpse);
        var open = new Button { Text = "BROWSE THE SHOP", ThemeTypeVariation = "PrimaryButton", MouseDefaultCursorShape = CursorShape.PointingHand, SizeFlagsHorizontal = SizeFlags.ShrinkBegin };
        open.AddThemeFontSizeOverride("font_size", 15);
        open.Pressed += () => { if (_shown != null) OpenDetail(_shown); };
        foot.AddChild(open);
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
        _showStatus.Text = !waits ? "EVERY WARE ON THE SHELF FROM THE START OR BY THEIR OWN TERMS"
            : locked == 0 ? "ALL LORD-BOUND WARES UNLOCKED" : $"{locked} WARES WAIT ON A LORD";
        _showStatus.AddThemeColorOverride("font_color", waits && locked == 0 ? LauncherTheme.Accent : LauncherTheme.TextDim);
    }

    void FillQuickStats(Merchant merchant)
    {
        _quickStats.QueueFreeChildren();
        var tiers = merchant.Tiers().ToList();
        var stats = new List<(string, string)> { ("WARES", merchant.Stock.Count.ToString()) };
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
                stage.ShowItem(creature.Part, size, CodexModelAssets.ViewYaw(row));
                break;
            case AssembledCharacter { Parts.Count: > 0 } figure:
                stage.ShowFigures(figure, $"{merchant.Name}, in their own gear");
                break;
            default:
                stage.ShowMannequin($"{merchant.Name}'s model was not found in this game's files.");
                break;
        }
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
            $"{merchant.Stock.Count} WARES",
            merchant.Stock.Any(l => l.Trade) ? $"{merchant.Stock.Count(l => l.Trade)} SOUL TRADES" : "",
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
        var list = List;
        int i = list.ToList().FindIndex(m => m.Id == _detailMerchant.Id);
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
        if (IsSpell(merchant.Game, line.Item) && line.Category == ItemCategory.Goods) kind = "Spell";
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
