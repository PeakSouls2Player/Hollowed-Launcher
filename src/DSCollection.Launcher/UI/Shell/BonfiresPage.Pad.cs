using DSCollection.Launcher.UI.Shell.Pad;
using Godot;

namespace DSCollection.Launcher.UI.Shell;

/// <summary>The pad lands on the first bonfire card shown (the player's own tier), not on the tier I chip.</summary>
public partial class BonfiresPage : IPadPage
{
    public Control? PadFocus => _list == null ? null : PadInput.FirstIn(_list);
}
