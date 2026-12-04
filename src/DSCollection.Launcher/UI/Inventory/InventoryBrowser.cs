using DSCollection.Core.Migration;
using DSCollection.Core.Model;
using DSCollection.Launcher.Model;
using DSCollection.Launcher.Model.Inventory;
using DSCollection.Launcher.UI.Render;
using DSCollection.Launcher.UI.Shell;
using DSCollection.Launcher.UI.Shell.Pad;
using Godot;

namespace DSCollection.Launcher.UI.Inventory;

/// <summary>
/// Character &gt; Inventory: everything the character carries in all three worlds, not only what fits a slot. The DS3
/// save holds the one character; DS2's and DSR's saves hold its synced copies, each with its own inventory. Left: the
/// categories with counts. Top: search, which world's inventory, sort. Middle: the items as tiles (icon, +N or count,
/// the world the item comes from, a diamond when equipped, a crimson X when the character's stats in that world fall
/// short). Right: the selected item, its requirements against your stats, and Equip, which puts the item on through the
/// Equipment tab's loadout draft (a DS1 or DS2 entry through the same item held in DS3). Reads the saves, writes none.
/// Pad: the tiles take focus and the d-pad walks the grid; X steps the category, Y opens Equip's slot picker (d-pad
/// chooses, A equips, B cancels), A selects.
/// </summary>
public partial class InventoryBrowser : Control, IPadPage, IPadHints, IPadActions, IPadTabs
{
    const float TileSize = 84, TileGap = 10;
    static readonly Game[] Worlds = [Game.Dsr, Game.Ds2, Game.Ds3];

    readonly Roster _roster;
    readonly LauncherSettings _settings;
    readonly EquipmentRules _rules = new();
    // The play mode's hover note; Classic reads each game's own character (the roster follows the mode) and equips nothing.
    PanelContainer _modeInfo = null!;
    DSCollection.Launcher.Model.Launch.Classic.PlayMode _mode;
    bool Classic => _mode == DSCollection.Launcher.Model.Launch.Classic.PlayMode.Classic;

    /// <summary>Repaints the mode note; the roster's own re-read brings the items.</summary>
    public void SetMode(DSCollection.Launcher.Model.Launch.Classic.PlayMode mode)
    {
        _mode = mode;
        if (_modeInfo == null) return;
        PaintMode();
        Reload();
    }

    void PaintMode()
    {
        ModeStyle.PaintInfo(_modeInfo, _mode, Classic
            ? "Each game's own character and what it carries. Nothing here changes them."
            : "Everything the shared character carries in all three worlds.");
    }
    ItemCatalog? _catalog;
    string? _catalogProblem;

    // State
    readonly Dictionary<Game, GameInventory> _byGame = new();
    OwnedCategory? _category;
    Game? _world;
    OwnedSort _sort = OwnedSort.Name;
    OwnedItem? _selected;
    readonly List<(OwnedItem Item, ItemTile Tile)> _tiles = [];
    int _listVersion;

    // Widgets
    Label _who = null!, _note = null!;
    VBoxContainer _rail = null!;
    readonly Dictionary<string, Button> _railButtons = new();
    readonly Dictionary<string, Control> _railRows = new();
    LineEdit _search = null!;
    WorldSwitch _worldSwitch = null!;
    OptionButton _sortPicker = null!;
    ScrollContainer _scroll = null!;
    GridContainer _grid = null!;
    Label _empty = null!;
    VBoxContainer _detail = null!, _actions = null!;
    Button _usableOnly = null!;
    bool _usableFilter;
    // The Equip slot picker, while open: the slot buttons and the slot each stands for.
    Control? _picker;
    readonly List<(EquipSlot Slot, Button Button)> _pickerSlots = [];

    /// <summary>
    /// The Equipment tab, whose <see cref="InventoryScreen.Draft"/> Equip changes (one loadout, one save path).
    /// Set by the root; without it the card has no Equip.
    /// </summary>
    public InventoryScreen? Loadout { get; set; }

    /// <summary>A wiki link in "Where to get it": the root opens that page in the Codex (meta "page:Title", and the game).</summary>
    public event Action<string, Game>? WikiRequested;

    public InventoryBrowser(Roster roster, LauncherSettings settings)
    {
        _roster = roster;
        _settings = settings;
    }

    public override void _Ready()
    {
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        InventoryData.Configure(_settings);
        BuildLayout();
        PaintMode();
        // DSC_INV_CATEGORY=<OwnedCategory> and DSC_INV_FILTER=ds1|ds2|ds3 open on that category and world (for screenshots).
        if (Enum.TryParse<OwnedCategory>(System.Environment.GetEnvironmentVariable("DSC_INV_CATEGORY"), true, out var startCategory))
            _category = startCategory;
        _world = System.Environment.GetEnvironmentVariable("DSC_INV_FILTER")?.ToLowerInvariant() switch
        {
            "ds1" or "dsr" => Game.Dsr,
            "ds2" => Game.Ds2,
            "ds3" => Game.Ds3,
            _ => null,
        };
        // DSC_INV_SEARCH=<words> opens with that search typed, so the first match is the selected item.
        if (System.Environment.GetEnvironmentVariable("DSC_INV_SEARCH") is { Length: > 0 } startSearch) _search.Text = startSearch;
        _railButtons[RailKey(_category)].SetPressedNoSignal(true);
        _worldSwitch.SelectWorld(_world);
        _roster.Changed += Reload;
        _roster.LiveChanged += Reload;
        InventoryData.Loaded += OnDataLoaded;
        InventoryData.StatusChanged += UpdateNote;
        if (Loadout != null) Loadout.DraftChanged += OnDraftChanged;
        AddChild(new FavoriteKeys { Browser = this });
        // The master catalog and the item standard (categories, where a ported item comes from): read once, off the main thread.
        Task.Run(() =>
        {
            try { return (ItemCatalog.Default, (string?)null); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { return ((ItemCatalog?)null, ex.Message); }
        }).ContinueWith(t => Callable.From(() =>
        {
            (_catalog, _catalogProblem) = t.IsCompletedSuccessfully ? t.Result : (null, t.Exception?.GetBaseException().Message);
            if (_catalog == null) _catalogProblem ??= "Item data is missing from this install. Reinstall the launcher to restore it";
            Reload();
        }).CallDeferred());
        Reload();
    }

    public override void _Notification(int what)
    {
        if (what == NotificationVisibilityChanged && _reloadPending && IsVisibleInTree()) Reload();
        if (what == NotificationDragEnd) EndDrag();
    }

    public override void _ExitTree()
    {
        _roster.Changed -= Reload;
        _roster.LiveChanged -= Reload;
        InventoryData.Loaded -= OnDataLoaded;
        InventoryData.StatusChanged -= UpdateNote;
        if (Loadout != null) Loadout.DraftChanged -= OnDraftChanged;
    }

    void OnDataLoaded()
    {
        RefreshGrid();
    }

    /// <summary>The Equipment tab's loadout changed (here or there): the DS3 diamonds follow it.</summary>
    void OnDraftChanged()
    {
        if (_byGame.Count == 0) return;
        ApplyDraft();
        RefreshGrid();
    }

    /// <summary>DS3 entries are marked equipped from the draft being edited, not the save, so Equip shows at once.</summary>
    void ApplyDraft()
    {
        if (Loadout?.Draft is not { } draft || !_byGame.TryGetValue(Game.Ds3, out var inv)) return;
        var home = _roster.Home?.Character;
        var items = inv.Items.Select(i => InventoryEquip.DraftCopy(draft, home, i) is { } copy ? i with { Equipped = draft.SlotOf(copy) != null } : i).ToList();
        if (_selected is { HeldIn: Game.Ds3 } s) _selected = items.FirstOrDefault(i => i.Order == s.Order) ?? _selected;
        _byGame[Game.Ds3] = inv with { Items = items };
    }

    // ================================================================ layout

    void BuildLayout()
    {
        var page = Ui.VBox(14);
        var margin = Ui.Margin(page, 48, 14, 28, 20);
        margin.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(margin);
        var row = Ui.HBox(24);
        row.SizeFlagsVertical = SizeFlags.ExpandFill;
        page.AddChild(row);
        row.AddChild(BuildRail());
        row.AddChild(BuildCenter());
        row.AddChild(BuildDetail());
        // The play mode as a hover note in the left gutter: whose items these are.
        _modeInfo = ModeStyle.InfoIcon(_mode, "");
        AddChild(_modeInfo);
    }

    Control BuildRail()
    {
        var col = Ui.VBox(4);
        col.CustomMinimumSize = new Vector2(250, 0);
        var title = Ui.Label("Inventory", "TitleLabel");
        title.AddThemeFontSizeOverride("font_size", 38);
        col.AddChild(title);
        _who = Ui.Label("", "ItalicLabel");
        _who.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        col.AddChild(_who);
        col.AddChild(Ui.Margin(BuildBoxSwitch(), 0, 8, 0, 0));
        col.AddChild(Ui.Margin(Ui.Rule(230), 0, 6, 0, 8));
        _rail = Ui.VBox(6);
        var scroll = new ScrollContainer { SizeFlagsVertical = SizeFlags.ExpandFill, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        _rail.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        scroll.AddChild(_rail);
        col.AddChild(scroll);

        var group = new ButtonGroup();
        AddRailButton(group, null);
        foreach (var c in OwnedItems.Rail) AddRailButton(group, c);
        _railButtons[RailKey(null)].SetPressedNoSignal(true);
        return col;
    }

    static string RailKey(OwnedCategory? c) => c?.ToString() ?? "All";

    void AddRailButton(ButtonGroup group, OwnedCategory? category)
    {
        var b = new Button
        {
            ThemeTypeVariation = "NavButton", ToggleMode = true, ButtonGroup = group, Alignment = HorizontalAlignment.Left,
            FocusMode = FocusModeEnum.All, MouseDefaultCursorShape = CursorShape.PointingHand,
        };
        b.AddThemeFontSizeOverride("font_size", 14);
        // Armor pieces sit indented under one heading, as the games group them.
        if (category is OwnedCategory c && OwnedItems.IsArmor(c) && c == OwnedCategory.Head)
            _rail.AddChild(Ui.Margin(Ui.Label("ARMOR", "Caption"), 0, 6, 0, 0));
        b.Pressed += () => SetCategory(category);
        _railButtons[RailKey(category)] = b;
        Control row = category is OwnedCategory a && OwnedItems.IsArmor(a) ? Ui.Margin(b, 14, 0, 0, 0) : b;
        _railRows[RailKey(category)] = row;
        _rail.AddChild(row);
    }

    Control BuildCenter()
    {
        var col = Ui.VBox(10);
        col.SizeFlagsHorizontal = SizeFlags.ExpandFill;

        var top = Ui.HBox(14);
        _search = new LineEdit { PlaceholderText = "Search items", ClearButtonEnabled = true, CustomMinimumSize = new Vector2(150, 0), SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _search.TextChanged += _ => RefreshGrid();
        top.AddChild(_search);

        // The world switch every page shares (LT / RT), short names: the row also holds the search and the sort.
        _worldSwitch = new WorldSwitch("All", compact: true);
        _worldSwitch.WorldChosen += game => { _world = game; RefreshGrid(); };
        _worldSwitch.Select(0);
        top.AddChild(_worldSwitch);

        _usableOnly = new Button
        {
            Text = "USABLE ONLY", ThemeTypeVariation = "NavButton", ToggleMode = true, FocusMode = FocusModeEnum.All,
            TooltipText = "Hide the items your stats fall short of in their world (marked with an X)",
            MouseDefaultCursorShape = CursorShape.PointingHand,
        };
        _usableOnly.AddThemeFontSizeOverride("font_size", 14);
        _usableOnly.Toggled += on => { _usableFilter = on; RefreshGrid(); };
        top.AddChild(_usableOnly);

        _sortPicker = new OptionButton { TooltipText = "Sort" };
        foreach (var s in new[] { "By name", "By type", "By game", "By quantity", "Last picked up" }) _sortPicker.AddItem(s);
        AddTierSorts(_sortPicker);
        _sortPicker.ItemSelected += i => { SetSortIndex((int)i); RefreshGrid(); };
        col.AddChild(top);
        // Show (favorites, a rarity, a tier) and the sort on their own line: beside the search they pushed the card off a 2560 px window.
        var order = Ui.HBox(14);
        order.Alignment = BoxContainer.AlignmentMode.End;
        order.AddChild(BuildShowPicker());
        order.AddChild(_sortPicker);
        col.AddChild(order);

        _note = Ui.Label("", "DimLabel");
        _note.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        col.AddChild(_note);

        _scroll = new ScrollContainer { SizeFlagsVertical = SizeFlags.ExpandFill, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        var inner = Ui.VBox(0);
        inner.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _grid = new GridContainer { Columns = 8 };
        _grid.AddThemeConstantOverride("h_separation", (int)TileGap);
        _grid.AddThemeConstantOverride("v_separation", (int)TileGap);
        inner.AddChild(_grid);
        _empty = Ui.Label("", "ItalicLabel");
        _empty.Visible = false;
        inner.AddChild(Ui.Margin(_empty, 4, 12, 0, 0));
        _scroll.AddChild(inner);
        _scroll.Resized += FitColumns;
        // The bag's grid, and beside it the box's when side by side (InventoryBrowser.Split.cs).
        col.AddChild(BuildPanes());
        return col;
    }

    /// <summary>LT / RT step the world.</summary>
    public void StepTab(int dir) => _worldSwitch.Step(dir);

    Control BuildDetail()
    {
        var card = new PanelContainer { ThemeTypeVariation = "Card", CustomMinimumSize = new Vector2(440, 0) };
        var col = Ui.VBox(10);
        card.AddChild(col);
        var scroll = new ScrollContainer { SizeFlagsVertical = SizeFlags.ExpandFill, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        _detail = Ui.VBox(6);
        _detail.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        scroll.AddChild(_detail);
        col.AddChild(scroll);
        col.AddChild(BuildModelRow());
        _actions = Ui.VBox(8);
        col.AddChild(_actions);
        return card;
    }

    void FitColumns()
    {
        int columns = Math.Max(1, (int)((_scroll.Size.X - 12 + TileGap) / (TileSize + TileGap)));
        if (_grid.Columns != columns) _grid.Columns = columns;
    }

    // ================================================================ data

    bool _reloadPending;

    void Reload()
    {
        // A hidden page reads the saves again when it is next shown: every save read rebuilt the whole grid (145 ms on
        // the main thread at start-up) for a page nobody was looking at.
        if (IsInsideTree() && !IsVisibleInTree()) { _reloadPending = true; return; }
        _reloadPending = false;
        _byGame.Clear();
        foreach (var g in Worlds)
            _byGame[g] = OwnedItems.From(g, _roster.Of(g)?.Character, _roster.ProblemOf(g), _catalog, _rules);
        _rawByGame.Clear();
        foreach (var (g, inv) in _byGame) _rawByGame[g] = inv;
        ApplyBoxToBag();
        ApplyDraft();
        ReloadBox();
        ReloadFavorites();
        var home = _roster.Home?.Character;
        if (Classic)
            _who.Text = string.Join("\n", Worlds.Reverse().Select(g => $"{ModeStyle.Short(g)}: " +
                (_roster.Of(g)?.Character is { } c ? $"{c.Name}  ·  SL {c.SoulLevel}" : _roster.Loaded ? "no character" : "…")));
        else _who.Text = home == null
            ? _roster.Loaded ? "No DS3 character found." : "Reading the saves…"
            : $"{home.Name}  ·  Soul Level {home.SoulLevel}";
        RefreshGrid();
    }

    IEnumerable<OwnedItem> InWorld() => _boxView ? BoxInWorld() :
        _byGame.Values.SelectMany(g => g.Items).Where(i => _world == null || i.HeldIn == _world);

    void RefreshGrid()
    {
        if (_grid == null) return;
        // Counts follow the world and the search, not the category.
        var matching = OwnedItems.Filter(InWorld(), null, null, _search.Text).ToList();
        var counts = OwnedItems.Counts(matching);
        foreach (var (key, button) in _railButtons)
        {
            OwnedCategory? c = key == "All" ? null : Enum.Parse<OwnedCategory>(key);
            int n = c is OwnedCategory cat ? counts.GetValueOrDefault(cat) : matching.Count;
            button.Text = $"{(c is OwnedCategory l ? OwnedItems.Label(l) : "All")}   {n}";
            // Empty categories stay in their place but step back.
            button.Modulate = new Color(1, 1, 1, n > 0 ? 1f : 0.4f);
            // Categories the saves never fill (Other) hide when empty.
            _railRows[key].Visible = c != OwnedCategory.Other || n > 0 || _category == OwnedCategory.Other;
        }
        UpdateNote();

        var focused = GetViewport()?.GuiGetFocusOwner();
        bool hadGridFocus = focused != null && _grid.IsAncestorOf(focused);
        _grid.QueueFreeChildren();
        _tiles.Clear();
        int version = ++_listVersion;
        var items = SortItems(matching.Where(i => (_category == null || i.Category == _category) && (!_usableFilter || Check(i).Met) && PassesShow(i))).ToList();
        var group = new ButtonGroup();
        _empty.Visible = items.Count == 0;
        _empty.Text = EmptyText();
        FitColumns();
        AddTiles(0);

        // The tiles are made a few frames' worth at a time (a full inventory took 80 ms of one frame on the first open):
        // the first rows at once, the rest on the next frames; a newer refresh stops an older one. The selection, as before,
        // once all are there.
        void AddTiles(int from)
        {
            if (version != _listVersion || !IsInstanceValid(_grid)) return;
            var budget = System.Diagnostics.Stopwatch.StartNew();
            double ms = from == 0 ? FirstSliceMs : SliceMs;
            int i = from;
            for (; i < items.Count && (i == from || budget.Elapsed.TotalMilliseconds < ms); i++)
            {
                var tile = MakeTile(items[i], group, () => version == _listVersion, BoxSide.Bag);
                _grid.AddChild(tile);
                _tiles.Add((items[i], tile));
            }
            if (i < items.Count)
            {
                // A long list keeps filling for a while: the detail panel reads the first item meanwhile, not "nothing here".
                if (from == 0 && _selected == null && _tiles.Count > 0 && !KeepsBoxSelection())
                {
                    Select(_tiles[0].Item);
                    _tiles[0].Tile.SetPressedNoSignal(true);
                }
                int next = i;
                GetTree().Connect(SceneTree.SignalName.ProcessFrame, Callable.From(() => AddTiles(next)), (uint)ConnectFlags.OneShot);
                return;
            }
            RefreshBoxPane();
            // Side by side, a selected box item stays selected while the bag refreshes.
            if (KeepsBoxSelection()) { Refocus(); return; }
            var keep = _tiles.FirstOrDefault(t => t.Item == _selected);
            if (keep.Tile == null) keep = _tiles.FirstOrDefault();
            Select(keep.Item);
            keep.Tile?.SetPressedNoSignal(true);
            if (hadGridFocus) Callable.From(() => keep.Tile?.GrabFocus()).CallDeferred();
            Refocus();
        }
    }

    // Time for tiles in one frame: the first slice fills the visible rows, later ones keep the frame short.
    const double FirstSliceMs = 15, SliceMs = 8;

    string EmptyText()
    {
        if (_boxView) return BoxEmptyText();
        if (_world is Game g && _byGame.GetValueOrDefault(g)?.Unavailable is { } why) return $"No items: {why}.";
        string where = _world is Game w ? $" in {WorldStyle.For(w).Realm}" : "";
        string what = _category is OwnedCategory c ? OwnedItems.Label(c).ToLowerInvariant() : "items";
        return _search.Text.Trim().Length > 0 ? $"No {what}{where} match \"{_search.Text.Trim()}\"." : $"No {what}{where}.";
    }

    /// <summary>A quiet line for the worlds whose inventory could not be read, and for a missing catalog.</summary>
    void UpdateNote()
    {
        var lines = new List<string>();
        foreach (var g in Worlds)
            if ((_world == null || _world == g) && _byGame.GetValueOrDefault(g)?.Unavailable is { } why)
                lines.Add($"{ChipLabel(g)}: {why}");
        if (_catalogProblem != null) lines.Add($"Categories from the save readers only ({_catalogProblem}).");
        if (InventoryData.Status is { } status) lines.Add(status);
        _note.Text = string.Join("   ·   ", lines);
        _note.Visible = lines.Count > 0;
        UpdateBoxNote();
    }

    ItemTile MakeTile(OwnedItem item, ButtonGroup group, Func<bool> current, BoxSide side)
    {
        bool unusable = !Check(item).Met;
        var tile = new ItemTile(TileSize) { ButtonGroup = group, TooltipText = Tooltip(item) + TierTooltip(item) + (unusable ? "\nRequirements not met" : "") };
        tile.SetItem(OwnedItems.Corner(item), item.Equipped);
        tile.SetUnusable(unusable);
        // Until an icon arrives (or for items no icon is found for), the name.
        var name = new Label
        {
            Text = Shown(item), ThemeTypeVariation = "DimLabel", AutowrapMode = TextServer.AutowrapMode.WordSmart,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            AnchorRight = 1, AnchorBottom = 1, OffsetLeft = 5, OffsetRight = -5, OffsetTop = 16, OffsetBottom = -14,
            ClipText = true, TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis, MouseFilter = MouseFilterEnum.Ignore,
        };
        name.AddThemeFontSizeOverride("font_size", 12);
        name.AddThemeConstantOverride("line_spacing", -2);
        tile.AddChild(name);
        tile.AddChild(Badge(item.Origin, item.Ported));
        AddTileMarks(tile, item);
        var it = item;
        tile.FocusEntered += () => { PressOnly(tile); Select(it); };
        tile.Pressed += () => { PressOnly(tile); Select(it); };
        WireDrag(tile, it, side);
        InventoryData.Icon(item.HeldIn, item.Item, tex =>
        {
            if (!current() || !IsInstanceValid(tile)) return;
            tile.SetIcon(tex);
            name.Visible = false;
        });
        return tile;
    }

    /// <summary>The display name, except a row no name was found for (the reader writes its id as "#…"): that reads as unknown.</summary>
    static string Shown(OwnedItem i) => i.Name.StartsWith('#') ? "Unknown item" : OwnedItems.DisplayName(i);

    static string Numeral(Game g) => g switch { Game.Dsr => "I", Game.Ds2 => "II", _ => "III" };

    static string ChipLabel(Game g) => g switch { Game.Dsr => "DS1", Game.Ds2 => "DS2", _ => "DS3" };

    /// <summary>The small mark in a tile's top right: I, II or III in that world's glow; brighter when the item came from another world.</summary>
    static Label Badge(Game origin, bool ported)
    {
        var b = new Label
        {
            Text = Numeral(origin), HorizontalAlignment = HorizontalAlignment.Right, MouseFilter = MouseFilterEnum.Ignore,
            AnchorLeft = 1, AnchorRight = 1, OffsetLeft = -36, OffsetRight = -5, OffsetTop = 2, OffsetBottom = 20,
        };
        b.AddThemeFontOverride("font", LauncherTheme.Display);
        b.AddThemeFontSizeOverride("font_size", 12);
        b.AddThemeColorOverride("font_color", ported ? WorldStyle.For(origin).Glow : new Color(WorldStyle.For(origin).Glow, 0.6f));
        b.AddThemeColorOverride("font_outline_color", Colors.Black);
        b.AddThemeConstantOverride("outline_size", 4);
        return b;
    }

    static string Tooltip(OwnedItem i)
    {
        string text = Shown(i);
        if (i.Name.StartsWith('#')) text += $"  (id {i.Name.TrimStart('#')})";
        if (i.Ported) text += $"\nFrom {WorldStyle.For(i.Origin).Title}, carried in {WorldStyle.For(i.HeldIn).Realm}";
        else text += $"\n{WorldStyle.For(i.HeldIn).Title}";
        if (i.Equipped) text += "  ·  equipped";
        if (i.Item.InStorage) text += "  ·  in storage";
        return text;
    }

    // ================================================================ selection and detail

    void SetCategory(OwnedCategory? category)
    {
        _category = category;
        _railButtons[RailKey(category)].SetPressedNoSignal(true);
        RefreshGrid();
    }

    void StepCategory(int dir)
    {
        var order = new List<OwnedCategory?> { null };
        order.AddRange(OwnedItems.Rail.Where(c => _railRows[RailKey(c)].Visible).Cast<OwnedCategory?>());
        int i = order.IndexOf(_category);
        SetCategory(order[((i + dir) % order.Count + order.Count) % order.Count]);
    }

    void Select(OwnedItem? item)
    {
        _selected = item;
        ShowDetail(item);
        ShowActions(item);
        ShowModelAction(item);
    }

    /// <summary>The item's requirements in its own world, against the character's stats in that world.</summary>
    RequirementCheck Check(OwnedItem item) =>
        Requirements.Check(item.HeldIn, InventoryData.Details(item.HeldIn, item.Item), RequirementsView.ForChecks(_roster.Of(item.HeldIn)?.Character));

    static bool CanBeEquipped(OwnedItem item) =>
        item.Item.Category is ItemCategory.Weapon or ItemCategory.Armor or ItemCategory.Ring or ItemCategory.Spell;

    /// <summary>
    /// What Equip puts on for <paramref name="item"/>: the draft's copy of it (DS3), or of the same item held in DS3
    /// (a DS1 or DS2 entry). Null when there is no draft or DS3 holds no copy out of storage.
    /// </summary>
    (OwnedItem Target, InventoryItem Copy)? EquipTarget(OwnedItem item)
    {
        if (Loadout?.Draft is not { } draft || !CanBeEquipped(item)) return null;
        var target = item.HeldIn == Game.Ds3 ? item : InventoryEquip.Ds3Counterpart(item, _byGame.GetValueOrDefault(Game.Ds3)?.Items ?? []);
        if (target == null || !OwnedItems.Equippable(target)) return null;
        return InventoryEquip.DraftCopy(draft, _roster.Home?.Character, target) is { } copy ? (target, copy) : null;
    }

    /// <summary>EQUIP (and UNEQUIP when it is on) under the card, or why this item cannot be equipped from here.</summary>
    void ShowActions(OwnedItem? item)
    {
        ClosePicker(refocus: false);
        _actions.QueueFreeChildren();
        if (!IsBoxed(item)) ShowEquipActions(item);
        AddBoxActions(item);
    }

    void ShowEquipActions(OwnedItem? item)
    {
        // Classic: each game's own character, shown as its save holds it; nothing is equipped from here.
        if (item == null || !CanBeEquipped(item) || Classic) return;
        if (EquipTarget(item) is not ({ } target, { } copy))
        {
            if (EquipsLiveAnywhere(item)) return; // the running game's own EQUIP / TAKE OFF row (box actions) covers it
            string why = Loadout?.Draft == null ? "Equip needs your DS3 character (Character > Equipment reads it)."
                : item.Item.InStorage ? "In the bottomless box: take it out in the game to equip it."
                : item.HeldIn == Game.Ds3 ? "Not in the held inventory the Equipment tab read."
                : $"Only your DS3 character's gear changes here (every world wears it). DS3 holds no copy of this item.";
            var l = Ui.Label(why, "DimLabel");
            l.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            _actions.AddChild(l);
            return;
        }
        var draft = Loadout!.Draft!;
        var row = Ui.HBox(8);
        bool ported = item.HeldIn != Game.Ds3;
        var equip = new Button
        {
            Text = ported ? "EQUIP IN DS3" : "EQUIP", ThemeTypeVariation = "PrimaryButton", SizeFlagsHorizontal = SizeFlags.ExpandFill,
            TooltipText = ported ? $"Put on the {OwnedItems.DisplayName(target)} your DS3 character holds; every world wears DS3's loadout" : "Choose a slot",
        };
        equip.AddThemeFontSizeOverride("font_size", 15);
        equip.Pressed += OpenPicker;
        row.AddChild(equip);
        if (draft.SlotOf(copy) is EquipSlot on)
        {
            var off = new Button { Text = "UNEQUIP", TooltipText = $"Take it off ({on.Label})" };
            off.AddThemeFontSizeOverride("font_size", 15);
            off.Pressed += () => draft.Unequip(on);
            row.AddChild(off);
        }
        _actions.AddChild(row);
    }

    /// <summary>
    /// Equip: the slots the item fits (R1-R3 / L1-L3, Ring 1-4, the spell slots), each with what it holds now, the
    /// first empty one chosen. An item with one slot and no shortfall goes straight on. The d-pad chooses, A puts it
    /// on, B closes.
    /// </summary>
    void OpenPicker()
    {
        if (_selected is not { } item || EquipTarget(item) is not (_, { } copy) || Loadout?.Draft is not { } draft) return;
        var slots = InventoryEquip.SlotsFor(draft, copy, _rules);
        if (slots.Count == 0) return;
        // The X is about the copy that goes on: DS3's, checked against DS3's stats.
        var check = Requirements.Check(Game.Ds3, InventoryData.Details(Game.Ds3, copy), RequirementsView.ForChecks(_roster.Home?.Character));
        if (slots.Count == 1 && check.Met)
        {
            draft.Equip(slots[0], copy);
            return;
        }
        ClosePicker(refocus: false);
        var box = Ui.VBox(6);
        box.AddChild(Ui.Label("EQUIP TO", "Caption"));
        if (!check.Met)
        {
            var warn = Ui.Label("Requirements not met" + (check.Summary is { } s ? $"  ·  {s}" : ""), "BodyLabel");
            warn.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            warn.AddThemeColorOverride("font_color", UnusableMark.Crimson.Lightened(0.25f));
            box.AddChild(warn);
        }
        var grid = new GridContainer { Columns = slots.Count > 4 ? 3 : Math.Max(1, slots.Count) };
        if (slots.All(s => s.Kind == SlotKind.Spell) || slots.All(s => s.Kind == SlotKind.Ring)) grid.Columns = Math.Min(4, slots.Count);
        grid.AddThemeConstantOverride("h_separation", 6);
        grid.AddThemeConstantOverride("v_separation", 6);
        var chosen = InventoryEquip.DefaultSlot(draft, copy, slots);
        var group = new ButtonGroup();
        _pickerSlots.Clear();
        foreach (var slot in slots)
        {
            string holds = draft[slot] is { } held ? ReferenceEquals(held, copy) ? "this item" : ItemName(held) : "Empty";
            var b = new Button
            {
                Text = $"{InventoryEquip.ShortLabel(slot)}\n{holds}", ToggleMode = true, ButtonGroup = group, FocusMode = FocusModeEnum.All,
                SizeFlagsHorizontal = SizeFlags.ExpandFill, ClipText = true, TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
                CustomMinimumSize = new Vector2(120, 52), TooltipText = $"{slot.Label}: {holds}", MouseDefaultCursorShape = CursorShape.PointingHand,
            };
            b.AddThemeFontSizeOverride("font_size", 13);
            if (draft[slot] == null) b.AddThemeColorOverride("font_color", LauncherTheme.Accent);
            var s2 = slot;
            b.FocusEntered += () => b.SetPressedNoSignal(true);
            b.Pressed += () => ConfirmEquip(s2);
            grid.AddChild(b);
            _pickerSlots.Add((slot, b));
        }
        box.AddChild(grid);
        var cancel = new Button { Text = "Cancel", FocusMode = FocusModeEnum.All };
        cancel.Pressed += () => ClosePicker(refocus: true);
        box.AddChild(cancel);
        _picker = box;
        _actions.AddChild(box);
        var first = _pickerSlots.FirstOrDefault(p => p.Slot == chosen).Button ?? _pickerSlots[0].Button;
        first.SetPressedNoSignal(true);
        Callable.From(() => { if (IsInstanceValid(first)) first.GrabFocus(); }).CallDeferred();
    }

    void ConfirmEquip(EquipSlot slot)
    {
        if (_selected is not { } item || EquipTarget(item) is not (_, { } copy) || Loadout?.Draft is not { } draft) return;
        ClosePicker(refocus: false);
        // The draft's Changed reaches the Equipment tab (its tiles, the 3D character) and, through DraftChanged, this grid.
        draft.Equip(slot, copy);
        Callable.From(() => _tiles.FirstOrDefault(t => t.Item == _selected).Tile?.GrabFocus()).CallDeferred();
    }

    void ClosePicker(bool refocus)
    {
        if (_picker == null) return;
        if (IsInstanceValid(_picker)) _picker.QueueFree();
        _picker = null;
        _pickerSlots.Clear();
        if (refocus) Callable.From(() => _tiles.FirstOrDefault(t => t.Item == _selected).Tile?.GrabFocus()).CallDeferred();
    }

    static string ItemName(InventoryItem i)
    {
        string name = i.Name ?? $"#{i.Id}";
        if (i.Infusion is { Length: > 0 } inf && !name.StartsWith(inf, StringComparison.OrdinalIgnoreCase)) name = $"{inf} {name}";
        return i.Upgrade > 0 ? $"{name} +{i.Upgrade}" : name;
    }

    public override void _UnhandledInput(InputEvent e)
    {
        if (_picker != null && IsVisibleInTree() && e.IsActionPressed("ui_cancel"))
        {
            ClosePicker(refocus: true);
            AcceptEvent();
        }
    }

    void ShowDetail(OwnedItem? item)
    {
        _detail.QueueFreeChildren();
        if (item == null)
        {
            _detail.AddChild(Ui.Label(_empty.Visible ? "Nothing carried here yet." : "Pick an item to read its lore, scaling and where it is found.", "ItalicLabel"));
            return;
        }
        // Collapsed until an icon arrives, so an item without one does not open on an empty square.
        var icon = new TextureRect
        {
            CustomMinimumSize = new Vector2(150, 150), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered, Visible = false,
        };
        InventoryData.Icon(item.HeldIn, item.Item, tex =>
        {
            if (_selected != item || !IsInstanceValid(icon) || tex == null) return;
            icon.Texture = tex;
            icon.Visible = true;
        });
        _detail.AddChild(icon);

        var name = Ui.Label(Shown(item), "HeaderMedium");
        name.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _detail.AddChild(name);
        var d = InventoryData.Details(item.HeldIn, item.Item);
        _detail.AddChild(Ui.Label(d?.Kind is { Length: > 0 } kind ? kind : OwnedItems.Label(item.Category), "ItalicLabel"));
        AddTierDetail(item);

        var origin = Ui.Label(item.Ported
            ? $"From {WorldStyle.For(item.Origin).Title}  ·  carried in {WorldStyle.For(item.HeldIn).Realm}"
            : $"{WorldStyle.For(item.HeldIn).Title}  ·  {WorldStyle.For(item.HeldIn).Realm}", "Caption");
        origin.AddThemeColorOverride("font_color", WorldStyle.For(item.Origin).Glow);
        // A ported item's line is long; wrapped, it keeps the card (and the grid beside it) at its width.
        origin.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _detail.AddChild(origin);

        var facts = new List<string>();
        if (item.Stackable || item.Item.Quantity > 1) facts.Add($"Held {item.Item.Quantity}");
        if (item.Item.Upgrade > 0) facts.Add($"Reinforced +{item.Item.Upgrade}");
        if (item.Item.Infusion is { Length: > 0 } inf) facts.Add(inf);
        if (item.Item.InStorage) facts.Add("In the bottomless box");
        if (d != null && d.Weight > 0) facts.Add($"Weight {d.Weight:0.0}");
        if (facts.Count > 0) _detail.AddChild(Ui.Label(string.Join("  ·  ", facts), "Caption"));
        if (item.Equipped) _detail.AddChild(Ui.Label("EQUIPPED", "Caption"));

        // Where else the item exists (the catalog), so a player knows what travels.
        if (item.Catalog is { } c)
        {
            var worlds = Worlds.Where(c.InGame).Select(ChipLabel).ToList();
            if (worlds.Count > 0) _detail.AddChild(Ui.Label($"Exists in {string.Join(" · ", worlds)}" + (c.Scope == ItemScope.GameBound ? "  ·  stays in its world" : ""), "DimLabel"));
            // marked game-specific on purpose, with the reason: "DS3 only: ..." (manual-links.tsv "only") and
            // "Not in DS1: ..." (data/items/standard-marks.tsv)
            foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(c.Notes, @"(DS[123] only|Not in DS[123]|No effect in DS[123]): [^;]+"))
            {
                if (m.Value.Contains(" only: ") && c.Scope != ItemScope.GameBound) continue;
                var why = Ui.Label(m.Value.Trim(), "DimLabel");
                why.AutowrapMode = TextServer.AutowrapMode.WordSmart;
                _detail.AddChild(why);
            }
            if (c.For(item.HeldIn).MaxUpgrade is int max and > 0) _detail.AddChild(Ui.Label($"Reinforces to +{max}", "DimLabel"));
        }

        if (d == null)
        {
            var l = Ui.Label(InventoryData.ReadyFor(item.HeldIn) != null ? $"No {ChipLabel(item.HeldIn)} data for this item."
                : InventoryData.ProblemOf(item.HeldIn) ?? (InventoryData.Loading(item.HeldIn) ? "Reading item data…" : $"No {ChipLabel(item.HeldIn)} item data."), "DimLabel");
            l.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            _detail.AddChild(l);
            AddSources(item);
            return;
        }

        // Requirements first, where a shortfall is seen without scrolling.
        RequirementsView.Add(_detail, item.HeldIn, d, _roster.Of(item.HeldIn)?.Character);

        foreach (var group in d.Stats.GroupBy(s => s.Group))
        {
            _detail.AddChild(Ui.Margin(Ui.Label(group.Key, "Caption"), 0, 8, 0, 0));
            var grid = new GridContainer { Columns = 4 };
            grid.AddThemeConstantOverride("h_separation", 14);
            foreach (var stat in group)
            {
                var n = Ui.Label(stat.Name, "BodyLabel");
                n.CustomMinimumSize = new Vector2(110, 0);
                grid.AddChild(n);
                var v = Ui.Label(stat.Text, "ValueLabel", HorizontalAlignment.Right);
                v.CustomMinimumSize = new Vector2(50, 0);
                grid.AddChild(v);
            }
            _detail.AddChild(grid);
        }


        foreach (var (text, variation) in new[] { (d.Effect, "BodyLabel"), (d.Lore, "ItalicLabel") })
        {
            if (text is not { Length: > 0 }) continue;
            var l = Ui.Label(text, variation);
            l.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            _detail.AddChild(Ui.Margin(l, 0, 8, 0, 0));
        }
        AddSources(item);
    }

    /// <summary>
    /// "Where to get it" in each world that has the item: its own world first (an item from another world is found
    /// only there), then the others the catalog maps it to. From the wikis the Codex imported.
    /// </summary>
    void AddSources(OwnedItem item)
    {
        var items = new List<(string Name, Game Game)> { (item.HeldIn == item.Origin ? item.Name : item.Catalog?.Name ?? item.Name, item.Origin) };
        if (item.Catalog is { } c)
            foreach (var g in Worlds.Where(g => g != item.Origin && c.For(g).Present))
                items.Add((g == item.HeldIn ? item.Name : c.Name, g));
        if (item.Name.StartsWith('#')) return;
        var data = DSCollection.Launcher.UI.Codex.CodexData.Shared(_settings);
        DSCollection.Launcher.UI.Codex.ItemSourcesView.Fill(_detail, () => data.Result.Sources.Across(items, item.Origin), (meta, game) =>
        {
            if (meta.StartsWith("web:")) OS.ShellOpen(meta[4..]);
            else WikiRequested?.Invoke(meta, game);
        }, textSize: 16, cap: 5);
    }

    // ================================================================ pad

    public Control? PadFocus => _gallery?.PadFocus ?? (_tiles.Count > 0 ? _tiles[0].Tile : _railButtons[RailKey(_category)]);

    public void AddPadHints(PadHints hints, Control? focus)
    {
        if (ModelHints(hints, focus)) return;
        FavoriteHints(hints, focus);
        if (_picker != null)
        {
            hints.Add(PadButton.DPad, "Slot").Add(PadButton.A, "Equip").Add(PadButton.B, "Cancel");
            return;
        }
        if (focus is ItemTile && (_grid.IsAncestorOf(focus) || InBoxPane(focus)) && _selected is { } s)
        {
            if (!SplitActive && !IsBoxed(s) && EquipTarget(s) != null) hints.Add(PadButton.Y, "Equip");
            else if (_boxMove != null) hints.Add(PadButton.Y, IsBoxed(s) ? "Take out" : "Put in box");
            if (SplitActive) hints.Add(PadButton.DPadH, "Bag · Box");
        }
        hints.Add(PadButton.X, "Category");
    }

    public bool PadAction(PadButton button)
    {
        if (_gallery != null) return true;
        if (_picker != null) return false;
        if (button == PadButton.X)
        {
            StepCategory(1);
            Callable.From(() => PadFocus?.GrabFocus()).CallDeferred();
            return true;
        }
        if (button == PadButton.Y && SplitActive && _boxMove != null) return PadMove();
        if (button == PadButton.Y && _selected is { } s && !IsBoxed(s) && EquipTarget(s) != null)
        {
            OpenPicker();
            return true;
        }
        if (button == PadButton.Y && _boxMove is { } move)
        {
            move.GrabFocus();
            return true;
        }
        return false;
    }
}
