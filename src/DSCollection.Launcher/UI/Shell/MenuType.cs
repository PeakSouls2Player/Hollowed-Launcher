using System.Text;
using Godot;

namespace DSCollection.Launcher.UI.Shell;

/// <summary>
/// The games set their menus in mixed-case Garamond: headings in title case over a thin rule, labels and values in
/// sentence case, never letter-spaced capitals. The launcher's pages were written with capitals in the text itself
/// ("LORDS FELLED", "SAVE CURRENT"); this is the one place that turns them back: every label and button that enters
/// the tree with a text in capitals gets it in title case (<see cref="Mixed"/>), and stays that way when the page sets
/// a new capital text later. Stat abbreviations, game numbers and the like keep their capitals; a control with meta
/// "keep_caps" (the wordmarks) is left alone.
/// </summary>
public partial class MenuType : Node
{
    // Words that are capitals by nature.
    static readonly HashSet<string> Keep = new(StringComparer.Ordinal)
    {
        "VGR", "VIG", "END", "VIT", "ATN", "ATT", "STR", "DEX", "ADP", "INT", "FTH", "LCK", "RES", "SL", "HP", "FP", "AR",
        "DS1", "DS2", "DS3", "DSR", "DLC", "NG", "NG+", "PC", "ID", "OK", "FPS", "HUD", "UI", "GPU", "CPU", "VRAM", "HDR", "DLSS", "FSR", "XESS", "TAA", "SSAO",
        "I", "II", "III", "IV", "V", "VI", "VII", "VIII", "IX", "X", "LB", "RB", "LT", "RT", "R1", "R2", "R3", "L1", "L2", "L3", "A", "B", "Y",
        "UXM", "ME3", "DSC", "SOTFS", "NPC", "NPCS", "AFK", "LAN", "IP", "URL", "MB", "GB", "KB", "MS",
    };

    // Words that stay small inside a heading.
    static readonly HashSet<string> Small = new(StringComparer.OrdinalIgnoreCase)
    {
        "a", "an", "the", "of", "in", "to", "and", "or", "for", "at", "on", "by", "with", "from", "as", "is", "per", "into", "vs",
    };

    /// <summary>
    /// A text written in capitals, in title case ("LORDS FELLED" becomes "Lords Felled", "IN THE OTHER WORLDS" becomes
    /// "In the Other Worlds"); a text that already has small letters is returned as it is.
    /// </summary>
    public static string Mixed(string text)
    {
        if (string.IsNullOrEmpty(text) || !NeedsMixing(text)) return text;
        var sb = new StringBuilder(text.Length);
        int i = 0;
        bool first = true;
        while (i < text.Length)
        {
            if (!char.IsLetterOrDigit(text[i]) && text[i] != '\'' && text[i] != '’' && text[i] != '+')
            {
                // A sentence end or a separator dot starts a new heading: its first word is capitalised again.
                if (text[i] is '.' or '·' or ':' or '?' or '!' or '(' or '/' or '"') first = true;
                sb.Append(text[i++]);
                continue;
            }
            int start = i;
            while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] == '\'' || text[i] == '’' || text[i] == '+')) i++;
            string word = text[start..i];
            // The last word of a heading is never small ("BRING A CHARACTER IN" ends "In"), and an "A" between two
            // words is the article, not the pad button ("MAKE A NEW ONE").
            bool last = !text.AsSpan(i).ContainsAnyInRange('A', 'Z') && !text.AsSpan(i).ContainsAnyInRange('0', '9');
            bool article = word == "A" && !first && !last;
            if (!article && (Keep.Contains(word) || word.Any(char.IsDigit) || word.Length == 1)) sb.Append(word);
            else if (!first && !last && Small.Contains(word)) sb.Append(word.ToLowerInvariant());
            else sb.Append(word[0]).Append(word[1..].ToLowerInvariant());
            first = false;
        }
        return sb.ToString();
    }

    /// <summary>True for a text of two letters or more with no small letter in it, that is not one kept word.</summary>
    static bool NeedsMixing(string text)
    {
        int letters = 0;
        foreach (char c in text)
        {
            if (char.IsLower(c)) return false;
            if (char.IsUpper(c)) letters++;
        }
        return letters >= 2 && !Keep.Contains(text.Trim());
    }

    public override void _Ready()
    {
        ProcessMode = ProcessModeEnum.Always;
        GetTree().NodeAdded += Adopt;
        Sweep(GetTree().Root);
    }

    public override void _ExitTree() => GetTree().NodeAdded -= Adopt;

    // Labels and buttons whose text a page may set again in capitals. Those on screen are looked at a few times a
    // second (a text read each; a few hundred at most), the rest when they next show.
    static readonly List<Control> Watched = [];
    double _since;
    static readonly bool Log = DevHooks.Enabled && System.Environment.GetEnvironmentVariable("DSC_TYPE_LOG") == "1";
    int _cursor;

    public override void _Process(double delta)
    {
        if ((_since += delta) < 0.2) return;
        _since = 0;
        // A slice of the list each time, so a launcher with thousands of labels never pays for all of them at once.
        int n = Math.Min(Watched.Count, 600);
        for (int i = 0; i < n && Watched.Count > 0; i++)
        {
            if (_cursor >= Watched.Count) _cursor = 0;
            var c = Watched[_cursor];
            if (!IsInstanceValid(c)) { Watched[_cursor] = Watched[^1]; Watched.RemoveAt(Watched.Count - 1); continue; }
            _cursor++;
            if (!c.IsVisibleInTree()) continue;
            // DSC_TYPE_LOG=1 names every text put right after it was on screen: its call site should write it in mixed case.
            string before = Log ? (c as Label)?.Text ?? (c as Button)?.Text ?? "" : "";
            if (c is Label label) Fix(label);
            else if (c is Button button) Fix(button);
            if (Log && before.Length > 1 && NeedsMixing(before) && Mixed(before) != before) GD.Print($"MenuType late: \"{before}\" at {c.GetPath()}");
        }
    }

    static void Sweep(Node node)
    {
        Adopt(node);
        foreach (var child in node.GetChildren(includeInternal: false)) Sweep(child);
    }

    // The label kinds that were written in capitals for the old tracked-capitals look. Titles, names and values are
    // left alone: a character called "MP" keeps its name.
    static readonly HashSet<string> CapsKinds = new(StringComparer.Ordinal) { "Caption", "SectionTitle", "HeaderLarge", "HeaderSmall", "DimLabel" };

    /// <summary>A plain label set by hand in the old heading faces (a prompt's title, a small caption).</summary>
    static bool HeadingFace(Label label) =>
        label.HasThemeFontOverride("font") && label.GetThemeFont("font") is { } f && (f == LauncherTheme.Display || f == LauncherTheme.DisplayWide);

    static void Adopt(Node node)
    {
        if (node is not (Label or Button) || node.HasMeta("keep_caps") || node.HasMeta("menu_type")) return;
        node.SetMeta("menu_type", true);
        switch (node)
        {
            case Label label:
                Resize(label, label.ThemeTypeVariation == "Caption" || label.ThemeTypeVariation == "SectionTitle");
                if (!CapsKinds.Contains(label.ThemeTypeVariation.ToString()) && !HeadingFace(label)) break;
                Fix(label);
                // A page may set a capital text later (a count, a place): the watch below puts it right.
                Watched.Add(label);
                break;
            case Button button:
                // Chips and small text buttons were sized for capitals too.
                Resize(button, true);
                Fix(button);
                Watched.Add(button);
                break;
        }
    }

    /// <summary>
    /// Sizes chosen for tracked capitals (10 to 14 px) are too small for mixed-case Garamond, whose small letters are
    /// half the height: a caption or a text button that carries such a size gets a readable one.
    /// </summary>
    static void Resize(Control c, bool small)
    {
        if (!small || !c.HasThemeFontSizeOverride("font_size")) return;
        int size = c.GetThemeFontSize("font_size");
        if (size >= 16) return;
        c.AddThemeFontSizeOverride("font_size", size <= 11 ? 14 : size <= 12 ? 15 : 16);
    }

    static void Fix(Label label)
    {
        string text = label.Text;
        if (text.Length < 2 || !NeedsMixing(text)) return;
        string mixed = Mixed(text);
        if (mixed != text) label.Text = mixed;
    }

    static void Fix(Button button)
    {
        string text = button.Text;
        if (text.Length < 2 || !NeedsMixing(text)) return;
        string mixed = Mixed(text);
        if (mixed != text) button.Text = mixed;
    }
}
