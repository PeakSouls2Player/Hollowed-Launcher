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

/// <summary>The Settings page's per-game frame gen row: an editable toggle, or (<see cref="Editable"/> false) read-only
/// status with <see cref="Hint"/>. <see cref="State"/> is <see cref="FrameGenState.Label"/>: what the driver has now.</summary>
public sealed record FrameGenToggle(bool Editable, string State, string? Hint);

/// <summary>
/// The games whose last apply the driver refused with every candidate (<see cref="FrameGen.Unavailable"/>), in
/// %LocalAppData%\DSCollection\framegen-unavailable.json. A later apply that works takes the game off again.
/// </summary>
public static class FrameGenRefusals
{
    public static string DefaultPath => Path.Combine(LauncherSettings.DefaultDirectory, "framegen-unavailable.json");

    public static bool Has(Game game, string? path = null) => Load(path ?? DefaultPath).Contains(GameNames.Arg(game));

    public static void Mark(Game game, bool refused, string? path = null)
    {
        path ??= DefaultPath;
        var games = Load(path);
        if (!(refused ? games.Add(GameNames.Arg(game)) : games.Remove(GameNames.Arg(game)))) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, JsonSerializer.Serialize(games.Order().ToList()));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    static HashSet<string> Load(string path)
    {
        try { return File.Exists(path) ? JsonSerializer.Deserialize<HashSet<string>>(File.ReadAllText(path)) ?? [] : []; }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { return []; }
    }
}

/// <summary>
/// Before a Collection boot: NVIDIA Smooth Motion on in the game's driver profile when <see cref="FrameGenSettings"/> has
/// the game on; after it exits, the profile's previous values back. Both go through the elevated "DSCollection FrameGen"
/// task (<see cref="FrameGenTask"/>), since the driver takes these settings from an elevated process only. Never aborts
/// or holds up a launch for more than the task's 5 s: without the GPU, the one-time setup or an answer, the game boots
/// without frame gen and the step's message says why. When NVIDIA App already has it on for the game, the task is not
/// asked and nothing is restored. Classic launches never run it.
/// </summary>
/// <param name="state">Reads the driver's current state (default <see cref="FrameGen.ReadState"/>; when a test passes
/// its own <paramref name="request"/>, nothing real is read unless it passes this too).</param>
/// <param name="refusalsPath">Where games the driver refused are remembered (default <see cref="FrameGenRefusals.DefaultPath"/>
/// with the real task; none with a test's own <paramref name="request"/>).</param>
public sealed class FrameGenStep(
    Func<FrameGenSettings>? settings = null,
    Func<string?>? unavailable = null,
    Func<Game, bool, FrameGenResult?>? request = null,
    Func<Game, FrameGenState?>? state = null,
    string? refusalsPath = null) : IPreLaunchStep, IPostExitStep
{
    readonly Func<FrameGenSettings> _settings = settings ?? (() => FrameGenSettings.Load());
    readonly Func<string?> _unavailable = unavailable ?? Unavailable;
    readonly Func<Game, bool, FrameGenResult?> _request = request ?? ((g, apply) => FrameGenTask.Request(g, apply));
    readonly Func<Game, FrameGenState?> _state = state ?? (request == null ? g => FrameGen.ReadState(g) : (Func<Game, FrameGenState?>)(static _ => null));
    readonly string? _refusals = refusalsPath ?? (request == null ? FrameGenRefusals.DefaultPath : null);
    // Per game: on a trip from one game to the next, the next one's boot applies before the last one's exit restores.
    readonly HashSet<Game> _applied = [];

    public string Name => "Frame generation";

    /// <summary>Why frame gen cannot run on this PC (for the Settings toggle), or null when it can.</summary>
    public static string? Unavailable() =>
        !FrameGen.IsSupported() ? "needs an NVIDIA RTX 40 or 50 series GPU"
        : !FrameGen.IsTaskInstalled() ? "needs one-time setup (dsc framegen install-task)"
        : null;

    /// <summary>
    /// For the Settings page: <paramref name="game"/>'s row. Read-only with <see cref="Unavailable"/>'s reason, or with
    /// <see cref="FrameGen.UnavailableHint"/> once the driver refused every way to turn it on; <see cref="FrameGenToggle.State"/>
    /// always shows what the driver has (NVIDIA App may have it on either way).
    /// </summary>
    public static FrameGenToggle ToggleFor(Game game, Func<Game, FrameGenState>? state = null, Func<string?>? unavailable = null, string? refusalsPath = null)
    {
        string label = (state ?? (g => FrameGen.ReadState(g)))(game).Label;
        if ((unavailable ?? Unavailable)() is string why) return new FrameGenToggle(false, label, why);
        return FrameGenRefusals.Has(game, refusalsPath) ? new FrameGenToggle(false, label, FrameGen.UnavailableHint) : new FrameGenToggle(true, label, null);
    }

    /// <summary>For launcher startup: values a session that never reached its post-exit step left in the driver go back.</summary>
    public static string RecoverAtStartup()
    {
        var pending = FrameGen.PendingRestores();
        if (pending.Count == 0) return "nothing to restore";
        if (!FrameGen.IsTaskInstalled()) return "values to restore, but the FrameGen task is not installed";
        return string.Join("; ", pending.Select(g => $"{GameNames.Label(g)}: {FrameGenTask.Request(g, false)?.Message ?? "the task did not answer"}"));
    }

    Task<StepResult> IPreLaunchStep.RunAsync(LaunchRequest request, CancellationToken cancel) =>
        Task.Run(() =>
        {
            if (!_settings().IsOn(request.Game)) return StepResult.Done("Smooth Motion off");
            if (_state(request.Game) is { State: SmoothMotionState.On } on) return StepResult.Done($"Smooth Motion already on in NVIDIA App ({on.Detail})");
            if (_unavailable() is string why) return StepResult.Done($"Smooth Motion not applied: {why}; booting without it");
            var r = _request(request.Game, true);
            if (_refusals != null && (r is { Ok: true } || FrameGen.IsUnavailable(r?.Message))) FrameGenRefusals.Mark(request.Game, r is not { Ok: true }, _refusals);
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