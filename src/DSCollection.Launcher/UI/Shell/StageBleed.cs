using Godot;

namespace DSCollection.Launcher.UI.Shell;

/// <summary>
/// Home's bonfire scene carried on under the window's top and bottom bars, the way the games' own menus lie over the world:
/// the bars are translucent, and behind them this draws the strips of the stage that <see cref="CharacterView.Bleed"/>
/// renders past the view's top and bottom edges. It sits under the bars and over the backdrop, follows Home as it fades
/// or slides, and hides on any other page.
/// </summary>
public partial class StageBleed : Control
{
    /// <summary>The view whose stage to draw: Home's, while it has one.</summary>
    public Func<CharacterView?> View { get; init; } = () => null;

    /// <summary>How far the bars reach over the page area: the top bar's height and the bottom bar's.</summary>
    public Func<(float Top, float Bottom)> Bars { get; init; } = () => (0, 0);

    Rect2 _drawn;
    float _top, _bottom;

    public override void _Ready()
    {
        MouseFilter = MouseFilterEnum.Ignore;
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
    }

    public override void _Process(double delta)
    {
        var view = View();
        bool on = view != null && IsInstanceValid(view) && view.IsVisibleInTree();
        var (top, bottom) = Bars();
        if (on) view!.Bleed = Mathf.Max(top, bottom);
        on = on && view!.StageBleed > 0;
        if (Visible != on) Visible = on;
        if (!on) return;
        // As faded as the view is: Home's page fade and the chrome's own fade over a game or behind the curtain.
        float alpha = 1;
        for (Node? n = view; n != null && n != GetParent(); n = n.GetParent())
            if (n is CanvasItem c) alpha *= c.Modulate.A * c.SelfModulate.A;
        Modulate = new Color(1, 1, 1, alpha);
        var rect = view.GetGlobalRect();
        rect.Position -= GetGlobalRect().Position;
        if (rect != _drawn || top != _top || bottom != _bottom)
        {
            _drawn = rect;
            _top = top;
            _bottom = bottom;
            QueueRedraw();
        }
    }

    public override void _Draw()
    {
        if (View() is not { } view || !IsInstanceValid(view) || view.StageBleed <= 0) return;
        var tex = view.StageTexture;
        var full = tex.GetSize();
        float bleed = view.StageBleed;
        float k = full.Y / (_drawn.Size.Y + 2 * bleed);
        // Above: the last _top pixels of the bleed, flush with the view's top edge. Below: the first _bottom pixels under it.
        float top = Mathf.Min(_top, bleed), bottom = Mathf.Min(_bottom, bleed);
        DrawTextureRectRegion(tex, new Rect2(_drawn.Position.X, _drawn.Position.Y - top, _drawn.Size.X, top),
            new Rect2(0, (bleed - top) * k, full.X, top * k));
        DrawTextureRectRegion(tex, new Rect2(_drawn.Position.X, _drawn.End.Y, _drawn.Size.X, bottom),
            new Rect2(0, (bleed + _drawn.Size.Y) * k, full.X, bottom * k));
    }
}
