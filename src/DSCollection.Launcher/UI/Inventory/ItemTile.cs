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
    }

    public ItemTile() : this(72) { }

    /// <summary>Clears the tile to its empty look.</summary>
    public void Clear()
    {
        _icon.Texture = null;
        _corner.Text = "";
        _empty.Visible = true;
        _mark.Visible = false;
    }

    public void SetItem(string corner, bool equipped)
    {
        _corner.Text = corner;
        _empty.Visible = false;
        _mark.Visible = equipped;
    }

    public void SetIcon(Texture2D? texture)
    {
        _icon.Texture = texture;
        if (texture != null) _empty.Visible = false;
    }
}
