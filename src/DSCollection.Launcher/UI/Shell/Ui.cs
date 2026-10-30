using Godot;

namespace DSCollection.Launcher.UI.Shell;

/// <summary>Small layout helpers shared by the shell's pages.</summary>
static partial class Ui
{
    public static MarginContainer Margin(Control child, int left, int top, int right, int bottom)
    {
        var m = new MarginContainer();
        m.AddThemeConstantOverride("margin_left", left);
        m.AddThemeConstantOverride("margin_top", top);
        m.AddThemeConstantOverride("margin_right", right);
        m.AddThemeConstantOverride("margin_bottom", bottom);
        m.AddChild(child);
        return m;
    }

    public static VBoxContainer VBox(int separation) { var b = new VBoxContainer(); b.AddThemeConstantOverride("separation", separation); return b; }

    public static HBoxContainer HBox(int separation) { var b = new HBoxContainer(); b.AddThemeConstantOverride("separation", separation); return b; }

    public static Label Label(string text, string variation, HorizontalAlignment align = HorizontalAlignment.Left) =>
        new() { Text = text, ThemeTypeVariation = variation, HorizontalAlignment = align, VerticalAlignment = VerticalAlignment.Center };

    public static Control Spacer(bool horizontal = true) =>
        new() { SizeFlagsHorizontal = horizontal ? Control.SizeFlags.ExpandFill : Control.SizeFlags.Fill, SizeFlagsVertical = horizontal ? Control.SizeFlags.Fill : Control.SizeFlags.ExpandFill, MouseFilter = Control.MouseFilterEnum.Ignore };

    /// <summary>A thin gold rule that fades out at both ends, with a diamond in the middle when <paramref name="jewel"/>.</summary>
    public static Control Rule(float width, bool jewel = false) => new RuleLine { CustomMinimumSize = new Vector2(width, 14), Jewel = jewel };

    sealed partial class RuleLine : Control
    {
        public bool Jewel;

        public override void _Draw()
        {
            float y = Size.Y / 2, w = Size.X;
            const int steps = 24;
            for (int i = 0; i < steps; i++)
            {
                float a = Mathf.Sin(Mathf.Pi * (i + 0.5f) / steps);
                DrawLine(new Vector2(w * i / steps, y), new Vector2(w * (i + 1) / steps, y), new Color(LauncherTheme.Accent, 0.55f * a), 1);
            }
            if (Jewel)
            {
                var c = new Vector2(w / 2, y);
                DrawColoredPolygon([c + new Vector2(0, -5), c + new Vector2(5, 0), c + new Vector2(0, 5), c + new Vector2(-5, 0)], LauncherTheme.Accent);
            }
        }
    }

    /// <summary>Fades and slides a page in. With reduced motion: fade only.</summary>
    public static void EnterPage(Control page, bool reduceMotion, float dx = 28)
    {
        page.Modulate = new Color(1, 1, 1, 0);
        var tween = page.CreateTween().SetParallel();
        tween.TweenProperty(page, "modulate:a", 1f, 0.38f).SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.Out);
        if (!reduceMotion)
        {
            page.Position = new Vector2(dx, 0);
            tween.TweenProperty(page, "position:x", 0f, 0.45f).SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.Out);
        }
    }

    public static Tween LeavePage(Control page, bool reduceMotion, float dx = -28)
    {
        var tween = page.CreateTween().SetParallel();
        tween.TweenProperty(page, "modulate:a", 0f, 0.18f).SetTrans(Tween.TransitionType.Sine);
        if (!reduceMotion)
            tween.TweenProperty(page, "position:x", dx, 0.2f).SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.In);
        return tween;
    }
}
