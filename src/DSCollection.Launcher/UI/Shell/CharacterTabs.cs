using DSCollection.Core.Model;
using Godot;

namespace DSCollection.Launcher.UI.Shell;

/// <summary>
/// Classic Mode's per-game characters as quiet tabs: each game's emblem, the character's name first, and a soft line
/// under it (DS3 · Soul Level 9). No boxes; the chosen one is lit and underlined in the mode's colour.
/// Emblems come from <see cref="GameEmblem"/>; without one a small diamond stands in.
/// </summary>
public partial class CharacterTabs : HBoxContainer
{
    public event Action<Game>? Chosen;

    readonly Dictionary<Game, (Control Tab, Label Name, Label Line, ColorRect Rule, Control Emblem)> _tabs = new();
    Game _selected = Game.Ds3;
    Color _accent = ModeStyle.ClassicColor;

    public CharacterTabs()
    {
        AddThemeConstantOverride("separation", 34);
        foreach (var style in WorldStyle.All) Add(style.Game);
    }

    void Add(Game game)
    {
        var tab = new VBoxContainer { MouseFilter = MouseFilterEnum.Stop, MouseDefaultCursorShape = CursorShape.PointingHand, FocusMode = FocusModeEnum.None };
        tab.AddThemeConstantOverride("separation", 2);
        tab.TooltipText = $"Show {WorldStyle.For(game).Title}'s own character";

        var head = new HBoxContainer();
        head.AddThemeConstantOverride("separation", 10);
        var emblem = Emblem(game);
        head.AddChild(emblem);
        var text = new VBoxContainer();
        text.AddThemeConstantOverride("separation", -2);
        var name = Ui.Label("…", "HeaderMedium");
        name.AddThemeFontSizeOverride("font_size", 21);
        text.AddChild(name);
        var line = Ui.Label(ModeStyle.Short(game), "ItalicLabel");
        line.AddThemeFontSizeOverride("font_size", 14);
        text.AddChild(line);
        head.AddChild(text);
        tab.AddChild(head);

        var rule = new ColorRect { CustomMinimumSize = new Vector2(0, 2), MouseFilter = MouseFilterEnum.Ignore };
        tab.AddChild(Ui.Margin(rule, 0, 6, 0, 0));

        tab.GuiInput += e =>
        {
            if (e is InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: true }) Chosen?.Invoke(game);
        };
        tab.MouseEntered += () => { if (game != _selected) tab.Modulate = new Color(1, 1, 1, 0.85f); };
        tab.MouseExited += () => Paint();
        _tabs[game] = (tab, name, line, rule, emblem);
        AddChild(tab);
    }

    static Control Emblem(Game game)
    {
        if (GameEmblem.For(game) is { } tex)
            return new TextureRect
            {
                Texture = tex, CustomMinimumSize = new Vector2(30, 30), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered, SizeFlagsVertical = SizeFlags.ShrinkCenter,
                MouseFilter = MouseFilterEnum.Ignore,
            };
        var diamond = Ui.Label("◆", "Caption");
        diamond.AddThemeFontSizeOverride("font_size", 13);
        diamond.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        return diamond;
    }

    /// <summary>Each game's character: name first, then the game and soul level; null shows the game alone.</summary>
    public void SetCharacter(Game game, string? name, int? soulLevel, bool loaded)
    {
        var t = _tabs[game];
        t.Name.Text = name ?? (loaded ? "No character" : "…");
        t.Line.Text = soulLevel is int sl ? $"{ModeStyle.Short(game)}  ·  Soul Level {sl}" : ModeStyle.Short(game);
    }

    public void Select(Game game)
    {
        _selected = game;
        Paint();
    }

    public void SetAccent(Color accent)
    {
        _accent = accent;
        Paint();
    }

    void Paint()
    {
        foreach (var (game, t) in _tabs)
        {
            bool on = game == _selected;
            t.Tab.Modulate = on ? Colors.White : new Color(1, 1, 1, 0.55f);
            t.Name.AddThemeColorOverride("font_color", on ? LauncherTheme.Bone : LauncherTheme.Text);
            t.Line.AddThemeColorOverride("font_color", on ? _accent : LauncherTheme.TextDim);
            t.Rule.Color = on ? _accent : new Color(0, 0, 0, 0);
            if (t.Emblem is TextureRect tr) tr.Modulate = on ? Colors.White : new Color(1, 1, 1, 0.6f);
            else t.Emblem.AddThemeColorOverride("font_color", on ? _accent : LauncherTheme.TextDim);
        }
    }
}
