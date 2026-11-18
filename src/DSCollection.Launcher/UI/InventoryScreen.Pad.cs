using DSCollection.Launcher.Model.Inventory;
using DSCollection.Launcher.Model.Launch.Classic;
using DSCollection.Launcher.UI.Inventory;
using DSCollection.Launcher.UI.Shell;
using DSCollection.Launcher.UI.Shell.Pad;
using Godot;

namespace DSCollection.Launcher.UI;

/// <summary>
/// Equipment on a pad, as in the games: A on a slot opens what fits it, A on an item equips it, X removes what the slot
/// holds, Y inspects the item (or, on the slots, switches whose body the character is drawn on), the right stick turns
/// and zooms the character.
/// </summary>
public partial class InventoryScreen : IPadHints, IPadActions, IPadTabs
{
    EquipSlot? FocusedSlot(Control? focus)
    {
        foreach (var (slot, tile) in _slotTiles)
            if (tile == focus) return slot;
        return null;
    }

    public void AddPadHints(PadHints hints, Control? focus)
    {
        if (FocusedSlot(focus) is EquipSlot slot)
        {
            hints.Add(PadButton.A, OwnView ? "Look" : "Change");
            if (_draft?[slot] != null && !OwnView) hints.Add(PadButton.X, "Remove");
        }
        else if (focus is ItemTile && _itemGrid.IsAncestorOf(focus))
        {
            hints.Add(PadButton.A, _selectedSlot != null && !OwnView ? "Equip" : "Select");
            if (!_inspect.Disabled) hints.Add(PadButton.Y, "Inspect");
        }
        if (_tab == Tab.Status && _live == null) hints.Add(PadButton.Y, _mode == PlayMode.Classic ? "Next game" : "Change body");
        hints.Add(PadButton.RStick, "Turn");
    }

    public bool PadAction(PadButton button)
    {
        var focus = GetViewport().GuiGetFocusOwner();
        if (button == PadButton.X && !OwnView && FocusedSlot(focus) is EquipSlot slot && _draft?[slot] != null)
        {
            _draft.Unequip(slot);
            return true;
        }
        if (button != PadButton.Y) return false;
        if (_tab != Tab.Status)
        {
            InspectHighlighted();
            return true;
        }
        StepBody(1);
        return true;
    }

    /// <summary>LT / RT: the next game's body (Classic: the next game's own character), in the order of the row under the stage.</summary>
    public void StepTab(int dir) => StepBody(dir);

    void StepBody(int dir)
    {
        // Over a running game the figure is that game's character on its own body.
        if (_live != null) return;
        if (_current == null && _mode != PlayMode.Classic) return;
        // Classic: the next game's own character, in the switcher's order.
        if (_mode == PlayMode.Classic)
        {
            var order = WorldStyle.All.Select(s => s.Game).ToList();
            ChooseClassicGame(order[(order.IndexOf(_classicGame) + dir + order.Count) % order.Count]);
            return;
        }
        // The next game's body, in the order of the buttons under the stage.
        var games = WorldStyle.All.Select(s => s.Game).ToList();
        int shown = games.FindIndex(g => _presentation[g].ButtonPressed);
        var next = games[(Math.Max(0, shown) + dir + games.Count) % games.Count];
        _presentation[next].SetPressedNoSignal(true);
        SetPresentation(next);
    }
}
