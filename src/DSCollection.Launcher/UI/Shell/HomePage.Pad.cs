using DSCollection.Launcher.Model.Launch.Classic;
using DSCollection.Launcher.UI.Shell.Pad;
using Godot;

namespace DSCollection.Launcher.UI.Shell;

/// <summary>Home on a pad: A picks a world and travels, X switches Cross Mode / Classic, Y opens the equipment.</summary>
public partial class HomePage : IPadPage, IPadHints, IPadActions
{
    public Control? PadFocus => _worldButtons.GetValueOrDefault(_world);

    public void AddPadHints(PadHints hints, Control? focus)
    {
        var world = _worldButtons.FirstOrDefault(w => w.Value == focus);
        if (ContinueFocused(focus)) hints.Add(PadButton.A, "Continue");
        else if (focus == _travel || world.Value != null && world.Key == _world) hints.Add(PadButton.A, "Travel");
        else if (world.Value != null) hints.Add(PadButton.A, "Choose world");
        hints.Add(PadButton.X, PlayModeChooser.Title(_mode == PlayMode.Classic ? PlayMode.Collection : PlayMode.Classic));
        hints.Add(PadButton.Y, "Equipment");
    }

    public bool PadAction(PadButton button)
    {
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
