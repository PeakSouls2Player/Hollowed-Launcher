using DSCollection.Launcher.UI.Shell.Pad;
using Godot;

namespace DSCollection.Launcher.UI.Shell;

/// <summary>
/// The pad lands on the merchant the stage shows (in the open drawer on its first filter, in a merchant's page on its
/// first service or ware). In the list A opens a merchant, Y opens the filter drawer, X clears the filter, LT/RT step
/// the worlds and LB/RB jump between areas; in the drawer A turns a filter on or off and B or Y close it; in a
/// merchant's page LB/RB step to the previous and next merchant the filter leaves.
/// </summary>
public partial class MerchantsPage : IPadPage, IPadHints, IPadActions, IPadOwnTabs
{
    public Control? PadFocus => _detail.Visible
        ? _firstShopRow is { } first && IsInstanceValid(first) && first.IsVisibleInTree() ? first : null
        : _drawerOpen ? FirstDrawerRow() : ListFocus();

    public bool OwnsTabs => IsVisibleInTree();

    public void StepTab(int dir) => StepWorld(dir);

    public void AddPadHints(PadHints hints, Control? focus)
    {
        if (_detail.Visible)
        {
            hints.Add(PadButton.LB, "Merchant").Add(PadButton.RB, "Merchant");
            hints.Add(PadButton.LT, "Game").Add(PadButton.RT, "Game");
            return;
        }
        if (_drawerOpen)
        {
            var row = _goodsRows.Values.Concat(_serviceRows.Values).Append(_lockedRow).FirstOrDefault(r => r.Button == focus);
            if (row != null) hints.Add(PadButton.A, row.Button.ButtonPressed ? "Turn off" : "Turn on");
            else if (focus == _goodsHead.Button || focus == _servicesHead.Button)
                hints.Add(PadButton.A, (focus == _goodsHead.Button ? _goodsHead : _servicesHead).Open ? "Collapse" : "Expand");
            if (FiltersActive) hints.Add(PadButton.X, "Clear all");
            hints.Add(PadButton.Y, "Close").Add(PadButton.B, "Close");
        }
        else
        {
            if (focus is Button b && _rows.ContainsValue(b)) hints.Add(PadButton.A, "Open");
            else if (focus == _filterButton) hints.Add(PadButton.A, "Filter");
            hints.Add(PadButton.Y, "Filter");
            if (FiltersActive) hints.Add(PadButton.X, "Clear");
        }
        hints.Add(PadButton.LB, "Area").Add(PadButton.RB, "Area");
        hints.Add(PadButton.LT, "Game").Add(PadButton.RT, "Game");
    }

    public bool PadAction(PadButton button)
    {
        if (_detail.Visible || !IsVisibleInTree()) return false;
        switch (button)
        {
            case PadButton.X when FiltersActive:
                ClearFilters();
                return true;
            case PadButton.Y:
                ToggleDrawer();
                return true;
        }
        return false;
    }
}
