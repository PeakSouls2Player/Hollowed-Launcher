using DSCollection.Launcher.UI.Shell.Pad;
using Godot;

namespace DSCollection.Launcher.UI.Codex;

/// <summary>LT / RT step Wiki, Lore and NPC quests; the pad lands in the open tab's list.</summary>
public partial class CodexPage : IPadTabs, IPadPage
{
    public void StepTab(int dir) => ShowTab(((_tab + dir) % Tabs.Length + Tabs.Length) % Tabs.Length);

    public Control? PadFocus => _tab < _views.Count && _views[_tab].Visible ? PadInput.FirstIn(_views[_tab]) : null;
}
