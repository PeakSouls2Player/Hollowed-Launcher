using DSCollection.Core.Model;
using DSCollection.Launcher.Model;
using DSCollection.Launcher.Model.Health;
using DSCollection.Launcher.Model.Launch.Classic;
using Godot;

namespace DSCollection.Launcher.UI;

/// <summary>
/// The pre-travel health check (<see cref="HealthCheck"/>, also Settings > Health check) before every Travel. A failing
/// line for the destination or for every world refuses the trip with its fix, before any save is written. Classic starts
/// the game as it is (no mods, no boot DLL), so there only the game's own files count. A check that cannot run never
/// stops a trip: the launch steps and the booter still guard it.
/// </summary>
public partial class LauncherRoot
{
    async Task<string?> HealthRefusalAsync(Game game)
    {
        HealthReport report;
        try
        {
            var options = new HealthCheckOptions
            {
                Settings = _settings,
                BootDll = OperatingSystem.IsWindows() ? FindBootDll(_settings) : null,
            };
            report = await Task.Run(() => HealthCheck.Run(options));
        }
        catch (Exception ex)
        {
            GD.Print($"Health check before {game} could not run: {ex.Message}");
            return null;
        }
        GD.Print("Health check before Travel:\n" + HealthCheck.Format(report));
        var failures = report.FailuresFor(game)
            .Where(i => _settings.PlayMode == PlayMode.Collection || i.Area == "Games")
            .ToList();
        if (failures.Count == 0) return null;
        return $"{GameInfo.Of(game).Name} was not started: the health check found {(failures.Count == 1 ? "a problem" : $"{failures.Count} problems")}.\n" +
            string.Join("\n", failures.Select(i => $"{i.Title}: {i.Detail}" + (i.Fix is { } f ? $"\nFix: {f}" : ""))) +
            "\nSettings > Health check lists everything.";
    }
}
