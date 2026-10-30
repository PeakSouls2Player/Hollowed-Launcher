using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using DSCollection.Core.Model;

[assembly: InternalsVisibleTo("DSCollection.Core.Tests")]

namespace DSCollection.Core.Launch;

/// <summary>How the Collection starts DSR and DS2 when nothing else (Seamless Co-op, the private server, a launch program) does.</summary>
public sealed record DirectStartOptions
{
    /// <summary>Start DarkSoulsRemastered.exe / Game\DarkSoulsII.exe directly instead of steam://rungameid. Default on.</summary>
    public bool Enabled { get; init; } = true;

    /// <summary>
    /// The boot DLL goes into the directly started process as soon as its loader is done (kernel32 and user32 listed, or
    /// WaitForInputIdle), at most <see cref="GameBooter.EarlyInjectionCap"/> after the start. Off by default: the DLL then
    /// lands one name-poll interval after the start, as with a Steam start. The process is never started suspended either way.
    /// <b>Nothing reads this value</b>: GameLauncher does not own the booter, so the launcher's call site sets
    /// <c>GameBooter.EarlyInjection</c> from the same setting (docs/research/direct-start.md section 3). Setting only this
    /// property changes nothing.
    /// </summary>
    public bool EarlyInjection { get; init; }

    public static DirectStartOptions Default { get; } = new();
    public static DirectStartOptions Off { get; } = new() { Enabled = false };
}

/// <summary>
/// Starts DSR or DS2 from its own exe, without the steam:// URL (Michael, 2026-10-30: "we don't need to launch the games
/// through Steam ... our online is custom"). The Steam client must run (the games call SteamAPI_Init, which talks to it), and
/// the start carries the app id in the environment (<c>SteamAppId</c>, <c>SteamGameId</c>, <c>SteamOverlayGameId</c>, as
/// me3 does for DS3) instead of a steam_appid.txt: <b>nothing is written into the game folder</b>. Working directory = the
/// exe's folder; <c>UseShellExecute = false</c> (needed for the environment); never suspended.
/// Evidence and the in-game checks: docs/research/direct-start.md.
/// <para>
/// A direct start is still a retail start: with Steam online the game can reach FromSoftware's servers, so the offline guard
/// treats it like a Steam start (Steam must be offline for a launcher-written or modded character).
/// </para>
/// </summary>
public sealed class DirectStart
{
    /// <summary>The environment variables a direct start sets, each to the game's Steam app id.</summary>
    public static readonly IReadOnlyList<string> EnvironmentNames = ["SteamAppId", "SteamGameId", "SteamOverlayGameId"];

    /// <summary>The Steamworks dev file a direct start never writes (and refuses when it names another game).</summary>
    public const string AppIdFile = "steam_appid.txt";

    readonly Func<bool> _isSteamRunning;

    /// <param name="game">DSR or DS2. DS3's Collection start is me3 (<see cref="Me3Launch"/>), so DS3 is refused.</param>
    /// <param name="exePath">The game's exe, e.g. LauncherSettings.ExePathOf(game).</param>
    /// <param name="isSteamRunning">Whether the Steam client runs. Null: <see cref="SteamClientRunning"/>.</param>
    public DirectStart(Game game, string exePath, Func<bool>? isSteamRunning = null)
    {
        Game = game;
        ExePath = exePath;
        _isSteamRunning = isSteamRunning ?? SteamClientRunning;
    }

    public Game Game { get; }
    public string ExePath { get; }

    /// <summary>The exe's folder: the working directory of the start (DS2: Game\, where Echoes' dinput8.dll is mounted).</summary>
    public string WorkingDirectory => Path.GetDirectoryName(Path.GetFullPath(ExePath)) ?? ".";

    /// <summary>Steam app ids: DSR 570940, DS2 SotFS 335300, DS3 374320 (the same as GameInfo's).</summary>
    public static int SteamAppIdOf(Game game) => game switch
    {
        Game.Dsr => 570940,
        Game.Ds2 => 335300,
        Game.Ds3 => 374320,
        _ => throw new ArgumentOutOfRangeException(nameof(game), game, null),
    };

    public static bool Supports(Game game) => game is Game.Dsr or Game.Ds2;

    /// <summary>The start: the exe, its folder as working directory, the app id variables, no shell, no window tricks.</summary>
    public ProcessStartInfo StartInfo()
    {
        var si = new ProcessStartInfo(Path.GetFullPath(ExePath))
        {
            UseShellExecute = false,
            WorkingDirectory = WorkingDirectory,
        };
        string id = SteamAppIdOf(Game).ToString(CultureInfo.InvariantCulture);
        foreach (var name in EnvironmentNames) si.Environment[name] = id;
        return si;
    }

    /// <summary>
    /// Why the direct start cannot run now, or null: not DSR/DS2, the exe is missing, Steam is not running, or a
    /// steam_appid.txt next to the exe names another app (that file "overrides the value that Steam provides", Steamworks
    /// docs, so the game would start as the wrong app). Only reads the game folder.
    /// </summary>
    public string? Problem()
    {
        if (!Supports(Game))
            return $"{Game} is not started directly: DS3's Collection start is me3, and Classic starts through Steam.";
        if (string.IsNullOrWhiteSpace(ExePath) || !File.Exists(ExePath))
            return $"The {Short(Game)} exe is not at {ExePath}: set the game's InstallDir in launcher.json.";
        if (AppIdFileId() is { } other && other != SteamAppIdOf(Game))
            return $"{Path.Combine(WorkingDirectory, AppIdFile)} names app {other}, not {Short(Game)}'s {SteamAppIdOf(Game)}; " +
                "Steam would start the game as that app. Remove or fix that file (the launcher never writes into the game folder).";
        bool steam;
        try { steam = _isSteamRunning(); }
        catch (Exception e) when (e is InvalidOperationException or Win32Exception or UnauthorizedAccessException) { steam = false; }
        if (!steam)
            return $"Steam is not running. {Short(Game)} starts from its exe but still needs the Steam client (SteamAPI_Init): " +
                "start Steam (in offline mode) first.";
        return null;
    }

    /// <summary>A line about the start for the launch log (e.g. an existing steam_appid.txt that the start does not need), or null.</summary>
    public string? Note() =>
        AppIdFileId() is { } id && id == SteamAppIdOf(Game)
            ? $"{AppIdFile} ({id}) is already in {WorkingDirectory} (left by another tool); the start does not need it"
            : null;

    public string Describe() =>
        $"{ExePath} directly (SteamAppId={SteamAppIdOf(Game)}; needs Steam running, nothing written to the game folder)";

    /// <summary>
    /// Starts the game. Throws <see cref="InvalidOperationException"/> with <see cref="Problem"/> when it cannot run, which
    /// makes GameLauncher abort the launch (and undo the mount) instead of falling back to an online Steam start.
    /// </summary>
    public Process Start()
    {
        if (Problem() is { } problem) throw new InvalidOperationException(problem);
        return Process.Start(StartInfo()) ?? throw new InvalidOperationException($"{ExePath} did not start.");
    }

    /// <summary>The number in steam_appid.txt next to the exe, null when there is none or it is not a number.</summary>
    public int? AppIdFileId()
    {
        if (string.IsNullOrWhiteSpace(ExePath)) return null; // no folder to look in (Path.GetFullPath("") throws)
        try
        {
            string path = Path.Combine(WorkingDirectory, AppIdFile);
            if (!File.Exists(path)) return null;
            return int.TryParse(File.ReadAllText(path).Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Whether a Steam client process runs (steam.exe on Windows; "steam" elsewhere). The same check me3's start uses.</summary>
    public static bool SteamClientRunning()
    {
        var ps = Process.GetProcessesByName("steam");
        foreach (var p in ps) p.Dispose();
        return ps.Length > 0;
    }

    static string Short(Game game) => game switch { Game.Dsr => "DSR", Game.Ds2 => "DS2", _ => "DS3" };

    // ---------------------------------------------------------------- the early-injection gate

    /// <summary>What the gate saw on one look at the started process.</summary>
    internal readonly record struct GateProbe(bool Exited, bool LoaderDone, bool InputIdle);

    /// <summary>Why the gate opened: "loader" (kernel32 and user32 are listed), "input idle", "cap" or "exited".</summary>
    public sealed record InjectionGate(string Reason, TimeSpan Waited)
    {
        public bool Exited => Reason == "exited";
        public string Describe() => $"injection gate: {Reason} after {Waited.TotalMilliseconds:0} ms";
    }

    /// <summary>
    /// The skip-title thread's rule for an early injection: never while suspended at creation (a direct start never is);
    /// wait until kernel32 and user32 are in the started process's module list, or WaitForInputIdle returns, at most
    /// <paramref name="cap"/>; then inject.
    /// </summary>
    public static Task<InjectionGate> WaitUntilInjectableAsync(Process process, TimeSpan cap, CancellationToken ct = default) =>
        WaitUntilInjectableAsync(() => Probe(process), cap, TimeSpan.FromMilliseconds(10), ct);

    internal static async Task<InjectionGate> WaitUntilInjectableAsync(Func<GateProbe> probe, TimeSpan cap, TimeSpan poll, CancellationToken ct)
    {
        var clock = Stopwatch.StartNew();
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var p = probe();
            if (p.Exited) return new InjectionGate("exited", clock.Elapsed);
            if (p.LoaderDone) return new InjectionGate("loader", clock.Elapsed);
            if (p.InputIdle) return new InjectionGate("input idle", clock.Elapsed);
            if (clock.Elapsed >= cap) return new InjectionGate("cap", clock.Elapsed);
            await Task.Delay(poll, ct).ConfigureAwait(false);
        }
    }

    /// <summary>One look at a real process. Early in its life the module list can fail (partial copy): that counts as not yet.</summary>
    static GateProbe Probe(Process process)
    {
        try
        {
            process.Refresh();
            if (process.HasExited) return new GateProbe(true, false, false);
        }
        catch (InvalidOperationException) { return new GateProbe(true, false, false); }
        return new GateProbe(false, LoaderDone(process), InputIdle(process));
    }

    static bool LoaderDone(Process process)
    {
        try
        {
            bool kernel32 = false, user32 = false;
            foreach (ProcessModule m in process.Modules)
            {
                kernel32 |= string.Equals(m.ModuleName, "kernel32.dll", StringComparison.OrdinalIgnoreCase);
                user32 |= string.Equals(m.ModuleName, "user32.dll", StringComparison.OrdinalIgnoreCase);
                m.Dispose();
            }
            return kernel32 && user32;
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or NotSupportedException) { return false; }
    }

    static bool InputIdle(Process process)
    {
        if (!OperatingSystem.IsWindows()) return false;
        try { return process.WaitForInputIdle(0); }
        catch (InvalidOperationException) { return false; } // no message loop yet (or not a GUI process)
    }
}
