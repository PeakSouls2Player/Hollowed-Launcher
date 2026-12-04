using Godot;

namespace DSCollection.Launcher.UI.Shell.Pad;

/// <summary>
/// The pad's cursor: gold corner marks with a soft glow that glide from one focused control to the next and breathe
/// while resting. Shown only to pad and keyboard players; large controls (the map, long lists) get a quiet inset edge.
/// </summary>
public partial class FocusFrame : Control
{
    Rect2 _rect, _target;
    float _alpha, _time;
    bool _placed, _big;

    public override void _Ready()
    {
        MouseFilter = MouseFilterEnum.Ignore;
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
    }

    public override void _Process(double delta)
    {
        float dt = (float)delta;
        _time += dt;
        var focus = GetViewport().GuiGetFocusOwner();
        bool show = PadInput.Device != InputDevice.Mouse && focus != null && focus.IsVisibleInTree() && Wants(focus) && Modulated(focus) > 0.5f;
        if (show)
        {
            _big = Big(focus!);
            var target = Clip(focus!, focus!.GetGlobalRect().Grow(_big ? -3 : 5));
            target.Position -= GetGlobalRect().Position;
            if (!_placed || _alpha < 0.05f) { _rect = target; _placed = true; }
            _target = target;
        }
        // Focus went to a control that draws its own (Home's menu, a text box): the corners go at once instead of
        // fading over it for a few frames where the last control was.
        if (!show && focus != null && !Wants(focus)) _alpha = 0;
        _alpha = Mathf.MoveToward(_alpha, show && _target.HasArea() ? 1 : 0, dt * 6);
        float k = 1 - Mathf.Exp(-18 * dt);
        _rect = new Rect2(_rect.Position.Lerp(_target.Position, k), _rect.Size.Lerp(_target.Size, k));
        QueueRedraw();
    }

    // Text boxes show their own caret and border; Home's worlds light up like a title-screen menu, and corners there
    // would sit on the realm line under the name. Controls with meta own_focus draw their own (Merchants' gold bar).
    static bool Wants(Control c) => c is not (TextEdit or LineEdit) && c.ThemeTypeVariation != "WorldButton" && !c.HasMeta("own_focus");

    /// <summary>A map or a long list: framed by a quiet edge inside it rather than the glowing corners.</summary>
    static bool Big(Control c)
    {
        var vp = c.GetViewportRect().Size;
        var r = c.GetGlobalRect();
        return r.Size.X * r.Size.Y >= vp.X * vp.Y * 0.18f || c is ItemList or Tree;
    }

    /// <summary>A fading page (between two pages) hides the frame with it.</summary>
    static float Modulated(Control c)
    {
        float a = 1;
        for (Node? n = c; n is CanvasItem item; n = n.GetParent()) a *= item.Modulate.A * item.SelfModulate.A;
        return a;
    }

    /// <summary>Keeps the frame inside the scroll box the control sits in.</summary>
    static Rect2 Clip(Control c, Rect2 r)
    {
        for (Node? n = c.GetParent(); n != null; n = n.GetParent())
            if (n is ScrollContainer s && s.IsVisibleInTree())
                r = r.Intersection(s.GetGlobalRect().Grow(4));
        return r;
    }

    public override void _Draw()
    {
        if (_alpha <= 0.01f || !_rect.HasArea()) return;
        float breathe = 0.78f + 0.22f * Mathf.Sin(_time * 2.6f);
        var gold = new Color(LauncherTheme.Accent, _alpha * breathe);
        var glow = new Color(LauncherTheme.Accent, 0.08f * _alpha);
        var r = _rect;
        if (_big)
        {
            DrawRect(r, new Color(LauncherTheme.Accent, 0.32f * _alpha * breathe), false, 1);
            float l = Mathf.Min(26, Mathf.Min(r.Size.X, r.Size.Y) / 4);
            Vector2[] cs = [r.Position, new(r.End.X, r.Position.Y), r.End, new(r.Position.X, r.End.Y)];
            Vector2[] ds = [new(1, 1), new(-1, 1), new(-1, -1), new(1, -1)];
            for (int i = 0; i < 4; i++)
            {
                DrawLine(cs[i], cs[i] + new Vector2(ds[i].X * l, 0), gold, 2);
                DrawLine(cs[i], cs[i] + new Vector2(0, ds[i].Y * l), gold, 2);
            }
            return;
        }
        // Soft glow: a few widening outlines.
        for (int i = 1; i <= 3; i++)
            DrawStyleBox(LauncherTheme.Box(new Color(0, 0, 0, 0), glow, 2, 4 + i * 2, 0), r.Grow(i * 2));
        DrawRect(r, new Color(LauncherTheme.Accent, 0.05f * _alpha));
        float len = Mathf.Min(14, Mathf.Min(r.Size.X, r.Size.Y) / 3);
        Vector2[] corners = [r.Position, new(r.End.X, r.Position.Y), r.End, new(r.Position.X, r.End.Y)];
        Vector2[] dirs = [new(1, 1), new(-1, 1), new(-1, -1), new(1, -1)];
        for (int i = 0; i < 4; i++)
        {
            var p = corners[i];
            DrawLine(p, p + new Vector2(dirs[i].X * len, 0), gold, 2);
            DrawLine(p, p + new Vector2(0, dirs[i].Y * len), gold, 2);
        }
    }
}
