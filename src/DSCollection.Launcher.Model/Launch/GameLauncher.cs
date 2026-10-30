using System.Diagnostics;
using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Launch.Classic;

namespace DSCollection.Launcher.Model.Launch;

/// <summary>
/// What the player picked: a game, and the character and loadout to bring into it. <paramref name="Mode"/> Classic plays the
/// game normally with its own characters (no save sync, no mods, nothing injected).
/// </summary>
public sealed record LaunchRequest(Game Game, string? SavePath, int? Slot, Loadout? Loadout, PlayMode Mode = PlayMode.Collection);

public sealed record StepResult(bool Ok, string Message)
{
    public static StepResult Done(string message) => new(true, message);
    public static StepResult Abort(string message) => new(false, message);
}

/// <summary>
/// Something that must happen before a game starts: writing the character into the save (save writer),
/// preparing the skip-title loader, writing the co-op settings. A step that fails aborts the launch, so a
/// modded game never starts half-prepared.
/// </summary>
public interface IPreLaunchStep
{
    string Name { get; }
    Task<StepResult> RunAsync(LaunchRequest request, CancellationToken cancel);

    /// <summary>Whether the step runs for a launch in <paramref name="mode"/>. Default: Collection launches only.</summary>
    bool RunsIn(PlayMode mode) => mode == PlayMode.Collection;
}

/// <summary>Starts the game itself. The default starts it through Steam; a multiplayer launch or mod launcher can replace it.</summary>
public interface IGameStarter
{
    string Describe(Game game);
    Process? Start(Game game);
}

public sealed record LaunchOutcome(bool Started, IReadOnlyList<string> Log, Process? Process);

/// <summary>
/// Runs the pre-launch steps in order and then starts the game. Steps are registered by the parts that own them;
/// with none registered the game starts with whatever its save already holds, and the log says so. A Classic launch runs
/// only the steps that run in Classic and starts the game through Steam, without <see cref="StarterOverride"/>,
/// <see cref="Booter"/> or a configured launch program.
/// </summary>
public sealed class GameLauncher
{
    readonly List<IPreLaunchStep> _steps = [];
    readonly LauncherSettings _settings;

    public GameLauncher(LauncherSettings settings) => _settings = settings;

    public IReadOnlyList<IPreLaunchStep> Steps => _steps;

    public void AddStep(IPreLaunchStep step) => _steps.Add(step);

    /// <summary>
    /// Overrides how a game is started, e.g. a co-op or private-server launch when the Multiplayer tab has the game
    /// online. Returning null means the default starter. Throwing aborts the launch with the exception's message.
    /// </summary>
    public Func<Game, CancellationToken, Task<IGameStarter?>>? StarterOverride { get; set; }

    /// <summary>
    /// Takes the game from "start it" to "in the world" (the skip-title boot DLL). Gets the start action and returns
    /// a line for the log. Null = just start the game.
    /// </summary>
    public Func<Game, Func<Process?>, CancellationToken, Task<string>>? Booter { get; set; }

    public async Task<IGameStarter> StarterForAsync(Game game, CancellationToken cancel = default) =>
        (StarterOverride == null ? null : await StarterOverride(game, cancel).ConfigureAwait(false)) ?? new SettingsStarter(_settings);

    /// <summary>Each launch log line as it happens (steps, starting, boot), for the loading screen. Raised off the main thread.</summary>
    public event Action<string>? Progress;

    /// <param name="startGate">
    /// Awaited after the steps and before the game starts, e.g. the loading screen finishing its fade-in. The steps run
    /// meanwhile instead of after it, which is time the player no longer waits.
    /// </param>
    public async Task<LaunchOutcome> LaunchAsync(LaunchRequest request, CancellationToken cancel = default, Task? startGate = null)
    {
        var log = new List<string>();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var timings = new List<string>();
        void Note(string line) { log.Add(line); Progress?.Invoke(line); }
        bool classic = request.Mode == PlayMode.Classic;
        var steps = _steps.Where(s => s.RunsIn(request.Mode)).ToList();
        if (classic)
            Note("Classic: the game is played normally with its own characters (no save sync, no mods, nothing injected).");
        else if (steps.Count == 0)
            Note("No save sync is installed yet: the game starts with the character its own save already has.");
        foreach (var step in steps)
        {
            StepResult r;
            long stepStart = clock.ElapsedMilliseconds;
            try { r = await step.RunAsync(request, cancel).ConfigureAwait(false); }
            catch (Exception ex) when (ex is not OperationCanceledException) { r = StepResult.Abort(ex.Message); }
            timings.Add($"{step.Name} {clock.ElapsedMilliseconds - stepStart} ms");
            Note($"{step.Name}: {r.Message}");
            if (!r.Ok)
            {
                Note($"Launch of {GameInfo.Of(request.Game).Name} aborted.");
                return new LaunchOutcome(false, log, null);
            }
        }

        // Not through Progress: the loading screen shows "Name: ..." lines as steps.
        log.Add($"Step timing: {(timings.Count == 0 ? "no steps" : string.Join(", ", timings))}, {clock.ElapsedMilliseconds} ms in all");
        if (startGate != null)
        {
            long gateStart = clock.ElapsedMilliseconds;
            await startGate.ConfigureAwait(false);
            if (clock.ElapsedMilliseconds - gateStart > 0) log.Add($"Waited {clock.ElapsedMilliseconds - gateStart} ms more for the loading screen");
        }

        IGameStarter starter;
        try { starter = classic ? new SteamStarter() : await StarterForAsync(request.Game, cancel).ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Note($"Online launch refused: {ex.Message}");
            Note($"Launch of {GameInfo.Of(request.Game).Name} aborted.");
            return new LaunchOutcome(false, log, null);
        }
        Note($"Starting {GameInfo.Of(request.Game).Name}: {starter.Describe(request.Game)}");
        try
        {
            if (Booter != null && !classic)
            {
                Note(await Booter(request.Game, () => starter.Start(request.Game), cancel).ConfigureAwait(false));
                return new LaunchOutcome(true, log, null);
            }
            var p = starter.Start(request.Game);
            return new LaunchOutcome(true, log, p);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or FileNotFoundException or PlatformNotSupportedException)
        {
            Note($"Could not start: {ex.Message}");
            return new LaunchOutcome(false, log, null);
        }
    }
}

/// <summary>The configured launch program for a game, or Steam (steam://rungameid/&lt;app id&gt;).</summary>
public sealed class SettingsStarter(LauncherSettings settings) : IGameStarter
{
    public ProcessStartInfo StartInfo(Game game)
    {
        var g = settings.For(game);
        if (!string.IsNullOrWhiteSpace(g.LaunchProgram))
        {
            return new ProcessStartInfo(g.LaunchProgram, g.LaunchArguments ?? "")
            {
                UseShellExecute = true,
                WorkingDirectory = Path.GetDirectoryName(g.LaunchProgram) ?? "",
            };
        }
        return new ProcessStartInfo($"steam://rungameid/{GameInfo.Of(game).SteamAppId}") { UseShellExecute = true };
    }

    public string Describe(Game game)
    {
        var si = StartInfo(game);
        return string.IsNullOrEmpty(si.Arguments) ? si.FileName : $"{si.FileName} {si.Arguments}";
    }

    public Process? Start(Game game) => Process.Start(StartInfo(game));
}

/// <summary>Starts the game through Steam (steam://rungameid/&lt;app id&gt;), ignoring any configured program: Classic launches.</summary>
public sealed class SteamStarter : IGameStarter
{
    public static ProcessStartInfo StartInfo(Game game) => new($"steam://rungameid/{GameInfo.Of(game).SteamAppId}") { UseShellExecute = true };

    public string Describe(Game game) => StartInfo(game).FileName;

    public Process? Start(Game game) => Process.Start(StartInfo(game));
}
