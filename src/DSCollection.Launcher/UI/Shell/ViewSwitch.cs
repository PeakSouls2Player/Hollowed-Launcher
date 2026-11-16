using DSCollection.Core.Model;
using Godot;

namespace DSCollection.Launcher.UI.Shell;

/// <summary>
/// The one row a page may carry under the header's tabs: its own categories or its world switch, the same control on
/// every page. LT and RT (Z / C) step it, drawn at its ends; the lit entry has the ember glow under it, as the header's
/// tabs. Mixed-case serif, no boxes.
/// </summary>
public partial class ViewSwitch : HBoxContainer
{
    /// <summary>An entry was chosen by click or by <see cref="Step"/>: its index.</summary>
    public event Action<int>? Chosen;

    readonly List<Button> _buttons = [];
    int _selected = -1;

    public int Selected => _selected;
    public int Count => _buttons.Count;

    public ViewSwitch(IEnumerable<(string Label, Texture2D? Icon)> entries, bool glyphs = true, int fontSize = 18)
    {
        AddThemeConstantOverride("separation", 24);
        if (glyphs) AddChild(new Pad.PadGlyph(Pad.PadButton.LT));
        foreach (var (label, icon) in entries)
        {
            int index = _buttons.Count;
            var b = new Button { Text = label, FocusMode = FocusModeEnum.None, ToggleMode = true, MouseDefaultCursorShape = CursorShape.PointingHand, SizeFlagsVertical = SizeFlags.ShrinkCenter };
            b.SetMeta("pad_skip", true);
            Style(b, fontSize);
            if (icon != null)
            {
                b.Icon = icon;
                b.IconAlignment = HorizontalAlignment.Left;
                b.AddThemeConstantOverride("icon_max_width", fontSize + 4);
                b.AddThemeConstantOverride("h_separation", 8);
                b.AddThemeColorOverride("icon_normal_color", new Color(1, 1, 1, 0.5f));
                b.AddThemeColorOverride("icon_hover_color", Colors.White);
                b.AddThemeColorOverride("icon_pressed_color", Colors.White);
                b.AddThemeColorOverride("icon_hover_pressed_color", Colors.White);
            }
            b.Pressed += () => { Select(index); Chosen?.Invoke(index); };
            _buttons.Add(b);
            AddChild(b);
        }
        if (glyphs) AddChild(new Pad.PadGlyph(Pad.PadButton.RT));
    }

    public ViewSwitch() : this([]) { }

    /// <summary>The colour an entry's text takes when it is the lit one.</summary>
    protected void Tint(int index, Color lit)
    {
        _buttons[index].AddThemeColorOverride("font_pressed_color", lit);
        _buttons[index].AddThemeColorOverride("font_hover_pressed_color", lit);
    }

    /// <summary>Lights an entry without raising <see cref="Chosen"/>.</summary>
    public void Select(int index)
    {
        _selected = index;
        for (int i = 0; i < _buttons.Count; i++) _buttons[i].SetPressedNoSignal(i == index);
    }

    /// <summary>Renames an entry (Journey's first tab is Overview for the trilogy and Progress for one world).</summary>
    public void SetLabel(int index, string label)
    {
        if (index >= 0 && index < _buttons.Count) _buttons[index].Text = label;
    }

    /// <summary>LT / RT: the next entry, wrapping; raises <see cref="Chosen"/>.</summary>
    public void Step(int dir)
    {
        if (_buttons.Count == 0) return;
        int next = ((Math.Max(0, _selected) + dir) % _buttons.Count + _buttons.Count) % _buttons.Count;
        Select(next);
        Chosen?.Invoke(next);
    }

    /// <summary>The look of an entry, for a row a page builds itself (Equipment's body switch keeps its own buttons).</summary>
    public static void Style(Button b, int fontSize = 18)
    {
        static StyleBox Glow(float strength)
        {
            var sb = MenuStyle.RowGlow(strength);
            sb.ExpandMarginLeft = sb.ExpandMarginRight = 12;
            sb.ExpandMarginTop = 1;
            sb.ExpandMarginBottom = 4;
            return sb;
        }
        var empty = new StyleBoxEmpty();
        foreach (var state in new[] { "normal", "disabled", "focus" }) b.AddThemeStyleboxOverride(state, empty);
        b.AddThemeStyleboxOverride("hover", Glow(0.4f));
        b.AddThemeStyleboxOverride("pressed", Glow(0.9f));
        b.AddThemeStyleboxOverride("hover_pressed", Glow(1f));
        b.AddThemeFontOverride("font", LauncherTheme.Serif);
        b.AddThemeFontSizeOverride("font_size", fontSize);
        b.AddThemeColorOverride("font_color", new Color(LauncherTheme.Text, 0.55f));
        b.AddThemeColorOverride("font_hover_color", LauncherTheme.Bone);
        b.AddThemeColorOverride("font_pressed_color", LauncherTheme.Bone);
        b.AddThemeColorOverride("font_hover_pressed_color", LauncherTheme.Bone);
    }
}

/// <summary>
/// The world switch every page shares: the three games by name with their emblems, optionally led by an entry for all
/// of them ("All three", "The Trilogy"). <see cref="Chosen"/> gives the game, or null for the leading entry.
/// </summary>
public partial class WorldSwitch : ViewSwitch
{
    /// <summary>A world was chosen (null: the leading "all" entry).</summary>
    public event Action<Game?>? WorldChosen;

    readonly List<Game?> _games;

    /// <param name="compact">Short names (DS3, DS2, DS1) for a row that shares its line with other controls.</param>
    public WorldSwitch(string? all = null, bool glyphs = true, bool compact = false) : base(Entries(all, compact), glyphs, compact ? 16 : 18)
    {
        _games = [];
        if (all != null) _games.Add(null);
        foreach (var style in WorldStyle.All) _games.Add(style.Game);
        Chosen += i => WorldChosen?.Invoke(_games[i]);
        // Each game's entry lights in a trace of its own colour (WorldStyle.TintOf).
        for (int i = 0; i < _games.Count; i++)
            if (_games[i] is { } g) Tint(i, LauncherTheme.Bone.Lerp(WorldStyle.TintOf(g), 0.38f));
    }

    public WorldSwitch() : this(null) { }

    static IEnumerable<(string, Texture2D?)> Entries(string? all, bool compact)
    {
        if (all != null) yield return (all, null);
        foreach (var style in WorldStyle.All) yield return (compact ? ModeStyle.Short(style.Game) : Name(style.Game), GameEmblem.For(style.Game));
    }

    /// <summary>The game's name as the switch writes it.</summary>
    public static string Name(Game game) => game switch { Game.Ds2 => "Dark Souls II", Game.Dsr => "Dark Souls", _ => "Dark Souls III" };

    /// <summary>Lights a world (null: the leading entry) without raising anything.</summary>
    public void SelectWorld(Game? game) => Select(Math.Max(0, _games.IndexOf(game)));

    public Game? World => Selected >= 0 && Selected < _games.Count ? _games[Selected] : null;
}

/// <summary>
/// Character, Status: one header tab over two pages, the attributes (the respec) and the covenants. Each page carries
/// this switch at its top; LT / RT step it.
/// </summary>
public static class StatusSwitch
{
    static readonly string[] Pages = ["Respec", "Covenants"];

    /// <summary>The other page was chosen: its name in LauncherRoot.Pages.</summary>
    public static event Action<string>? Chosen;

    public static ViewSwitch Build(string current)
    {
        var s = new ViewSwitch([("Attributes", null), ("Covenants", null)]);
        int at = Array.IndexOf(Pages, current);
        s.Select(at);
        s.Chosen += i =>
        {
            // The page itself does not change: the shell swaps to the other one, whose switch shows it lit.
            s.Select(at);
            if (i != at) Chosen?.Invoke(Pages[i]);
        };
        return s;
    }

    /// <summary>LT / RT on either page.</summary>
    public static void Step(string current) => Chosen?.Invoke(Pages[(Array.IndexOf(Pages, current) + 1) % Pages.Length]);
}

public partial class ViewSwitch
{
    /// <summary>
    /// A filter entry (Lords: All, Remaining, Felled; the wiki's categories): the same text entry as the switch's, lit by
    /// the glow when chosen, with its own side room so a row of them can sit close. No pill, no box.
    /// </summary>
    public static void StyleChip(Button b, int fontSize = 16)
    {
        static StyleBox Glow(float strength)
        {
            var sb = MenuStyle.RowGlow(strength);
            sb.ContentMarginLeft = sb.ContentMarginRight = 9;
            sb.ContentMarginTop = 2;
            sb.ContentMarginBottom = 4;
            return sb;
        }
        var empty = new StyleBoxEmpty { ContentMarginLeft = 9, ContentMarginRight = 9, ContentMarginTop = 2, ContentMarginBottom = 4 };
        foreach (var state in new[] { "normal", "disabled", "focus" }) b.AddThemeStyleboxOverride(state, empty);
        b.AddThemeStyleboxOverride("hover", Glow(0.4f));
        b.AddThemeStyleboxOverride("pressed", Glow(0.9f));
        b.AddThemeStyleboxOverride("hover_pressed", Glow(1f));
        b.AddThemeFontOverride("font", LauncherTheme.Serif);
        b.AddThemeFontSizeOverride("font_size", fontSize);
        b.AddThemeColorOverride("font_color", new Color(LauncherTheme.Text, 0.55f));
        b.AddThemeColorOverride("font_hover_color", LauncherTheme.Bone);
        b.AddThemeColorOverride("font_pressed_color", LauncherTheme.Bone);
        b.AddThemeColorOverride("font_hover_pressed_color", LauncherTheme.Bone);
    }
}
