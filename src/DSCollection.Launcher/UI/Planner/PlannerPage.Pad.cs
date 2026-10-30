using DSCollection.Launcher.UI.Shell.Pad;
using Godot;

namespace DSCollection.Launcher.UI.Planner;

/// <summary>The pad lands on the first gear slot, not the build name box and Save button that come first in the header.</summary>
public partial class PlannerPage : IPadPage
{
    public Control? PadFocus => _slotButtons.Values.FirstOrDefault(b => b.IsVisibleInTree());
}
