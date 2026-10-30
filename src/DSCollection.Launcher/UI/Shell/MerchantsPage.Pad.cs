using DSCollection.Launcher.UI.Shell.Pad;
using Godot;

namespace DSCollection.Launcher.UI.Shell;

/// <summary>The pad lands on the merchant the stage shows, or in the open shop on its first ware.</summary>
public partial class MerchantsPage : IPadPage
{
    public Control? PadFocus => _detail.Visible
        ? _firstShopRow is { } first && IsInstanceValid(first) && first.IsVisibleInTree() ? first : null
        : _shown != null && _rows.TryGetValue(_shown.Id, out var row) && row.IsVisibleInTree() ? row : null;
}
