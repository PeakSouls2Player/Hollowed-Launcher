using Godot;

namespace DSCollection.Launcher.UI.Shell.Pad;

/// <summary>Which face-button art the prompts use: the pad in use, or one picked in Settings.</summary>
public enum PromptStyle { Auto, Xbox, PlayStation, Nintendo }

/// <summary>
/// The launcher's remappable controls (Settings, Controls): which pad button and which key does A, B, X, Y, the
/// bumpers, the triggers and Menu. A binding names the logical button the code and prompts speak of (A = select) and the
/// physical one pressed for it; the prompts draw the physical one. Moving the focus (d-pad, left stick, arrows) and Back
/// to game (View / F1, the same key that opens the launcher in game) stay fixed. Also applies the UI scale.
/// </summary>
public static class PadBindings
{
    /// <summary>The logical buttons the player can rebind, in the order Settings lists them.</summary>
    public static readonly (PadButton Button, string Action, string Label)[] Remappable =
    [
        (PadButton.A, "ui_accept", "Select"),
        (PadButton.B, "ui_cancel", "Back"),
        (PadButton.X, "pad_x", "Page action"),
        (PadButton.Y, "pad_y", "Second page action"),
        (PadButton.LB, "nav_prev", "Previous page"),
        (PadButton.RB, "nav_next", "Next page"),
        (PadButton.LT, "nav_sub_prev", "Previous world or category"),
        (PadButton.RT, "nav_sub_next", "Next world or category"),
        (PadButton.Menu, "pad_menu", "Quick menu"),
    ];

    /// <summary>Physical pad buttons a binding may use (View is Back to game; the d-pad moves the focus).</summary>
    public static readonly PadButton[] PadChoices =
        [PadButton.A, PadButton.B, PadButton.X, PadButton.Y, PadButton.LB, PadButton.RB, PadButton.LT, PadButton.RT, PadButton.LStick, PadButton.RStick, PadButton.Menu];

    /// <summary>Keys that keep their own job: typing, moving, confirming, backing out and Back to game.</summary>
    public static readonly Key[] ReservedKeys =
        [Key.Enter, Key.KpEnter, Key.Space, Key.Escape, Key.Up, Key.Down, Key.Left, Key.Right, Key.Tab, Key.F1, Key.Backspace, Key.Delete];

    public static readonly Dictionary<PadButton, Key> DefaultKeys = new()
    {
        [PadButton.X] = Key.X, [PadButton.Y] = Key.Y, [PadButton.LB] = Key.Q, [PadButton.RB] = Key.E,
        [PadButton.LT] = Key.Z, [PadButton.RT] = Key.C, [PadButton.Menu] = Key.F10,
    };

    /// <summary>The UI scales Settings offers.</summary>
    public static readonly float[] Scales = [0.8f, 0.9f, 1f, 1.1f, 1.25f, 1.4f, 1.6f];

    static Dictionary<PadButton, PadButton> _pad = new();
    static Dictionary<PadButton, Key> _keys = new();

    /// <summary>Goes up on every change, so the prompt bar redraws.</summary>
    public static int Revision { get; private set; }

    /// <summary>True while Settings waits for the button or key to bind; the shell ignores the press.</summary>
    public static bool Capturing { get; set; }

    /// <summary>The pad button pressed for <paramref name="logical"/>.</summary>
    public static PadButton PadOf(PadButton logical) => _pad.TryGetValue(logical, out var b) ? b : logical;

    /// <summary>The key pressed for <paramref name="logical"/>, or null for A and B (Enter and Esc, fixed).</summary>
    public static Key? KeyOf(PadButton logical) =>
        _keys.TryGetValue(logical, out var k) ? k : DefaultKeys.TryGetValue(logical, out var d) ? d : null;

    /// <summary>Applies ui.json's bindings, prompt style and UI scale. Safe to call again after any change.</summary>
    public static void Apply(UiSettings ui, Window root)
    {
        _pad = Clean(ui.PadMap.Where(p => Remappable.Any(r => r.Button == p.Key) && PadChoices.Contains(p.Value)));
        _keys = new Dictionary<PadButton, Key>(ui.KeyMap.Where(p => DefaultKeys.ContainsKey(p.Key) && !ReservedKeys.Contains(p.Value)));
        var keys = DefaultKeys.Keys.Select(b => _keys.TryGetValue(b, out var k) ? k : DefaultKeys[b]).ToList();
        if (keys.Distinct().Count() != keys.Count) _keys = new();
        foreach (var (logical, action, _) in Remappable)
        {
            if (!InputMap.HasAction(action)) InputMap.AddAction(action, 0.5f);
            foreach (var e in InputMap.ActionGetEvents(action))
                if (e is InputEventJoypadButton || e is InputEventJoypadMotion { Axis: JoyAxis.TriggerLeft or JoyAxis.TriggerRight }
                    || e is InputEventKey && DefaultKeys.ContainsKey(logical))
                    InputMap.ActionEraseEvent(action, e);
            InputMap.ActionAddEvent(action, PadEvent(PadOf(logical)));
            if (KeyOf(logical) is Key key) InputMap.ActionAddEvent(action, new InputEventKey { Keycode = key });
        }
        PadInput.SetStyleOverride(ui.ButtonPrompts);
        FitScale.Apply(root, Mathf.Clamp(ui.UiScale, Scales[0], Scales[^1]));
        Revision++;
        PadInput.NotifyChanged();
    }

    /// <summary>Binds <paramref name="logical"/> to a pad button; the button it had moves to whatever used it before.</summary>
    public static void SetPad(UiSettings ui, PadButton logical, PadButton physical)
    {
        var map = Remappable.ToDictionary(r => r.Button, r => PadOf(r.Button));
        var old = map[logical];
        foreach (var other in map.Keys.ToList())
            if (other != logical && map[other] == physical) map[other] = old;
        map[logical] = physical;
        ui.PadMap = map.Where(p => p.Key != p.Value).ToDictionary();
    }

    /// <summary>Binds <paramref name="logical"/> to a key, swapping with the action that had it. False for a reserved key.</summary>
    public static bool SetKey(UiSettings ui, PadButton logical, Key key)
    {
        if (ReservedKeys.Contains(key) || !DefaultKeys.ContainsKey(logical)) return false;
        var map = DefaultKeys.Keys.ToDictionary(b => b, b => KeyOf(b)!.Value);
        var old = map[logical];
        foreach (var other in map.Keys.ToList())
            if (other != logical && map[other] == key) map[other] = old;
        map[logical] = key;
        ui.KeyMap = map.Where(p => DefaultKeys[p.Key] != p.Value).ToDictionary();
        return true;
    }

    public static void Reset(UiSettings ui)
    {
        ui.PadMap = new();
        ui.KeyMap = new();
    }

    /// <summary>The pad button an event pressed, if it is one a binding may use.</summary>
    public static PadButton? Pressed(InputEvent e) => e switch
    {
        InputEventJoypadButton { Pressed: true } j => j.ButtonIndex switch
        {
            JoyButton.A => PadButton.A, JoyButton.B => PadButton.B, JoyButton.X => PadButton.X, JoyButton.Y => PadButton.Y,
            JoyButton.LeftShoulder => PadButton.LB, JoyButton.RightShoulder => PadButton.RB,
            JoyButton.LeftStick => PadButton.LStick, JoyButton.RightStick => PadButton.RStick, JoyButton.Start => PadButton.Menu,
            _ => null,
        },
        InputEventJoypadMotion { Axis: JoyAxis.TriggerLeft, AxisValue: > 0.5f } => PadButton.LT,
        InputEventJoypadMotion { Axis: JoyAxis.TriggerRight, AxisValue: > 0.5f } => PadButton.RT,
        _ => null,
    };

    static InputEvent PadEvent(PadButton b) => b switch
    {
        PadButton.LT => new InputEventJoypadMotion { Axis = JoyAxis.TriggerLeft, AxisValue = 1 },
        PadButton.RT => new InputEventJoypadMotion { Axis = JoyAxis.TriggerRight, AxisValue = 1 },
        _ => new InputEventJoypadButton
        {
            ButtonIndex = b switch
            {
                PadButton.A => JoyButton.A, PadButton.B => JoyButton.B, PadButton.X => JoyButton.X, PadButton.Y => JoyButton.Y,
                PadButton.LB => JoyButton.LeftShoulder, PadButton.RB => JoyButton.RightShoulder,
                PadButton.LStick => JoyButton.LeftStick, PadButton.RStick => JoyButton.RightStick, _ => JoyButton.Start,
            },
        },
    };

    /// <summary>A hand-edited ui.json with two actions on one button falls back to the default layout.</summary>
    static Dictionary<PadButton, PadButton> Clean(IEnumerable<KeyValuePair<PadButton, PadButton>> pairs)
    {
        var map = new Dictionary<PadButton, PadButton>(pairs);
        var used = Remappable.Select(r => map.TryGetValue(r.Button, out var p) ? p : r.Button).ToList();
        return used.Distinct().Count() == used.Count ? map : new();
    }
}
