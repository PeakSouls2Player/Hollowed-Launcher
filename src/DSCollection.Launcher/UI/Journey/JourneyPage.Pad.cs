using DSCollection.Launcher.UI.Shell.Pad;

namespace DSCollection.Launcher.UI.Journey;

/// <summary>LT / RT step the world (The Trilogy, then the three games); Overview, Timeline and Achievements are header tabs (LB / RB).</summary>
public partial class JourneyPage : IPadTabs
{
    public void StepTab(int dir) => _worldSwitch.Step(dir);
}
