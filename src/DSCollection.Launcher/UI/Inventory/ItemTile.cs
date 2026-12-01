using Godot;

namespace DSCollection.Launcher.UI.Inventory;

/// <summary>
/// A square tile for an equipment slot or an inventory item: the icon, the upgrade level in the corner, a diamond
/// when equipped, a faint caption when empty. Focusable, so a controller can walk the grid.
/// </summary>
public partial class ItemTile : Button
{
    readonly TextureRect _icon;
    readonly Label _corner, _empty;
    readonly TextureRect _mark;
    readonly UnusableMark _x;

    public ItemTile(float size, string emptyText = "")
    {
        ThemeTypeVariation = "SlotButton";
        CustomMinimumSize = new Vector2(size, size);
        ToggleMode = true;
        FocusMode = FocusModeEnum.All;
        MouseDefaultCursorShape = CursorShape.PointingHand;
        ClipContents = true;
        _empty = new Label { Text = emptyText, ThemeTypeVariation = "Caption", HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, AnchorRight = 1, AnchorBottom = 1, MouseFilter = MouseFilterEnum.Ignore };
        _empty.AddThemeColorOverride("font_color", new Color(LauncherTheme.TextDim, 0.45f));
        _empty.AddThemeFontSizeOverride("font_size", 10);
        AddChild(_empty);
        _icon = new TextureRect { AnchorRight = 1, AnchorBottom = 1, OffsetLeft = 4, OffsetTop = 4, OffsetRight = -4, OffsetBottom = -4, ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered, MouseFilter = MouseFilterEnum.Ignore };
        AddChild(_icon);
        _corner = new Label { AnchorLeft = 1, AnchorRight = 1, AnchorTop = 1, AnchorBottom = 1, OffsetLeft = -40, OffsetTop = -20, OffsetRight = -5, OffsetBottom = -2, HorizontalAlignment = HorizontalAlignment.Right, MouseFilter = MouseFilterEnum.Ignore };
        _corner.AddThemeFontOverride("font", LauncherTheme.Serif);
        _corner.AddThemeFontSizeOverride("font_size", 14);
        _corner.AddThemeColorOverride("font_color", LauncherTheme.Bone);
        _corner.AddThemeColorOverride("font_outline_color", Colors.Black);
        _corner.AddThemeConstantOverride("outline_size", 4);
        AddChild(_corner);
        _mark = new TextureRect { Texture = LauncherTheme.Diamond(9, LauncherTheme.Accent), Position = new Vector2(5, 5), Visible = false, MouseFilter = MouseFilterEnum.Ignore };
        AddChild(_mark);
        _x = new UnusableMark { AnchorTop = 1, AnchorBottom = 1, OffsetLeft = 4, OffsetTop = -24, OffsetRight = 24, OffsetBottom = -4, Visible = false, MouseFilter = MouseFilterEnum.Ignore };
        AddChild(_x);
    }

    public ItemTile() : this(72) { }

    /// <summary>Clears the tile to its empty look.</summary>
    public void Clear()
    {
        _icon.Texture = null;
        _corner.Text = "";
        _empty.Visible = true;
        _mark.Visible = false;
        _x.Visible = false;
    }

    public void SetItem(string corner, bool equipped)
    {
        _corner.Text = corner;
        _empty.Visible = false;
        _mark.Visible = equipped;
    }

    /// <summary>The games' crimson X: the character's stats fall short of the item's requirements.</summary>
    public void SetUnusable(bool unusable) => _x.Visible = unusable;

    public void SetIcon(Texture2D? texture)
    {
        _icon.Texture = texture;
        if (texture != null) _empty.Visible = false;
    }

    /// <summary>The icon shown, if one arrived (a drag's picture).</summary>
    public Texture2D? IconTexture => _icon.Texture;

    /// <summary>The upgrade or count in the corner.</summary>
    public string CornerText => _corner.Text;

    /// <summary>Drag and drop (Inventory side by side): what a drag from this tile carries (none: no drag), and drops on it.</summary>
    public Func<Variant>? DragData;
    public Func<Variant, bool>? CanDrop;
    public Action<Variant>? Drop;
    /// <summary>Keys and pad before the tile's own handling and focus moves: true takes the event.</summary>
    public Func<InputEvent, bool>? Nav;

    public override Variant _GetDragData(Vector2 atPosition) => DragData?.Invoke() ?? default;
    public override bool _CanDropData(Vector2 atPosition, Variant data) => CanDrop?.Invoke(data) ?? false;
    public override void _DropData(Vector2 atPosition, Variant data) => Drop?.Invoke(data);

    public override void _GuiInput(InputEvent e)
    {
        if (Nav?.Invoke(e) == true) AcceptEvent();
    }
}

/// <summary>A crimson X with a dark edge, drawn in the tile's bottom-left corner like the games' "cannot use" mark.</summary>
public partial class UnusableMark : Control
{
    public static readonly Color Crimson = new("c8202a");

    public override void _Draw()
    {
        var s = Size;
        float pad = 3;
        Vector2 a = new(pad, pad), b = new(s.X - pad, s.Y - pad), c = new(s.X - pad, pad), d = new(pad, s.Y - pad);
        foreach (var (w, color) in new[] { (6.5f, new Color(0, 0, 0, 0.85f)), (3.5f, Crimson) })
        {
            DrawLine(a, b, color, w, antialiased: true);
            DrawLine(c, d, color, w, antialiased: true);
        }
    }
}