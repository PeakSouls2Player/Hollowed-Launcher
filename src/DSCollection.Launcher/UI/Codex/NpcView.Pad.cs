using DSCollection.Launcher.UI.Shell.Pad;
using Godot;

namespace DSCollection.Launcher.UI.Codex;

/// <summary>NPC quests on a pad: Y to the search box.</summary>
public partial class NpcView : IPadHints, IPadActions
{
    public void AddPadHints(PadHints hints, Control? focus)
    {
        if (focus != _search) hints.Add(PadButton.Y, "Search");
    }

    public bool PadAction(PadButton button)
    {
        if (button != PadButton.Y) return false;
        _search.GrabFocus();
        _search.SelectAll();
        return true;
    }
}
