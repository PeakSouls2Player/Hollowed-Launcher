using System.Text.Json;
using DSCollection.Core.Graphics;
using DSCollection.Core.Model;
using DSCollection.Core.Saves;

namespace DSCollection.Launcher.Model.Launch;

/// <summary>Which games get NVIDIA Smooth Motion on a Collection boot, in %LocalAppData%\DSCollection\framegen.json (keys dsr, ds2, ds3). All off by default.</summary>
public sealed class FrameGenSettings
{
    public Dictionary<string, bool> Games { get; set; } = new() { ["dsr"] = false, ["ds2"] = false, ["ds3"] = false };

    public static string DefaultPath => Path.Combine(LauncherSettings.DefaultDirectory, "framegen.json");

    public bool IsOn(Game game) => Games.TryGetValue(GameNames.Arg(game), out bool on) && on;

    public void Set(Game game, bool on) => Games[GameNames.Arg(game)] = on;

    public static FrameGenSettings Load(string? path = null)
    {
        path ??= DefaultPath;
        try
        {
            var games = File.Exists(path) ? JsonSerializer.Deserialize<Dictionary<string, bool>>(File.ReadAllText(path)) : null;
            var s = new FrameGenSettings();
            foreach (var (k, v) in games ?? []) s.Games[k.ToLowerInvariant()] = v;
            return s;
        }
        catch (Exception ex) when (ex is JsonException or IOException) { return new FrameGenSettings(); }
    }

    public void Save(string? path = null)
    {
        path ??= DefaultPath;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(Games, new JsonSerializerOptions { WriteIndented = true }));
    }
}

/// <summary>
/// Before a Collection boot: NVIDIA Smooth Motion on in the game's driver profile when <see cref="FrameGenSettings"/> has
/// the game on; after it exits, the profile's previous values back. Both go through the elevated "DSCollection FrameGen"
/// task (<see cref="FrameGenTask"/>), since the driver takes these settings from an elevated process only. Never aborts
/// or holds up a launch for more than the task's 5 s: without the GPU, the one-time setup or an answer, the game boots
/// without frame gen and the step's message says why. Classic launches never run it.
/// </summary>
public sealed class FrameGenStep(
    Func<FrameGenSettings>? settings = null,
    Func<string?>? unavailable = null,
    Func<Game, bool, FrameGenResult?>? request = null) : IPreLaunchStep, IPostExitStep
{
    readonly Func<FrameGenSettings> _settings = settings ?? (() => FrameGenSettings.Load());
    readonly Func<string?> _unavailable = unavailable ?? Unavailable;
    readonly Func<Game, bool, FrameGenResult?> _request = request ?? ((g, apply) => FrameGenTask.Request(g, apply));
    // Per game: on a trip from one game to the next, the next one's boot applies before the last one's exit restores.
    readonly HashSet<Game> _applied = [];

    public string Name => "Frame generation";

    /// <summary>Why frame gen cannot run on this PC (for the Settings toggle), or null when it can.</summary>
    public static string? Unavailable() =>
        !FrameGen.IsSupported() ? "needs an NVIDIA RTX 40 or 50 series GPU"
        : !FrameGen.IsTaskInstalled() ? "needs one-time setup (dsc framegen install-task)"
        : null;

    /// <summary>For launcher startup: values a session that never reached its post-exit step left in the driver go back.</summary>
    public static string RecoverAtStartup()
    {
        var pending = FrameGen.PendingRestores();
        if (pending.Count == 0) return "nothing to restore";
        if (!FrameGen.IsTaskInstalled()) return "values to restore, but the FrameGen task is not installed";
        return string.Join("; ", pending.Select(g => $"{GameNames.Short(g)}: {FrameGenTask.Request(g, false)?.Message ?? "the task did not answer"}"));
    }

    Task<StepResult> IPreLaunchStep.RunAsync(LaunchRequest request, CancellationToken cancel) =>
        Task.Run(() =>
        {
            if (!_settings().IsOn(request.Game)) return StepResult.Done("Smooth Motion off");
            if (_unavailable() is string why) return StepResult.Done($"Smooth Motion not applied: {why}; booting without it");
            var r = _request(request.Game, true);
            if (r is not { Ok: true }) return StepResult.Done($"Smooth Motion not applied: {r?.Message ?? "the FrameGen task did not answer"}; booting without it");
            lock (_applied) _applied.Add(request.Game);
            return StepResult.Done($"Smooth Motion {r.Message}");
        }, cancel);

    Task<StepResult> IPostExitStep.RunAsync(LaunchRequest request, CancellationToken cancel) =>
        Task.Run(() =>
        {
            bool applied;
            lock (_applied) applied = _applied.Remove(request.Game);
            if (!applied) return StepResult.Done("Smooth Motion: nothing to restore");
            var r = _request(request.Game, false);
            return StepResult.Done($"Smooth Motion: {r?.Message ?? "the FrameGen task did not answer; restored at the next launcher start"}");
        }, cancel);
}