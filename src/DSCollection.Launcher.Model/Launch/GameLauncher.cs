using System.Diagnostics;
using DSCollection.Core.Launch;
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
    /// <summary>What the player sees when the step refused, where <see cref="Message"/> is meant for the log (null: the message).</summary>
    public string? Shown { get; init; }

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

/// <summary>
/// A pre-launch step that has something to do right before the start, after every step ran (the mod mount checks that
/// its mount still matches the sources a later step may have rewritten, e.g. the difficulty writer). A refusal aborts.
/// </summary>
public interface IBeforeStartStep
{
    Task<StepResult> BeforeStartAsync(LaunchRequest request, CancellationToken cancel);
}

/// <summary>
/// A pre-launch step that must be undone when the launch does not start after it ran: a later step refused, the starter
/// was refused, or the start threw (the mod mount unmounts). Called in reverse order; exceptions are logged, not thrown.
/// </summary>
public interface ILaunchAbortStep
{
    Task<string?> OnLaunchAbortedAsync(LaunchRequest request, CancellationToken cancel);
}

/// <summary>Starts the game itself. The default starts it through Steam; a multiplayer launch or mod launcher can replace it.</summary>
public interface IGameStarter
{
    string Describe(Game game);
    Process? Start(Game game);
}

/// <param name="Refusal">A launch that did not start: why, in the refusing step's (or the start's) own words; null when it started.
/// Show this, not the log's last lines (undo lines follow a refusal) and not a save-write report from an earlier launch.</param>
/// <param name="RefusedBy">The name of the step that refused (<see cref="IPreLaunchStep.Name"/>), or <see cref="GameLauncher.StartRefusal"/>
/// when the start itself was refused or failed; null when the launch started.</param>
/// <param name="Warning">A launch that started, but not as planned: the game was not running after the boot (it never came up,
/// or kept exiting; me3 exits without saying why), or the direct start fell back to steam://. Null when nothing is wrong.</param>
public sealed record LaunchOutcome(bool Started, IReadOnlyList<string> Log, Process? Process,
    string? Refusal = null, string? RefusedBy = null, string? Warning = null);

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

    public GameLauncher(LauncherSettings settings)
    {
        _settings = settings;
        DirectStartOptions = settings.DirectStartSettings(); // launcher.json DirectStart (default on)
    }

    public IReadOnlyList<IPreLaunchStep> Steps => _steps;

    /// <summary><see cref="LaunchOutcome.RefusedBy"/> when the start (the starter, its override or the boot's start) refused.</summary>
    public const string StartRefusal = "Start";

    /// <summary>Whether the game's process runs, checked after the boot function returned (null: by process name on Windows,
    /// not checked elsewhere). Test seam.</summary>
    public Func<Game, bool>? IsGameRunning { get; set; }

    /// <summary>How long, after the boot function returned, the game's process is looked for before the outcome says it never
    /// came up (the booter itself already waited up to 90 s; a boot function that only starts the game returns at once).</summary>
    public TimeSpan GameAppearTimeout { get; set; } = TimeSpan.FromSeconds(30);

    async Task<bool> GameCameUpAsync(Game game, CancellationToken cancel)
    {
        var running = IsGameRunning ?? (OperatingSystem.IsWindows() ? GameRunning : null);
        if (running == null) return true;
        var clock = Stopwatch.StartNew();
        try
        {
            while (true)
            {
                if (running(game)) return true;
                if (clock.Elapsed >= GameAppearTimeout) return false;
                await Task.Delay(TimeSpan.FromMilliseconds(250), cancel).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            return true; // not known: no warning
        }
    }

    static bool GameRunning(Game game)
    {
        return GameProcesses.IsRunning(game);
    }

    public void AddStep(IPreLaunchStep step) => _steps.Add(step);

    /// <summary>
    /// Overrides how a game is started, e.g. a co-op or private-server launch when the Multiplayer tab has the game
    /// online. Returning null means the default starter. Throwing aborts the launch with the exception's message.
    /// </summary>
    public Func<Game, CancellationToken, Task<IGameStarter?>>? StarterOverride { get; set; }

    /// <summary>How a Classic launch starts the game: Steam (<see cref="SteamStarter"/>). Tests replace it so no steam:// URL opens.</summary>
    public IGameStarter ClassicStarter { get; set; } = new SteamStarter();

    /// <summary>
    /// Takes the game from "start it" to "in the world" (the skip-title boot DLL). Gets the start action and returns
    /// a line for the log. Null = just start the game.
    /// </summary>
    public Func<Game, Func<Process?>, CancellationToken, Task<string>>? Booter { get; set; }

    public async Task<IGameStarter> StarterForAsync(Game game, CancellationToken cancel = default) =>
        (StarterOverride == null ? null : await StarterOverride(game, cancel).ConfigureAwait(false)) ?? DefaultStarter(game);

    /// <summary>
    /// The Collection start when no override applies (<see cref="StarterOverride"/>, Seamless Co-op or the private server,
    /// always comes first). DS3: me3 (<see cref="Me3Starter"/>, Bonfire Collection and GearPort served from their own
    /// folders) unless a launch program is configured. DSR and DS2: <see cref="SettingsStarter"/> with
    /// <see cref="DirectStartOptions"/>, which is the configured program if there is one, else the game's exe directly
    /// (<see cref="DirectStart"/>, when enabled and the exe exists), else Steam with a note in the log.
    /// </summary>
    public IGameStarter DefaultStarter(Game game) =>
        game == Game.Ds3 && string.IsNullOrWhiteSpace(_settings.For(game).LaunchProgram)
            ? new Me3Starter(_settings, Me3DataDirectory)
            : new SettingsStarter(_settings, DirectStartOptions, IsSteamRunning);

    /// <summary>
    /// Whether the Collection starts DSR and DS2 from their exe (default) instead of steam://rungameid
    /// (docs/research/direct-start.md). Set from launcher.json's DirectStart in the constructor; <see cref="DirectStartOptions.Off"/> turns it off.
    /// Classic always starts through Steam.
    /// </summary>
    public DirectStartOptions DirectStartOptions { get; set; }

    /// <summary>
    /// Run before every Collection start (not Classic, which starts through steam:// anyway): makes sure the Steam client is up,
    /// e.g. <c>ct =&gt; new SteamClient().EnsureRunningAsync(ct)</c>, so the player never starts Steam by hand. Returns a log
    /// line or null; throwing refuses the start. Null: nothing is checked.
    /// </summary>
    public Func<CancellationToken, Task<string?>>? EnsureSteam { get; set; }

    /// <summary>Whether the Steam client runs, for the direct start's check (null: <see cref="DirectStart.SteamClientRunning"/>).</summary>
    public Func<bool>? IsSteamRunning { get; set; }

    /// <summary>Where the me3 profile and log go (null: the launcher data folder).</summary>
    public string? Me3DataDirectory { get; set; }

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
        var ran = new List<IPreLaunchStep>();
        string? refusal = null, refusedBy = null;
        void Refused(string by, string why) { refusedBy ??= by; refusal ??= why; }
        async Task<LaunchOutcome> Aborted()
        {
            // Undo what the steps that ran left for the session (the mod mount), newest first. The cancel token is not
            // passed on: a cancelled launch must still unmount.
            for (int i = ran.Count - 1; i >= 0; i--)
            {
                if (ran[i] is not ILaunchAbortStep undo) continue;
                try { if (await undo.OnLaunchAbortedAsync(request, CancellationToken.None).ConfigureAwait(false) is { } line) Note($"{ran[i].Name}: {line}"); }
                catch (Exception ex) { Note($"{ran[i].Name}: undo failed ({ex.Message}); the next start recovers it"); }
            }
            return new LaunchOutcome(false, log, null, refusal ?? "The launch was cancelled.", refusedBy);
        }

        try
        {
            foreach (var step in steps)
            {
                StepResult r;
                long stepStart = clock.ElapsedMilliseconds;
                try { r = await step.RunAsync(request, cancel).ConfigureAwait(false); }
                catch (Exception ex) when (ex is not OperationCanceledException) { r = StepResult.Abort(ex.Message); }
                timings.Add($"{step.Name} {clock.ElapsedMilliseconds - stepStart} ms");
                // A step that refused may still have done part of its work (a mount refused half-way is undone by itself,
                // but undoing twice is harmless), so it is undone too.
                ran.Add(step);
                Note($"{step.Name}: {r.Message}");
                if (!r.Ok)
                {
                    Refused(step.Name, r.Shown ?? r.Message);
                    Note($"Launch of {GameInfo.Of(request.Game).Name} aborted.");
                    return await Aborted().ConfigureAwait(false);
                }
            }
            foreach (var step in ran)
            {
                if (step is not IBeforeStartStep before) continue;
                StepResult r;
                try { r = await before.BeforeStartAsync(request, cancel).ConfigureAwait(false); }
                catch (Exception ex) when (ex is not OperationCanceledException) { r = StepResult.Abort(ex.Message); }
                if (!r.Ok || r.Message.Length > 0) Note($"{step.Name}: {r.Message}");
                if (!r.Ok)
                {
                    Refused(step.Name, r.Shown ?? r.Message);
                    Note($"Launch of {GameInfo.Of(request.Game).Name} aborted.");
                    return await Aborted().ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException)
        {
            await Aborted().ConfigureAwait(false);
            throw;
        }

        // Not through Progress: the loading screen shows "Name: ..." lines as steps.
        log.Add($"Step timing: {(timings.Count == 0 ? "no steps" : string.Join(", ", timings))}, {clock.ElapsedMilliseconds} ms in all");
        if (startGate != null)
        {
            long gateStart = clock.ElapsedMilliseconds;
            await startGate.ConfigureAwait(false);
            if (clock.ElapsedMilliseconds - gateStart > 0) log.Add($"Waited {clock.ElapsedMilliseconds - gateStart} ms more for the loading screen");
        }

        if (!classic && EnsureSteam != null)
        {
            try
            {
                if (await EnsureSteam(cancel).ConfigureAwait(false) is { } steamLine) Note(steamLine);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Note($"Could not start: {ex.Message}");
                Refused(StartRefusal, ex.Message);
                Note($"Launch of {GameInfo.Of(request.Game).Name} aborted.");
                return await Aborted().ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                await Aborted().ConfigureAwait(false);
                throw;
            }
        }

        IGameStarter starter;
        try { starter = classic ? ClassicStarter : await StarterForAsync(request.Game, cancel).ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Note($"Online launch refused: {ex.Message}");
            Refused(StartRefusal, ex.Message);
            Note($"Launch of {GameInfo.Of(request.Game).Name} aborted.");
            return await Aborted().ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            await Aborted().ConfigureAwait(false);
            throw;
        }
        Note($"Starting {GameInfo.Of(request.Game).Name}: {starter.Describe(request.Game)}");
        // The direct start wanted but not used (its exe is missing): said in the outcome, not only inside the "Starting" line.
        string? fallback = starter is SettingsStarter settingsStarter && settingsStarter.FallbackNote(request.Game) is { } why
            ? $"{GameInfo.Of(request.Game).Name} was {why}."
            : null;
        string? Warn(string? more) => fallback == null ? more : more == null ? fallback : $"{more} {fallback}";
        // Whether the start function returned: until then the game was not started, and anything that throws (a starter's
        // own error, the boot function failing to stage its DLL, a cancel) is undone like a refusal. After it, the game may
        // be coming up (Steam starts it a few seconds later), so nothing is undone: the caller's post-exit wait recovers it.
        bool startReturned = false;
        Process? Start()
        {
            var p = starter.Start(request.Game);
            startReturned = true;
            return p;
        }
        try
        {
            if (Booter != null && !classic)
            {
                Note(await Booter(request.Game, Start, cancel).ConfigureAwait(false));
                // The boot function returns a line whatever happened (the booter waits up to 90 s for the game, me3 exits 0
                // even when it failed). Started stays true (the start ran: the post-exit wait recovers the mount), but a game
                // that is not running now never arrived, and the outcome says so.
                string? notRunning = null;
                if (!await GameCameUpAsync(request.Game, cancel).ConfigureAwait(false))
                {
                    notRunning = $"{GameInfo.Of(request.Game).Name} is not running: the start did not bring it into the world.";
                    if (starter is Me3Starter me3) notRunning += $" me3's output: {me3.Launch().LogPath}.";
                    Note($"Started, but {notRunning}");
                }
                return new LaunchOutcome(true, log, null, Warning: Warn(notRunning));
            }
            return new LaunchOutcome(true, log, Start(), Warning: Warn(null));
        }
        catch (Exception ex) when (!startReturned && ex is System.ComponentModel.Win32Exception or InvalidOperationException or FileNotFoundException or PlatformNotSupportedException)
        {
            Note($"Could not start: {ex.Message}");
            Refused(StartRefusal, ex.Message);
            return await Aborted().ConfigureAwait(false);
        }
        catch (Exception ex) when (!startReturned)
        {
            Note($"Could not start: {ex.Message}");
            Refused(StartRefusal, ex.Message);
            await Aborted().ConfigureAwait(false);
            throw;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or FileNotFoundException or PlatformNotSupportedException)
        {
            // The game was started; only the boot after it failed. Started, so the post-exit steps (the unmount) run after it exits.
            Note($"Started, but the boot failed: {ex.Message}");
            return new LaunchOutcome(true, log, null, Warning: Warn($"The boot failed: {ex.Message}"));
        }
    }
}

/// <summary>How <see cref="SettingsStarter"/> starts a game.</summary>
public enum StartRoute
{
    /// <summary>The configured launch program (GameSettings.LaunchProgram).</summary>
    Program,
    /// <summary>The game's own exe (<see cref="DirectStart"/>): DSR and DS2 in the Collection.</summary>
    Direct,
    /// <summary>steam://rungameid/&lt;app id&gt;.</summary>
    Steam,
}

/// <summary>
/// The configured launch program for a game; else, with <paramref name="direct"/> enabled, DSR's and DS2's own exe
/// (<see cref="DirectStart"/>: app id in the environment, Steam must run, nothing written to the game folder); else Steam
/// (steam://rungameid/&lt;app id&gt;). Without <paramref name="direct"/> (null) it never starts an exe directly. A direct start
/// whose exe is missing falls back to Steam and says so in <see cref="Describe"/>; one that cannot run (Steam not running)
/// throws from <see cref="Start"/>, which aborts the launch: it never falls back to an online Steam start.
/// </summary>
public sealed class SettingsStarter(LauncherSettings settings, DirectStartOptions? direct = null, Func<bool>? isSteamRunning = null) : IGameStarter
{
    public StartRoute Route(Game game)
    {
        if (!string.IsNullOrWhiteSpace(settings.For(game).LaunchProgram)) return StartRoute.Program;
        if (direct is { Enabled: true } && DirectStart.Supports(game) && File.Exists(settings.ExePathOf(game))) return StartRoute.Direct;
        return StartRoute.Steam;
    }

    /// <summary>The direct start for <paramref name="game"/> (also when <see cref="Route"/> is not <see cref="StartRoute.Direct"/>).</summary>
    public DirectStart Direct(Game game) => new(game, settings.ExePathOf(game), isSteamRunning);

    public ProcessStartInfo StartInfo(Game game)
    {
        var g = settings.For(game);
        switch (Route(game))
        {
            case StartRoute.Program:
                return new ProcessStartInfo(g.LaunchProgram!, g.LaunchArguments ?? "")
                {
                    UseShellExecute = true,
                    WorkingDirectory = Path.GetDirectoryName(g.LaunchProgram) ?? "",
                };
            case StartRoute.Direct:
                return Direct(game).StartInfo();
            default:
                return new ProcessStartInfo($"steam://rungameid/{GameInfo.Of(game).SteamAppId}") { UseShellExecute = true };
        }
    }

    /// <summary>Why the direct start was wanted but not used (the exe is missing), or null.</summary>
    public string? FallbackNote(Game game) =>
        direct is { Enabled: true } && DirectStart.Supports(game) && Route(game) == StartRoute.Steam
            ? $"not started directly: {settings.ExePathOf(game)} does not exist, so through Steam"
            : null;

    public string Describe(Game game)
    {
        if (Route(game) == StartRoute.Direct)
        {
            var d = Direct(game);
            return d.Note() is { } note ? $"{d.Describe()}; {note}" : d.Describe();
        }
        var si = StartInfo(game);
        string line = string.IsNullOrEmpty(si.Arguments) ? si.FileName : $"{si.FileName} {si.Arguments}";
        return FallbackNote(game) is { } why ? $"{line} ({why})" : line;
    }

    public Process? Start(Game game)
    {
        if (Route(game) == StartRoute.Direct) return Direct(game).Start();
        var si = StartInfo(game);
        if (si.FileName.StartsWith("steam://", StringComparison.OrdinalIgnoreCase)) return SteamRecord.StartUrl(si.FileName);
        LaunchGuard.Check(si.FileName);
        SteamRecord.HealBeforeStart();
        return Process.Start(si);
    }
}

/// <summary>Starts the game through Steam (steam://rungameid/&lt;app id&gt;), ignoring any configured program: Classic launches.</summary>
public sealed class SteamStarter : IGameStarter
{
    public static ProcessStartInfo StartInfo(Game game) => new($"steam://rungameid/{GameInfo.Of(game).SteamAppId}") { UseShellExecute = true };

    public string Describe(Game game) => StartInfo(game).FileName;

    public Process? Start(Game game) => SteamRecord.StartUrl(StartInfo(game).FileName);
}

/// <summary>
/// DS3's Collection start: me3 (Mod Engine 3) with the launcher's generated profile (<see cref="Me3Launch"/>). Nothing
/// goes in the DS3 folder. Throws <see cref="InvalidOperationException"/> when a prerequisite is missing (me3, a package,
/// the Collection save, Steam), which aborts the launch. The returned process is me3.exe, which lives as long as the game;
/// the boot DLL and the read-back find DarkSoulsIII.exe by name.
/// </summary>
public sealed class Me3Starter(LauncherSettings settings, string? dataDirectory = null) : IGameStarter
{
    public Me3Launch Launch()
    {
        string data = dataDirectory ?? LauncherSettings.DefaultDirectory;
        return new Me3Launch(new ModSources(settings.ModSourceRoots(), data), settings.Me3Options(), data);
    }

    public string Describe(Game game) => Launch().Describe();

    public Process? Start(Game game)
    {
        if (game != Game.Ds3) throw new InvalidOperationException($"me3 starts DS3 only, not {GameInfo.Of(game).Label}.");
        return Launch().Start();
    }
}

