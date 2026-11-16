using DSCollection.Launcher.UI.Shell.Pad;
using Godot;

namespace DSCollection.Launcher.UI.Shell;

public partial class MapPage : IPadTabs, IPadHints, IPadActions
{
    /// <summary>LT / RT step the world.</summary>
    public void StepTab(int dir) => _worldSwitch.Step(dir);

    /// <summary>X steps the view (Map, Routes, Checklist), as the option row in the map's frame.</summary>
    public void AddPadHints(PadHints hints, Control? focus) => hints.Add(PadButton.X, "View");

    public bool PadAction(PadButton button)
    {
        if (button != PadButton.X) return false;
        CycleView(1);
        return true;
    }

    /// <summary>The area map on a pad: the d-pad walks the areas (MapCanvas._GuiInput), A travels to the one picked.</summary>
    sealed partial class MapCanvas : IPadHints
    {
        public void AddPadHints(PadHints hints, Control? focus)
        {
            if (focus != this) return;
            if (_page.SelectedArea != null) hints.Add(PadButton.A, "Travel");
            hints.Add(PadButton.DPad, "Move");
        }
    }
}
