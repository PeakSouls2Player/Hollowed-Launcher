using System.Diagnostics;
using System.Runtime.Versioning;

namespace DSCollection.Core.Launch;

/// <summary>
/// Steam's record of its running client, HKCU\Software\Valve\Steam\ActiveProcess "pid". The games' SteamAPI_Init and me3 read
/// it and refuse ("Steam is required") when it names a dead pid. Inside the Claude desktop app (an MSIX package) HKCU is
/// virtualized: every process started from it, even one without package identity, reads and writes a private copy of this
/// key, which keeps the pid of whatever Steam last wrote there while the real key follows the live client (Michael's PC
/// 2026-11-03: copy pid 30444 dead, real pid 1832 live, the games said Steam was not running). Pointing the record at the
/// live steam.exe heals the copy; outside the package it writes the value Steam already wrote.
/// </summary>
public static class SteamRecord
{
    public const string ActiveProcessKey = @"Software\Valve\Steam\ActiveProcess";

    /// <summary>
    /// The pid to write: the live steam.exe when the record names none of them. Null when the record names a live steam.exe
    /// or no steam.exe runs (then there is nothing to point it at).
    /// </summary>
    public static int? PidToHeal(int? recorded, IReadOnlyCollection<int> liveSteam) =>
        liveSteam.Count == 0 || recorded is int r && liveSteam.Contains(r) ? null : liveSteam.Min();

    /// <summary>The steam.exe pids of this process's Windows session (another Windows user's Steam is not ours).</summary>
    public static IReadOnlyList<int> LiveSteamPids()
    {
        try
        {
            using var self = Process.GetCurrentProcess();
            int session = self.SessionId;
            var all = Process.GetProcessesByName("steam");
            try
            {
                var ids = new List<int>();
                foreach (var p in all)
                {
                    try { if (p.SessionId == session && !p.HasExited) ids.Add(p.Id); }
                    catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { if (SafeSession(p) == session) ids.Add(p.Id); }
                }
                return ids;
            }
            finally { foreach (var p in all) p.Dispose(); }
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or PlatformNotSupportedException) { return []; }
    }

    static int SafeSession(Process p)
    {
        try { return p.SessionId; } catch (InvalidOperationException) { return -1; }
    }

    /// <summary>
    /// Run right before every game, me3 or co-op launcher start: points a stale record at the running steam.exe so the game's
    /// SteamAPI_Init (and me3's require_steam check) find Steam. Returns a line for the log when it changed the record, else
    /// null. Does nothing under <see cref="LaunchGuard"/> (tests never touch the PC's registry).
    /// </summary>
    public static string? HealBeforeStart()
    {
        if (LaunchGuard.Active || !OperatingSystem.IsWindows()) return null;
        int? recorded = ReadPid();
        if (PidToHeal(recorded, LiveSteamPids()) is not int live) return null;
        return TryWritePid(live)
            ? $"Steam's record named pid {recorded?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "(missing)"}, not a running steam.exe; pointed it at steam.exe {live}"
            : $"Steam's record names pid {recorded?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "(missing)"}, not the running steam.exe {live}, and could not be fixed";
    }

    /// <summary>explorer.exe in the Windows folder.</summary>
    public static string Explorer =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows) is { Length: > 0 } w ? w : @"C:\Windows", "explorer.exe");

    /// <summary>
    /// A steam:// URL (e.g. steam://rungameid/374320) opened through explorer.exe. Opened from our own process, Windows runs
    /// a steam.exe in our process tree to hand the URL over; inside the Claude desktop app that steam.exe reads the stale
    /// record and can come up as a second client inside the package. Through explorer it runs outside.
    /// </summary>
    public static ProcessStartInfo UrlStartInfo(string url) => new(Explorer, $"\"{url}\"") { UseShellExecute = false };

    /// <summary>Opens a steam:// URL through explorer.exe (<see cref="UrlStartInfo"/>). Returns null: the game is Steam's child.</summary>
    public static Process? StartUrl(string url)
    {
        LaunchGuard.Check(url);
        using var _ = Process.Start(UrlStartInfo(url));
        return null;
    }

    static int? ReadPid() => OperatingSystem.IsWindows() ? ReadPidWindows() : null;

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

    /// <summary>Writes the pid into the record (DWORD). False when it cannot (not Windows, access denied).</summary>
    public static bool TryWritePid(int pid) => OperatingSystem.IsWindows() && WritePidWindows(pid);

    [SupportedOSPlatform("windows")]
    static bool WritePidWindows(int pid)
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(ActiveProcessKey);
            key.SetValue("pid", pid, Microsoft.Win32.RegistryValueKind.DWord);
            return true;
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { return false; }
    }
}
