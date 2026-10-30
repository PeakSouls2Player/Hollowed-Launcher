using DSCollection.Launcher.UI.Shell.Pad;
using Godot;

namespace DSCollection.Launcher.UI.Shell;

/// <summary>The pad lands on the lord the stage shows, not on the first world tab.</summary>
public partial class BossesPage : IPadPage
{
    public Control? PadFocus => _shown != null && _rows.TryGetValue(_shown.Id, out var row) && row.IsVisibleInTree() ? row : null;
}
