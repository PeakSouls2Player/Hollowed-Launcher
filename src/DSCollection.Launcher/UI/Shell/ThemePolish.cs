using Godot;

namespace DSCollection.Launcher.UI.Shell;

/// <summary>
/// The finishing layer on <see cref="LauncherTheme"/>: every plain control (labels, buttons, drop-downs, text fields,
/// menus, tooltips) speaks the launcher's own type instead of the system's UI font, so no page falls back to a stock
/// desktop look. Plain text is EB Garamond; buttons are Cinzel with light tracking, like the title-screen entries.
/// Pages that set their own font or type variation keep it.
/// </summary>
public static class ThemePolish
{
    /// <summary>Cinzel with light tracking: compact enough for small buttons, still the launcher's display face.</summary>
    static Font ButtonFont { get; } = Tracked(LauncherTheme.Display, 1);

    public static void Apply(Theme t)
    {
        t.DefaultFont = LauncherTheme.Serif;
        t.DefaultFontSize = 17;

        foreach (var type in new[] { "Button", "OptionButton", "MenuButton" })
        {
            t.SetFont("font", type, ButtonFont);
            t.SetFontSize("font_size", type, 14);
            t.SetColor("font_color", type, LauncherTheme.Bone);
            t.SetColor("font_focus_color", type, LauncherTheme.Bone);
            t.SetConstant("h_separation", type, 8);
        }
        foreach (var state in new[] { "normal", "hover", "pressed", "disabled", "focus" })
            if (t.GetStylebox(state, "Button") is StyleBoxFlat sb) { sb.ContentMarginLeft = sb.ContentMarginRight = 14; sb.ContentMarginTop = sb.ContentMarginBottom = 9; }
        // Small notes and empty states stay readable at a glance.
        t.SetFontSize("font_size", "DimLabel", 14);
        // A drop-down shows a value (a character, a preset, a save), not a command: serif reads better there.
        t.SetFont("font", "OptionButton", LauncherTheme.Serif);
        t.SetFontSize("font_size", "OptionButton", 16);
        t.SetIcon("arrow", "OptionButton", Chevron(10, LauncherTheme.AccentDim.Lightened(0.3f)));

        t.SetFont("font", "LineEdit", LauncherTheme.Serif);
        t.SetFontSize("font_size", "LineEdit", 16);
        t.SetColor("font_color", "LineEdit", LauncherTheme.Bone);
        t.SetColor("selection_color", "LineEdit", new Color(LauncherTheme.Accent, 0.28f));

        t.SetFont("font", "PopupMenu", LauncherTheme.Serif);
        t.SetFontSize("font_size", "PopupMenu", 16);
        t.SetColor("font_color", "PopupMenu", LauncherTheme.Text);
        t.SetColor("font_hover_color", "PopupMenu", LauncherTheme.Bone);
        t.SetStylebox("hover", "PopupMenu", LauncherTheme.Box(new Color("2a2318"), LauncherTheme.AccentDim, 1, 1, 4));
        t.SetConstant("v_separation", "PopupMenu", 8);
        t.SetConstant("item_start_padding", "PopupMenu", 10);
        t.SetConstant("item_end_padding", "PopupMenu", 14);

        t.SetFont("font", "TooltipLabel", LauncherTheme.Serif);
        t.SetFontSize("font_size", "TooltipLabel", 16);
        t.SetColor("font_color", "TooltipLabel", LauncherTheme.Bone);

        foreach (var type in new[] { "CheckBox" })
        {
            t.SetFont("font", type, LauncherTheme.Serif);
            t.SetFontSize("font_size", type, 17);
            t.SetColor("font_hover_color", type, LauncherTheme.Bone);
        }

        t.SetFont("normal_font", "RichTextLabel", LauncherTheme.Serif);
        t.SetFont("italics_font", "RichTextLabel", LauncherTheme.SerifItalic);
        t.SetFontSize("normal_font_size", "RichTextLabel", 17);
        t.SetFontSize("italics_font_size", "RichTextLabel", 17);
        t.SetFontSize("bold_font_size", "RichTextLabel", 17);
    }

    static Font Tracked(Font font, int glyphSpacing)
    {
        if (font is not FontVariation v) return font;
        var copy = (FontVariation)v.Duplicate();
        copy.SetSpacing(TextServer.SpacingType.Glyph, glyphSpacing);
        return copy;
    }

    /// <summary>A thin down chevron for drop-downs (the stock arrow is a solid grey triangle).</summary>
    static ImageTexture Chevron(int size, Color color)
    {
        int h = size / 2 + 2;
        var img = Image.CreateEmpty(size, h, false, Image.Format.Rgba8);
        float c = (size - 1) / 2f;
        for (int y = 0; y < h; y++)
            for (int x = 0; x < size; x++)
            {
                // Distance to the two strokes of a "v" from (0,0) to (c, c) to (size-1, 0), 1.4 px wide.
                float d = Mathf.Abs((y + 0.5f) - (c - Mathf.Abs(x - c)) * (h - 1) / c);
                float a = Mathf.Clamp(1.4f - d, 0, 1);
                img.SetPixel(x, y, new Color(color, color.A * a));
            }
        return ImageTexture.CreateFromImage(img);
    }
}
