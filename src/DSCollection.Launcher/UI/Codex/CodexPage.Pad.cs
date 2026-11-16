using DSCollection.Launcher.UI.Shell.Pad;
using Godot;

namespace DSCollection.Launcher.UI.Codex;

/// <summary>
/// LB / RB step Wiki, Lore and Questlines (the header's tabs); LT / RT step the world; the pad lands in the open tab's list (the planner: its first gear slot). X and Y belong to the open tab
/// (its own *.Pad.cs), also while the focus is outside it.
/// </summary>
public partial class CodexPage : IPadTabs, IPadPage, IPadHints, IPadActions
{
    public void StepTab(int dir) => _worldSwitch.Step(dir);

    public Control? PadFocus => OpenView is IPadPage page ? page.PadFocus : OpenView is { } view ? PadInput.FirstIn(view) : null;

    Control? OpenView => _tab < _views.Count && _views[_tab].Visible ? _views[_tab] : null;

    public void AddPadHints(PadHints hints, Control? focus)
    {
        if (OpenView is IPadHints view && (focus == null || !OpenView.IsAncestorOf(focus))) view.AddPadHints(hints, focus);
    }

    public bool PadAction(PadButton button) => OpenView is IPadActions view && view.PadAction(button);
}
