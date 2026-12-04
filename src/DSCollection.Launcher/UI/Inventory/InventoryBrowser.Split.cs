using DSCollection.Core.Migration;
using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Inventory;
using DSCollection.Launcher.UI.Shell;
using DSCollection.Launcher.UI.Shell.Pad;
using Godot;

namespace DSCollection.Launcher.UI.Inventory;

/// <summary>
/// Side by side (Michael 2026-12-01: "the bottomless box on the right and the inventory on the left for easy dragging"):
/// the bag's grid on the left (the rail's categories and counts are the bag's), the box's on the right with its own
/// category and count. A tile dragged onto the other side moves through <see cref="SharedBoxService"/> by the card's rules
/// (<see cref="BoxDrag"/>): a stack asks how many on the card's quantity row, Shift moves it whole. The card's Put in box
/// and Take out stay; on a pad the d-pad crosses between the grids at their edges and Y moves the item. Remembered in
/// ui.json; a window too narrow for two grids keeps the single view with the switch. Over a running game the page is
/// live and read-only (every move waits for the game to close).
/// </summary>
public partial class InventoryBrowser
{
    /// <summary>The side-by-side setting (ui.json), set by the root before the page is ready.</summary>
    public bool SideBySide { get; set; }

    /// <summary>The toggle changed: the root keeps it in ui.json.</summary>
    public event Action<bool>? SideBySideChanged;

    // Two grids need about three tiles each beside each other.
    const float MinPaneWidth = 3 * (TileSize + TileGap) + 14;
    // The page's margins, the rail, the card and the gaps between them (BuildLayout).
    const float BesideGrids = 48 + 28 + 250 + 440 + 2 * 24;

    Control _panes = null!, _bagCol = null!, _boxCol = null!;
    Label _bagTitle = null!, _boxTitle = null!, _boxCountLabel = null!, _splitNote = null!, _bagDropHint = null!, _boxDropHint = null!;
    DropZone _bagZone = null!, _boxZone = null!;
    ScrollContainer _boxScroll = null!;
    GridContainer _boxGrid = null!;
    Label _boxEmpty = null!;
    OptionButton _boxCategoryPicker = null!;
    Button? _splitToggle;
    OwnedCategory? _boxCategory;
    readonly List<(OwnedItem Item, ItemTile Tile)> _boxTiles = [];
    int _boxPaneVersion;
    bool _splitFits = true;
    // The drag in progress: the item and the side it left.
    (OwnedItem Item, BoxSide From)? _drag;
    // The picker's id for All (an id of -1 would be given the next free one).
    const int AllId = 1000;
    const string DragToken = "dsc-inventory-box-drag";
    // A stack dropped without Shift: its card's quantity row asks how many.
    OwnedItem? _askFor;
    // After a move, where the focus goes back to (the side and the position the item had), for pad and keys.
    (BoxSide Side, int Index)? _refocus;

    bool SplitActive => SideBySide && _splitFits && BoxAvailable && _boxState?.Master != null;

    bool IsBoxed(OwnedItem? item) => item != null && _boxEntryOf.ContainsKey(item);

    bool InBoxPane(Control focus) => _boxGrid != null && _boxGrid.IsAncestorOf(focus);

    // ================================================================ layout

    Control BuildPanes()
    {
        var row = Ui.HBox(18);
        row.SizeFlagsVertical = SizeFlags.ExpandFill;
        _panes = row;

        var bag = Ui.VBox(6);
        bag.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        bag.SizeFlagsStretchRatio = 1;
        var bagHead = Ui.HBox(10);
        _bagTitle = Ui.Label("Bag", "HeaderSmall");
        bagHead.AddChild(_bagTitle);
        _bagDropHint = DropHint();
        bagHead.AddChild(_bagDropHint);
        bag.AddChild(bagHead);
        _bagZone = new DropZone(this, BoxSide.Bag);
        _bagZone.AddChild(_scroll);
        bag.AddChild(_bagZone);
        _bagCol = bag;
        row.AddChild(bag);

        var box = Ui.VBox(6);
        box.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        var boxHead = Ui.HBox(10);
        _boxTitle = Ui.Label("Bottomless Box", "HeaderSmall");
        boxHead.AddChild(_boxTitle);
        _boxCountLabel = Ui.Label("", "DimLabel");
        _boxCountLabel.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        boxHead.AddChild(_boxCountLabel);
        _boxDropHint = DropHint();
        boxHead.AddChild(_boxDropHint);
        _boxCategoryPicker = new OptionButton { TooltipText = "What kind of item the box shows", FocusMode = FocusModeEnum.All };
        _boxCategoryPicker.ItemSelected += i =>
        {
            int id = _boxCategoryPicker.GetItemId((int)i);
            _boxCategory = id == AllId ? null : (OwnedCategory)id;
            RefreshBoxPane();
        };
        boxHead.AddChild(_boxCategoryPicker);
        box.AddChild(boxHead);
        _boxZone = new DropZone(this, BoxSide.Box);
        _boxScroll = new ScrollContainer { SizeFlagsVertical = SizeFlags.ExpandFill, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        var inner = Ui.VBox(0);
        inner.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _boxGrid = new GridContainer { Columns = 4 };
        _boxGrid.AddThemeConstantOverride("h_separation", (int)TileGap);
        _boxGrid.AddThemeConstantOverride("v_separation", (int)TileGap);
        inner.AddChild(_boxGrid);
        _boxEmpty = Ui.Label("", "ItalicLabel");
        _boxEmpty.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _boxEmpty.Visible = false;
        inner.AddChild(Ui.Margin(_boxEmpty, 4, 12, 4, 0));
        _boxScroll.AddChild(inner);
        _boxScroll.Resized += FitBoxColumns;
        _boxZone.AddChild(_boxScroll);
        box.AddChild(_boxZone);
        _boxCol = box;
        row.AddChild(box);

        // The note over both grids: a refused drop, a held-back box, or how to use it.
        var col = Ui.VBox(6);
        col.SizeFlagsVertical = SizeFlags.ExpandFill;
        _splitNote = Ui.Label("", "DimLabel");
        _splitNote.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _splitNote.AddThemeFontSizeOverride("font_size", 15);
        _splitNote.Visible = false;
        col.AddChild(_splitNote);
        col.AddChild(row);
        // What the page's place leaves for the grids (the page itself grows to its content's minimum width, the grids'
        // too, which would push the card off the window instead).
        Resized += CheckSplitFits;
        if (GetParent() is Control host) host.Resized += CheckSplitFits;
        GetViewport().SizeChanged += CheckSplitFits;
        // DSC_INV_SPLIT=1 opens side by side (screenshots).
        if (System.Environment.GetEnvironmentVariable("DSC_INV_SPLIT") == "1") SideBySide = true;
        PaintSplit();
        return col;
    }

    static Label DropHint()
    {
        var l = Ui.Label("", "ItalicLabel");
        l.AddThemeColorOverride("font_color", LauncherTheme.Accent);
        l.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        l.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        l.HorizontalAlignment = HorizontalAlignment.Right;
        // It must not widen its pane: the two grids keep their halves while a drag is on.
        l.ClipText = true;
        l.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        l.Visible = false;
        return l;
    }

    /// <summary>The "Side by side" switch under Bag | Bottomless Box.</summary>
    Control BuildSplitToggle()
    {
        _splitToggle = new Button
        {
            Text = "Side by side", ThemeTypeVariation = "NavButton", ToggleMode = true, FocusMode = FocusModeEnum.All,
            SizeFlagsHorizontal = SizeFlags.ShrinkBegin, Alignment = HorizontalAlignment.Left, MouseDefaultCursorShape = CursorShape.PointingHand,
            TooltipText = "Your bag on the left, the box on the right: drag items between them",
        };
        _splitToggle.AddThemeFontSizeOverride("font_size", 15);
        _splitToggle.Toggled += on =>
        {
            SideBySide = on;
            SideBySideChanged?.Invoke(on);
            _selected = null;
            ApplySplit();
        };
        return _splitToggle;
    }

    void PaintSplit()
    {
        bool on = SplitActive;
        if (_boxCol != null) _boxCol.Visible = on;
        if (_bagTitle != null) _bagTitle.GetParent<Control>().Visible = on;
        if (_bagTabRow != null) _bagTabRow.Visible = !on;
        if (_splitToggle != null)
        {
            _splitToggle.SetPressedNoSignal(SideBySide);
            _splitToggle.TooltipText = SideBySide && !_splitFits
                ? "The window is too narrow for both grids: widen it to see the bag and the box side by side"
                : "Your bag on the left, the box on the right: drag items between them";
        }
    }

    /// <summary>The layout follows the setting, the width and the box: the single view keeps the switch.</summary>
    void ApplySplit()
    {
        if (SplitActive) _boxView = false;
        _askFor = null;
        _boxFlash = null;
        PaintSplit();
        PaintBoxTabs();
        // The width is known while the page is still being built: the grid fills once it is.
        if (_detail == null) return;
        RefreshGrid();
    }

    void CheckSplitFits()
    {
        if (!IsInstanceValid(this) || !IsInsideTree()) return;
        float room = GetParent() is Control host && host.Size.X > 0 ? host.Size.X : GetViewportRect().Size.X;
        if (room <= 0) return;
        bool fits = room - BesideGrids >= 2 * MinPaneWidth + 18;
        if (fits == _splitFits) return;
        _splitFits = fits;
        ApplySplit();
    }
    void FitBoxColumns()
    {
        int columns = Math.Max(1, (int)((_boxScroll.Size.X - 12 + TileGap) / (TileSize + TileGap)));
        if (_boxGrid.Columns != columns) _boxGrid.Columns = columns;
    }

    // ================================================================ the box's grid

    void RefreshBoxPane()
    {
        PaintSplit();
        if (_boxGrid == null) return;
        var focused = GetViewport()?.GuiGetFocusOwner();
        bool hadFocus = focused != null && _boxGrid.IsAncestorOf(focused);
        _boxGrid.QueueFreeChildren();
        _boxTiles.Clear();
        int version = ++_boxPaneVersion;
        if (!SplitActive) return;
        var matching = OwnedItems.Filter(BoxInWorld(), null, null, _search.Text).ToList();
        var counts = OwnedItems.Counts(matching).ToDictionary(kv => kv.Key, kv => kv.Value);
        // The box's own categories: All, then each kind it holds, with counts.
        _boxCategoryPicker.Clear();
        _boxCategoryPicker.AddItem($"All   {matching.Count}", AllId);
        if (_boxCategory is OwnedCategory chosen && counts.GetValueOrDefault(chosen) == 0) counts[chosen] = 0;
        foreach (var c in OwnedItems.Rail.Where(counts.ContainsKey))
            _boxCategoryPicker.AddItem($"{OwnedItems.Label(c)}   {counts[c]}", (int)c);
        _boxCategoryPicker.Select(_boxCategoryPicker.GetItemIndex(_boxCategory is OwnedCategory sel ? (int)sel : AllId));
        _boxCountLabel.Text = _boxItems.Count == 1 ? "1 item" : $"{_boxItems.Count} items";

        var items = SortItems(matching.Where(i => (_boxCategory == null || i.Category == _boxCategory) && PassesShow(i))).ToList();
        var group = new ButtonGroup();
        FitBoxColumns();
        foreach (var item in items)
        {
            var tile = MakeTile(item, group, () => version == _boxPaneVersion, BoxSide.Box);
            _boxGrid.AddChild(tile);
            _boxTiles.Add((item, tile));
        }
        _boxEmpty.Visible = items.Count == 0;
        _boxEmpty.Text = _boxItems.Count == 0 && _boxState?.Missing == null
            ? "The box is empty. Drag something here from your bag: it waits for you in every world."
            : BoxEmptyText();
        if (_selected is { } s && _boxTiles.FirstOrDefault(t => t.Item == s).Tile is { } kept)
        {
            kept.SetPressedNoSignal(true);
            if (hadFocus) Callable.From(() => { if (IsInstanceValid(kept)) kept.GrabFocus(); }).CallDeferred();
        }
    }

    /// <summary>Side by side, a selected box entry that is still in the box keeps the selection when the bag refreshes.</summary>
    bool KeepsBoxSelection() => SplitActive && _selected is { } s && _boxTiles.Any(t => t.Item == s);

    /// <summary>One tile pressed across both grids.</summary>
    void PressOnly(ItemTile tile)
    {
        foreach (var (_, t) in _tiles) if (t != tile && IsInstanceValid(t)) t.SetPressedNoSignal(false);
        foreach (var (_, t) in _boxTiles) if (t != tile && IsInstanceValid(t)) t.SetPressedNoSignal(false);
        tile.SetPressedNoSignal(true);
    }

    /// <summary>After a move, the focus goes back to the side the item left, at the place it had (pad and keys).</summary>
    void Refocus()
    {
        if (_refocus is not var (side, index) || !SplitActive) return;
        var list = side == BoxSide.Bag ? _tiles : _boxTiles;
        _refocus = null;
        if (list.Count == 0)
        {
            var other = side == BoxSide.Bag ? _boxTiles : _tiles;
            if (other.Count > 0) FocusTile(other[0].Tile, other[0].Item);
            return;
        }
        var (item, tile) = list[Math.Min(index, list.Count - 1)];
        FocusTile(tile, item);
    }

    void FocusTile(ItemTile tile, OwnedItem item)
    {
        Callable.From(() =>
        {
            if (!IsInstanceValid(tile)) return;
            PressOnly(tile);
            Select(item);
            tile.GrabFocus();
            (_boxGrid.IsAncestorOf(tile) ? _boxScroll : _scroll).EnsureControlVisible(tile);
        }).CallDeferred();
    }

    // ================================================================ notes

    /// <summary>Over a running game the page shows it live. Where the game takes box moves (DSR: SharedBoxService.MoveInGame)
    /// drags and the card's buttons move inside it; elsewhere every move waits for the game to close.</summary>
    string? LiveNote() => Loadout?.LiveGame is Game g && Box?.MovesInGame?.Invoke(g) != true
        ? $"{ChipLabel(g)} is running and this page shows it live. {SharedBoxService.WaitsFor(g)}"
        : null;

    /// <summary>Side by side, the box's note sits over both grids: a refused drop, a held-back box, or how it works.</summary>
    bool PaintSplitNote()
    {
        if (_splitNote == null) return false;
        if (!SplitActive) { _splitNote.Visible = false; return false; }
        string text = _boxFlash?.Message ?? _boxState?.Blocked ?? LiveNote()
            ?? "Drag an item between your bag and the box. Shift moves a whole stack. On a pad, cross with the d-pad and press Y.";
        _splitNote.Text = text;
        _splitNote.Visible = true;
        if (_boxFlash is { Ok: false } || (_boxFlash == null && (_boxState?.Blocked ?? LiveNote()) != null))
            _splitNote.AddThemeColorOverride("font_color", UnusableMark.Crimson.Lightened(0.25f));
        else if (_boxFlash is { Ok: true }) _splitNote.AddThemeColorOverride("font_color", LauncherTheme.Bone);
        else _splitNote.RemoveThemeColorOverride("font_color");
        return true;
    }

    // ================================================================ drag and drop

    void WireDrag(ItemTile tile, OwnedItem item, BoxSide side)
    {
        tile.DragData = () =>
        {
            if (!SplitActive) return default;
            _drag = (item, side);
            PressOnly(tile);
            Select(item);
            SetDragPreview(DragPreview(tile));
            _bagZone.Repaint();
            _boxZone.Repaint();
            return DragToken;
        };
        tile.CanDrop = data => CanDropOn(side, data);
        tile.Drop = _ => DropOn(side);
        tile.Nav = e => TileNav(tile, side, e);
    }

    static Control DragPreview(ItemTile tile)
    {
        var holder = new Control { MouseFilter = MouseFilterEnum.Ignore };
        var size = new Vector2(72, 72);
        var frame = new Panel { ThemeTypeVariation = "SlotButton", Size = size, Position = -size / 2, Modulate = new Color(1, 1, 1, 0.9f), MouseFilter = MouseFilterEnum.Ignore };
        holder.AddChild(frame);
        if (tile.IconTexture is { } tex)
            frame.AddChild(new TextureRect
            {
                Texture = tex, ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
                Position = new Vector2(4, 4), Size = size - new Vector2(8, 8), MouseFilter = MouseFilterEnum.Ignore,
            });
        if (tile.CornerText is { Length: > 0 } corner)
        {
            var l = new Label { Text = corner, HorizontalAlignment = HorizontalAlignment.Right, Position = new Vector2(0, size.Y - 22), Size = new Vector2(size.X - 5, 20), MouseFilter = MouseFilterEnum.Ignore };
            l.AddThemeFontOverride("font", LauncherTheme.Serif);
            l.AddThemeFontSizeOverride("font_size", 14);
            l.AddThemeColorOverride("font_outline_color", Colors.Black);
            l.AddThemeConstantOverride("outline_size", 4);
            frame.AddChild(l);
        }
        return holder;
    }

    bool CanDropOn(BoxSide side, Variant data) =>
        SplitActive && _drag is { } d && d.From != side && data.VariantType == Variant.Type.String && data.AsString() == DragToken;

    /// <summary>A drag that ends anywhere: the highlights go.</summary>
    void EndDrag()
    {
        if (_drag == null) return;
        _drag = null;
        _bagZone?.Repaint();
        _boxZone?.Repaint();
    }

    /// <summary>What a bag or box entry is for a move: its master entry and the save record it stands for.</summary>
    BoxDragItem? DragItemOf(OwnedItem item, BoxSide from)
    {
        if (from == BoxSide.Box) return _boxEntryOf.TryGetValue(item, out var e) ? BoxDragItem.FromBox(e) : null;
        if (!_bagRecordOf.TryGetValue((item.HeldIn, item.Order), out var record)) return null;
        int? uid = _boxState?.Master is { } master && !record.InStorage ? SharedBox.UidOf(master, item.HeldIn, record) : null;
        bool bound = uid == null && item.Catalog?.Scope == ItemScope.GameBound;
        // The view's quantity: part of a stack that went in already is not offered again.
        return BoxDragItem.FromBag(item.HeldIn, Shown(item), record with { Quantity = item.Item.Quantity }, uid, item.Stackable, bound, item.Equipped);
    }

    void DropOn(BoxSide target)
    {
        if (_drag is not var (item, from)) return;
        _drag = null;
        _bagZone.Repaint();
        _boxZone.Repaint();
        if (from == target) return;
        if (_boxState?.Master == null) { Refuse(_boxState?.Missing ?? "Opening the box…"); return; }
        if (DragItemOf(item, from) is not { } src) { Refuse(BoxDrag.NotSharedMessage); return; }
        bool whole = Input.IsKeyPressed(Key.Shift);
        var plan = BoxDrag.Plan(src, target, whole, _boxState.Blocked, LiveNote());
        switch (plan.Kind)
        {
            case BoxDropKind.Refused:
                Refuse(plan.Message!);
                break;
            case BoxDropKind.AskCount:
                AskHowMany(item, from);
                break;
            case BoxDropKind.Move:
                RunMove(src, plan.Count, from, item);
                break;
        }
    }

    void Refuse(string why)
    {
        _boxFlash = (false, why);
        UpdateBoxNote();
    }

    /// <summary>A stack dropped without Shift: the card's quantity row, set to all of it, takes the count; Enter moves.</summary>
    void AskHowMany(OwnedItem item, BoxSide from)
    {
        _askFor = item;
        _boxFlash = null;
        var list = from == BoxSide.Bag ? _tiles : _boxTiles;
        if (list.FirstOrDefault(t => t.Item == item).Tile is { } tile) PressOnly(tile);
        Select(item);
        UpdateBoxNote();
    }

    void RunMove(BoxDragItem src, int? count, BoxSide from, OwnedItem item)
    {
        var list = from == BoxSide.Bag ? _tiles : _boxTiles;
        int index = list.FindIndex(t => t.Item == item);
        var service = Box!;
        _askFor = null;
        Task.Run(() => BoxDrag.Execute(service, src, count)).ContinueWith(t => Callable.From(() =>
        {
            if (!IsInstanceValid(this)) return;
            var (ok, message) = t.IsCompletedSuccessfully ? t.Result : (false, t.Exception?.GetBaseException().Message ?? "failed");
            if (ok && PadInput.Device != InputDevice.Mouse) _refocus = (from, Math.Max(0, index));
            ShowBoxResult(ok, message);
        }).CallDeferred());
    }

    // ================================================================ pad and keys

    /// <summary>Left at the box's first column goes to the bag's last, right at the bag's last column to the box.</summary>
    bool TileNav(ItemTile tile, BoxSide side, InputEvent e)
    {
        if (!SplitActive) return false;
        bool right = e.IsActionPressed("ui_right"), left = e.IsActionPressed("ui_left");
        if (!right && !left) return false;
        var list = side == BoxSide.Bag ? _tiles : _boxTiles;
        int index = list.FindIndex(t => t.Tile == tile);
        if (index < 0) return false;
        int columns = Math.Max(1, (side == BoxSide.Bag ? _grid : _boxGrid).Columns);
        int column = index % columns, row = index / columns;
        if (side == BoxSide.Bag && right && (column == columns - 1 || index == list.Count - 1))
        {
            if (_boxTiles.Count == 0) { _boxCategoryPicker.GrabFocus(); return true; }
            int boxColumns = Math.Max(1, _boxGrid.Columns);
            var (item, t) = _boxTiles[Math.Min(row * boxColumns, _boxTiles.Count - 1)];
            FocusTile(t, item);
            return true;
        }
        if (side == BoxSide.Box && left && column == 0)
        {
            if (_tiles.Count == 0) return false;
            int bagColumns = Math.Max(1, _grid.Columns);
            var (item, t) = _tiles[Math.Min(row * bagColumns + bagColumns - 1, _tiles.Count - 1)];
            FocusTile(t, item);
            return true;
        }
        return false;
    }

    /// <summary>Y side by side: a single item moves at once; a stack's quantity row takes the focus (A moves).</summary>
    bool PadMove()
    {
        if (_selected is not { } item || _boxMove is not { } move) return false;
        var from = IsBoxed(item) ? BoxSide.Box : BoxSide.Bag;
        if (DragItemOf(item, from) is { Splittable: true })
        {
            AskHowMany(item, from);
            return true;
        }
        var list = from == BoxSide.Bag ? _tiles : _boxTiles;
        _refocus = (from, Math.Max(0, list.FindIndex(t => t.Item == item)));
        move.EmitSignal(BaseButton.SignalName.Pressed);
        return true;
    }

    /// <summary>
    /// A grid's drop target: the whole pane, empty space included. While a drag from the other side is on, it shows a
    /// faint edge; under the pointer, the accent and a line saying what letting go does.
    /// </summary>
    sealed partial class DropZone : PanelContainer
    {
        readonly InventoryBrowser _browser;
        readonly BoxSide _side;
        bool _hover;
        readonly StyleBoxFlat _idle = new() { BgColor = Colors.Transparent }, _armed, _hot;

        public DropZone(InventoryBrowser browser, BoxSide side)
        {
            _browser = browser;
            _side = side;
            SizeFlagsVertical = SizeFlags.ExpandFill;
            MouseFilter = MouseFilterEnum.Pass;
            _armed = Frame(new Color(LauncherTheme.Accent, 0.35f), new Color(0, 0, 0, 0.12f));
            _hot = Frame(LauncherTheme.Accent, new Color(LauncherTheme.Accent, 0.10f));
            AddThemeStyleboxOverride("panel", _idle);
            SetProcess(false);
        }

        static StyleBoxFlat Frame(Color edge, Color fill)
        {
            var s = new StyleBoxFlat { BgColor = fill, BorderColor = edge, DrawCenter = true };
            s.SetBorderWidthAll(2);
            s.SetCornerRadiusAll(4);
            s.SetContentMarginAll(4);
            return s;
        }

        bool Armed => _browser._drag is { } d && d.From != _side;

        public void Repaint()
        {
            SetProcess(Armed);
            if (!Armed) _hover = false;
            Paint();
        }

        public override void _Process(double delta)
        {
            bool hover = GetGlobalRect().HasPoint(GetGlobalMousePosition());
            if (hover == _hover) return;
            _hover = hover;
            Paint();
        }

        void Paint()
        {
            AddThemeStyleboxOverride("panel", !Armed ? _idle : _hover ? _hot : _armed);
            var hint = _side == BoxSide.Box ? _browser._boxDropHint : _browser._bagDropHint;
            hint.Visible = Armed;
            hint.Text = _side == BoxSide.Box ? "Let go to put it in the box" : "Let go to take it out";
            hint.Modulate = new Color(1, 1, 1, _hover ? 1f : 0.55f);
        }

        public override bool _CanDropData(Vector2 atPosition, Variant data) => _browser.CanDropOn(_side, data);
        public override void _DropData(Vector2 atPosition, Variant data) => _browser.DropOn(_side);
    }
}
