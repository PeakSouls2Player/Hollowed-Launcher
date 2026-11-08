using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Launch.Classic;
using Godot;

namespace DSCollection.Launcher.UI.Shell;

/// <summary>
/// How each play mode looks, so the mode is never in doubt: Cross Mode wears the Collection's gold, Classic a cold
/// steel blue. The top bar's badge and band, Home's Travel, the Character pages' mode strip and the travel curtain use it.
/// </summary>
public static class ModeStyle
{
    public static readonly Color ClassicColor = new("8fb4d6");
    public static readonly Color ClassicDim = new("3e5870");

    public static Color Of(PlayMode mode) => mode == PlayMode.Classic ? ClassicColor : LauncherTheme.Accent;
    public static Color DimOf(PlayMode mode) => mode == PlayMode.Classic ? ClassicDim : LauncherTheme.AccentDim;

    public static string Title(PlayMode mode) => mode == PlayMode.Classic ? "Classic Mode" : "Cross Mode";

    /// <summary>The version of the trilogy being played, as the top bar's mark names it.</summary>
    public static string Edition(PlayMode mode) => mode == PlayMode.Classic ? "Classic Trilogy" : "Hollowed Collection";

    /// <summary>One line on what the mode means for characters.</summary>
    public static string Characters(PlayMode mode) => mode == PlayMode.Classic
        ? "Each game plays its own character"
        : "One character shared across all three games";

    /// <summary>DS1 / DS2 / DS3: "DARK SOULS" alone reads as the whole trilogy.</summary>
    public static string Short(Game game) => game switch { Game.Dsr => "DS1", Game.Ds2 => "DS2", _ => "DS3" };

    /// <summary>Home's and the Map's Travel button.</summary>
    public static string TravelText(PlayMode mode, Game game) => mode == PlayMode.Classic
        ? $"PLAY {Short(game)} CLASSIC"
        : $"TRAVEL TO {WorldStyle.For(game).Realm.ToUpperInvariant()}";

    /// <summary>The mode as an engraved label: "◆ CROSS MODE" in wide serif caps, in the mode's colour, no fill.</summary>
    public static PanelContainer Badge(PlayMode mode, int fontSize = 12)
    {
        var holder = new PanelContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        holder.AddThemeStyleboxOverride("panel", new StyleBoxEmpty());
        var l = new Label { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Name = "Text" };
        l.AddThemeFontSizeOverride("font_size", fontSize);
        l.AddThemeFontOverride("font", LauncherTheme.DisplayWide);
        holder.AddChild(l);
        Paint(holder, mode);
        return holder;
    }

    /// <summary>Repaints a <see cref="Badge"/> for <paramref name="mode"/>.</summary>
    public static void Paint(PanelContainer badge, PlayMode mode)
    {
        if (badge.GetNodeOrNull<Label>("Text") is not { } l) return;
        l.Text = "◆  " + Title(mode).ToUpperInvariant();
        l.AddThemeColorOverride("font_color", Of(mode));
    }

    /// <summary>
    /// Covers a page that only works on the shared character (Respec) while Classic Mode is on: what it is for, why it is
    /// off, and a way back to Cross Mode. Full-rect; the caller shows it in Classic only.
    /// </summary>
    public static Control ClassicCover(string title, string body, Action toCross)
    {
        var cover = new PanelContainer { MouseFilter = Control.MouseFilterEnum.Stop };
        cover.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        cover.AddThemeStyleboxOverride("panel", new StyleBoxFlat { BgColor = new Color(0.02f, 0.03f, 0.05f, 0.93f) });
        var center = new CenterContainer();
        cover.AddChild(center);
        var card = new PanelContainer { CustomMinimumSize = new Vector2(620, 0) };
        PaintStrip(card, PlayMode.Classic);
        if (card.GetThemeStylebox("panel") is StyleBoxFlat cardBox) { cardBox.SetContentMarginAll(30); cardBox.ContentMarginLeft = 36; }
        center.AddChild(card);
        var col = new VBoxContainer();
        col.AddThemeConstantOverride("separation", 14);
        card.AddChild(col);
        var badge = Badge(PlayMode.Classic, 13);
        badge.SizeFlagsHorizontal = Control.SizeFlags.ShrinkBegin;
        col.AddChild(badge);
        var head = Ui.Label(title, "TitleLabel");
        head.AddThemeFontSizeOverride("font_size", 30);
        col.AddChild(head);
        var text = Ui.Label(body, "BodyLabel");
        text.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        col.AddChild(text);
        var back = new Button { Text = "SWITCH TO CROSS MODE", ThemeTypeVariation = "PrimaryButton", SizeFlagsHorizontal = Control.SizeFlags.ShrinkBegin, MouseDefaultCursorShape = Control.CursorShape.PointingHand };
        back.Pressed += toCross;
        col.AddChild(back);
        return cover;
    }

    /// <summary>Travel's button in the mode's colours: the theme's gold for Cross Mode, steel for Classic.</summary>
    public static void PaintPrimary(Button b, PlayMode mode)
    {
        foreach (var state in new[] { "normal", "hover", "focus", "pressed" })
        {
            if (mode != PlayMode.Classic)
            {
                b.RemoveThemeStyleboxOverride(state);
                continue;
            }
            if (b.GetThemeStylebox(state, "PrimaryButton") is not StyleBoxFlat themed) continue;
            var box = (StyleBoxFlat)themed.Duplicate();
            box.BorderColor = state == "normal" ? ClassicDim : ClassicColor;
            if (box.BgColor.A > 0)
                box.BgColor = state switch { "hover" => new Color(0.10f, 0.15f, 0.21f, 0.95f), "pressed" => new Color(0.12f, 0.19f, 0.27f, 1f), _ => new Color(0.07f, 0.11f, 0.16f, 0.9f) };
            b.AddThemeStyleboxOverride(state, box);
        }
        if (mode == PlayMode.Classic) b.AddThemeColorOverride("font_hover_color", new Color("d9e8f5"));
        else b.RemoveThemeColorOverride("font_hover_color");
    }

    /// <summary>
    /// A Character page's note on the mode: a small ringed "i" in the mode's colour whose tooltip says what the page shows
    /// in this mode. The top bar already names the mode, so the page does not spell it out again in a band. The caller
    /// adds it to the page; it sits in the page's left gutter, at <see cref="InfoAt"/>.
    /// </summary>
    public static PanelContainer InfoIcon(PlayMode mode, string text)
    {
        var icon = new PanelContainer
        {
            CustomMinimumSize = new Vector2(22, 22), Size = new Vector2(22, 22), Position = InfoAt,
            MouseFilter = Control.MouseFilterEnum.Stop, MouseDefaultCursorShape = Control.CursorShape.Help,
        };
        var l = new Label
        {
            Text = "i", Name = "Text", HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        l.AddThemeFontOverride("font", LauncherTheme.SerifItalic);
        l.AddThemeFontSizeOverride("font_size", 15);
        icon.AddChild(l);
        icon.MouseEntered += () => icon.Modulate = new Color(1.25f, 1.25f, 1.25f);
        icon.MouseExited += () => icon.Modulate = Colors.White;
        PaintInfo(icon, mode, text);
        return icon;
    }

    /// <summary>Where <see cref="InfoIcon"/> sits: in the 48 px left gutter the Character pages keep, level with the top row.</summary>
    public static readonly Vector2 InfoAt = new(14, 18);

    /// <summary>Repaints an <see cref="InfoIcon"/> for <paramref name="mode"/>, with <paramref name="text"/> as its tooltip.</summary>
    public static void PaintInfo(PanelContainer icon, PlayMode mode, string text)
    {
        var box = new StyleBoxFlat { BgColor = new Color(0, 0, 0, 0.45f), BorderColor = new Color(Of(mode), 0.8f), AntiAliasing = true };
        box.SetBorderWidthAll(1);
        box.SetCornerRadiusAll(11);
        box.SetContentMarginAll(0);
        icon.AddThemeStyleboxOverride("panel", box);
        icon.GetNodeOrNull<Label>("Text")?.AddThemeColorOverride("font_color", Of(mode));
        icon.TooltipText = $"{Title(mode)}: {text}";
    }

    public static void PaintStrip(PanelContainer strip, PlayMode mode)
    {
        var box = new StyleBoxFlat { BgColor = new Color(DimOf(mode), 0.35f), BorderColor = Of(mode) };
        box.BorderWidthLeft = 3;
        box.SetCornerRadiusAll(2);
        box.SetContentMarginAll(6);
        box.ContentMarginLeft = 12;
        strip.AddThemeStyleboxOverride("panel", box);
    }
}
