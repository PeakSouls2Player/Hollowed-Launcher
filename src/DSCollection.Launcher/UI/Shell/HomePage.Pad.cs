using DSCollection.Launcher.Model.Launch.Classic;
using DSCollection.Launcher.UI.Shell.Pad;
using Godot;

namespace DSCollection.Launcher.UI.Shell;

/// <summary>
/// Home on a pad. The menu: A opens the lit entry. The world choice (Travel): A picks a world and travels, X switches
/// Cross Mode / Classic, Y opens the equipment, B goes back to the menu.
/// </summary>
public partial class HomePage : IPadPage, IPadHints, IPadActions
{
    public Control? PadFocus => _travelOpen ? _worldButtons.GetValueOrDefault(_world) : MenuDefault();

    public void AddPadHints(PadHints hints, Control? focus)
    {
        if (!_travelOpen)
        {
            hints.Add(PadButton.A, ContinueFocused(focus) ? "Continue" : focus == _travelRow ? "Travel" : "Open");
            return;
        }
        var world = _worldButtons.FirstOrDefault(w => w.Value == focus);
        if (focus == _travel || world.Value != null && world.Key == _world) hints.Add(PadButton.A, "Travel");
        else if (world.Value != null) hints.Add(PadButton.A, "Choose world");
        hints.Add(PadButton.X, PlayModeChooser.Title(_mode == PlayMode.Classic ? PlayMode.Collection : PlayMode.Classic));
        hints.Add(PadButton.Y, "Equipment");
        hints.Add(PadButton.B, "Back");
    }

    public bool PadAction(PadButton button)
    {
        if (!_travelOpen) return false;
        switch (button)
        {
            case PadButton.X:
                PlayModeChosen?.Invoke(_mode == PlayMode.Classic ? PlayMode.Collection : PlayMode.Classic);
                return true;
            case PadButton.Y:
                EquipmentRequested?.Invoke();
                return true;
        }
        return false;
    }
}
