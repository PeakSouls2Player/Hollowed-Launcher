using System.Diagnostics;
using System.Text;
using DSCollection.Core.Model;

namespace DSCollection.Core.Launch;

/// <summary>What a Collection launch of DS3 through me3 (Mod Engine 3, garyttierney/me3) needs besides the packages.</summary>
public sealed record Me3Options
{
    /// <summary>me3 v0.13.0's CLI on Michael's PC (observed, docs/research/mod-mount-ds3.md 1).</summary>
    public const string DefaultMe3Exe = @"C:\Modding\BonfireCollection\tools\me3\v0.13.0\bin\me3.exe";

    /// <summary>Bonfire Collection's save. me3 redirects every .sl2 DS3 opens to this name in the same folder.</summary>
    public const string DefaultSavefile = "BonfireCollection.sl2";

    public string Me3Exe { get; init; } = DefaultMe3Exe;
    public string Savefile { get; init; } = DefaultSavefile;

    /// <summary>The DS3 exe me3 starts (--exe). Null: me3 finds it through the Steam library.</summary>
    public string? GameExe { get; init; }

    /// <summary>More package folders, loaded after the mod sources' packages (e.g. a per-session difficulty package).</summary>
    public IReadOnlyList<string> ExtraPackages { get; init; } = [];

    /// <summary>%APPDATA%\DarkSoulsIII (the folders of each Steam account). Null: the real one.</summary>
    public string? SaveRoot { get; init; }

    /// <summary>Whether Steam runs (me3's launcher calls SteamAPI_Init and stops without it). Null: the process check on Windows, true elsewhere.</summary>
    public Func<bool>? IsSteamRunning { get; init; }
}

/// <summary>
/// The DS3 Collection start through me3. me3 starts DarkSoulsIII.exe itself and serves the mod from its package folders,
/// so nothing is placed in the DS3 folder (docs/research/mod-mount-ds3.md). This writes the launcher's own profile,
/// &lt;launcher data&gt;\me3\collection-ds3.me3, before every start (packages from <see cref="ModSources"/>, in load order,
/// the later one winning a conflicting file; <c>savefile</c>, <c>start_online = false</c>, <c>disable_arxan = true</c>), and
/// starts <c>me3.exe launch --profile &lt;profile&gt; --game darksouls3 [--exe &lt;DS3 exe&gt;] --online=false</c>.
/// me3.exe lives as long as the game and exits 0 even when it failed (source), so the caller waits on DarkSoulsIII.exe
/// (GameBooter and the read-back already do), never on me3.exe.
/// </summary>
public sealed class Me3Launch
{
    public const string ProfileFileName = "collection-ds3.me3";

    readonly ModSources _sources;
    readonly string _dataDir;

    public Me3Launch(ModSources sources, Me3Options? options = null, string? dataDirectory = null)
    {
        _sources = sources;
        Options = options ?? new Me3Options();
        _dataDir = dataDirectory ?? sources.DataDirectory;
    }

    public Me3Options Options { get; }

    public string ProfilePath => Path.Combine(_dataDir, "me3", ProfileFileName);

    /// <summary>me3.exe's stdout and stderr of the last start (its own log is %LocalAppData%\garyttierney\me3\data\logs\collection-ds3\).</summary>
    public string LogPath => Path.Combine(_dataDir, "me3", "last-launch.log");

    // KnownFolders.RoamingAppData() is GetFolderPath(ApplicationData) for a normal process (the same Known Folder), and
    // the test run's own folder in a test host (round 6 isolation), so a test never reaches the real DS3 saves.
    public string SaveRoot => Options.SaveRoot
        ?? Path.Combine(DSCollection.Core.Saves.KnownFolders.RoamingAppData(), "DarkSoulsIII");

    /// <summary>The package folders the profile lists, in load order.</summary>
    public IReadOnlyList<string> Packages => [.. _sources.Roots.Ds3Packages, .. Options.ExtraPackages];

    /// <summary>
    /// Why the DS3 Collection start cannot run now, or null. Checks me3.exe, every package (me3 drops a missing one with
    /// only a warning), the save name, that the save exists (otherwise me3 silently makes it as a copy of DS30000.sl2,
    /// Classic's save), and that Steam runs (me3 fails without it, and still exits 0).
    /// </summary>
    public string? Problem()
    {
        if (string.IsNullOrWhiteSpace(Options.Me3Exe) || !File.Exists(Options.Me3Exe))
            return $"me3 (Mod Engine 3) is not at {Options.Me3Exe}. DS3's Collection mods start through it: reinstall the launcher to restore it.";
        if (_sources.Problem(Game.Ds3) is { } p) return p;
        foreach (var extra in Options.ExtraPackages)
            if (!Directory.Exists(extra)) return $"The DS3 me3 package {extra} does not exist.";
        if (SavefileNameProblem(Options.Savefile) is { } n) return n;
        if (SavefileProblem() is { } s) return s;
        if (Options.GameExe is { Length: > 0 } exe && !File.Exists(exe)) return $"DS3 is not at {exe}.";
        bool steam = Options.IsSteamRunning?.Invoke() ?? DefaultSteamRunning();
        if (!steam) return "Steam is not running. me3 needs Steam to start DS3: start Steam (in offline mode) first.";
        return null;
    }

    /// <summary>me3 refuses these characters in a savefile name (source); the launcher also keeps the .sl2 extension SaveLocator lists.</summary>
    public static string? SavefileNameProblem(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "The DS3 Collection save name is empty.";
        if (name.IndexOfAny(['\\', '/', ':', '*', '?', '"', '<', '>', '|']) >= 0 || name.Any(char.IsControl))
            return $"The DS3 Collection save name '{name}' has a character me3 refuses (\\ / : * ? \" < > | or a control character).";
        if (!name.EndsWith(".sl2", StringComparison.OrdinalIgnoreCase)) return $"The DS3 Collection save name '{name}' must end in .sl2.";
        if (string.Equals(name, "DS30000.sl2", StringComparison.OrdinalIgnoreCase)) return "The DS3 Collection save cannot be DS30000.sl2: that is Classic's save.";
        return null;
    }

    /// <summary>
    /// Null when some account folder under <see cref="SaveRoot"/> holds the save. me3 copies DS30000.sl2 (Classic's save)
    /// to make a missing one (mod-mount-ds3.md 4), so a missing save refuses the start. The launcher never creates it here.
    /// </summary>
    public string? SavefileProblem()
    {
        string root = SaveRoot;
        var folders = Directory.Exists(root) ? Directory.GetDirectories(root) : [];
        if (folders.Any(f => File.Exists(Path.Combine(f, Options.Savefile)))) return null;
        // Polish audit: it said "Put the Collection's save there first" without saying how; nothing in the launcher makes it.
        string where = folders.FirstOrDefault(f => File.Exists(Path.Combine(f, "DS30000.sl2"))) is { } account
            ? $"{Path.Combine(account, "DS30000.sl2")} to {Path.Combine(account, Options.Savefile)}"
            : $"your account folder's DS30000.sl2 (under {root}) to {Options.Savefile} beside it";
        return $"The DS3 Collection save {Options.Savefile} is not in any folder under {root}. me3 would make it silently as a copy of " +
            "DS30000.sl2 (Classic's save), so the launch is refused. Make it once yourself: quit DS3, then copy " + where +
            ". Classic's save stays as it is; the copy starts with Classic's characters, and DS3 Cross Mode plays only the copy.";
    }

    /// <summary>The account folders that have the game's own save but not the Collection's (me3 would copy DS30000.sl2 there if that account plays).</summary>
    public IReadOnlyList<string> FoldersWithoutSavefile()
    {
        string root = SaveRoot;
        if (!Directory.Exists(root)) return [];
        return [.. Directory.GetDirectories(root).Where(f => File.Exists(Path.Combine(f, "DS30000.sl2")) && !File.Exists(Path.Combine(f, Options.Savefile)))];
    }

    /// <summary>The profile (TOML, me3 profileVersion v1). Paths are TOML basic strings, so any path is written correctly.</summary>
    public string ProfileText()
    {
        var sb = new StringBuilder();
        sb.Append("profileVersion = \"v1\"\n");
        sb.Append("# Written by DSCollection before each Collection launch of DS3. Rewritten every launch; do not edit.\n");
        sb.Append("start_online = false\n");
        sb.Append("disable_arxan = true\n");
        sb.Append("savefile = ").Append(Toml(Options.Savefile)).Append('\n');
        sb.Append("\n[[supports]]\ngame = \"darksouls3\"\n");
        var ids = PackageIds();
        for (int i = 0; i < ids.Count; i++)
        {
            sb.Append("\n[[packages]]\n");
            sb.Append("id = ").Append(Toml(ids[i])).Append('\n');
            sb.Append("path = ").Append(Toml(LooksAbsolute(Packages[i]) ? Packages[i] : Path.GetFullPath(Packages[i]))).Append('\n');
            // Declared order is me3's order; load_after pins it (the later package wins a conflicting file).
            if (i > 0) sb.Append("load_after = [{ id = ").Append(Toml(ids[i - 1])).Append(", optional = true }]\n");
        }
        return sb.ToString();
    }

    /// <summary>Package ids: "p1-bonfire", "p2-ds3-build", ... (unique, lower-case letters, digits and '-').</summary>
    public IReadOnlyList<string> PackageIds()
    {
        var ids = new List<string>();
        for (int i = 0; i < Packages.Count; i++)
        {
            string name = Path.GetFileName(Path.TrimEndingDirectorySeparator(Packages[i].Replace('\\', Path.DirectorySeparatorChar)));
            var clean = new string(name.ToLowerInvariant().Select(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') ? c : '-').ToArray()).Trim('-');
            ids.Add($"p{i + 1}" + (clean.Length > 0 ? "-" + clean : ""));
        }
        return ids;
    }

    /// <summary>Writes <see cref="ProfilePath"/> (temp file and rename; only when it differs) and returns its path.</summary>
    public string WriteProfile()
    {
        string path = ProfilePath;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        byte[] bytes = new UTF8Encoding(false).GetBytes(ProfileText());
        if (File.Exists(path) && File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes)) return path;
        string tmp = path + ".tmp";
        File.WriteAllBytes(tmp, bytes);
        File.Move(tmp, path, overwrite: true);
        return path;
    }

    /// <summary>
    /// <c>me3.exe launch --profile &lt;profile&gt; --game darksouls3 [--exe &lt;exe&gt;] --online=false</c>, no window, output
    /// redirected (the caller must drain it: <see cref="Start"/> does). --online=false pins offline even if the profile were
    /// edited (the CLI overrides the profile, source).
    /// </summary>
    public ProcessStartInfo StartInfo()
    {
        var si = new ProcessStartInfo(Options.Me3Exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            StandardErrorEncoding = Encoding.UTF8,
            StandardOutputEncoding = Encoding.UTF8,
            WorkingDirectory = Path.GetDirectoryName(Options.Me3Exe) ?? "",
        };
        si.ArgumentList.Add("launch");
        si.ArgumentList.Add("--profile");
        si.ArgumentList.Add(ProfilePath);
        si.ArgumentList.Add("--game");
        si.ArgumentList.Add("darksouls3");
        if (Options.GameExe is { Length: > 0 } exe)
        {
            si.ArgumentList.Add("--exe");
            si.ArgumentList.Add(exe);
        }
        si.ArgumentList.Add("--online=false");
        return si;
    }

    public string Describe() => $"me3 launch --profile {ProfilePath} ({string.Join(" + ", Packages)}; save {Options.Savefile})";

    static readonly HashSet<Process> Running = [];

    /// <summary>
    /// Checks <see cref="Problem"/> (throws <see cref="InvalidOperationException"/> with it), writes the profile and starts
    /// me3. Its output is drained into <see cref="LogPath"/> until it exits (an undrained pipe could back up into the game's
    /// logging, mod-mount-ds3.md 2.4). Returns a separate handle on the me3.exe process, so the caller may dispose it (GameBooter
    /// does) without stopping the drain; null when me3 already exited.
    /// </summary>
    public Process? Start(Action<string>? line = null)
    {
        if (Problem() is { } p) throw new InvalidOperationException(p);
        LaunchGuard.Check(Options.Me3Exe);
        WriteProfile();
        Directory.CreateDirectory(Path.GetDirectoryName(LogPath)!);
        var log = new StreamWriter(LogPath, append: false, new UTF8Encoding(false)) { AutoFlush = true };
        log.WriteLine($"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {Options.Me3Exe} {string.Join(' ', StartInfo().ArgumentList.Select(a => a.Contains(' ') ? $"\"{a}\"" : a))}");
        // me3's require_steam reads Steam's record: a stale one (inside the Claude app) makes it refuse with Steam open.
        if (SteamRecord.HealBeforeStart() is { } healed)
        {
            log.WriteLine(healed);
            try { line?.Invoke(healed); } catch (Exception) { }
        }
        var process = new Process { StartInfo = StartInfo(), EnableRaisingEvents = true };
        var said = new List<string>();
        var drained = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Line(string? s)
        {
            if (s is null) return;
            // A log that cannot be written (disk full, 2026-11-05: an IOException here closed the launcher) loses lines only.
            lock (log) { try { log.WriteLine(s); } catch (Exception ex) when (ex is ObjectDisposedException or IOException) { } }
            lock (said) said.Add(s);
            try { line?.Invoke(s); } catch (Exception) { }
        }
        process.OutputDataReceived += (_, e) => Line(e.Data);
        process.ErrorDataReceived += (_, e) => Line(e.Data);
        process.Exited += (_, _) =>
        {
            try { process.WaitForExit(); } catch (Exception) { }
            int code = -1;
            try { code = process.ExitCode; } catch (Exception) { }
            lock (log) { try { log.WriteLine($"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] me3 exited ({code}; me3 exits 0 even when it failed)"); } catch (Exception ex) when (ex is ObjectDisposedException or IOException) { } try { log.Dispose(); } catch (IOException) { } }
            lock (Running) Running.Remove(process);
            process.Dispose();
            drained.TrySetResult();
        };
        try
        {
            if (!process.Start()) throw new InvalidOperationException($"{Options.Me3Exe} did not start.");
        }
        catch
        {
            lock (log) log.Dispose();
            process.Dispose();
            throw;
        }
        lock (Running) Running.Add(process);
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        try { return Process.GetProcessById(process.Id); }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException)
        {
            // me3 is already gone (a refusal such as "require_steam" takes milliseconds): with no handle the boot would wait
            // its 90 s for the game, so its ERROR lines end the start here instead.
            drained.Task.Wait(TimeSpan.FromSeconds(2));
            string? why;
            lock (said) why = Refusal(said);
            if (why != null) throw new InvalidOperationException(why);
            return null;
        }
    }

    /// <summary>
    /// Ends the me3.exe processes this program started (<see cref="Start"/>) that outlived their DS3: each one started
    /// before <paramref name="startedBefore"/> (when the caller saw DarkSoulsIII.exe exit) gets <paramref name="wait"/>
    /// (default 5 s) to exit by itself, then is ended (real run 2026-11-03: me3 stayed after its game crashed on exit). Does
    /// nothing while a DarkSoulsIII.exe runs: that game's me3 is not a leftover. One line per me3 it ended.
    /// </summary>
    public static IReadOnlyList<string> EndLeftovers(DateTime startedBefore, TimeSpan? wait = null)
    {
        var ended = new List<string>();
        Process[] mine;
        lock (Running) mine = [.. Running];
        foreach (var p in mine)
        {
            try
            {
                if (p.HasExited || p.StartTime >= startedBefore || GameRunning()) continue;
                if (p.WaitForExit(wait ?? TimeSpan.FromSeconds(5))) continue;
                int pid = p.Id;
                p.Kill(entireProcessTree: false);
                ended.Add($"me3.exe (pid {pid}) was still running {(wait ?? TimeSpan.FromSeconds(5)).TotalSeconds:0} s after DarkSoulsIII.exe exited: ended it");
            }
            // It exited (and the Exited handler disposed it) meanwhile.
            catch (Exception e) when (e is InvalidOperationException or ObjectDisposedException or System.ComponentModel.Win32Exception or NotSupportedException) { }
        }
        return ended;
    }

    static bool GameRunning()
    {
        var ps = Process.GetProcessesByName("DarkSoulsIII");
        foreach (var p in ps) p.Dispose();
        return ps.Length > 0;
    }

    /// <summary>
    /// Why me3 refused, from its output: its last ERROR lines (at most 2) without the terminal colours, e.g. "me3 refused to
    /// start DS3: ERROR run:require_steam: me3_launcher::steam: error=Steam is required to run this game". Null without one.
    /// </summary>
    public static string? Refusal(IEnumerable<string> output)
    {
        var errors = output
            .Select(l => System.Text.RegularExpressions.Regex.Replace(l, @"\x1B(\[[0-9;]*[A-Za-z]|\][^\x07]*\x07?)", "").Trim())
            .Where(l => l.StartsWith("ERROR", StringComparison.Ordinal))
            .TakeLast(2)
            .ToList();
        return errors.Count == 0 ? null : $"me3 refused to start DS3: {string.Join(" ", errors)}";
    }

    static bool DefaultSteamRunning()
    {
        if (!OperatingSystem.IsWindows()) return true;
        var ps = Process.GetProcessesByName("steam");
        foreach (var p in ps) p.Dispose();
        return ps.Length > 0;
    }

    /// <summary>Absolute here, or a Windows absolute path (C:\..., \\server\...) seen from another OS: written as given.</summary>
    static bool LooksAbsolute(string p) =>
        Path.IsPathFullyQualified(p) || (p.Length > 2 && char.IsAsciiLetter(p[0]) && p[1] == ':' && p[2] is '\\' or '/') || p.StartsWith(@"\\", StringComparison.Ordinal);

    /// <summary>A TOML basic string.</summary>
    static string Toml(string s)
    {
        var sb = new StringBuilder("\"");
        foreach (char c in s)
        {
            switch (c)
            {
                case '\\': sb.Append(@"\\"); break;
                case '"': sb.Append("\\\""); break;
                case '\n': sb.Append(@"\n"); break;
                case '\r': sb.Append(@"\r"); break;
                case '\t': sb.Append(@"\t"); break;
                default:
                    if (char.IsControl(c)) sb.Append($"\\u{(int)c:X4}");
                    else sb.Append(c);
                    break;
            }
        }
        return sb.Append('"').ToString();
    }
}
