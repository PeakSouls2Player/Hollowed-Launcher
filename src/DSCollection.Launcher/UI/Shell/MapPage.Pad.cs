using DSCollection.Launcher.UI.Shell.Pad;
using Godot;

namespace DSCollection.Launcher.UI.Shell;

public partial class MapPage
{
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
