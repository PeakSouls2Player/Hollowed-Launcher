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
