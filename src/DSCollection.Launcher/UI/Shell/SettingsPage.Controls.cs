using DSCollection.Launcher.UI.Shell.Pad;
using Godot;

namespace DSCollection.Launcher.UI.Shell;

/// <summary>
/// Settings, Controls: interface size, which button art the prompts use, and the launcher's buttons remapped for pad
/// and keyboard (PadBindings). Press a cell, then the button or key to put there; the action that had it takes the old
/// one, so nothing is ever left unbound. Moving the focus and Back to game (View / F1, as in the games) stay fixed.
/// </summary>
public partial class SettingsPage
{
    /// <summary>The cell waiting for a press, and whether it wants a pad button (else a key).</summary>
    (Button Cell, PadButton Logical, bool Pad)? _capture;
    SceneTreeTimer? _captureTimeout;
    readonly List<Action> _controlRefresh = [];

    void ControlsSection(VBoxContainer column)
    {
        var box = Section(column, "Controls");

        var scaleRow = Ui.HBox(16);
        var scaleName = Ui.Label("Interface size", "BodyLabel");
        scaleName.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        scaleRow.AddChild(scaleName);
        var scale = new OptionButton { MouseDefaultCursorShape = CursorShape.PointingHand };
        var scales = PadBindings.Scales;
        foreach (var s in scales) scale.AddItem(Mathf.IsEqualApprox(s, 1f) ? "100% (as designed)" : $"{s * 100:0}%");
        scale.Selected = Nearest(scales, _ui.UiScale);
        scale.ItemSelected += i => { _ui.UiScale = scales[(int)i]; ApplyControls(); };
        scaleRow.AddChild(scale);
        box.AddChild(scaleRow);

        var promptRow = Ui.HBox(16);
        var promptName = Ui.Label("Button prompts", "BodyLabel");
        promptName.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        promptRow.AddChild(promptName);
        var prompts = new OptionButton { MouseDefaultCursorShape = CursorShape.PointingHand };
        foreach (var name in new[] { "Match the pad in use", "Xbox", "PlayStation", "Nintendo" }) prompts.AddItem(name);
        prompts.Selected = (int)_ui.ButtonPrompts;
        prompts.ItemSelected += i => { _ui.ButtonPrompts = (PromptStyle)(int)i; ApplyControls(); };
        promptRow.AddChild(prompts);
        box.AddChild(promptRow);
        Note(box, "Keyboard and mouse players see keys. With a pad, the prompts follow the one you last pressed.");

        box.AddChild(Ui.Margin(Ui.Label("Launcher buttons", "BodyLabel"), 0, 8, 0, 0));
        var grid = new GridContainer { Columns = 3 };
        grid.AddThemeConstantOverride("h_separation", 12);
        grid.AddThemeConstantOverride("v_separation", 6);
        grid.AddChild(Ui.Label("", "DimLabel"));
        grid.AddChild(Ui.Label("PAD", "Caption", HorizontalAlignment.Center));
        grid.AddChild(Ui.Label("KEY", "Caption", HorizontalAlignment.Center));
        foreach (var (logical, _, label) in PadBindings.Remappable)
        {
            var name = Ui.Label(label, "DimLabel");
            name.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            grid.AddChild(name);

            var pad = Cell();
            var glyph = new PadGlyph(logical) { ForcePad = true };
            var center = new CenterContainer { MouseFilter = MouseFilterEnum.Ignore };
            center.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
            center.AddChild(glyph);
            pad.AddChild(center);
            pad.Pressed += () => BeginCapture(pad, logical, padCell: true);
            grid.AddChild(pad);
            _controlRefresh.Add(() =>
            {
                pad.Text = "";
                center.Visible = true;
                glyph.Button = logical;
            });

            var key = Cell();
            bool fixedKey = !PadBindings.DefaultKeys.ContainsKey(logical);
            key.Disabled = fixedKey;
            if (fixedKey) key.TooltipText = logical == PadButton.A ? "Enter (and Space) always select." : "Esc always backs out.";
            key.Pressed += () => BeginCapture(key, logical, padCell: false);
            grid.AddChild(key);
            _controlRefresh.Add(() => key.Text = PadGlyph.KeyOf(logical));
        }
        // Fixed rows, shown so the whole layout is in one place.
        FixedRow(grid, "Move", "D-pad / left stick", "Arrows");
        FixedRow(grid, "Back to game", "View", "F1");
        box.AddChild(grid);
        Note(box, "Back to game stays on View and F1 to match the games: in game, F1, or Open launcher (L3) in the start menu, brings the launcher up.");

        var reset = new Button { Text = "Reset buttons to default", SizeFlagsHorizontal = SizeFlags.ShrinkBegin };
        reset.Pressed += () => { PadBindings.Reset(_ui); ApplyControls(); };
        box.AddChild(reset);
        RefreshControls();
    }

    static Button Cell() => new()
    {
        CustomMinimumSize = new Vector2(132, 34),
        MouseDefaultCursorShape = CursorShape.PointingHand,
        ClipText = true,
    };

    static void FixedRow(GridContainer grid, string label, string pad, string key)
    {
        grid.AddChild(Ui.Label(label, "DimLabel"));
        grid.AddChild(Ui.Label(pad, "ItalicLabel", HorizontalAlignment.Center));
        grid.AddChild(Ui.Label(key, "ItalicLabel", HorizontalAlignment.Center));
    }

    static void Note(VBoxContainer box, string text)
    {
        var n = Ui.Label(text, "DimLabel");
        n.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        box.AddChild(Ui.Margin(n, 4, -6, 0, 4));
    }

    static int Nearest(float[] values, float value)
    {
        int best = 0;
        for (int i = 1; i < values.Length; i++)
            if (Mathf.Abs(values[i] - value) < Mathf.Abs(values[best] - value)) best = i;
        return best;
    }

    void BeginCapture(Button cell, PadButton logical, bool padCell)
    {
        EndCapture();
        _capture = (cell, logical, padCell);
        PadBindings.Capturing = true;
        foreach (var child in cell.GetChildren()) if (child is CenterContainer g) g.Visible = false;
        cell.Text = padCell ? "Press a button…" : "Press a key…";
        var timer = GetTree().CreateTimer(6);
        _captureTimeout = timer;
        timer.Timeout += () => { if (_captureTimeout == timer) EndCapture(); };
    }

    void EndCapture()
    {
        if (_capture == null) return;
        var cell = _capture.Value.Cell;
        _capture = null;
        _captureTimeout = null;
        RefreshControls();
        cell.GrabFocus();
        // The press that set the binding must not also act as that button this frame (the shell polls the triggers).
        GetTree().CreateTimer(0.2).Timeout += () => { if (_capture == null) PadBindings.Capturing = false; };
    }

    public override void _Input(InputEvent e)
    {
        if (_capture is not { } c) return;
        switch (e)
        {
            case InputEventMouseButton { Pressed: true }:
                EndCapture();
                return;
            case InputEventKey { Pressed: true, Echo: false } k when k.Keycode == Key.Escape:
                EndCapture();
                break;
            case InputEventKey { Pressed: true, Echo: false } k when !c.Pad:
                if (PadBindings.SetKey(_ui, c.Logical, k.Keycode)) { EndCapture(); ApplyControls(); }
                else c.Cell.Text = $"{OS.GetKeycodeString(k.Keycode)} is kept";
                break;
            case InputEventJoypadButton or InputEventJoypadMotion when c.Pad && PadBindings.Pressed(e) is PadButton b:
                PadBindings.SetPad(_ui, c.Logical, b);
                EndCapture();
                ApplyControls();
                break;
            case InputEventJoypadButton { Pressed: true } when !c.Pad:
                EndCapture();
                break;
            case InputEventKey or InputEventJoypadButton or InputEventJoypadMotion:
                break;
            default:
                return;
        }
        GetViewport().SetInputAsHandled();
    }

    void ApplyControls()
    {
        PadBindings.Apply(_ui, GetTree().Root);
        RefreshControls();
        Commit();
    }

    void RefreshControls()
    {
        foreach (var refresh in _controlRefresh) refresh();
    }
}
