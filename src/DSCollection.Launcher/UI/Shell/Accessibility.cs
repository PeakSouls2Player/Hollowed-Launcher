using System.Runtime.InteropServices;
using Godot;

namespace DSCollection.Launcher.UI.Shell;

/// <summary>Which colours mark good and bad (better / worse stats, met / unmet requirements, warnings).</summary>
public enum ColorVision
{
    /// <summary>Green and red, as designed.</summary>
    Standard,
    /// <summary>Protanopia and deuteranopia: blue and orange (Okabe-Ito).</summary>
    RedGreen,
    /// <summary>Tritanopia: cyan and rose.</summary>
    BlueYellow,
}

/// <summary>
/// Settings, Accessibility: text size, colour vision, stronger contrast and reduced motion, applied live to the whole
/// launcher. Text size scales every font size in the theme and every font size override a page sets on its own controls
/// (each control's own size is kept as its base in meta, so a later change scales from the base, never compounding).
/// Display type (titles, the top bar, world names) keeps its size. Interface size (Settings, Controls) scales everything;
/// the two multiply. Pages that draw their own text with DrawString keep their sizes.
/// </summary>
public static class Accessibility
{
    /// <summary>Text sizes offered: 1 = as designed.</summary>
    public static readonly IReadOnlyList<float> TextSizes = [1f, 1.15f, 1.3f, 1.5f];

    /// <summary>ui.json ReduceMotion, for code that has no settings at hand. Use <see cref="Seconds"/> for tween lengths.</summary>
    public static bool ReduceMotion { get; private set; }

    /// <summary>The current text size (1 = as designed).</summary>
    public static float TextScale { get; private set; } = 1f;

    /// <summary>A tween or fade length that respects reduced motion: short plain fades instead of long moves.</summary>
    public static float Seconds(float seconds) => ReduceMotion ? Mathf.Min(seconds, 0.12f) : seconds;

    /// <summary>A movement distance (slide, drift) that respects reduced motion: none.</summary>
    public static float Distance(float pixels) => ReduceMotion ? 0f : pixels;

    static readonly string[] SizeOverrides =
        ["font_size", "normal_font_size", "bold_font_size", "italics_font_size", "bold_italics_font_size", "mono_font_size"];
    const string BaseMeta = "dsc_text_base";

    /// <summary>Display type (titles, the top bar, world names, the Travel button) keeps its size: it is already large,
    /// and growing it would push the top bar and Home's menu off the screen. Text size is for what is read.</summary>
    static readonly HashSet<string> DisplayTypes =
        ["NavButton", "TitleLabel", "Caption", "WorldButton", "GameButton", "PrimaryButton", "HeaderLarge", "TabContainer"];

    static Theme? _theme;
    static readonly Dictionary<(string Name, string Type), int> BaseSizes = [];
    static int _baseDefault;
    static readonly Dictionary<(string Name, string Type), Color> BaseColors = [];
    static bool _hooked;

    /// <summary>Applies <paramref name="ui"/>'s accessibility settings to <paramref name="root"/>'s theme and tree. Safe to call again.</summary>
    public static void Apply(Control root, UiSettings ui)
    {
        ReduceMotion = ui.ReduceMotion;
        LauncherTheme.SetColorVision(ui.ColorVision);
        if (root.Theme is not { } theme) return;
        if (!ReferenceEquals(theme, _theme))
        {
            _theme = theme;
            BaseSizes.Clear();
            BaseColors.Clear();
            _baseDefault = theme.DefaultFontSize;
            foreach (var type in theme.GetFontSizeTypeList())
                if (!DisplayTypes.Contains(type))
                    foreach (var name in theme.GetFontSizeList(type))
                        BaseSizes[(name, type)] = theme.GetFontSize(name, type);
            foreach (var key in ContrastColors.Keys)
                if (theme.HasColor(key.Name, key.Type)) BaseColors[key] = theme.GetColor(key.Name, key.Type);
        }

        float scale = ui.TextSize is var t && t >= TextSizes[0] && t <= TextSizes[^1] ? t : 1f;
        bool rescale = !Mathf.IsEqualApprox(scale, TextScale) || !_hooked;
        TextScale = scale;
        // Only what differs: every Theme set emits "changed" even for the same value, and each one sends a theme change
        // to every control of every page. Applied again at the end of start-up (ApplyUi) with nothing to change, its 26
        // sets made the first frame's deferred work over the 5,000 controls of the hidden pages take 3 s.
        if (_baseDefault > 0 && theme.DefaultFontSize != Scaled(_baseDefault)) theme.DefaultFontSize = Scaled(_baseDefault);
        foreach (var ((name, type), size) in BaseSizes)
            if (theme.GetFontSize(name, type) != Scaled(size)) theme.SetFontSize(name, type, Scaled(size));

        foreach (var (key, strong) in ContrastColors)
            if (BaseColors.TryGetValue(key, out var color) && theme.GetColor(key.Name, key.Type) != (ui.StrongContrast ? strong : color))
                theme.SetColor(key.Name, key.Type, ui.StrongContrast ? strong : color);

        if (!_hooked && root.IsInsideTree())
        {
            _hooked = true;
            root.GetTree().NodeAdded += node =>
            {
                // Pages set their overrides right after AddChild as often as before it: look once the frame settles.
                if (node is Control c && TextScale != 1f) Callable.From(() => ScaleOverrides(c)).CallDeferred();
            };
        }
        if (rescale) Walk(root);
    }

    static int Scaled(int size) => Mathf.Max(1, Mathf.RoundToInt(size * TextScale));

    static void Walk(Node node)
    {
        if (node is Control c) ScaleOverrides(c);
        foreach (var child in node.GetChildren()) Walk(child);
    }

    /// <summary>
    /// Scales <paramref name="c"/>'s own font size overrides. A size that differs from what was set last time was put
    /// there by the page since: it becomes the new base.
    /// </summary>
    static void ScaleOverrides(Control c)
    {
        if (!GodotObject.IsInstanceValid(c)) return;
        var bases = c.HasMeta(BaseMeta) ? c.GetMeta(BaseMeta).AsGodotDictionary() : null;
        foreach (var name in SizeOverrides)
        {
            if (!c.HasThemeFontSizeOverride(name)) continue;
            int current = c.GetThemeFontSize(name);
            int baseSize = current;
            if (bases != null && bases.TryGetValue(name, out var stored))
            {
                var pair = stored.AsInt32Array();
                // [base, last written]: still ours, so scale from the base.
                if (pair.Length == 2 && pair[1] == current) baseSize = pair[0];
            }
            int want = Scaled(baseSize);
            bases ??= new Godot.Collections.Dictionary();
            bases[name] = new[] { baseSize, want };
            if (want != current) c.AddThemeFontSizeOverride(name, want);
        }
        if (bases != null) c.SetMeta(BaseMeta, bases);
    }

    /// <summary>Stronger contrast: the dim and italic texts move toward bone white, captions toward gold.</summary>
    static readonly Dictionary<(string Name, string Type), Color> ContrastColors = new()
    {
        [("font_color", "DimLabel")] = new Color("c9bfac"),
        [("font_color", "ItalicLabel")] = new Color("cfc5b2"),
        [("font_color", "Caption")] = new Color("d8b46a"),
        [("font_color", "Label")] = new Color("efe6d4"),
        [("font_color", "NavButton")] = new Color("c9bfac"),
        [("font_color", "WorldButton")] = new Color("d8d0c0"),
        [("font_unselected_color", "TabContainer")] = new Color("c9bfac"),
        [("font_disabled_color", "Button")] = new Color("a89f8f"),
        [("font_placeholder_color", "LineEdit")] = new Color("a89f8f"),
    };

    /// <summary>
    /// Windows' own "Show animations in Windows" (Settings, Accessibility, Visual effects) is off: start with reduced
    /// motion. Only the default for a ui.json that has no ReduceMotion yet; the launcher's own toggle wins after that.
    /// </summary>
    public static bool SystemPrefersReducedMotion()
    {
        if (!OperatingSystem.IsWindows()) return false;
        try
        {
            return SystemParametersInfoW(SPI_GETCLIENTAREAANIMATION, 0, out int on, 0) && on == 0;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { return false; }
    }

    const uint SPI_GETCLIENTAREAANIMATION = 0x1042;

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool SystemParametersInfoW(uint action, uint param, out int value, uint winIni);
}
