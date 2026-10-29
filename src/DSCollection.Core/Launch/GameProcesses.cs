using System.Diagnostics;
using DSCollection.Core.Model;

namespace DSCollection.Core.Launch;

public static class GameProcesses
{
    /// <summary>Process name (exe without ".exe") of each game.</summary>
    public static string ProcessName(Game game) => game switch
    {
        Game.Dsr => "DarkSoulsRemastered",
        Game.Ds2 => "DarkSoulsII",
        Game.Ds3 => "DarkSoulsIII",
        _ => throw new ArgumentOutOfRangeException(nameof(game), game, null),
    };

    /// <summary>
    /// Waits for the game's process to appear, whoever starts it: Steam, the exe itself, Yui's
    /// Seamless Co-op launcher or a mod launcher. Ignores processes already running before
    /// <paramref name="startedAfter"/> and any in <paramref name="ignore"/>.
    /// </summary>
    public static async Task<Process?> WaitForNewAsync(
        Game game, DateTime startedAfter, TimeSpan timeout, IReadOnlySet<int>? ignore = null, CancellationToken ct = default)
    {
        var deadline = DateTime.UtcNow + timeout;
        var name = ProcessName(game);
        while (DateTime.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();
            foreach (var p in Process.GetProcessesByName(name))
            {
                if (ignore?.Contains(p.Id) == true || !StartedAfter(p, startedAfter))
                {
                    p.Dispose();
                    continue;
                }
                return p;
            }
            await Task.Delay(100, ct).ConfigureAwait(false);
        }
        return null;
    }

    private static bool StartedAfter(Process p, DateTime startedAfter)
    {
        try
        {
            // Two seconds of slack for clock granularity between our timestamp and the OS's.
            return p.StartTime >= startedAfter.AddSeconds(-2);
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false; // exited already, or not ours to inspect
        }
    }
}
