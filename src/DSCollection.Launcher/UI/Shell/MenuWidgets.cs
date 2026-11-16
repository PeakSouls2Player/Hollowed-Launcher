using Godot;

namespace DSCollection.Launcher.UI.Shell;

/// <summary>
/// The games' option rows on the launcher's stock widgets (applied over <see cref="MenuStyle"/>), so no page shows a
/// phone-style switch or a boxed drop-down:
/// <list type="bullet">
/// <item>a toggle is a row of text with a small diamond at its end, lit gold when on and hollow when off (the games mark
/// a chosen entry with a lit mark, never a sliding pill);</item>
/// <item>a drop-down is a value on a thin underline with a small chevron, lit by the ember glow when chosen, as a value
/// in the games' option lists; its list opens on the framed plate;</item>
/// <item>a text field is a dark well on the same underline.</item>
/// </list>
/// </summary>
public static class MenuWidgets
{
    public static void Apply(Theme t)
    {
        var on = Mark(18, lit: true);
        var off = Mark(18, lit: false);
        var onDim = Mark(18, lit: true, alpha: 0.4f);
        var offDim = Mark(18, lit: false, alpha: 0.4f);
        foreach (var type in new[] { "CheckButton", "CheckBox" })
        {
            foreach (var name in new[] { "checked", "checked_mirrored", "radio_checked" }) t.SetIcon(name, type, on);
            foreach (var name in new[] { "unchecked", "unchecked_mirrored", "radio_unchecked" }) t.SetIcon(name, type, off);
            foreach (var name in new[] { "checked_disabled", "checked_disabled_mirrored", "radio_checked_disabled" }) t.SetIcon(name, type, onDim);
            foreach (var name in new[] { "unchecked_disabled", "unchecked_disabled_mirrored", "radio_unchecked_disabled" }) t.SetIcon(name, type, offDim);
            t.SetConstant("h_separation", type, 10);
        }

        // A value on an underline; the glow when it has the cursor.
        t.SetStylebox("normal", "OptionButton", Underline(0.55f));
        t.SetStylebox("disabled", "OptionButton", Underline(0.25f));
        t.SetStylebox("hover", "OptionButton", Lit(0.6f));
        t.SetStylebox("focus", "OptionButton", Lit(0.85f));
        t.SetStylebox("pressed", "OptionButton", Lit(1f));
        t.SetStylebox("hover_pressed", "OptionButton", Lit(1f));
        t.SetConstant("arrow_margin", "OptionButton", 6);

        t.SetStylebox("normal", "LineEdit", Well(0.35f));
        t.SetStylebox("focus", "LineEdit", Well(0.9f));
        t.SetStylebox("read_only", "LineEdit", Well(0.2f));
    }

    /// <summary>The toggle's mark: a diamond, filled and haloed when lit, a thin outline when not.</summary>
    static ImageTexture Mark(int size, bool lit, float alpha = 1f)
    {
        var img = Image.CreateEmpty(size, size, false, Image.Format.Rgba8);
        float c = (size - 1) / 2f, r = size * 0.3f;
        var gold = new Color(LauncherTheme.Accent.Lightened(0.15f), 1);
        var rim = new Color(LauncherTheme.Text, 0.55f);
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                float d = Mathf.Abs(x - c) + Mathf.Abs(y - c);
                float fill = Mathf.Clamp(r - d + 0.5f, 0, 1);
                float edge = Mathf.Clamp(1.1f - Mathf.Abs(d - r), 0, 1);
                float halo = lit ? Mathf.Clamp(1 - (d - r) / (size * 0.22f), 0, 1) * 0.35f : 0;
                Color px = lit
                    ? new Color(gold, Mathf.Max(fill, halo))
                    : new Color(rim, edge * rim.A);
                img.SetPixel(x, y, new Color(px, px.A * alpha));
            }
        return ImageTexture.CreateFromImage(img);
    }

    static StyleBoxFlat Underline(float strength)
    {
        var sb = new StyleBoxFlat { BgColor = new Color(0, 0, 0, 0.22f), BorderColor = new Color(LauncherTheme.Accent, 0.5f * strength), AntiAliasing = false };
        sb.BorderWidthBottom = 1;
        sb.ContentMarginLeft = 24; sb.ContentMarginRight = 8;
        sb.ContentMarginTop = 6; sb.ContentMarginBottom = 7;
        return sb;
    }

    static StyleBox Lit(float strength)
    {
        var sb = MenuStyle.RowGlow(strength);
        sb.ContentMarginLeft = 24; sb.ContentMarginRight = 8;
        sb.ContentMarginTop = 6; sb.ContentMarginBottom = 7;
        return sb;
    }

    static StyleBoxFlat Well(float strength)
    {
        var sb = new StyleBoxFlat { BgColor = new Color(0, 0, 0, 0.42f), BorderColor = new Color(LauncherTheme.Accent, 0.25f + 0.45f * strength), AntiAliasing = false };
        sb.BorderWidthBottom = 1;
        sb.ContentMarginLeft = 10; sb.ContentMarginRight = 10;
        sb.ContentMarginTop = 6; sb.ContentMarginBottom = 7;
        return sb;
    }
}

/// <summary>
/// A drop-down as the games show an option's value: the value between two small arrows, "‹ Bonfire scene ›". Left and
/// right change it in place on a pad or the keyboard, as in the games' option lists; a click (or A) still opens the
/// whole list. Every OptionButton that enters the tree is dressed this way; meta "plain_option" opts one out.
/// </summary>
public partial class OptionRows : Node
{
    static ImageTexture? _left, _right;

    public override void _Ready()
    {
        _left ??= Arrow(left: true);
        _right ??= Arrow(left: false);
        GetTree().NodeAdded += Adopt;
        Sweep(GetTree().Root);
    }

    public override void _ExitTree() => GetTree().NodeAdded -= Adopt;

    static void Sweep(Node node)
    {
        Adopt(node);
        foreach (var child in node.GetChildren()) Sweep(child);
    }

    static void Adopt(Node node)
    {
        if (node is not OptionButton option || option.HasMeta("plain_option") || option.HasMeta("option_row")) return;
        option.SetMeta("option_row", true);
        option.Alignment = HorizontalAlignment.Center;
        option.AddThemeIconOverride("arrow", _right);
        option.AddThemeConstantOverride("arrow_margin", 8);
        // The left arrow: a mark on the button, level with its text.
        var mark = new TextureRect
        {
            Texture = _left, StretchMode = TextureRect.StretchModeEnum.KeepCentered, MouseFilter = Control.MouseFilterEnum.Ignore,
            AnchorTop = 0, AnchorBottom = 1, OffsetLeft = 8, OffsetRight = 8 + 8,
        };
        option.AddChild(mark);
        option.GuiInput += e =>
        {
            int dir = e.IsActionPressed("ui_left", true) ? -1 : e.IsActionPressed("ui_right", true) ? 1 : 0;
            if (dir == 0 || option.Disabled || option.ItemCount < 2) return;
            int at = option.Selected;
            for (int n = 0; n < option.ItemCount; n++)
            {
                at = ((at + dir) % option.ItemCount + option.ItemCount) % option.ItemCount;
                if (!option.IsItemDisabled(at) && !option.IsItemSeparator(at)) break;
            }
            if (at != option.Selected)
            {
                option.Select(at);
                option.EmitSignal(OptionButton.SignalName.ItemSelected, at);
            }
            option.AcceptEvent();
        };
    }

    /// <summary>A thin "‹" or "›", 8 x 12, in worn gold.</summary>
    static ImageTexture Arrow(bool left)
    {
        const int w = 8, h = 12;
        var img = Image.CreateEmpty(w, h, false, Image.Format.Rgba8);
        var colour = LauncherTheme.Accent.Lightened(0.1f);
        float mid = (h - 1) / 2f;
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                // The stroke runs from the outer tip at mid height to the inner ends at top and bottom.
                float t = Mathf.Abs(y - mid) / mid;
                float sx = left ? 1 + t * (w - 3) : (w - 2) - t * (w - 3);
                float a = Mathf.Clamp(1.3f - Mathf.Abs(x - sx), 0, 1);
                img.SetPixel(x, y, new Color(colour, a));
            }
        return ImageTexture.CreateFromImage(img);
    }
}
