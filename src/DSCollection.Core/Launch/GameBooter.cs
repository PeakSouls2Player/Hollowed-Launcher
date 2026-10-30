using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using DSCollection.Core.Model;

namespace DSCollection.Core.Launch;

/// <summary>
/// Takes a game from "start it" to "the character is standing in the world": starts it through
/// whatever launch path the caller chose, finds the game's process, loads dscboot.dll into it,
/// and waits for the DLL's result. Falls back to a timed key script when the DLL cannot drive.
///
/// The caller owns how the game starts, so this composes with every launch path, e.g.
/// <c>() => seamlessSession.Launch()</c> for Seamless Co-op, a mod launcher, or the Steam URL.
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

    public static string DefaultWorkDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DSCollection", "autoboot");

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

    /// <param name="start">Starts the game (or the launcher that starts it). The returned process, if any, is not the one injected.</param>
    public async Task<BootResult> BootAsync(Game game, Func<Process?> start, AutoBootSettings? settings = null, CancellationToken ct = default)
    {
        settings ??= AutoBootSettings.DefaultFor(game);
        var dll = Stage(game, ref settings);
        var startedAfter = DateTime.Now;
        var timeline = new BootTimeline(game, startedAfter);
        _logStart = LogLength();
        using (start()) { }
        Report($"Waiting for {GameProcesses.ProcessName(game)}.exe");
        var result = await BootCoreAsync(game, settings, dll, startedAfter, t => timeline = t(timeline), ct).ConfigureAwait(false);
        timeline = timeline with { Finished = DateTime.Now, Outcome = result.Outcome.ToString() };
        LastTimeline = timeline;
        timeline.AppendTo(TimesPath);
        Report(timeline.Describe());
        return result;
    }

    private async Task<BootResult> BootCoreAsync(Game game, AutoBootSettings settings, string dll, DateTime startedAfter,
        Action<Func<BootTimeline, BootTimeline>> note, CancellationToken ct)
    {
        // A game started outside Steam can exit at once and be restarted by Steam with a new
        // process id, so a game that exits before the DLL reports gets one more try.
        var tried = new HashSet<int>();
        for (var attempt = 0; attempt < 3; attempt++)
        {
            using var process = await GameProcesses.WaitForNewAsync(game, startedAfter, TimeSpan.FromSeconds(90), tried, ct).ConfigureAwait(false);
            if (process is null)
                return new BootResult(BootOutcome.NoResult, "The game did not start within 90 seconds.");
            tried.Add(process.Id);
            var seen = DateTime.Now;
            DateTime? processStart = null;
            try { processStart = process.StartTime; } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            note(t => t with { ProcessSeen = seen, ProcessStarted = processStart });

            try
            {
                DllInjector.Inject(process, dll, TimeSpan.FromSeconds(15));
                note(t => t with { DllLoaded = DateTime.Now });
                Report($"Boot DLL loaded into pid {process.Id}");
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                if (process.HasExited) continue;
                Report($"Could not load the boot DLL: {e.Message}");
                return await FallbackAsync(game, process, new BootResult(BootOutcome.NoResult, e.Message), ct).ConfigureAwait(false);
            }

            var result = await WaitForResultAsync(process, TimeSpan.FromMilliseconds(settings.TimeoutMs + 15_000), ct).ConfigureAwait(false);
            if (ReadLog() is { } log) note(t => t with { Stages = BootLog.StageTimes(log, process.Id) });
            if (result is null && process.HasExited) continue;
            result ??= new BootResult(BootOutcome.NoResult, "The boot DLL did not report.");
            Report($"Boot result: {result.Outcome} ({result.Detail})");
            return result.Outcome is BootOutcome.NoState or BootOutcome.NoResult
                ? await FallbackAsync(game, process, result, ct).ConfigureAwait(false)
                : result;
        }
        return new BootResult(BootOutcome.NoResult, "The game kept exiting before it finished starting.");
    }

    /// <summary>Copies the DLL under a content-hashed name (a running game keeps the old file locked) and writes the ini next to it.</summary>
    /// <summary>dscboot.dll reads it next to itself (casts.cpp); GearPort ds3-spells writes it.</summary>
    public const string CastsTable = "dscboot-casts.tsv";

    private string Stage(Game game, ref AutoBootSettings settings)
    {
        Directory.CreateDirectory(_workDir);
        var dll = CopyHashed(_dllSource, "dscboot");
        settings = StageFps(game, settings);
        File.WriteAllText(Path.Combine(_workDir, "dscboot.ini"), settings.ToIni());
        // DS3 casts per spell: the table ships next to the DLL (native/AutoBoot/prebuilt/dscboot-casts.tsv)
        var casts = Path.Combine(Path.GetDirectoryName(_dllSource) ?? ".", CastsTable);
        if (settings.Ds3Casts && File.Exists(casts)) File.Copy(casts, Path.Combine(_workDir, CastsTable), overwrite: true);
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
