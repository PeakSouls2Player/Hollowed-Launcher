using DSCollection.Launcher.UI.Shell;
using Godot;

namespace DSCollection.Launcher.UI.Looks;

/// <summary>
/// One line of the Appearance page: its name on the left, the current choice on the right between two chevrons, and a
/// colour chip for swatches. Controller first: left / right (d-pad or stick) step the choice, A steps forward; with a
/// mouse the chevrons step and a click on the line steps forward. The line lights in the world's colour when focused.
/// </summary>
public partial class LookStepper : Button
{
    public sealed record Choice(string Label, Color? Chip = null);

    readonly Label _name, _value, _left, _right, _hint;
    readonly ColorRect _chip;
    readonly ReferenceRect _chipEdge;
    IReadOnlyList<Choice> _choices = [];
    int _index;
    Color _accent = LauncherTheme.Accent;

    /// <summary>The choice moved (by the player): the new index.</summary>
    public event Action<int>? Changed;

    public LookStepper(string name, string? hint = null)
    {
        FocusMode = FocusModeEnum.All;
        MouseDefaultCursorShape = CursorShape.PointingHand;
        CustomMinimumSize = new Vector2(0, hint == null ? 52 : 64);
        SizeFlagsHorizontal = SizeFlags.ExpandFill;
        Flat = true;
        foreach (var state in new[] { "normal", "hover", "pressed", "hover_pressed", "focus", "disabled" })
            AddThemeStyleboxOverride(state, new StyleBoxEmpty());

        var row = Ui.HBox(14);
        row.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        row.OffsetLeft = 18; row.OffsetRight = -14;
        row.MouseFilter = MouseFilterEnum.Ignore;
        AddChild(row);

        var names = Ui.VBox(0);
        names.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        names.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        names.MouseFilter = MouseFilterEnum.Ignore;
        _name = Ui.Label(name, "Caption");
        _name.MouseFilter = MouseFilterEnum.Ignore;
        names.AddChild(_name);
        _hint = Ui.Label(hint ?? "", "DimLabel");
        _hint.AddThemeFontSizeOverride("font_size", 13);
        _hint.Visible = hint != null;
        // A long hint trims rather than pushing the chevrons along.
        _hint.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        _hint.CustomMinimumSize = new Vector2(1, 0);
        _name.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        _hint.MouseFilter = MouseFilterEnum.Ignore;
        names.AddChild(_hint);
        row.AddChild(names);

        _left = Chevron("‹");
        row.AddChild(_left);
        _chip = new ColorRect { CustomMinimumSize = new Vector2(22, 22), SizeFlagsVertical = SizeFlags.ShrinkCenter, MouseFilter = MouseFilterEnum.Ignore };
        // A thin edge, so a dark shade (black hair) still reads as a swatch on the dark panel.
        _chipEdge = new ReferenceRect { BorderColor = new Color(LauncherTheme.Bone, 0.4f), BorderWidth = 1, EditorOnly = false, MouseFilter = MouseFilterEnum.Ignore };
        _chipEdge.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _chip.AddChild(_chipEdge);
        // Always takes its room, clear when the line has no colour, so chevrons line up.
        row.AddChild(_chip);
        _value = Ui.Label("", "HeaderMedium", HorizontalAlignment.Center);
        _value.AddThemeFontSizeOverride("font_size", 19);
        _value.CustomMinimumSize = new Vector2(230, 0);
        _value.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        _value.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        _value.MouseFilter = MouseFilterEnum.Ignore;
        row.AddChild(_value);
        _right = Chevron("›");
        row.AddChild(_right);

        FocusEntered += Paint;
        FocusExited += Paint;
        MouseEntered += Paint;
        MouseExited += Paint;
        Pressed += () => Step(+1);
        Paint();
    }

    static Label Chevron(string glyph)
    {
        var l = Ui.Label(glyph, "HeaderMedium", HorizontalAlignment.Center);
        l.AddThemeFontSizeOverride("font_size", 26);
        l.CustomMinimumSize = new Vector2(22, 0);
        l.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        l.MouseFilter = MouseFilterEnum.Ignore;
        return l;
    }

    /// <summary>The player asked for less motion (Settings): steps change without the slide.</summary>
    public static bool ReduceMotion { get; set; }

    public int Index => _index;
    public int Count => _choices.Count;

    public Color Accent { get => _accent; set { _accent = value; Paint(); } }

    /// <summary>Sets the list and the shown choice without raising <see cref="Changed"/>.</summary>
    public void Set(IReadOnlyList<Choice> choices, int index)
    {
        _choices = choices;
        _index = choices.Count == 0 ? 0 : Math.Clamp(index, 0, choices.Count - 1);
        Paint();
    }

    public void Step(int dir)
    {
        if (_choices.Count < 2) return;
        _index = ((_index + dir) % _choices.Count + _choices.Count) % _choices.Count;
        Paint();
        Bump(dir);
        Changed?.Invoke(_index);
    }

    public override void _GuiInput(InputEvent e)
    {
        if (e.IsActionPressed("ui_left", allowEcho: true)) { Step(-1); AcceptEvent(); return; }
        if (e.IsActionPressed("ui_right", allowEcho: true)) { Step(+1); AcceptEvent(); return; }
        // A click on the left chevron's half steps back; anywhere else steps forward (Pressed).
        if (e is InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: true } mb && mb.Position.X < _value.GetGlobalRect().Position.X - GlobalPosition.X + 4
            && mb.Position.X > _left.GetGlobalRect().Position.X - GlobalPosition.X - 10)
        { Step(-1); AcceptEvent(); }
    }

    void Bump(int dir)
    {
        if (ReduceMotion) return;
        _value.PivotOffset = _value.Size / 2;
        var t = CreateTween();
        _value.Position += new Vector2(8 * dir, 0);
        _value.Modulate = new Color(1, 1, 1, 0.4f);
        t.SetParallel().TweenProperty(_value, "position:x", _value.Position.X - 8 * dir, 0.16).SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.Out);
        t.TweenProperty(_value, "modulate:a", 1f, 0.16);
    }

    void Paint()
    {
        bool lit = HasFocus() || IsHovered();
        var choice = _choices.Count > 0 ? _choices[_index] : null;
        _value.Text = choice?.Label ?? "—";
        _chip.Color = choice?.Chip ?? new Color(0, 0, 0, 0);
        _chipEdge.Visible = choice?.Chip != null;
        bool many = _choices.Count > 1;
        _left.Modulate = _right.Modulate = new Color(1, 1, 1, many ? (lit ? 1f : 0.35f) : 0f);
        _left.AddThemeColorOverride("font_color", lit ? _accent : LauncherTheme.TextDim);
        _right.AddThemeColorOverride("font_color", lit ? _accent : LauncherTheme.TextDim);
        _name.AddThemeColorOverride("font_color", lit ? _accent : LauncherTheme.TextDim);
        _value.AddThemeColorOverride("font_color", lit ? LauncherTheme.Bone : LauncherTheme.Text);
        var box = LauncherTheme.Box(lit ? new Color(_accent, 0.10f) : new Color(0, 0, 0, 0.18f), lit ? new Color(_accent, 0.55f) : new Color(LauncherTheme.Border, 0.6f), 1, 3, 0);
        box.BorderWidthLeft = lit ? 3 : 1;
        AddThemeStyleboxOverride("normal", box);
        AddThemeStyleboxOverride("hover", box);
        AddThemeStyleboxOverride("focus", box);
        AddThemeStyleboxOverride("pressed", box);
        AddThemeStyleboxOverride("hover_pressed", box);
    }
}
