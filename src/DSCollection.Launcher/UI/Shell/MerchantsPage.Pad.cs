using DSCollection.Launcher.UI.Shell.Pad;
using Godot;

namespace DSCollection.Launcher.UI.Shell;

/// <summary>
/// The pad lands on the merchant the stage shows, or in the open shop on its first service or ware. Up from the ledger
/// reaches the filter chips (A turns one on or off), X clears them, Y lets locked stock in or out; in a merchant's
/// page LB/RB step to the previous and next merchant the chips leave.
/// </summary>
public partial class MerchantsPage : IPadPage, IPadHints, IPadActions
{
    public Control? PadFocus => _detail.Visible
        ? _firstShopRow is { } first && IsInstanceValid(first) && first.IsVisibleInTree() ? first : null
        : _shown != null && _rows.TryGetValue(_shown.Id, out var row) && row.IsVisibleInTree() && row.GetMeta("on", true).AsBool() ? row
        : FirstChip();

    public void AddPadHints(PadHints hints, Control? focus)
    {
        if (_detail.Visible) return;
        if (_goodsChips.Values.Concat(_serviceChips.Values).Append(_lockedChip).FirstOrDefault(c => c.Button == focus) is { } chip)
            hints.Add(PadButton.A, chip.Button.ButtonPressed ? "Turn off" : "Filter");
        if (FiltersActive) hints.Add(PadButton.X, "Clear filters");
        hints.Add(PadButton.Y, _includeLocked ? "Hide locked stock" : "Show locked stock");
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
                ToggleLocked();
                return true;
        }
        return false;
    }
}
