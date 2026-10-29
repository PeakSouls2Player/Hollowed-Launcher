using DSCollection.Launcher.Model.Inventory;

namespace DSCollection.Launcher.Model.Launch;

/// <summary>
/// First step of every launch: records the loadout picked in the inventory screen as a PendingLoadout file,
/// for the save writer step that runs after it. Writes only the launcher's own file, never a save.
/// </summary>
public sealed class PendingLoadoutStep(string? directory = null) : IPreLaunchStep
{
    public string Name => "Loadout";

    public Task<StepResult> RunAsync(LaunchRequest request, CancellationToken cancel)
    {
        if (request.Loadout == null || request.SavePath == null || request.Slot == null)
            return Task.FromResult(StepResult.Done("no character loaded, nothing to record"));
        var pending = new PendingLoadout(request.Game, request.SavePath, request.Slot.Value, request.Loadout, DateTime.UtcNow);
        pending.Save(directory);
        return Task.FromResult(StepResult.Done($"recorded in {PendingLoadout.PathFor(request.Game, directory)}"));
    }
}
