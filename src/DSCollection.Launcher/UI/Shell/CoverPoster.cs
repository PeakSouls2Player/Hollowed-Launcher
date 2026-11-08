using DSCollection.Core.Model;
using Godot;

namespace DSCollection.Launcher.UI.Shell;

/// <summary>
/// The chosen world's cover, flat in a thin frame beside Home's world list, level with the chosen title. A new world
/// crossfades in with a short glide to its row; a world without a cover (themes\&lt;game&gt;\boxart.*) shows none.
/// The whole cover always shows, logo included: the frame takes the picture's own shape (the Steam covers are 2:3, a
/// player's own box scan may be squarer) and the picture is fitted inside it, never cropped.
/// Static between changes, so it costs nothing to draw at rest.
/// </summary>
public partial class CoverPoster : Control
{
    public const float Width = 150, Margin = 4;

    /// <summary>The frame's height for <paramref name="game"/>'s cover: its own aspect at <see cref="Width"/>, within reason.</summary>
    public static float HeightFor(Game game)
    {
        float inner = Width - 2 * Margin;
        var tex = ThemeAssets.BoxArt(game);
        float ratio = tex is { } t && t.GetWidth() > 0 ? (float)t.GetHeight() / t.GetWidth() : 1.5f;
        return Mathf.Round(inner * Math.Clamp(ratio, 0.6f, 1.6f) + 2 * Margin);
    }

    TextureRect _art = null!, _old = null!;
    PanelContainer _frame = null!;
    Game? _shown;
    Tween? _tween;

    public override void _Ready()
    {
        MouseFilter = MouseFilterEnum.Ignore;
        Size = CustomMinimumSize = new Vector2(Width, Width * 1.5f);
        Modulate = new Color(1, 1, 1, 0);

        var style = LauncherTheme.Box(new Color(0.03f, 0.028f, 0.025f, 0.9f), new Color(LauncherTheme.Accent, 0.45f), 1, 2, 0);
        style.ShadowColor = new Color(0, 0, 0, 0.55f);
        style.ShadowSize = 18;
        style.ShadowOffset = new Vector2(0, 8);
        style.SetContentMarginAll(Margin);
        _frame = new PanelContainer { MouseFilter = MouseFilterEnum.Ignore };
        _frame.AddThemeStyleboxOverride("panel", style);
        _frame.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(_frame);

        var stack = new Control { MouseFilter = MouseFilterEnum.Ignore, ClipContents = true };
        _frame.AddChild(stack);
        TextureRect Art() => new()
        {
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            MouseFilter = MouseFilterEnum.Ignore, AnchorRight = 1, AnchorBottom = 1, TextureFilter = TextureFilterEnum.LinearWithMipmaps,
        };
        stack.AddChild(_old = Art());
        stack.AddChild(_art = Art());
    }

    /// <summary>Shows <paramref name="game"/>'s cover with its top-left at <paramref name="at"/> (glides there if already showing).</summary>
    public void ShowAt(Game game, Vector2 at)
    {
        var tex = ThemeAssets.BoxArt(game);
        if (tex == null) { Fade(); return; }
        _tween?.Kill();
        _tween = CreateTween().SetParallel();
        float seconds = Accessibility.Seconds(0.35f);
        bool first = Modulate.A < 0.05f;
        var size = new Vector2(Width, HeightFor(game));
        if (first) { Position = at + new Vector2(-12, 0); Size = CustomMinimumSize = size; }
        _tween.TweenProperty(this, "modulate:a", 1f, seconds).SetTrans(Tween.TransitionType.Sine);
        _tween.TweenProperty(this, "position", at, seconds).SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.Out);
        if (!first && size != Size)
        {
            CustomMinimumSize = new Vector2(Width, Math.Min(Size.Y, size.Y));
            _tween.TweenProperty(this, "size", size, seconds).SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.Out);
        }
        if (_shown == game && _art.Texture == tex) return;
        _shown = game;
        _old.Texture = first ? null : _art.Texture;
        _art.Texture = tex;
        _art.Modulate = new Color(1, 1, 1, first ? 1 : 0);
        if (!first) _tween.TweenProperty(_art, "modulate:a", 1f, seconds).SetTrans(Tween.TransitionType.Sine);
    }

    /// <summary>Fades the cover out (no world chosen, or the chosen one has no cover).</summary>
    public void Fade()
    {
        if (Modulate.A <= 0.001f) return;
        _tween?.Kill();
        _tween = CreateTween();
        _tween.TweenProperty(this, "modulate:a", 0f, Accessibility.Seconds(0.3f));
    }
}
