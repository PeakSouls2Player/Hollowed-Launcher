using DSCollection.Launcher.UI.Shell.Pad;
using Godot;

namespace DSCollection.Launcher.UI.Codex;

/// <summary>The wiki on a pad: Y to the search box, X back to the page read before.</summary>
public partial class WikiView : IPadHints, IPadActions
{
    public void AddPadHints(PadHints hints, Control? focus)
    {
        if (_back.Count > 0) hints.Add(PadButton.X, "Previous page");
        if (focus != _search) hints.Add(PadButton.Y, "Search");
    }

    public bool PadAction(PadButton button)
    {
        switch (button)
        {
            case PadButton.X when _back.Count > 0:
                GoBack();
                return true;
            case PadButton.Y:
                _search.GrabFocus();
                _search.SelectAll();
                return true;
        }
        return false;
    }
}
