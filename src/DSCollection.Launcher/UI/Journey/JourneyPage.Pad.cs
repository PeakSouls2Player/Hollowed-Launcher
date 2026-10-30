using DSCollection.Launcher.UI.Shell.Pad;

namespace DSCollection.Launcher.UI.Journey;

/// <summary>LT / RT step Overview, Timeline and Achievements.</summary>
public partial class JourneyPage : IPadTabs
{
    public void StepTab(int dir)
    {
        var views = Enum.GetValues<View>();
        _view = views[((Array.IndexOf(views, _view) + dir) % views.Length + views.Length) % views.Length];
        _tabs[_view].SetPressedNoSignal(true);
        Rebuild();
    }
}
