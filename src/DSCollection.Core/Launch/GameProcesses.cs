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
    /// The games running now, from one look at the process list. Each Process.GetProcessesByName reads every process on
    /// the machine (5-15 ms with a few hundred running); asking about three games costs the same as asking about one.
    /// </summary>
    public static IReadOnlySet<Game> Running()
    {
        var running = new HashSet<Game>();
        foreach (var p in Process.GetProcesses())
        {
            using (p)
            {
                foreach (var game in Games)
                    if (string.Equals(p.ProcessName, ProcessName(game), StringComparison.OrdinalIgnoreCase)) running.Add(game);
            }
        }
        return running;
    }

    static readonly Game[] Games = [Game.Dsr, Game.Ds2, Game.Ds3];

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

    /// <summary>
    /// Closes every process of the game started at or after <paramref name="startedAfter"/> (the same 2 s slack), and any whose
    /// start time cannot be read (fail closed: it may be the one just started). For a start whose server block was not proven.
    /// </summary>
    public static int KillStartedSince(Game game, DateTime startedAfter)
    {
        int closed = 0;
        foreach (var p in Process.GetProcessesByName(ProcessName(game)))
        {
            using (p)
            {
                bool ours;
                try { ours = p.StartTime >= startedAfter.AddSeconds(-2); }
                catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { ours = true; }
                if (!ours) continue;
                try { p.Kill(); closed++; }
                catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            }
        }
        return closed;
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
