using Godot;

namespace DSCollection.Launcher.UI;

/// <summary>
/// The launcher's look, built in code so it needs no imported assets: near-black panels, warm grey text, a muted
/// gold accent, serif headings. Set on the root Control; every tab inherits it. HeaderLarge and HeaderSmall
/// are defined so the Multiplayer tab's labels match.
/// </summary>
public static class LauncherTheme
{
    public static readonly Color Background = new("0b0a09");
    public static readonly Color Panel = new("15130f");
    public static readonly Color PanelRaised = new("1e1b16");
    public static readonly Color Border = new("3a332a");
    public static readonly Color Text = new("d8d0c0");
    public static readonly Color TextDim = new("8f8676");
    public static readonly Color Accent = new("c9a55c");
    public static readonly Color AccentDim = new("6e5a33");
    public static readonly Color Danger = new("d07a5c");

    public static Font Serif { get; } = new SystemFont
    {
        FontNames = ["Garamond", "EB Garamond", "Cormorant Garamond", "Georgia", "Times New Roman", "serif"],
        FontWeight = 500,
    };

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
        t.SetFont("font", "GameButton", Serif);
        t.SetFontSize("font_size", "GameButton", 22);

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
        t.SetFont("font", "TabContainer", Serif);
        t.SetFontSize("font_size", "TabContainer", 18);

        // Headings (also used by the Multiplayer tab)
        t.SetTypeVariation("HeaderLarge", "Label");
        t.SetFont("font", "HeaderLarge", Serif);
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

        t.SetStylebox("panel", "TooltipPanel", Box(PanelRaised, AccentDim, 1, 2, 8));
        t.SetColor("separator", "HSeparator", Border);
        t.SetStylebox("separator", "HSeparator", new StyleBoxLine { Color = Border, Thickness = 1 });
        return t;
    }
}
