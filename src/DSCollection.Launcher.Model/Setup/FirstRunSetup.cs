using System.Diagnostics;
using System.Text.Json;
using DSCollection.Core.Launch;
using DSCollection.Core.Model;
using DSCollection.Core.Saves;
using DSCollection.Launcher.Model.Health;
using DSCollection.Launcher.Model.Launch;
using DSCollection.Launcher.Model.Launch.Classic;

namespace DSCollection.Launcher.Model.Setup;

/// <summary>The wizard's pages, in order.</summary>
public enum SetupStep { Welcome, Games, Steam, Mods, PlayMode, Character, Ready }

/// <summary>Where one game was found (or not). <paramref name="Exe"/> is set only when the exe is really there.</summary>
public sealed record GameFound(Game Game, string Name, string? Folder, string? Exe, string Where, HealthStatus Status, string Detail, string? Fix = null)
{
    public bool Found => Exe != null;
}

/// <summary>Steam as the wizard sees it. Offline mode is fine: Steam only proves the games are owned.</summary>
public sealed record SteamFound(bool Installed, bool Running, bool RecordLive, int? StaleRecordPid, string? Exe, HealthStatus Status, string Detail, string? Fix = null);

/// <summary>A problem the wizard can fix by itself. <see cref="Apply"/> does it and says what it did.</summary>
public sealed record SetupRepair(string Id, SetupStep Step, string Title, string Detail, Func<string> Apply);

/// <summary>One full look at the PC: the games, Steam, the mods (the health check's lines) and what can be repaired.</summary>
public sealed record SetupReport(
    IReadOnlyList<GameFound> Games,
    SteamFound Steam,
    IReadOnlyList<HealthItem> Mods,
    IReadOnlyList<HealthItem> Saves,
    IReadOnlyList<SetupRepair> Repairs,
    IReadOnlyList<string> Libraries)
{
    public HealthStatus StatusOf(SetupStep step) => step switch
    {
        SetupStep.Games => Worst(Games.Select(g => g.Status)),
        SetupStep.Steam => Steam.Status,
        SetupStep.Mods => Worst(Mods.Select(m => m.Status)),
        _ => HealthStatus.Ok,
    };

    /// <summary>At least one game can be played: the wizard can finish. A missing game only greys it out on Home.</summary>
    public bool CanFinish => Games.Any(g => g.Found) && Steam.Installed;

    public HealthStatus Worst() => Worst([StatusOf(SetupStep.Games), StatusOf(SetupStep.Steam), StatusOf(SetupStep.Mods)]);

    static HealthStatus Worst(IEnumerable<HealthStatus> s) => s.DefaultIfEmpty(HealthStatus.Ok).Max();
}

/// <summary>What the wizard reads and touches. Every seam defaults to the real PC; tests replace them.</summary>
public sealed record SetupEnvironment
{
    public required LauncherSettings Settings { get; init; }
    /// <summary>The launcher folder (setup.json, character.json, the quarantine). Default <see cref="LauncherSettings.DefaultDirectory"/>.</summary>
    public string? DataDirectory { get; init; }
    /// <summary>launcher.json to save repairs into. Default: <c>&lt;data&gt;\launcher.json</c>.</summary>
    public string? SettingsPath { get; init; }
    public string? BootDll { get; init; }
    public SaveRoots? SaveRoots { get; init; }
    public Func<Game, bool>? IsRunning { get; init; }
    /// <summary>The Steam library folders to search. Default: <see cref="SteamLibraries.Find"/> from the settings' Steam folder and the registry.</summary>
    public Func<IReadOnlyList<string>>? Libraries { get; init; }
    /// <summary>The Steam client's seams (installed exe, running, record, heal). Default: a real <see cref="SteamClient"/>.</summary>
    public SteamClient? Steam { get; init; }
    /// <summary>The health check to reuse for the mods and saves. Default: <see cref="HealthCheck.Run"/>.</summary>
    public Func<HealthCheckOptions, HealthReport>? Health { get; init; }
    public Func<DateTime> UtcNow { get; init; } = () => DateTime.UtcNow;

    public string Data => DataDirectory ?? LauncherSettings.DefaultDirectory;
    public string SettingsFile => SettingsPath ?? Path.Combine(Data, "launcher.json");
}

/// <summary>
/// The first-run setup wizard's brain (UI: UI/Shell/SetupWizard.cs, CLI: <c>dsc setup</c>). It finds the three games in
/// every Steam library, checks that Steam is installed and running (offline mode is fine), reuses the pre-travel
/// <see cref="HealthCheck"/> for the mods pack, me3, dscboot.dll's server block and the saves, and lists the problems it
/// can fix by itself (<see cref="SetupRepair"/>): pinning a found game's folder, a setting that points at a file that is
/// gone, DS3's Cross Mode save set to Classic's file, a stale Steam record (<see cref="SteamRecord"/>), and a stray Mod
/// Engine loader in DS3's folder (moved to a quarantine folder, never deleted). It never starts Steam or a game itself;
/// the UI's "Start Steam" button goes through <see cref="SteamClient.EnsureRunningAsync"/>.
/// </summary>
public static class FirstRunSetup
{
    public const string StateFileName = "setup.json";
    /// <summary>Bump when the wizard gains a step every player should see once more.</summary>
    public const int Version = 1;

    // ------------------------------------------------------------------ when to show it

    sealed record State(int Version, DateTime CompletedUtc, string? Result);

    /// <summary>
    /// Whether the wizard opens by itself at start: never finished on this PC (no setup.json) and not an install that
    /// already has a character (a player from before the wizard keeps the launcher as it is; Settings can run it again).
    /// </summary>
    public static bool IsNeeded(string dataDirectory)
    {
        if (ReadState(dataDirectory) is { } s && s.Version >= 1) return false;
        bool hasCharacter = File.Exists(Path.Combine(dataDirectory, "character.json"));
        bool hasSettings = File.Exists(Path.Combine(dataDirectory, "launcher.json"));
        return !(hasCharacter && hasSettings);
    }

    /// <summary>Records that the wizard was finished (or skipped), so it does not open by itself again.</summary>
    public static void MarkDone(string dataDirectory, string result, DateTime? utc = null)
    {
        Directory.CreateDirectory(dataDirectory);
        string path = Path.Combine(dataDirectory, StateFileName);
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(new State(Version, utc ?? DateTime.UtcNow, result), new JsonSerializerOptions { WriteIndented = true }));
        File.Move(path + ".tmp", path, overwrite: true);
    }

    static State? ReadState(string dataDirectory)
    {
        string path = Path.Combine(dataDirectory, StateFileName);
        try { return File.Exists(path) ? JsonSerializer.Deserialize<State>(File.ReadAllText(path)) : null; }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { return null; }
    }

    // ------------------------------------------------------------------ the scan

    public static SetupReport Scan(SetupEnvironment env)
    {
        var s = env.Settings;
        var libraries = SafeLibraries(env);
        var running = env.IsRunning ?? IsRunning;
        var repairs = new List<SetupRepair>();

        // ---- games
        var games = new List<GameFound>();
        foreach (var info in GameInfo.All)
            games.Add(FindGame(env, info, libraries, running, repairs));

        // ---- Steam
        var steam = ReadSteam(env, repairs);

        // ---- mods and saves: the health check's own lines
        HealthReport health;
        var options = new HealthCheckOptions
        {
            Settings = s, BootDll = env.BootDll, DataDirectory = env.Data, SaveRoots = env.SaveRoots,
            IsRunning = running, Steam = () => SteamOnlineState.Probe(s.SteamRoot),
        };
        try { health = (env.Health ?? HealthCheck.Run)(options); }
        catch (Exception ex)
        {
            health = new([new("Mods", null, "Health check", HealthStatus.Fail, $"The check could not run: {ex.Message}", "Check again; if it keeps failing, send the launcher log.")], env.UtcNow());
        }
        var mods = health.Items.Where(i => i.Area is "Mods" or "Offline" && i.Title != "Steam offline mode").ToList();
        var saves = health.Items.Where(i => i.Area == "Saves").ToList();

        SettingsRepairs(env, games, repairs);
        StrayLoaderRepairs(env, games, running, repairs);

        return new SetupReport(games, steam, mods, saves, repairs, libraries);
    }

    /// <summary>Applies every repair (or only <paramref name="ids"/>), saving launcher.json once at the end. One line per repair.</summary>
    public static IReadOnlyList<string> Repair(SetupEnvironment env, SetupReport report, IEnumerable<string>? ids = null)
    {
        var want = ids?.ToHashSet(StringComparer.Ordinal);
        var lines = new List<string>();
        foreach (var r in report.Repairs.Where(r => want == null || want.Contains(r.Id)))
        {
            try { lines.Add(r.Apply()); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                lines.Add($"{r.Title}: could not be fixed ({ex.Message}).");
            }
        }
        if (lines.Count > 0) SaveSettings(env);
        return lines;
    }

    /// <summary>
    /// Uses a folder the player picked for <paramref name="game"/>: the install folder, its Game folder, or the exe itself.
    /// Returns null and sets InstallDir when the exe is there; otherwise why not.
    /// </summary>
    public static string? UseFolder(SetupEnvironment env, Game game, string picked)
    {
        var info = GameInfo.Of(game);
        if (string.IsNullOrWhiteSpace(picked)) return "No folder was picked.";
        string p = Path.TrimEndingDirectorySeparator(picked.Trim().Trim('"'));
        if (File.Exists(p)) p = Path.GetDirectoryName(p) ?? p;
        string exeRel = info.ExeRelative.Replace('\\', Path.DirectorySeparatorChar);
        string exeName = Path.GetFileName(exeRel);
        // Up to two levels: picked Game\ itself, or the install folder.
        foreach (var candidate in new[] { p, Path.GetDirectoryName(p) })
        {
            if (candidate is not { Length: > 0 }) continue;
            if (File.Exists(Path.Combine(candidate, exeRel)))
            {
                env.Settings.For(game).InstallDir = candidate;
                SaveSettings(env);
                return null;
            }
        }
        return $"{exeName} is not in {picked}. Pick the {info.Name} folder from your Steam library (steamapps\\common\\{info.SteamFolder}).";
    }

    // ------------------------------------------------------------------ games

    static GameFound FindGame(SetupEnvironment env, GameInfo info, IReadOnlyList<string> libraries, Func<Game, bool> running, List<SetupRepair> repairs)
    {
        var s = env.Settings;
        string exeRel = info.ExeRelative.Replace('\\', Path.DirectorySeparatorChar);
        string? configured = s.For(info.Game).InstallDir is { Length: > 0 } c ? c : null;
        string? fromSteam = SteamLibraries.FindGame(libraries, info.SteamFolder) is { } d && File.Exists(Path.Combine(d, exeRel)) ? d : null;

        if (configured != null && File.Exists(Path.Combine(configured, exeRel)))
            return Found(info, configured, "your chosen folder", running);

        if (configured != null)
        {
            // The chosen folder lost the game (moved library, uninstall): point it at the Steam copy, or forget it.
            string id = $"game-folder-{info.Short.ToLowerInvariant()}";
            if (fromSteam != null)
                repairs.Add(new(id, SetupStep.Games, $"{info.Short}: use the copy in your Steam library",
                    $"The folder in Settings ({configured}) no longer holds the game; {fromSteam} does.",
                    () => { s.For(info.Game).InstallDir = fromSteam; return $"{info.Short} now plays from {fromSteam}."; }));
            else
                repairs.Add(new(id, SetupStep.Games, $"{info.Short}: forget a folder that is gone",
                    $"The folder in Settings ({configured}) no longer holds the game.",
                    () => { s.For(info.Game).InstallDir = null; return $"{info.Short}'s old folder was forgotten; the launcher looks in Steam again."; }));
        }

        if (fromSteam != null)
        {
            var found = Found(info, fromSteam, LibraryOf(fromSteam), running);
            // Pin the folder, so a second library or a slow drive is not searched again on every start.
            if (configured == null)
                repairs.Add(new($"pin-{info.Short.ToLowerInvariant()}", SetupStep.Games, $"{info.Short}: remember where it is",
                    $"Found in {LibraryOf(fromSteam)}.", () => { s.For(info.Game).InstallDir = fromSteam; return $"{info.Short}: remembered {fromSteam}."; }));
            return found;
        }

        return new(info.Game, info.Name, null, null, "not found", HealthStatus.Fail,
            libraries.Count == 0
                ? "No Steam library was found on this PC."
                : $"Not in {Plural(libraries.Count, "Steam library", "Steam libraries")} ({string.Join(", ", libraries)}).",
            $"Install {info.Name} through Steam, or pick its folder if it lives somewhere else. You can play the other games without it.");
    }

    static GameFound Found(GameInfo info, string folder, string where, Func<Game, bool> running)
    {
        string exe = Path.Combine(folder, info.ExeRelative.Replace('\\', Path.DirectorySeparatorChar));
        string exeDir = Path.GetDirectoryName(exe)!;
        if (File.Exists(ModMount.MirrorPath(exeDir)) && !running(info.Game))
            return new(info.Game, info.Name, folder, exe, where, HealthStatus.Warn,
                "The mods from an earlier session are still in place.",
                "Restart the launcher: it puts the game folder back on start.");
        if (running(info.Game))
            return new(info.Game, info.Name, folder, exe, where, HealthStatus.Warn, $"{info.Short} is running now.", "Quit it before you travel.");
        return new(info.Game, info.Name, folder, exe, where, HealthStatus.Ok, folder);
    }

    static string LibraryOf(string gameFolder)
    {
        // <library>\steamapps\common\<game>
        string? lib = Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(gameFolder)));
        return lib is { Length: > 0 } ? $"Steam library {lib}" : "your Steam library";
    }

    static IReadOnlyList<string> SafeLibraries(SetupEnvironment env)
    {
        try
        {
            if (env.Libraries is { } f) return f();
            string root = env.Settings.SteamRoot;
            return SteamLibraries.Find(root, useRegistry: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    // ------------------------------------------------------------------ Steam

    static SteamFound ReadSteam(SetupEnvironment env, List<SetupRepair> repairs)
    {
        var client = env.Steam ?? new SteamClient();
        string? exe = Safe(() => client.SteamExe());
        bool installed = exe is { Length: > 0 } && File.Exists(exe)
            || Directory.Exists(env.Settings.SteamRoot) && File.Exists(Path.Combine(env.Settings.SteamRoot, "steam.exe"));
        bool running = Safe(() => client.AnySteamRunning());
        bool live = Safe(() => client.IsUp());
        int? recorded = Safe(() => client.RecordedPid());
        var pids = Safe(() => client.LiveSteamPids()) ?? [];
        int? heal = running && !live ? SteamRecord.PidToHeal(recorded, pids) : null;

        if (heal is int pid)
            repairs.Add(new("steam-record", SetupStep.Steam, "Steam: point the games at the running Steam",
                $"Windows still remembers an old Steam (pid {recorded?.ToString() ?? "none"}); the games would say Steam is not running.",
                () => client.WritePid(pid)
                    ? $"Steam's record now names the running steam.exe ({pid})."
                    : throw new InvalidOperationException("the record could not be written")));

        if (!installed)
            return new(false, running, live, null, exe, HealthStatus.Fail, "Steam is not installed.",
                "Install Steam and sign in once with \"Remember me\" ticked. The games need it to prove you own them.");
        if (!running)
            return new(true, false, false, recorded, exe, HealthStatus.Ok,
                "Steam is closed. The launcher starts it quietly in the background when you travel.",
                null);
        if (heal != null)
            return new(true, true, false, recorded, exe, HealthStatus.Warn, "Steam is running, but Windows still points the games at an older Steam.",
                "Repair fixes this for you.");
        return new(true, true, live, null, exe, HealthStatus.Ok,
            live ? "Steam is running." : "Steam is running in offline mode. That is fine: Steam only proves you own the games.");
    }

    // ------------------------------------------------------------------ settings and files

    static void SettingsRepairs(SetupEnvironment env, IReadOnlyList<GameFound> games, List<SetupRepair> repairs)
    {
        var s = env.Settings;
        bool cross = s.PlayMode == PlayMode.Collection;

        // A path setting that points at nothing: forget it so the launcher's own (bundled) default takes over.
        void Gone(string id, string title, string? path, bool isFile, Action clear)
        {
            if (path is not { Length: > 0 }) return;
            if (isFile ? File.Exists(path) : Directory.Exists(path)) return;
            repairs.Add(new(id, SetupStep.Mods, title, $"Settings point at {path}, which is not there any more.",
                () => { clear(); return $"{title}: forgot {path}; the launcher uses its own copy."; }));
        }
        Gone("boot-dll", "dscboot.dll setting", s.BootDll, true, () => s.BootDll = null);
        Gone("me3-exe", "Mod Engine 3 setting", s.Me3Exe, true, () => s.Me3Exe = null);
        Gone("ds2-pack", "DS2 pack setting", s.Ds2Pack, false, () => s.Ds2Pack = null);
        Gone("mod-root", "Mods folder setting", s.ModRoot, false, () => s.ModRoot = null);

        foreach (var info in GameInfo.All)
        {
            var g = s.For(info.Game);
            string key = info.Short.ToLowerInvariant();
            if (g.SavePath is { Length: > 0 } save && !File.Exists(save))
            {
                repairs.Add(new($"save-gone-{key}", SetupStep.Character, $"{info.Short}: forget a save that is gone",
                    $"The save picked in Settings ({save}) is not there any more.",
                    () => { g.SavePath = null; g.Slot = null; return $"{info.Short}: the launcher finds the save by itself again."; }));
                continue;
            }
            // Cross Mode plays BonfireCollection.sl2; DS30000.sl2 is the player's own Classic save and is refused.
            if (info.Game == Game.Ds3 && cross && g.SavePath is { Length: > 0 } ds3
                && string.Equals(Path.GetFileName(ds3), SaveLocations.GameFileName(Game.Ds3), StringComparison.OrdinalIgnoreCase))
            {
                string collection = Path.Combine(Path.GetDirectoryName(ds3) ?? "", s.Me3Options().Savefile);
                bool exists = File.Exists(collection);
                repairs.Add(new("ds3-cross-save", SetupStep.Character, "DS3: use the Collection save in Cross Mode",
                    $"DS3's save is set to {Path.GetFileName(ds3)}, your own Classic save, which Cross Mode refuses so your characters stay safe.",
                    () =>
                    {
                        g.SavePath = exists ? collection : null;
                        g.Slot = exists ? g.Slot : null;
                        return exists ? $"DS3 now plays {collection} in Cross Mode." : "DS3: the Classic save was unset; Cross Mode makes its own save on the first trip.";
                    }));
            }
        }
    }

    static void StrayLoaderRepairs(SetupEnvironment env, IReadOnlyList<GameFound> games, Func<Game, bool> running, List<SetupRepair> repairs)
    {
        // DS3 only: a Mod Engine 0.1 dinput8.dll crashes DS3 1.15.2 (me3 starts it). DS2's is the player's own business.
        var ds3 = games.FirstOrDefault(g => g.Game == Game.Ds3 && g.Found);
        if (ds3?.Exe is not { } exe || running(Game.Ds3)) return;
        string folder = Path.GetDirectoryName(exe)!;
        if (File.Exists(ModMount.MirrorPath(folder))) return;  // a mount: the launcher's recovery owns those files
        var stray = ModSources.StrayLoaderFiles.Select(f => Path.Combine(folder, f)).Where(File.Exists).ToList();
        if (stray.Count == 0) return;
        repairs.Add(new("ds3-stray-loader", SetupStep.Mods, "DS3: move an old Mod Engine loader aside",
            $"{string.Join(" and ", stray.Select(Path.GetFileName))} in DS3's Game folder would crash DS3; the Collection starts DS3 through me3.",
            () =>
            {
                string to = Path.Combine(env.Data, "setup", "quarantine", "ds3", env.UtcNow().ToString("yyyyMMdd-HHmmss"));
                Directory.CreateDirectory(to);
                foreach (var f in stray) File.Move(f, Path.Combine(to, Path.GetFileName(f)));
                return $"Moved {string.Join(", ", stray.Select(Path.GetFileName))} to {to} (nothing deleted).";
            }));
    }

    static void SaveSettings(SetupEnvironment env)
    {
        try { env.Settings.Save(env.SettingsFile); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    // ------------------------------------------------------------------ helpers

    static bool IsRunning(Game game)
    {
        try
        {
            var ps = Process.GetProcessesByName(GameProcesses.ProcessName(game));
            foreach (var p in ps) p.Dispose();
            return ps.Length > 0;
        }
        catch (InvalidOperationException) { return false; }
    }

    static T? Safe<T>(Func<T> f)
    {
        try { return f(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception or PlatformNotSupportedException) { return default; }
    }

    static string Plural(int n, string one, string many) => n == 1 ? $"1 {one}" : $"{n} {many}";

    /// <summary>The report as plain text (dsc setup).</summary>
    public static string Format(SetupReport r)
    {
        static string Mark(HealthStatus s) => s switch { HealthStatus.Ok => " ok ", HealthStatus.Warn => "warn", _ => "FAIL" };
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("GAMES");
        foreach (var g in r.Games)
        {
            sb.AppendLine($"  [{Mark(g.Status)}] {g.Name}: {(g.Found ? $"{g.Folder} ({g.Where})" : g.Detail)}");
            if (g.Status != HealthStatus.Ok && g.Fix != null) sb.AppendLine($"         fix: {g.Fix}");
        }
        sb.AppendLine("STEAM");
        sb.AppendLine($"  [{Mark(r.Steam.Status)}] {r.Steam.Detail}");
        if (r.Steam.Fix != null) sb.AppendLine($"         fix: {r.Steam.Fix}");
        sb.AppendLine("MODS");
        foreach (var m in r.Mods)
        {
            sb.AppendLine($"  [{Mark(m.Status)}] {m.Title}: {m.Detail}");
            if (m.Status != HealthStatus.Ok && m.Fix != null) sb.AppendLine($"         fix: {m.Fix}");
        }
        if (r.Repairs.Count > 0)
        {
            sb.AppendLine("CAN REPAIR");
            foreach (var x in r.Repairs) sb.AppendLine($"  [{x.Id}] {x.Title}: {x.Detail}");
        }
        sb.AppendLine(r.CanFinish ? "Ready to play." : "Not ready: " + (r.Steam.Installed ? "no game was found." : "Steam is not installed."));
        return sb.ToString();
    }
}
