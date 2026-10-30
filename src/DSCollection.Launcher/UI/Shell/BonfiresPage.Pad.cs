using DSCollection.Core.Model;
using DSCollection.Launcher.UI.Shell.Pad;
using Godot;

namespace DSCollection.Launcher.UI.Shell;

/// <summary>
/// The pad lands on the bonfire the showcase shows; the d-pad walks the ledger, A travels, X switches kindled/all
/// bonfires and Y steps the world (All worlds, Lordran, Drangleic, Lothric).
/// </summary>
public partial class BonfiresPage : IPadPage, IPadHints, IPadActions
{
    public Control? PadFocus => _shown != null && _rows.TryGetValue(_shown.Key, out var row) && IsInstanceValid(row) && row.IsVisibleInTree()
        ? row
        : _ledger == null ? null : PadInput.FirstIn(_ledger);

    public void AddPadHints(PadHints hints, Control? focus)
    {
        if (_shown is { CanTravel: true } && focus is Button b && _rows.ContainsValue(b)) hints.Add(PadButton.A, "Travel");
        hints.Add(PadButton.X, _litOnly ? "All bonfires" : "Kindled only");
        hints.Add(PadButton.Y, "World");
    }

    public bool PadAction(PadButton button)
    {
        if (button == PadButton.X)
        {
            SetLitOnly(!_litOnly);
            Callable.From(() => PadFocus?.GrabFocus()).CallDeferred();
            return true;
        }
        if (button == PadButton.Y)
        {
            Game?[] order = [null, Game.Dsr, Game.Ds2, Game.Ds3];
            PickWorld(order[(Array.IndexOf(order, _game) + 1) % order.Length]);
            Callable.From(() => PadFocus?.GrabFocus()).CallDeferred();
            return true;
        }
        return false;
    }
}
