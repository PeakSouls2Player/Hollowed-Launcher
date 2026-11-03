using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.Versioning;

namespace DSCollection.Core.Launch;

/// <summary>
/// Makes sure the Steam client runs before a Collection start, so the player never has to (Michael, 2026-10-30: Steam only
/// proves ownership). The games call SteamAPI_Init, and me3 reads Steam's own record of its running client
/// (HKCU\Software\Valve\Steam\ActiveProcess pid); after a Steam crash or restart that record can name a dead pid, and me3
/// then says "Steam is required". When the record does not name a live steam.exe but one runs, the record is pointed at it
/// (<see cref="SteamRecord"/>: inside the Claude desktop app the record is a stale private copy). When none runs, this starts
/// <c>steam.exe -silent</c> (no window; it signs in, or comes up offline, as the player left it) through explorer.exe, so
/// Steam never runs inside our own process tree (or the Claude package with it), and waits until Steam has written a fresh
/// record. Whether Steam is online or offline does not matter: the in-game server block keeps FromSoftware's servers out of
/// reach (docs/research/offline-guard.md section 0).
/// </summary>
public sealed class SteamClient
{
    public const string SteamKey = @"Software\Valve\Steam";
    public const string ActiveProcessKey = @"Software\Valve\Steam\ActiveProcess";

    /// <summary>The pid in ActiveProcess (null: missing or unreadable). Test seam.</summary>
    public Func<int?> RecordedPid { get; init; } = ReadRecordedPid;
    /// <summary>Whether a process with this pid runs and is steam.exe. Test seam.</summary>
    public Func<int, bool> IsSteamPid { get; init; } = IsLiveSteam;
    /// <summary>steam.exe's path (null: not installed or unreadable). Test seam.</summary>
    public Func<string?> SteamExe { get; init; } = ReadSteamExe;
    /// <summary>Starts steam.exe with the arguments. Test seam.</summary>
    public Action<string, string> StartProcess { get; init; } = (exe, args) =>
    {
        using var _ = Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(exe) ?? "" });
    };

    /// <summary>Whether any steam.exe runs in this session (also one that has not signed in yet). Test seam.</summary>
    public Func<bool> AnySteamRunning { get; init; } = DirectStart.SteamClientRunning;
    /// <summary>The steam.exe pids of this Windows session. Test seam.</summary>
    public Func<IReadOnlyList<int>> LiveSteamPids { get; init; } = SteamRecord.LiveSteamPids;
    /// <summary>Writes a pid into Steam's record; false when it cannot. Test seam.</summary>
    public Func<int, bool> WritePid { get; init; } = SteamRecord.TryWritePid;

    /// <summary>
    /// The message for a Steam that runs but has not signed in (kept for callers that word it themselves; the start no longer
    /// refuses on it, see <see cref="OfflineNote"/>). Steam writes its ActiveProcess record only once an account is
    /// signed in (online or offline mode); observed 2026-10-30: with Steam at "Logged Off", DSR started directly showed a
    /// dialog and exited within 0.2 s, so a signed-out client cannot start the games.
    /// </summary>
    public const string SignedOut = "Steam is open but not signed in, and the games need a signed-in Steam to prove you own them. " +
        "Sign in to Steam once with \"Remember me\" ticked (online or offline mode both work), then travel again. " +
        "Nothing was started.";

    /// <summary>The launch-log line when steam.exe runs without a sign-in record (offline mode, or still signing in).</summary>
    public const string OfflineNote = "Steam is running without an online sign-in record (offline mode or still signing in); " +
        "starting anyway. If Steam asks whether to play offline, the player confirms it.";

    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(45);
    /// <summary>How long a steam.exe that is already open gets to sign in before the start is refused.</summary>
    public TimeSpan SignInWait { get; init; } = TimeSpan.FromSeconds(10);
    public TimeSpan Poll { get; init; } = TimeSpan.FromMilliseconds(250);

    /// <summary>Whether Steam's record names a live steam.exe now.</summary>
    public bool IsUp() => RecordedPid() is int pid && pid > 0 && IsSteamPid(pid);

    /// <summary>
    /// Null when Steam was already up; otherwise a line for the launch log once Steam is up. Throws
    /// <see cref="InvalidOperationException"/> when Steam is not installed or does not come up in <see cref="Timeout"/>.
    /// </summary>
    public async Task<string?> EnsureRunningAsync(CancellationToken ct = default)
    {
        if (IsUp()) return null;
        int? stale = RecordedPid();
        // A steam.exe runs but the record names another pid: point the record at it (a stale copy inside the Claude app).
        if (SteamRecord.PidToHeal(stale, LiveSteamPids()) is int live && WritePid(live) && IsUp())
            return $"Steam's record named pid {stale?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "(missing)"}, which is not a running steam.exe; pointed it at the running steam.exe {live}";
        var clock = Stopwatch.StartNew();
        if (AnySteamRunning())
        {
            // Open but its record names no live steam.exe. Starting it again would only hand the request to that window.
            // Steam in offline mode leaves pid 0 in the real HKCU record (observed 2026-11-03 on Michael's PC: steam.exe
            // 30444 running offline, ActiveProcess pid 0), and the games still start there once the player clicks through
            // Steam's "play offline" prompt (Michael). So a running steam.exe is enough: give a signing-in client a few
            // seconds to write its record, then go ahead either way.
            while (clock.Elapsed < SignInWait)
            {
                await Task.Delay(Poll, ct).ConfigureAwait(false);
                if (IsUp()) return $"Steam signed in after {clock.Elapsed.TotalSeconds:0.0} s";
            }
            return OfflineNote;
        }
        string exe = SteamExe() is { Length: > 0 } e && File.Exists(e)
            ? e
            : throw new InvalidOperationException("Steam is not installed (no steam.exe in HKCU\\Software\\Valve\\Steam). The games need the Steam app to prove you own them.");
        var (shell, args) = OutsideStart(exe);
        StartProcess(shell, args);
        clock.Restart();
        while (clock.Elapsed < Timeout)
        {
            await Task.Delay(Poll, ct).ConfigureAwait(false);
            if (IsUp())
                return $"Steam was not running{(stale is > 0 ? $" (its record named pid {stale}, which is gone)" : "")}; started it in the background ({clock.Elapsed.TotalSeconds:0.0} s)";
            // Inside the Claude app the fresh record lands in the real key, not our copy: heal the copy from the live client.
            if (SteamRecord.PidToHeal(RecordedPid(), LiveSteamPids()) is int up && WritePid(up) && IsUp())
                return $"Steam was not running; started it in the background and pointed its record at steam.exe {up} ({clock.Elapsed.TotalSeconds:0.0} s)";
        }
        if (AnySteamRunning()) return OfflineNote;
        throw new InvalidOperationException($"Steam did not come up within {Timeout.TotalSeconds:0} seconds after the launcher started it ({exe} -silent). " +
            "Open Steam once and sign in with \"Remember me\", then travel again.");
    }

    /// <summary>
    /// The process to start for <c>steam.exe -silent</c> outside our process tree: explorer.exe opening a one-line .cmd in
    /// %TEMP% (explorer cannot pass arguments itself). Started from explorer, Steam is not our child, and inside the Claude
    /// desktop app it does not run in the package context, whose registry writes the games outside it never see.
    /// </summary>
    public static (string Exe, string Args) OutsideStart(string steamExe)
    {
        string cmd = Path.Combine(Path.GetTempPath(), "dsc-start-steam.cmd");
        File.WriteAllText(cmd, $"@start \"\" \"{steamExe}\" -silent\r\n");
        string explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows) is { Length: > 0 } w ? w : @"C:\Windows", "explorer.exe");
        return (explorer, $"\"{cmd}\"");
    }

    static int? ReadRecordedPid()
    {
        if (!OperatingSystem.IsWindows()) return null;
        return ReadPidWindows();
    }

    [SupportedOSPlatform("windows")]
    static int? ReadPidWindows()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(ActiveProcessKey);
            return key?.GetValue("pid") is int pid ? pid : null;
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { return null; }
    }

    static string? ReadSteamExe()
    {
        if (!OperatingSystem.IsWindows()) return null;
        return ReadSteamExeWindows();
    }

    [SupportedOSPlatform("windows")]
    static string? ReadSteamExeWindows()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(SteamKey);
            if (key?.GetValue("SteamExe") is string exe && exe.Length > 0) return Path.GetFullPath(exe.Replace('/', '\\'));
            if (key?.GetValue("SteamPath") is string root && root.Length > 0) return Path.Combine(Path.GetFullPath(root.Replace('/', '\\')), "steam.exe");
            return null;
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { return null; }
    }

    static bool IsLiveSteam(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return !p.HasExited && string.Equals(p.ProcessName, "steam", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or Win32Exception) { return false; }
    }
}
