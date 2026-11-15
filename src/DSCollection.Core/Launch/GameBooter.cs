using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using DSCollection.Core.Common;
using DSCollection.Core.Model;

namespace DSCollection.Core.Launch;

/// <summary>
/// Takes a game from "start it" to "the character is standing in the world": starts it through
/// whatever launch path the caller chose, finds the game's process, loads dscboot.dll into it,
/// and waits for the DLL's result. Falls back to a timed key script when the DLL cannot drive.
///
/// The caller owns how the game starts, so this composes with every launch path, e.g.
/// <c>() => seamlessSession.Launch()</c> for Seamless Co-op, a mod launcher, the Steam URL, or <see cref="DirectStart"/>
/// (the game's own exe: the start returns the game's process itself, and that pid is the one booted; a relaunch with a
/// new pid is still accepted). <see cref="Begin"/> + <see cref="BootAsync(BootStart, Process, DateTime, CancellationToken)"/>
/// is the same for a caller that starts the process itself.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class GameBooter
{
    private readonly string _dllSource;
    private readonly string _workDir;

    /// <param name="dllSource">The built dscboot.dll shipped with the launcher.</param>
    /// <param name="workDir">Where the DLL copy, dscboot.ini and dscboot.log live, e.g. %LOCALAPPDATA%\DSCollection\autoboot.</param>
    public GameBooter(string dllSource, string workDir)
    {
        _dllSource = dllSource;
        _workDir = workDir;
    }

    /// <summary>&lt;launcher data&gt;\autoboot: <see cref="AppDataPaths.Autoboot"/> (DSC_DATA_DIR when set, never a package's copy,
    /// never the real folder from a test host; docs/research/packaged-appdata.md 5).</summary>
    public static string DefaultWorkDir => AppDataPaths.Autoboot;

    public string LogPath => Path.Combine(_workDir, "dscboot.log");

    /// <summary>Fallback key script per game; null turns the fallback off. Defaults to <see cref="KeyScript.DefaultFor"/>.</summary>
    public Func<Game, string?> FallbackScript { get; init; } = KeyScript.DefaultFor;

    public event Action<string>? Status;

    /// <summary>The DLL's STAGE lines as they appear (boot, menus, loading, world), for a loading screen.</summary>
    public event Action<string>? StageReached;

    /// <summary>Where the last boot's time went (also appended to boot-times.tsv next to the log).</summary>
    public BootTimeline? LastTimeline { get; private set; }

    public string TimesPath => Path.Combine(_workDir, BootTimeline.FileName);

    // dscboot.log only ever grows (every boot appends), so a boot reads it from where it ended when this boot began.
    private long _logStart;

    /// <summary>
    /// Early injection for a directly started game (launcher.json DirectStartEarlyInjection, set by the call site): the DLL goes in as soon
    /// as <see cref="DirectStart.WaitUntilInjectableAsync(Process, TimeSpan, CancellationToken)"/> opens (kernel32 and user32
    /// listed, or input idle), at most <see cref="EarlyInjectionCap"/>. Off (default): one <see cref="DirectInjectDelay"/>
    /// after the start, no earlier than a Steam start's name poll gets it in. Never while suspended: a direct start is not.
    /// </summary>
    public bool EarlyInjection { get; init; }

    public TimeSpan EarlyInjectionCap { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Without early injection, how long after a direct start the DLL goes in: one name-poll interval (100 ms), so it lands
    /// no earlier than through Steam, where the poll first sees the game (boot-times.tsv on the PC: DLL 28 to 113 ms after
    /// the OS start time, observed). Measured from the start returning.
    /// </summary>
    public TimeSpan DirectInjectDelay { get; init; } = TimeSpan.FromMilliseconds(100);

    // ---- seams for tests (the defaults are the real Windows calls)
    internal Func<Game, DateTime, TimeSpan, IReadOnlySet<int>, CancellationToken, Task<Process?>> FindProcess { get; init; } =
        (game, after, timeout, ignore, ct) => GameProcesses.WaitForNewAsync(game, after, timeout, ignore, ct);
    internal Action<Process, string, TimeSpan> Inject { get; init; } = DllInjector.Inject;
    /// <summary>Calls the DLL's DscServerBlock in the game; its exit code (<see cref="ServerBlockOk"/> = in place and self-tested).</summary>
    internal Func<Process, string, uint> ConfirmServerBlock { get; init; } =
        (p, dll) => DllInjector.CallExport(p, dll, ServerBlockExport, TimeSpan.FromSeconds(10));
    /// <summary>Closes a game whose server block is not proven. Test seam.</summary>
    internal Action<Process> Kill { get; init; } = p => { try { p.Kill(); } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { } };
    /// <summary>Closes every process of the game started at or after the time given (the one a failed boot could not prove). Test seam.</summary>
    internal Func<Game, DateTime, int> KillStartedSince { get; init; } = GameProcesses.KillStartedSince;

    /// <summary>dscboot.dll's export that puts the in-game FromSoftware server block in place (native/AutoBoot/src/serverblock.h).</summary>
    public const string ServerBlockExport = "DscServerBlock";
    public const uint ServerBlockOk = 0x53420001;
    internal Func<Process, TimeSpan, CancellationToken, Task<DirectStart.InjectionGate>> Gate { get; init; } = DirectStart.WaitUntilInjectableAsync;
    internal Func<Process, Game, bool> IsGameProcess { get; init; } = IsGameItself;
    internal Func<Process, bool> HasExited { get; init; } = p => p.HasExited;
    internal Func<Process, int?> ExitCodeOf { get; init; } = ReadExitCode;

    /// <summary>
    /// How long to look for a new pid after the game exited before the DLL reported (Steam relaunching a game started
    /// outside it brings the new process up within seconds). The first search of a Steam start keeps its 90 seconds.
    /// </summary>
    public TimeSpan RelaunchWait { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>What <see cref="Begin"/> fixed before the start: the staged DLL, the settings, the request time, the log offset.</summary>
    public sealed record BootStart(Game Game, AutoBootSettings Settings, string Dll, DateTime Requested, long LogOffset);

    /// <summary>
    /// Everything that must happen BEFORE the game starts: stage the DLL and its ini, take the request time (the timeline's
    /// start) and where dscboot.log ends now (this boot reads only what is written after it). Start the game after this.
    /// </summary>
    public BootStart Begin(Game game, AutoBootSettings? settings = null)
    {
        settings ??= AutoBootSettings.DefaultFor(game);
        var dll = Stage(game, ref settings);
        var requested = DateTime.Now;
        _logStart = LogLength();
        return new BootStart(game, settings, dll, requested, _logStart);
    }

    /// <param name="start">Starts the game (or the launcher that starts it). When it returns the game's own process (a direct
    /// start), that process is booted first; anything else it returns (me3, a co-op launcher) is only disposed.</param>
    public async Task<BootResult> BootAsync(Game game, Func<Process?> start, AutoBootSettings? settings = null, CancellationToken ct = default)
    {
        var begun = Begin(game, settings);
        var started = start();
        var created = DateTime.Now;
        if (started != null && IsGameProcess(started, game))
        {
            using (started) return await BootAsync(begun, started, created, ct).ConfigureAwait(false);
        }
        Report($"Waiting for {GameProcesses.ProcessName(game)}.exe");
        if (started == null) return await RunAsync(begun, null, null, ct).ConfigureAwait(false);
        // A program in front of the game (me3) that exits with no game come up refused to start it, and me3 exits 0 even
        // then (e.g. "require_steam"): the boot fails at once instead of waiting 90 s. One that hands off and exits while
        // the game comes up (or lives as long as the game) changes nothing.
        using (started)
        using (var gone = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            string? why = null;
            var watch = Task.Run(async () =>
            {
                try
                {
                    await started.WaitForExitAsync(gone.Token).ConfigureAwait(false);
                    await Task.Delay(StarterExitGrace, gone.Token).ConfigureAwait(false);
                }
                catch (Exception e) when (e is OperationCanceledException or InvalidOperationException) { return; }
                if (GameStartedSince(game, begun.Requested)) return;
                string name = "the game's launcher";
                int? code = null;
                try { name = started.ProcessName + ".exe"; } catch (Exception e) when (e is InvalidOperationException or NotSupportedException) { }
                try { code = started.ExitCode; } catch (Exception e) when (e is InvalidOperationException or NotSupportedException) { }
                why = $"{name} (pid {SafeId(started)}) exited{(code is int c ? $" with code {c}" : "")} and {GameProcesses.ProcessName(game)}.exe did not start.";
                Report(why);
                try { gone.Cancel(); } catch (ObjectDisposedException) { }
            });
            try { return await RunAsync(begun, null, null, gone.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested && why != null)
            {
                return new BootResult(BootOutcome.NoResult, why, StarterExited: true);
            }
            finally
            {
                try { gone.Cancel(); } catch (ObjectDisposedException) { }
                await watch.ConfigureAwait(false);
            }
        }
    }

    /// <summary>How long after the game's launcher (me3) exits the game still has to come up before the boot gives up.</summary>
    public TimeSpan StarterExitGrace { get; init; } = TimeSpan.FromSeconds(3);

    /// <summary>Whether a process of the game started at or after the given (local) time.</summary>
    internal Func<Game, DateTime, bool> GameStartedSince { get; init; } = (game, since) =>
    {
        var found = Process.GetProcessesByName(GameProcesses.ProcessName(game));
        try
        {
            return found.Any(p =>
            {
                try { return p.StartTime >= since.AddSeconds(-2); }
                catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { return true; }
            });
        }
        finally { foreach (var p in found) p.Dispose(); }
    };

    static int SafeId(Process p)
    {
        try { return p.Id; }
        catch (InvalidOperationException) { return -1; }
    }

    /// <summary>
    /// Boots a game the caller already started (a direct start), after <see cref="Begin"/> ran before that start. The
    /// timeline's process time is <paramref name="createdAt"/> (when the start returned), so boot-times.tsv stays comparable
    /// with Steam starts. If this process exits before the DLL reports (Steam relaunched it), the new pid is booted instead.
    /// The caller keeps ownership of <paramref name="started"/>.
    /// </summary>
    public Task<BootResult> BootAsync(BootStart begun, Process started, DateTime createdAt, CancellationToken ct = default)
    {
        _logStart = begun.LogOffset;
        Report($"Started {GameProcesses.ProcessName(begun.Game)}.exe directly (pid {started.Id})");
        return RunAsync(begun, started, createdAt, ct);
    }

    /// <summary>Starts <paramref name="direct"/> right after <see cref="Begin"/> and boots it.</summary>
    public async Task<BootResult> BootAsync(DirectStart direct, AutoBootSettings? settings = null, CancellationToken ct = default)
    {
        var begun = Begin(direct.Game, settings);
        using var started = direct.Start();
        return await BootAsync(begun, started, DateTime.Now, ct).ConfigureAwait(false);
    }

    private async Task<BootResult> RunAsync(BootStart begun, Process? direct, DateTime? createdAt, CancellationToken ct)
    {
        var timeline = new BootTimeline(begun.Game, begun.Requested);
        ServerBlockConfirmedPid = null;
        BootResult result;
        try
        {
            result = await BootCoreAsync(begun.Game, begun.Settings, begun.Dll, begun.Requested, direct, createdAt,
                t => timeline = t(timeline), ct).ConfigureAwait(false);
        }
        catch when (begun.Settings.RequireServerBlock && ServerBlockConfirmedPid == null)
        {
            KillStartedSince(begun.Game, begun.Requested); // a cancelled or failed boot leaves no unproven game running
            throw;
        }
        // Every way out without a proven block (the game never found, kept exiting, ...) closes any copy of the game this
        // start brought up, so one that comes up late is not left running unblocked.
        if (begun.Settings.RequireServerBlock && ServerBlockConfirmedPid == null)
        {
            int closed = KillStartedSince(begun.Game, begun.Requested);
            if (closed > 0 && result.Outcome != BootOutcome.ServerBlockFailed)
                result = new BootResult(BootOutcome.ServerBlockFailed,
                    $"{result.Detail} The block of FromSoftware's servers was never confirmed, so no copy of the game is left running.");
        }
        timeline = timeline with { Finished = DateTime.Now, Outcome = result.Outcome.ToString() };
        LastTimeline = timeline;
        timeline.AppendTo(TimesPath);
        Report(timeline.Describe());
        return result;
    }

    /// <summary>Whether <paramref name="p"/> is the game's own exe (a direct start), not a launcher in front of it.</summary>
    private static bool IsGameItself(Process p, Game game)
    {
        try { return string.Equals(p.ProcessName, GameProcesses.ProcessName(game), StringComparison.OrdinalIgnoreCase); }
        catch (Exception e) when (e is InvalidOperationException or NotSupportedException or System.ComponentModel.Win32Exception) { return false; }
    }

    private async Task<BootResult> BootCoreAsync(Game game, AutoBootSettings settings, string dll, DateTime startedAfter,
        Process? direct, DateTime? createdAt, Action<Func<BootTimeline, BootTimeline>> note, CancellationToken ct)
    {
        // A game started outside Steam can exit at once and be restarted by Steam with a new
        // process id, so a game that exits before the DLL reports gets one more try.
        var tried = new HashSet<int>();
        int? previous = null;   // the pid tried last, which exited: the one a relaunch line names
        for (var attempt = 0; attempt < 3; attempt++)
        {
            ServerBlockConfirmedPid = null; // only the pid this attempt boots counts
            bool ours = attempt == 0 && direct != null;
            var wait = previous is null ? TimeSpan.FromSeconds(90) : RelaunchWait;
            Process? found = ours ? null
                : await FindProcess(game, startedAfter, wait, tried, ct).ConfigureAwait(false);
            using var owned = found; // a process this booter found is disposed here; the direct one belongs to the caller
            var process = ours ? direct! : found;
            if (process is null)
                return new BootResult(BootOutcome.NoResult, previous is null
                    ? "The game did not start within 90 seconds."
                    : $"pid {previous} exited before the boot DLL reported and no new pid came up within {wait.TotalSeconds:0} seconds.");
            tried.Add(process.Id);
            var seen = ours ? createdAt ?? DateTime.Now : DateTime.Now;
            DateTime? processStart = null;
            try { processStart = process.StartTime; } catch (Exception e) when (e is InvalidOperationException or NotSupportedException or System.ComponentModel.Win32Exception) { }
            note(t => t with { ProcessSeen = seen, ProcessStarted = processStart });
            if (previous is int exited)
                Report($"pid {exited} exited before the boot DLL reported; booting the new pid {process.Id} (Steam may have restarted the game)");
            previous = process.Id;

            if (ours && !await DirectReadyAsync(process, seen, ct).ConfigureAwait(false))
            {
                if (Crashed(game, process) is { } crashedEarly) return crashedEarly;
                continue;
            }

            try
            {
                Inject(process, dll, TimeSpan.FromSeconds(15));
                note(t => t with { DllLoaded = DateTime.Now });
                Report($"Boot DLL loaded into pid {process.Id}");
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                if (HasExited(process))
                {
                    if (Crashed(game, process) is { } crashedAtInject) return crashedAtInject;
                    continue;
                }
                Report($"Could not load the boot DLL: {e.Message}");
                if (settings.RequireServerBlock) return Refuse(game, process, $"the boot DLL could not be loaded ({e.Message})");
                return await FallbackAsync(game, process, new BootResult(BootOutcome.NoResult, e.Message), ct).ConfigureAwait(false);
            }

            // The FromSoftware server block: proven in place now, or the game is closed (fail closed, whatever Steam's state).
            if (settings.RequireServerBlock)
            {
                uint code;
                string? why = null;
                try { code = ConfirmServerBlock(process, dll); }
                catch (Exception e) when (e is not OperationCanceledException) { code = 0; why = e.Message; }
                if (code != ServerBlockOk)
                {
                    if (HasExited(process))
                    {
                        if (Crashed(game, process) is { } crashedAtBlock) return crashedAtBlock;
                        continue;
                    }
                    return Refuse(game, process, why ?? $"{ServerBlockExport} answered 0x{code:x8}");
                }
                ServerBlockConfirmedPid = process.Id;
                Report($"FromSoftware server block in place in pid {process.Id} ({settings.ServerBlock})");
            }

            using var granting = new CancellationTokenSource();
            _ = GrantForegroundAsync(process.Id, granting.Token);
            var result = await WaitForResultAsync(process, TimeSpan.FromMilliseconds(settings.TimeoutMs + 15_000), ct).ConfigureAwait(false);
            granting.Cancel();
            if (ReadLog() is { } log) note(t => t with { Stages = BootLog.StageTimes(log, process.Id) });
            if (result is null && HasExited(process))
            {
                if (Crashed(game, process) is { } crashed) return crashed;
                continue;
            }
            result ??= new BootResult(BootOutcome.NoResult, "The boot DLL did not report.");
            Report($"Boot result: {result.Outcome} ({result.Detail})");
            return result.Outcome is BootOutcome.NoState or BootOutcome.NoResult
                ? await FallbackAsync(game, process, result, ct).ConfigureAwait(false)
                : result;
        }
        return new BootResult(BootOutcome.NoResult, "The game kept exiting before it finished starting.");
    }

    /// <summary>
    /// While the DLL drives the boot: lets the game take the foreground, which its boot presses need (a game reads the pad
    /// only as the foreground app, real DS2 run 2026-11-02). Windows grants that only from the foreground process, so it
    /// works when the launcher (or a console that is in front) runs the boot, and does nothing otherwise.
    /// </summary>
    private static async Task GrantForegroundAsync(int pid, CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                AllowSetForegroundWindow(pid);
                await Task.Delay(500, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int processId);

    /// <summary>The pid whose server block the last boot proved (null: none was proven).</summary>
    public int? ServerBlockConfirmedPid { get; private set; }

    /// <summary>Closes a game whose server block is not proven, and says why.</summary>
    private BootResult Refuse(Game game, Process process, string why)
    {
        Kill(process);
        var detail = $"{GameProcesses.ProcessName(game)}.exe (pid {process.Id}) was closed: the block of FromSoftware's servers could not be confirmed ({why}). " +
            "A Collection character never plays where it could reach them.";
        Report(detail);
        return new BootResult(BootOutcome.ServerBlockFailed, detail);
    }

    /// <summary>
    /// A game that exited with a Windows error status (0xC0000005 access violation and the like) crashed: Steam does not
    /// start it again, so waiting for a new pid only adds a minute. Null when it exited some other way (a Steam relaunch
    /// exits on its own) or the code cannot be read.
    /// </summary>
    private BootResult? Crashed(Game game, Process process)
    {
        if (ExitCodeOf(process) is not int code || (unchecked((uint)code) & 0xF0000000u) != 0xC0000000u) return null;
        var detail = $"{GameProcesses.ProcessName(game)}.exe (pid {process.Id}) crashed with 0x{unchecked((uint)code):x8} before it reached the world.";
        Report(detail);
        return new BootResult(BootOutcome.NoResult, detail, unchecked((uint)code));
    }

    private static int? ReadExitCode(Process p)
    {
        try { return p.ExitCode; }
        catch (Exception e) when (e is InvalidOperationException or NotSupportedException or System.ComponentModel.Win32Exception) { return null; }
    }

    /// <summary>
    /// When the DLL may go into a directly started process: early injection waits for the gate (loader done or input
    /// idle, capped); otherwise one <see cref="DirectInjectDelay"/> after the start. False when the process exited meanwhile.
    /// </summary>
    private async Task<bool> DirectReadyAsync(Process process, DateTime created, CancellationToken ct)
    {
        if (EarlyInjection)
        {
            var gate = await Gate(process, EarlyInjectionCap, ct).ConfigureAwait(false);
            Report($"Early injection into pid {process.Id}: {gate.Describe()}");
            return !gate.Exited && !HasExited(process);
        }
        var wait = DirectInjectDelay - (DateTime.Now - created);
        if (wait > TimeSpan.Zero) await Task.Delay(wait, ct).ConfigureAwait(false);
        return !HasExited(process);
    }

    /// <summary>dscboot.dll reads it next to itself (casts.cpp); GearPort ds3-spells writes it.</summary>
    public const string CastsTable = "dscboot-casts.tsv";

    /// <summary>dscboot.dll's DSR attune page reads it next to itself (attune_page.cpp); GearPort dsr-spell-names writes it.</summary>
    public const string SpellNames = "dscboot-spells.tsv";

    /// <summary>Copies the DLL under a content-hashed name (a running game keeps the old file locked) and writes the ini next to it.</summary>
    private string Stage(Game game, ref AutoBootSettings settings)
    {
        Directory.CreateDirectory(_workDir);
        var dll = CopyHashed(_dllSource, "dscboot");
        settings = StageFps(game, settings);
        File.WriteAllText(Path.Combine(_workDir, "dscboot.ini"), settings.ToIni());
        // DS3 casts per spell: the table ships next to the DLL (native/AutoBoot/prebuilt/dscboot-casts.tsv)
        var casts = Path.Combine(Path.GetDirectoryName(_dllSource) ?? ".", CastsTable);
        if (settings.Ds3Casts && File.Exists(casts)) File.Copy(casts, Path.Combine(_workDir, CastsTable), overwrite: true);
        // DSR attune page: the spell names ship the same way (without them the page shows "Spell <id>")
        var names = Path.Combine(Path.GetDirectoryName(_dllSource) ?? ".", SpellNames);
        if (settings.DsrAttune && File.Exists(names)) File.Copy(names, Path.Combine(_workDir, SpellNames), overwrite: true);
        // The minimap's place names (maps\<game>\labels.txt) from the atlas drawn on this PC; skipped without one.
        Maps.MinimapLabels.TryWrite(game, Path.Combine(Maps.MinimapLabels.MapsRoot, game.ToString().ToLowerInvariant()),
            AppContext.BaseDirectory, Directory.GetCurrentDirectory(), Path.GetDirectoryName(Path.GetFullPath(_dllSource)));
        return dll;
    }

    /// <summary>Copies a file under a content-hashed name, so a game still holding an older copy does not block it.</summary>
    private string CopyHashed(string source, string stem)
    {
        var bytes = File.ReadAllBytes(source);
        var hash = Convert.ToHexStringLower(SHA256.HashData(bytes))[..12];
        var path = Path.Combine(_workDir, $"{stem}-{hash}.dll");
        if (!File.Exists(path)) File.WriteAllBytes(path, bytes);
        return path;
    }

    /// <summary>
    /// DSR / DS2 with a cap above 60: stage the vendored unlock (shipped next to dscboot.dll) and its INI, and name it
    /// in [fps]. Missing files leave the game at its own frame rate.
    /// </summary>
    private AutoBootSettings StageFps(Game game, AutoBootSettings settings)
    {
        if (settings.Fps is not { Unlocked: true } fps || FpsSettings.VendoredDll(game) is not { } name) return settings;
        var dir = Path.GetDirectoryName(_dllSource) ?? ".";
        var source = Path.Combine(dir, name);
        var iniName = FpsSettings.VendoredIni(game)!;
        var template = Path.Combine(dir, iniName);
        if (!File.Exists(source) || !File.Exists(template))
        {
            Report($"Frame rate unlock for {game} not shipped ({name}); the game keeps 60 FPS");
            return settings with { Fps = fps with { Cap = FpsSettings.Native } };
        }
        var staged = CopyHashed(source, Path.GetFileNameWithoutExtension(name));
        File.WriteAllText(Path.Combine(_workDir, iniName), FpsSettings.VendoredIniText(game, File.ReadAllText(template), fps.Cap));
        return settings with { Fps = fps with { Dll = Path.GetFileName(staged) } };
    }

    private async Task<BootResult?> WaitForResultAsync(Process game, TimeSpan timeout, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow + timeout;
        string? stage = null;
        while (DateTime.UtcNow < deadline && !game.HasExited)
        {
            var log = ReadLog();
            if (log != null && BootLog.FindStage(log, game.Id) is { } now && now != stage)
            {
                stage = now;
                StageReached?.Invoke(now);
            }
            var result = log == null ? null : BootLog.FindResult(log, game.Id);
            if (result is not null) return result;
            await Task.Delay(100, ct).ConfigureAwait(false);
        }
        return ReadLog() is { } last ? BootLog.FindResult(last, game.Id) : null;
    }

    private long LogLength()
    {
        try { return new FileInfo(LogPath).Length; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return 0; }
    }

    /// <summary>The log from where it ended when this boot began (all of it if it was replaced meanwhile).</summary>
    private string? ReadLog()
    {
        try
        {
            using var stream = new FileStream(LogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (_logStart <= stream.Length) stream.Position = _logStart;
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    private async Task<BootResult> FallbackAsync(Game game, Process process, BootResult dllResult, CancellationToken ct)
    {
        var script = FallbackScript(game);
        if (script is null) return dllResult;
        Report("Using the fallback key script");
        var done = await KeyScript.RunAsync(process, KeyScript.Parse(script), ct).ConfigureAwait(false);
        return new BootResult(dllResult.Outcome, $"{dllResult.Detail}; fallback key script {(done ? "played" : "gave up")}");
    }

    private void Report(string message) => Status?.Invoke(message);
}
