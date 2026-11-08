using DSCollection.Core.Model;
using Godot;

namespace DSCollection.Launcher.UI.Shell;

/// <summary>
/// The chosen world's cover, flat in a thin frame beside Home's world list, level with the chosen title. A new world
/// crossfades in with a short glide to its row; a world without a cover (themes\&lt;game&gt;\boxart.*) shows none.
/// Static between changes, so it costs nothing to draw at rest.
/// </summary>
public partial class CoverPoster : Control
{
    public const float Width = 150, Height = 225;

    TextureRect _art = null!, _old = null!;
    PanelContainer _frame = null!;
    Game? _shown;
    Tween? _tween;

    public override void _Ready()
    {
        MouseFilter = MouseFilterEnum.Ignore;
        Size = CustomMinimumSize = new Vector2(Width, Height);
        Modulate = new Color(1, 1, 1, 0);

        var style = LauncherTheme.Box(new Color(0.03f, 0.028f, 0.025f, 0.9f), new Color(LauncherTheme.Accent, 0.45f), 1, 2, 0);
        style.ShadowColor = new Color(0, 0, 0, 0.55f);
        style.ShadowSize = 18;
        style.ShadowOffset = new Vector2(0, 8);
        style.SetContentMarginAll(4);
        _frame = new PanelContainer { MouseFilter = MouseFilterEnum.Ignore };
        _frame.AddThemeStyleboxOverride("panel", style);
        _frame.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(_frame);

        var stack = new Control { MouseFilter = MouseFilterEnum.Ignore, ClipContents = true };
        _frame.AddChild(stack);
        TextureRect Art() => new()
        {
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCovered,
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
        if (first) Position = at + new Vector2(-12, 0);
        _tween.TweenProperty(this, "modulate:a", 1f, seconds).SetTrans(Tween.TransitionType.Sine);
        _tween.TweenProperty(this, "position", at, seconds).SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.Out);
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
