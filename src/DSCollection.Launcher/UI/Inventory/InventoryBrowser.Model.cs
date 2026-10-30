using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Inventory;
using DSCollection.Launcher.UI.Render;
using DSCollection.Launcher.UI.Shell;
using DSCollection.Launcher.UI.Shell.Pad;
using Godot;

namespace DSCollection.Launcher.UI.Inventory;

/// <summary>
/// View 3D model: under the selected item's card when it is equipment (<see cref="ItemRender.HasRender"/>) and its game
/// data has a part for it (the Codex's loader, a DS1 or DS2 item as its DS3 counterpart only where its own part is
/// missing). R3 or V (or the button) opens the Codex's stage over the page as a <see cref="ModelGallery"/>; B, Esc or R3
/// closes it and the grid, its scroll and the selection are as they were. Any other item, or a part that fails to load,
/// gets no row at all and the card closes up.
/// </summary>
public partial class InventoryBrowser
{
    HBoxContainer _modelRow = null!;
    PadGlyph _modelGlyph = null!;
    ModelGallery? _gallery;
    Control? _beforeGallery;
    // Items whose part was looked for, and the last part found (opening the gallery on it is instant).
    readonly Dictionary<(Game, ItemCategory, int), bool> _hasModel = new();
    ((Game, ItemCategory, int) Key, CodexModelAssets.ItemModel Model)? _lastModel;
    int _modelProbe;
    // DSC_INV_MODEL=<item name or id> (with DSC_PAGE=Inventory): selects that item and opens its model (for screenshots).
    string? _debugModel = System.Environment.GetEnvironmentVariable("DSC_INV_MODEL") is { Length: > 0 } v ? v.Trim() : null;

    static (Game, ItemCategory, int) ModelKey(OwnedItem item) => (item.HeldIn, item.Item.Category, item.Item.Id);

    /// <summary>Equipment only (an arrow is a weapon row in DS3 but gets no render), and only where a part can exist.</summary>
    static bool HasRender(OwnedItem item) => ItemRender.HasRender(item.Category) && CodexModelAssets.MayHaveModel(item.Item.Category);

    Control BuildModelRow()
    {
        _modelRow = Ui.HBox(8);
        _modelRow.Visible = false;
        _modelGlyph = new PadGlyph(PadButton.RStick);
        var open = new Button
        {
            Text = "VIEW 3D MODEL", SizeFlagsHorizontal = SizeFlags.ExpandFill, FocusMode = FocusModeEnum.All,
            TooltipText = "See it turn on the Codex's stage (R3, V)", MouseDefaultCursorShape = CursorShape.PointingHand,
        };
        open.AddThemeFontSizeOverride("font_size", 15);
        open.Pressed += OpenModel;
        _modelRow.AddChild(_modelGlyph);
        _modelRow.AddChild(open);
        AddChild(new ModelKeys { Browser = this });
        return _modelRow;
    }

    /// <summary>
    /// Shows the row for <paramref name="item"/> once its part is known to exist. An unknown item is looked up after a
    /// short rest, so walking the grid with the d-pad loads nothing until the focus stops.
    /// </summary>
    void ShowModelAction(OwnedItem? item)
    {
        _modelProbe++;
        _modelRow.Visible = false;
        if (_debugModel != null && DebugModel()) return;
        if (item == null || !HasRender(item)) return;
        var key = ModelKey(item);
        if (_hasModel.TryGetValue(key, out bool has))
        {
            if (has) RevealModelRow(fade: false);
            return;
        }
        int probe = _modelProbe;
        GetTree().CreateTimer(0.15).Timeout += async () =>
        {
            if (probe != _modelProbe || !IsInstanceValid(this)) return;
            CodexModelAssets.ItemModel? model = null;
            try { model = await CodexModelAssets.ItemModelAsync(item.HeldIn, item.Item); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { }
            if (!IsInstanceValid(this)) return;
            _hasModel[key] = model != null;
            if (model != null) _lastModel = (key, model);
            if (probe == _modelProbe && model != null) RevealModelRow(fade: true);
        };
    }

    void RevealModelRow(bool fade)
    {
        _modelGlyph.Visible = PadInput.Device == InputDevice.Pad;
        _modelRow.Visible = true;
        if (!fade) return;
        _modelRow.Modulate = new Color(1, 1, 1, 0);
        _modelRow.CreateTween().TweenProperty(_modelRow, "modulate:a", 1f, 0.18f).SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.Out);
    }

    void OpenModel()
    {
        if (_gallery != null || _selected is not { } item || !HasRender(item)) return;
        var key = ModelKey(item);
        if (_hasModel.TryGetValue(key, out bool has) && !has) return;
        var ready = _lastModel is { } last && last.Key == key ? last.Model : null;
        var held = WorldStyle.For(item.HeldIn);
        string kind = InventoryData.Details(item.HeldIn, item.Item)?.Kind is { Length: > 0 } k ? k : OwnedItems.Label(item.Category);
        string subtitle = item.Ported ? $"{kind}  ·  from {WorldStyle.For(item.Origin).Title}, carried in {held.Realm}" : $"{kind}  ·  {held.Title}";
        _beforeGallery = GetViewport().GuiGetFocusOwner();
        _gallery = ModelGallery.Open(this, Shown(item), subtitle, WorldStyle.For(item.Origin).Glow,
            () => ready != null ? Task.FromResult<CodexModelAssets.ItemModel?>(ready) : CodexModelAssets.ItemModelAsync(item.HeldIn, item.Item));
        _gallery.Closed += () =>
        {
            _gallery = null;
            if (!IsVisibleInTree()) return;
            // Back where the player was: the control they opened it from, or the item's tile.
            var back = _beforeGallery is { } b && IsInstanceValid(b) && b.IsVisibleInTree() ? b : _tiles.FirstOrDefault(t => t.Item == _selected).Tile;
            if (back != null && PadInput.Device != InputDevice.Mouse) back.GrabFocus();
        };
    }

    /// <summary>Pad prompts while the gallery is open (true: nothing else applies), and R3 on a tile with a model.</summary>
    bool ModelHints(PadHints hints, Control? focus)
    {
        if (_gallery != null)
        {
            hints.Add(PadButton.B, "Back").Add(PadButton.RStick, "Turn");
            return true;
        }
        if (focus is ItemTile && _grid.IsAncestorOf(focus) && _modelRow.Visible) hints.Add(PadButton.RStick, "3D model");
        return false;
    }

    /// <summary>DSC_INV_MODEL: once the saves are read, selects the named item (or id) and opens its model.</summary>
    bool DebugModel()
    {
        if (_tiles.Count == 0 || !_roster.Loaded) return false;
        string want = _debugModel!;
        _debugModel = null;
        bool byId = int.TryParse(want, out int id);
        var hit = _tiles.FirstOrDefault(t => byId ? t.Item.Item.Id == id : string.Equals(Shown(t.Item), want, StringComparison.OrdinalIgnoreCase) || string.Equals(t.Item.Name, want, StringComparison.OrdinalIgnoreCase));
        if (hit.Tile == null && !byId) hit = _tiles.FirstOrDefault(t => Shown(t.Item).Contains(want, StringComparison.OrdinalIgnoreCase));
        if (hit.Tile == null)
        {
            GD.PushWarning($"DSC_INV_MODEL: no item \"{want}\" in this view (try DSC_INV_CATEGORY / DSC_INV_FILTER)");
            return false;
        }
        var (item, tile) = hit;
        Callable.From(() =>
        {
            if (!IsInstanceValid(tile)) return;
            tile.SetPressedNoSignal(true);
            Select(item);
            tile.GrabFocus();
            _scroll.EnsureControlVisible(tile);
            OpenWhenShown(item, 40);
        }).CallDeferred();
        return true;
    }

    /// <summary>Opens the gallery once the page is on screen (start-up shows and hides pages before the first one settles).</summary>
    void OpenWhenShown(OwnedItem item, int tries)
    {
        if (!IsInstanceValid(this) || _selected != item) return;
        if (IsVisibleInTree())
        {
            GD.Print($"DSC_INV_MODEL: opening {Shown(item)} ({item.HeldIn})");
            OpenModel();
        }
        else if (tries > 0) GetTree().CreateTimer(0.25).Timeout += () => OpenWhenShown(item, tries - 1);
    }

    /// <summary>R3 (or V) opens the selected item's model from the grid; the gallery itself closes on R3.</summary>
    sealed partial class ModelKeys : Node
    {
        public InventoryBrowser Browser = null!;

        public override void _EnterTree() => PadInput.DeviceChanged += Repaint;
        public override void _ExitTree() => PadInput.DeviceChanged -= Repaint;

        void Repaint()
        {
            if (IsInstanceValid(Browser._modelGlyph)) Browser._modelGlyph.Visible = PadInput.Device == InputDevice.Pad;
        }

        public override void _UnhandledInput(InputEvent e)
        {
            if (Browser._gallery != null || !Browser.IsVisibleInTree() || !Browser._modelRow.Visible) return;
            bool r3 = e is InputEventJoypadButton { ButtonIndex: JoyButton.RightStick, Pressed: true };
            bool v = e is InputEventKey { Keycode: Key.V, Pressed: true, Echo: false } && GetViewport().GuiGetFocusOwner() is not (LineEdit or TextEdit);
            if (!r3 && !v) return;
            Browser.OpenModel();
            GetViewport().SetInputAsHandled();
        }
    }
}
