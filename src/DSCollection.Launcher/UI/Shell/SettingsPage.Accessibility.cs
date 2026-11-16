using Godot;

namespace DSCollection.Launcher.UI.Shell;

/// <summary>Settings, Accessibility: text size, colour vision, stronger contrast, reduced motion (Accessibility applies them live).</summary>
public partial class SettingsPage
{
    void AccessibilitySection(VBoxContainer column)
    {
        var box = Section(column, "Accessibility");

        var sizes = Accessibility.TextSizes;
        int nearest = 0;
        for (int i = 1; i < sizes.Count; i++)
            if (Mathf.Abs(sizes[i] - _ui.TextSize) < Mathf.Abs(sizes[nearest] - _ui.TextSize)) nearest = i;
        var text = Pick(box, "Text size", sizes.Select(s => Mathf.IsEqualApprox(s, 1f) ? "100% (as designed)" : $"{s * 100:0}%"), nearest);
        text.ItemSelected += i => { _ui.TextSize = sizes[(int)i]; Commit(); };

        var visions = Enum.GetValues<ColorVision>();
        var vision = Pick(box, "Colour vision", visions.Select(v => v switch
        {
            ColorVision.RedGreen => "Red-green safe (blue / orange)",
            ColorVision.BlueYellow => "Blue-yellow safe (cyan / rose)",
            _ => "Standard (green / red)",
        }), Array.IndexOf(visions, _ui.ColorVision));
        // A swatch of the pair in use: better / worse as the inventory and requirements show them.
        var swatch = new RichTextLabel { BbcodeEnabled = true, FitContent = true, ScrollActive = false, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        void Swatch() => swatch.Text =
            $"[color=#{LauncherTheme.Good.ToHtml(false)}]▲ better, requirement met[/color]      [color=#{LauncherTheme.Danger.ToHtml(false)}]▼ worse, not enough[/color]";
        vision.ItemSelected += i =>
        {
            _ui.ColorVision = visions[(int)i];
            Commit();
            Swatch();
        };
        Swatch();
        box.AddChild(Ui.Margin(swatch, 4, -2, 0, 2));
        Note(box, "Stat changes also show ▲ and ▼, so colour is not the only sign there. Screens already open take the new colours when they next refresh.");

        Toggle(box, "Stronger contrast", _ui.StrongContrast, v => _ui.StrongContrast = v,
            "Brighter notes, captions and idle tabs over the backdrops.");
        Toggle(box, "Reduce motion", _ui.ReduceMotion, v => _ui.ReduceMotion = v,
            "Plain fades instead of dissolves and slides, still fog, no embers. Starts as Windows' own animation setting.");
        Note(box, "Interface size (Controls) makes everything larger; text size makes only the words larger. They add up.");
    }

    /// <summary>
    /// Every choice on the page clips its text instead of widening its column: at a large text size the longest choice
    /// ("Cross Mode: one character across all three worlds") would otherwise push the right column off the screen.
    /// </summary>
    static void ClipLongChoices(Node node)
    {
        if (node is OptionButton pick && !pick.ClipText)
        {
            pick.ClipText = true;
            pick.FitToLongestItem = false;
            // Room for the value between its two arrows (the pane is one wide column now).
            pick.CustomMinimumSize = new Vector2(Mathf.Max(pick.CustomMinimumSize.X, 250), pick.CustomMinimumSize.Y);
            pick.TooltipText = pick.TooltipText is { Length: > 0 } t ? t : pick.Text;
            pick.ItemSelected += _ => { if (pick.TooltipText.Length == 0 || pick.HasMeta("dsc_auto_tip")) { pick.TooltipText = pick.Text; pick.SetMeta("dsc_auto_tip", true); } };
            if (pick.TooltipText == pick.Text) pick.SetMeta("dsc_auto_tip", true);
        }
        // Long one-line notes wrap for the same reason (a clipped path keeps its ellipsis).
        else if (node is Label { AutowrapMode: TextServer.AutowrapMode.Off, ClipText: false } line && line.Text.Length > 28 && (string)line.ThemeTypeVariation is "DimLabel" or "ItalicLabel" or "")
            line.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        foreach (var child in node.GetChildren()) ClipLongChoices(child);
    }
}
