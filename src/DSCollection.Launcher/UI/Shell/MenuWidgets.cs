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
        sb.ContentMarginLeft = 10; sb.ContentMarginRight = 8;
        sb.ContentMarginTop = 6; sb.ContentMarginBottom = 7;
        return sb;
    }

    static StyleBox Lit(float strength)
    {
        var sb = MenuStyle.RowGlow(strength);
        sb.ContentMarginLeft = 10; sb.ContentMarginRight = 8;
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
