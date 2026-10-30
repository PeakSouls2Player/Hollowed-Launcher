using DSCollection.Launcher.UI.Shell.Pad;
using Godot;

namespace DSCollection.Launcher.UI.Codex;

/// <summary>Lore on a pad: Y to the search box, X shows or hides what you haven't found.</summary>
public partial class LoreView : IPadHints, IPadActions
{
    public void AddPadHints(PadHints hints, Control? focus)
    {
        hints.Add(PadButton.X, _spoilers.ButtonPressed ? "Found only" : "Show all");
        if (focus != _search) hints.Add(PadButton.Y, "Search");
    }

    public bool PadAction(PadButton button)
    {
        switch (button)
        {
            case PadButton.X:
                _spoilers.ButtonPressed = !_spoilers.ButtonPressed;
                return true;
            case PadButton.Y:
                _search.GrabFocus();
                _search.SelectAll();
                return true;
        }
        return false;
    }
}
