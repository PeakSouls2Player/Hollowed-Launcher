using DSCollection.Core.Model;
using Godot;

namespace DSCollection.Launcher.UI.Shell;

/// <summary>
/// Each game's emblem, shown wherever the launcher names a game. The player's own art wins: themes\&lt;dsr|ds2|ds3&gt;\
/// emblem.png (an in-game item icon, which never ships with the launcher, see <see cref="ThemeAssets"/>); else the
/// drawn emblem in res://Assets/Emblems/ds1|ds2|ds3.svg. Read once per game.
/// </summary>
public static class GameEmblem
{
    static readonly Dictionary<Game, Texture2D?> Cache = new();

    public static Texture2D? For(Game game)
    {
        if (Cache.TryGetValue(game, out var cached)) return cached;
        var tex = FromTheme(game) ?? Builtin(game);
        Cache[game] = tex;
        return tex;
    }

    static Texture2D? FromTheme(Game game)
    {
        string path = Path.Combine(ThemeAssets.FolderOf(game), "emblem.png");
        if (!File.Exists(path)) return null;
        var img = Image.LoadFromFile(path);
        return img == null ? null : ImageTexture.CreateFromImage(img);
    }

    static Texture2D? Builtin(Game game)
    {
        string path = $"res://Assets/Emblems/{game switch { Game.Dsr => "ds1", Game.Ds2 => "ds2", _ => "ds3" }}.svg";
        return ResourceLoader.Exists(path) ? GD.Load<Texture2D>(path) : null;
    }

    /// <summary>The emblem as a square of <paramref name="size"/> px, kept in proportion and centered.</summary>
    public static TextureRect Rect(Game game, float size) => new()
    {
        Texture = For(game), CustomMinimumSize = new Vector2(size, size), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
        StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered, SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
        MouseFilter = Control.MouseFilterEnum.Ignore,
    };

    /// <summary>
    /// Puts the emblem before a button's text, at most <paramref name="size"/> px wide. With <paramref name="dimIdle"/>
    /// it is faded like a NavButton's text until the button is hovered or pressed.
    /// </summary>
    public static void OnButton(Button button, Game game, int size, bool dimIdle = false)
    {
        button.Icon = For(game);
        button.IconAlignment = HorizontalAlignment.Left;
        button.AddThemeConstantOverride("icon_max_width", size);
        if (!dimIdle) return;
        button.AddThemeColorOverride("icon_normal_color", new Color(1, 1, 1, 0.5f));
        button.AddThemeColorOverride("icon_focus_color", new Color(1, 1, 1, 0.5f));
    }
}
