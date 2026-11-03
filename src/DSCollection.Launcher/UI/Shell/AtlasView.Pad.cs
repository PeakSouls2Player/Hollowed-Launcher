using DSCollection.Launcher.UI.Shell.Pad;
using Godot;

namespace DSCollection.Launcher.UI.Shell;

/// <summary>
/// The real map on a pad: the d-pad pans (AtlasView._GuiInput), the right stick zooms, X / Y step the floors, A pins the
/// spot under the crosshair (or opens the pin there).
/// </summary>
public partial class AtlasView : IPadStick, IPadHints, IPadActions
{
    public void PadStick(Vector2 stick, float delta)
    {
        if (Mathf.Abs(stick.Y) < 0.2f) return;
        ZoomAt(Size / 2, Mathf.Exp(-stick.Y * 1.8f * delta));
    }

    public void AddPadHints(PadHints hints, Control? focus)
    {
        if (focus != this) return;
        hints.Add(PadButton.DPad, "Pan").Add(PadButton.RStick, "Zoom");
        if (PlaceRequested != null) hints.Add(PadButton.A, PinAt(Size / 2) != null ? "Open pin" : "Pin here");
        if (FloorLabel().Length > 0) hints.Add(PadButton.X, "Floor down").Add(PadButton.Y, "Floor up");
    }

    public bool PadAction(PadButton button)
    {
        if (button is not (PadButton.X or PadButton.Y) || FloorLabel().Length == 0) return false;
        StepFloor(button == PadButton.Y ? 1 : -1);
        return true;
    }

    /// <summary>A on the map: the pin under the crosshair is opened, else a new one is placed there.</summary>
    bool PinAtCrosshair()
    {
        if (PlaceRequested == null) return false;
        if (!ClickPin(Size / 2)) PlaceAtCenter();
        return true;
    }

    /// <summary>The crosshair shows while a pad or the keyboard drives the map.</summary>
    void UpdateCrosshair()
    {
        bool on = HasFocus() && PadInput.Device != InputDevice.Mouse && PlaceRequested != null;
        if (on != Crosshair) { Crosshair = on; QueueRedraw(); }
    }
}
