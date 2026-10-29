using System.Diagnostics;
using DSCollection.Core.Model;

namespace DSCollection.Launcher.Model.Launch;

/// <summary>What the player picked: a game, and the character and loadout to bring into it.</summary>
public sealed record LaunchRequest(Game Game, string? SavePath, int? Slot, Loadout? Loadout);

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
/// with none registered the game starts with whatever its save already holds, and the log says so.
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

    public async Task<LaunchOutcome> LaunchAsync(LaunchRequest request, CancellationToken cancel = default)
    {
        var log = new List<string>();
        if (_steps.Count == 0)
            log.Add("No save sync is installed yet: the game starts with the character its own save already has.");
        foreach (var step in _steps)
        {
            StepResult r;
            try { r = await step.RunAsync(request, cancel).ConfigureAwait(false); }
            catch (Exception ex) when (ex is not OperationCanceledException) { r = StepResult.Abort(ex.Message); }
            log.Add($"{step.Name}: {r.Message}");
            if (!r.Ok)
            {
                log.Add($"Launch of {GameInfo.Of(request.Game).Name} aborted.");
                return new LaunchOutcome(false, log, null);
            }
        }

        IGameStarter starter;
        try { starter = await StarterForAsync(request.Game, cancel).ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.Add($"Online launch refused: {ex.Message}");
            log.Add($"Launch of {GameInfo.Of(request.Game).Name} aborted.");
            return new LaunchOutcome(false, log, null);
        }
        log.Add($"Starting {GameInfo.Of(request.Game).Name}: {starter.Describe(request.Game)}");
        try
        {
            if (Booter != null)
            {
                log.Add(await Booter(request.Game, () => starter.Start(request.Game), cancel).ConfigureAwait(false));
                return new LaunchOutcome(true, log, null);
            }
            var p = starter.Start(request.Game);
            return new LaunchOutcome(true, log, p);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or FileNotFoundException or PlatformNotSupportedException)
        {
            log.Add($"Could not start: {ex.Message}");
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
