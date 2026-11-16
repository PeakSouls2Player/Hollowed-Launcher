using Godot;

namespace DSCollection.Launcher.UI.Shell.Pad;

/// <summary>
/// The one place a launcher run without a person at it shuts real controllers out. Godot reads pads while its window is
/// unfocused, so a pad driving a game beside an off-screen screenshot run (another thread's DS3 boot) reached the run:
/// View and R3 opened Search (the overhaul's SearchKeys reads the raw buttons), B went back to Home. Three ways in, three
/// guards here:
/// <list type="bullet">
/// <item>Events (_Input, GUI, _UnhandledInput, raw InputEventJoypad* checks anywhere): this node sits last under the root
/// window, where Godot hands every input event first, and marks pad events handled, so nothing after it sees them.</item>
/// <item>Actions (InputMap: ui_*, nav_*, pad_*, polled with Input.IsAction*): their pad bindings are erased, again whenever
/// some were added since (a binding registered after start).</item>
/// <item>Direct polling (Input.GetJoyAxis, IsJoyButtonPressed, GetConnectedJoypads): <see cref="Axis"/>, <see cref="Pressed"/>
/// and <see cref="AnyPad"/> read nothing while the gate is shut. Launcher code polls pads only through them (a test checks).</item>
/// </list>
/// Scripted input (DSC_PAD_SCRIPT) keeps the gate open: the script is the pad then.
/// </summary>
public sealed partial class PadGate : Node
{
    /// <summary>Real controllers are shut out (a screenshot run with no pad script).</summary>
    public static bool Shut { get; private set; }

    double _sinceErase;

    /// <summary>Shuts real controllers out for the rest of the run and puts the gate under <paramref name="root"/>.</summary>
    public static void ShutOut(Window root)
    {
        Shut = true;
        PadInput.IgnoreRealPads = true;
        EraseBindings();
        var gate = new PadGate { Name = "PadGate", ProcessMode = ProcessModeEnum.Always };
        root.CallDeferred(Node.MethodName.AddChild, gate);
    }

    /// <summary>A pad event the gate drops: any controller button or axis while shut.</summary>
    public static bool Drops(InputEvent e) => Shut && e is InputEventJoypadButton or InputEventJoypadMotion;

    /// <summary>A pad axis, or 0 while the gate is shut.</summary>
    public static float Axis(int device, JoyAxis axis) => Shut ? 0 : Input.GetJoyAxis(device, axis);

    /// <summary>A pad button held, or false while the gate is shut.</summary>
    public static bool Pressed(int device, JoyButton button) => !Shut && Input.IsJoyButtonPressed(device, button);

    /// <summary>Whether a controller is connected (none while the gate is shut).</summary>
    public static bool AnyPad => !Shut && Input.GetConnectedJoypads().Count > 0;

    public override void _Input(InputEvent e)
    {
        if (Drops(e)) GetViewport().SetInputAsHandled();
    }

    public override void _Process(double delta)
    {
        // Stay the last child, where events arrive first, when other nodes are added under the root after this one.
        if (GetParent() is { } parent && GetIndex() != parent.GetChildCount() - 1) parent.MoveChild(this, -1);
        if ((_sinceErase += delta) >= 1) { _sinceErase = 0; EraseBindings(); }
    }

    static void EraseBindings()
    {
        foreach (var action in InputMap.GetActions())
            foreach (var ev in InputMap.ActionGetEvents(action))
                if (ev is InputEventJoypadButton or InputEventJoypadMotion) InputMap.ActionEraseEvent(action, ev);
    }
}
