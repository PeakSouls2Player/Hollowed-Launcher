using Godot;

namespace DSCollection.Launcher.UI;

/// <summary>
/// The launcher's look, built in code: smoked-glass panels over the shell's backdrop, bone-white text, a muted gold
/// accent, Cinzel for titles and navigation, EB Garamond for headings (both OFL, in Assets/Fonts). Set on the root
/// Control; every page inherits it. HeaderLarge and HeaderSmall are defined so the Multiplayer tab's labels match.
/// </summary>
public static class LauncherTheme
{
    public static readonly Color Background = new("0b0a09");
    // Panels are translucent so the backdrop and its firelight show through.
    public static readonly Color Panel = new(0.07f, 0.063f, 0.05f, 0.82f);
    public static readonly Color PanelRaised = new(0.11f, 0.098f, 0.08f, 0.88f);
    public static readonly Color Border = new(0.85f, 0.72f, 0.5f, 0.16f);
    public static readonly Color Bone = new("e8dcc4");
    public static readonly Color Text = new("d8d0c0");
    public static readonly Color TextDim = new("8f8676");
    public static readonly Color Accent = new("c9a55c");
    public static readonly Color AccentDim = new("6e5a33");
    /// <summary>Bad, worse, unmet, warnings. Follows Settings, Accessibility, Colour vision (<see cref="SetColorVision"/>).</summary>
    public static Color Danger { get; private set; } = new("d07a5c");
    /// <summary>Good, better, met. Follows Settings, Accessibility, Colour vision.</summary>
    public static Color Good { get; private set; } = new("8fc27a");

    /// <summary>The good / bad pair for a kind of colour vision: green and red as designed, or pairs that stay apart.</summary>
    public static void SetColorVision(Shell.ColorVision vision) => (Good, Danger) = vision switch
    {
        Shell.ColorVision.RedGreen => (new Color("5aaee6"), new Color("e8892f")),
        Shell.ColorVision.BlueYellow => (new Color("4ec6cc"), new Color("e0607e")),
        _ => (new Color("8fc27a"), new Color("d07a5c")),
    };

    /// <summary>EB Garamond (headings, values), falling back to the system's Garamond.</summary>
    public static Font Serif { get; } = Bundled("EBGaramond.ttf", 500, 0) ?? new SystemFont
    {
        FontNames = ["Garamond", "EB Garamond", "Cormorant Garamond", "Georgia", "Times New Roman", "serif"],
        FontWeight = 500,
    };

    /// <summary>
    /// The heading face. It was Cinzel in tracked capitals; since the overhaul of 2026-11-16 headings, navigation and
    /// buttons are EB Garamond in mixed case, as the games set their menus. The name stays for the pages that ask for it.
    /// </summary>
    public static Font Display { get; } = Bundled("EBGaramond.ttf", 500, 0) ?? Serif;

    /// <summary>The caption face: EB Garamond as well (it was Cinzel with very wide tracking).</summary>
    public static Font DisplayWide { get; } = Bundled("EBGaramond.ttf", 500, 0) ?? Serif;

    /// <summary>Cinzel, wide-tracked capitals: only the wordmark (the title screen and the bonfire menu) is set in it.</summary>
    public static Font Wordmark { get; } = Bundled("Cinzel.ttf", 500, 3) ?? Serif;

    /// <summary>Cinzel with very wide tracking, for the wordmark's second line.</summary>
    public static Font WordmarkWide { get; } = Bundled("Cinzel.ttf", 500, 5) ?? Serif;

    public static Font SerifItalic { get; } = Bundled("EBGaramond-Italic.ttf", 400, 0) ?? Serif;

    static Font? Bundled(string file, int weight, int tracking)
    {
        string path = $"res://Assets/Fonts/{file}";
        if (!ResourceLoader.Exists(path)) return null;
        var font = ResourceLoader.Load<FontFile>(path);
        if (font == null) return null;
        var v = new FontVariation { BaseFont = font };
        var ts = TextServerManager.Singleton.GetPrimaryInterface();
        v.VariationOpentype = new Godot.Collections.Dictionary { [ts.NameToTag("wght")] = weight };
        if (tracking != 0) v.SetSpacing(TextServer.SpacingType.Glyph, tracking);
        return v;
    }

    public static Font Sans { get; } = new SystemFont
    {
        FontNames = ["Segoe UI", "Noto Sans", "Helvetica", "Arial", "sans-serif"],
    };

    public static StyleBoxFlat Box(Color bg, Color? border = null, int borderWidth = 1, int radius = 2, float margin = 8)
    {
        var sb = new StyleBoxFlat { BgColor = bg, BorderColor = border ?? Border, AntiAliasing = true };
        sb.SetBorderWidthAll(borderWidth);
        sb.SetCornerRadiusAll(radius);
        sb.SetContentMarginAll(margin);
        return sb;
    }

    // The panel looks that go translucent over a running game, and their full colours while they are.
    static readonly (string Name, string Type)[] OverlayPanels =
    [
        ("panel", "PanelContainer"), ("panel", "Panel"), ("panel", "RaisedPanel"), ("panel", "BarPanel"), ("panel", "ItemList"),
        ("panel", "TabContainer"), ("panel", "Card"), ("panel", "CardFelled"), ("panel", "CardDim"),
    ];
    static readonly Dictionary<StyleBox, Color> SolidPanels = [];

    /// <summary>
    /// Over a running game (the launcher as an overlay): panels and cards let the live game read through; off: as made.
    /// The theme's style boxes are shared, so every page follows. Only their fill's alpha changes, never a size: the
    /// boxes change with their signals blocked and what is on screen under <paramref name="redrawRoot"/> is redrawn.
    /// Through the signals, each box's change went to the theme and from there to every control of every page (theme
    /// changed: caches, minimum sizes, layout, text shaped again), nine times over: about 0.5-0.9 s on the main thread
    /// before the first frame, each time the launcher came up over the game and again as it went away. A control out of
    /// sight now redraws as it comes into view (Godot redraws an item when it is shown).
    /// </summary>
    public static void SetOverlayLook(Theme theme, bool on, Node redrawRoot)
    {
        bool changed = false;
        foreach (var (name, type) in OverlayPanels)
        {
            if (!theme.HasStylebox(name, type)) continue;
            var style = theme.GetStylebox(name, type);
            style.SetBlockSignals(true);
            // Flat boxes fade their fill; the menu plates (MenuStyle) fade the whole plate.
            switch (style)
            {
                case StyleBoxFlat box:
                    if (on)
                    {
                        if (!SolidPanels.TryGetValue(box, out var solid)) SolidPanels[box] = solid = box.BgColor;
                        box.BgColor = solid with { A = solid.A * 0.6f };
                        changed = true;
                    }
                    else if (SolidPanels.Remove(box, out var solid)) { box.BgColor = solid; changed = true; }
                    break;
                case StyleBoxTexture plate:
                    if (on)
                    {
                        if (!SolidPanels.TryGetValue(plate, out var solid)) SolidPanels[plate] = solid = plate.ModulateColor;
                        plate.ModulateColor = solid with { A = solid.A * 0.6f };
                        changed = true;
                    }
                    else if (SolidPanels.Remove(plate, out var solid)) { plate.ModulateColor = solid; changed = true; }
                    break;
            }
            style.SetBlockSignals(false);
        }
        if (changed) RedrawShown(redrawRoot);
    }

    /// <summary>Queues a redraw of every item shown under <paramref name="node"/> (hidden branches redraw when shown).</summary>
    static void RedrawShown(Node node)
    {
        if (node is CanvasItem item)
        {
            if (!item.Visible) return;
            item.QueueRedraw();
        }
        foreach (var child in node.GetChildren(includeInternal: true)) RedrawShown(child);
    }
    public static Theme Create()
    {
        var t = new Theme { DefaultFont = Sans, DefaultFontSize = 15 };

        foreach (var type in new[] { "Label", "Button", "LineEdit", "ItemList", "OptionButton", "CheckBox", "CheckButton", "TabContainer", "TabBar", "RichTextLabel", "PopupMenu", "TooltipLabel" })
        {
            t.SetColor("font_color", type, Text);
        }
        t.SetColor("default_color", "RichTextLabel", Text);

        // Panels
        t.SetStylebox("panel", "PanelContainer", Box(Panel));
        t.SetStylebox("panel", "Panel", Box(Panel));
        t.SetTypeVariation("RaisedPanel", "PanelContainer");
        t.SetStylebox("panel", "RaisedPanel", Box(PanelRaised));
        t.SetTypeVariation("BarPanel", "PanelContainer");
        t.SetStylebox("panel", "BarPanel", Box(new Color("100e0b"), Border, 0, 0, 10));

        // Buttons
        var normal = Box(PanelRaised, Border, 1, 2, 8);
        var hover = Box(new Color("2a251d"), AccentDim, 1, 2, 8);
        var pressed = Box(new Color("2f281c"), Accent, 1, 2, 8);
        var disabled = Box(Panel, new Color("2a2520"), 1, 2, 8);
        var focus = Box(new Color(0, 0, 0, 0), AccentDim, 1, 2, 8);
        foreach (var type in new[] { "Button", "OptionButton" })
        {
            t.SetStylebox("normal", type, normal);
            t.SetStylebox("hover", type, hover);
            t.SetStylebox("pressed", type, pressed);
            t.SetStylebox("hover_pressed", type, pressed);
            t.SetStylebox("disabled", type, disabled);
            t.SetStylebox("focus", type, focus);
            t.SetColor("font_hover_color", type, Accent);
            t.SetColor("font_pressed_color", type, Accent);
            t.SetColor("font_hover_pressed_color", type, Accent);
            t.SetColor("font_disabled_color", type, TextDim);
        }

        // An equipment slot tile: a toggle button, gold border when selected.
        t.SetTypeVariation("SlotButton", "Button");
        t.SetStylebox("normal", "SlotButton", Box(new Color("12100d"), Border, 1, 3, 6));
        t.SetStylebox("hover", "SlotButton", Box(new Color("1d1913"), AccentDim, 1, 3, 6));
        t.SetStylebox("pressed", "SlotButton", Box(new Color("221c13"), Accent, 2, 3, 6));
        t.SetStylebox("hover_pressed", "SlotButton", Box(new Color("221c13"), Accent, 2, 3, 6));

        // The big game buttons along the bottom.
        t.SetTypeVariation("GameButton", "Button");
        t.SetStylebox("normal", "GameButton", Box(new Color("15120e"), AccentDim, 1, 2, 14));
        t.SetStylebox("hover", "GameButton", Box(new Color("221c13"), Accent, 1, 2, 14));
        t.SetStylebox("pressed", "GameButton", Box(new Color("2c2417"), Accent, 2, 2, 14));
        t.SetStylebox("disabled", "GameButton", Box(Panel, new Color("2a2520"), 1, 2, 14));
        t.SetFont("font", "GameButton", Display);
        t.SetFontSize("font_size", "GameButton", 20);

        // Text input and lists
        t.SetStylebox("normal", "LineEdit", Box(new Color("0f0d0b"), Border, 1, 2, 6));
        t.SetStylebox("focus", "LineEdit", Box(new Color("0f0d0b"), AccentDim, 1, 2, 6));
        t.SetColor("font_placeholder_color", "LineEdit", TextDim);
        t.SetColor("caret_color", "LineEdit", Accent);
        t.SetStylebox("panel", "ItemList", Box(new Color("0f0d0b"), Border, 1, 2, 4));
        t.SetStylebox("focus", "ItemList", Box(new Color(0, 0, 0, 0), new Color(0, 0, 0, 0), 0, 0, 0));
        t.SetStylebox("selected", "ItemList", Box(new Color("2a2318"), AccentDim, 1, 2, 2));
        t.SetStylebox("selected_focus", "ItemList", Box(new Color("2f281c"), Accent, 1, 2, 2));
        t.SetStylebox("hovered", "ItemList", Box(new Color("1b1813"), new Color(0, 0, 0, 0), 0, 2, 2));
        t.SetColor("font_selected_color", "ItemList", Accent);
        t.SetColor("font_hovered_color", "ItemList", Text);
        t.SetColor("guide_color", "ItemList", new Color(1, 1, 1, 0.03f));
        t.SetConstant("v_separation", "ItemList", 6);
        t.SetStylebox("panel", "PopupMenu", Box(PanelRaised, Border, 1, 2, 6));
        t.SetColor("font_hover_color", "PopupMenu", Accent);

        // Tabs
        t.SetStylebox("panel", "TabContainer", Box(Background, Background, 0, 0, 0));
        t.SetStylebox("tab_selected", "TabContainer", Box(Background, Accent, 0, 0, 10));
        t.SetStylebox("tab_unselected", "TabContainer", Box(new Color("100e0b"), Border, 0, 0, 10));
        t.SetStylebox("tab_hovered", "TabContainer", Box(new Color("17140f"), Border, 0, 0, 10));
        t.SetColor("font_selected_color", "TabContainer", Accent);
        t.SetColor("font_unselected_color", "TabContainer", TextDim);
        t.SetColor("font_hovered_color", "TabContainer", Text);
        t.SetFont("font", "TabContainer", Display);
        t.SetFontSize("font_size", "TabContainer", 18);

        // Headings (also used by the Multiplayer tab)
        t.SetTypeVariation("HeaderLarge", "Label");
        t.SetFont("font", "HeaderLarge", Display);
        t.SetFontSize("font_size", "HeaderLarge", 30);
        t.SetColor("font_color", "HeaderLarge", Accent);
        t.SetTypeVariation("HeaderMedium", "Label");
        t.SetFont("font", "HeaderMedium", Serif);
        t.SetFontSize("font_size", "HeaderMedium", 22);
        t.SetColor("font_color", "HeaderMedium", Text);
        t.SetTypeVariation("HeaderSmall", "Label");
        t.SetFont("font", "HeaderSmall", Serif);
        t.SetFontSize("font_size", "HeaderSmall", 17);
        t.SetColor("font_color", "HeaderSmall", Accent);
        t.SetTypeVariation("DimLabel", "Label");
        t.SetColor("font_color", "DimLabel", TextDim);
        t.SetFontSize("font_size", "DimLabel", 13);
        t.SetTypeVariation("ValueLabel", "Label");
        t.SetFont("font", "ValueLabel", Serif);
        t.SetFontSize("font_size", "ValueLabel", 18);

        // ---- Shell (UI/Shell): navigation, title menu entries, cards, sliders
        var clear = new StyleBoxEmpty();
        t.SetTypeVariation("NavButton", "Button");
        foreach (var state in new[] { "normal", "hover", "pressed", "hover_pressed", "focus", "disabled" })
            t.SetStylebox(state, "NavButton", clear);
        t.SetFont("font", "NavButton", Display);
        t.SetFontSize("font_size", "NavButton", 18);
        t.SetColor("font_color", "NavButton", TextDim);
        t.SetColor("font_hover_color", "NavButton", Bone);
        t.SetColor("font_pressed_color", "NavButton", Accent);
        t.SetColor("font_hover_pressed_color", "NavButton", Accent);
        t.SetColor("font_focus_color", "NavButton", Bone);

        // A world on the Home page, drawn like a title-screen menu entry: no box, the text carries it.
        t.SetTypeVariation("WorldButton", "Button");
        foreach (var state in new[] { "normal", "hover", "pressed", "hover_pressed", "focus", "disabled" })
            t.SetStylebox(state, "WorldButton", clear);
        t.SetFont("font", "WorldButton", Display);
        t.SetFontSize("font_size", "WorldButton", 34);
        t.SetColor("font_color", "WorldButton", new Color(Text, 0.55f));
        t.SetColor("font_hover_color", "WorldButton", Bone);
        t.SetColor("font_focus_color", "WorldButton", Bone);
        t.SetColor("font_pressed_color", "WorldButton", Bone);
        t.SetColor("font_hover_pressed_color", "WorldButton", Bone);

        // The one call to action: "Travel to …".
        t.SetTypeVariation("PrimaryButton", "Button");
        t.SetStylebox("normal", "PrimaryButton", Box(new Color(0.16f, 0.12f, 0.07f, 0.9f), AccentDim, 1, 1, 14));
        t.SetStylebox("hover", "PrimaryButton", Box(new Color(0.24f, 0.17f, 0.09f, 0.95f), Accent, 1, 1, 14));
        t.SetStylebox("focus", "PrimaryButton", Box(new Color(0, 0, 0, 0), Accent, 1, 1, 14));
        t.SetStylebox("pressed", "PrimaryButton", Box(new Color(0.3f, 0.21f, 0.1f, 1f), Accent, 2, 1, 14));
        t.SetStylebox("disabled", "PrimaryButton", Box(Panel, Border, 1, 1, 14));
        t.SetFont("font", "PrimaryButton", Display);
        t.SetFontSize("font_size", "PrimaryButton", 22);
        t.SetColor("font_color", "PrimaryButton", Bone);
        t.SetColor("font_hover_color", "PrimaryButton", new Color("f4e2b8"));

        t.SetTypeVariation("Card", "PanelContainer");
        var card = Box(new Color(0.05f, 0.045f, 0.035f, 0.72f), Border, 1, 1, 18);
        card.ShadowColor = new Color(0, 0, 0, 0.45f);
        card.ShadowSize = 18;
        t.SetStylebox("panel", "Card", card);
        t.SetTypeVariation("CardFelled", "PanelContainer");
        t.SetStylebox("panel", "CardFelled", Box(new Color(0.12f, 0.09f, 0.05f, 0.78f), AccentDim, 1, 1, 14));
        t.SetTypeVariation("CardDim", "PanelContainer");
        t.SetStylebox("panel", "CardDim", Box(new Color(0.04f, 0.035f, 0.03f, 0.6f), new Color(1, 1, 1, 0.05f), 1, 1, 14));

        t.SetTypeVariation("Caption", "Label");
        t.SetFont("font", "Caption", DisplayWide);
        t.SetFontSize("font_size", "Caption", 16);
        t.SetColor("font_color", "Caption", AccentDim.Lightened(0.38f));
        t.SetTypeVariation("TitleLabel", "Label");
        t.SetFont("font", "TitleLabel", Display);
        t.SetFontSize("font_size", "TitleLabel", 40);
        t.SetColor("font_color", "TitleLabel", Bone);
        t.SetTypeVariation("BodyLabel", "Label");
        t.SetFont("font", "BodyLabel", Serif);
        t.SetFontSize("font_size", "BodyLabel", 19);
        t.SetTypeVariation("ItalicLabel", "Label");
        t.SetFont("font", "ItalicLabel", SerifItalic);
        t.SetFontSize("font_size", "ItalicLabel", 18);
        t.SetColor("font_color", "ItalicLabel", TextDim);

        // Sliders and toggles (Settings)
        var track = Box(new Color(1, 1, 1, 0.08f), new Color(0, 0, 0, 0), 0, 1, 0);
        track.ContentMarginTop = track.ContentMarginBottom = 2;
        var fill = Box(AccentDim, new Color(0, 0, 0, 0), 0, 1, 0);
        fill.ContentMarginTop = fill.ContentMarginBottom = 2;
        t.SetStylebox("slider", "HSlider", track);
        t.SetStylebox("grabber_area", "HSlider", fill);
        t.SetStylebox("grabber_area_highlight", "HSlider", Box(Accent, new Color(0, 0, 0, 0), 0, 1, 0));
        t.SetIcon("grabber", "HSlider", Diamond(14, Bone));
        t.SetIcon("grabber_highlight", "HSlider", Diamond(16, Accent));
        foreach (var state in new[] { "normal", "hover", "pressed", "hover_pressed", "focus" })
            t.SetStylebox(state, "CheckButton", state == "focus" ? Box(new Color(0, 0, 0, 0), AccentDim, 1, 1, 4) : new StyleBoxEmpty { ContentMarginLeft = 4, ContentMarginRight = 4, ContentMarginTop = 4, ContentMarginBottom = 4 });
        t.SetFont("font", "CheckButton", Serif);
        t.SetFontSize("font_size", "CheckButton", 18);
        t.SetColor("font_hover_color", "CheckButton", Bone);
        t.SetColor("font_pressed_color", "CheckButton", Text);
        t.SetColor("font_hover_pressed_color", "CheckButton", Bone);

        // Scrollbars: a thin gold thread.
        foreach (var bar in new[] { "VScrollBar", "HScrollBar" })
        {
            t.SetStylebox("scroll", bar, Box(new Color(0, 0, 0, 0), new Color(0, 0, 0, 0), 0, 0, 2));
            t.SetStylebox("grabber", bar, Box(new Color(AccentDim, 0.6f), new Color(0, 0, 0, 0), 0, 2, 2));
            t.SetStylebox("grabber_highlight", bar, Box(AccentDim, new Color(0, 0, 0, 0), 0, 2, 2));
            t.SetStylebox("grabber_pressed", bar, Box(Accent, new Color(0, 0, 0, 0), 0, 2, 2));
        }

        t.SetStylebox("panel", "TooltipPanel", Box(PanelRaised, AccentDim, 1, 2, 8));
        t.SetColor("separator", "HSeparator", Border);
        t.SetStylebox("separator", "HSeparator", new StyleBoxLine { Color = Border, Thickness = 1 });
        Shell.ThemePolish.Apply(t);
        Shell.MenuStyle.Apply(t);
        Shell.MenuWidgets.Apply(t);
        return t;
    }

    /// <summary>A small filled diamond, the shell's marker glyph (slider grabber, selection marks).</summary>
    public static ImageTexture Diamond(int size, Color color)
    {
        var img = Image.CreateEmpty(size, size, false, Image.Format.Rgba8);
        float c = (size - 1) / 2f;
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                float d = Mathf.Abs(x - c) + Mathf.Abs(y - c);
                float a = Mathf.Clamp(c - d + 0.5f, 0, 1);
                img.SetPixel(x, y, new Color(color, color.A * a));
            }
        return ImageTexture.CreateFromImage(img);
    }
}
