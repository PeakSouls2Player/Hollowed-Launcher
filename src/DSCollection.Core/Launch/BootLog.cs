namespace DSCollection.Core.Launch;

public enum BootOutcome
{
    /// <summary>The character is standing in the world.</summary>
    Ok,
    /// <summary>The player pressed a pad button or Esc, so the DLL stopped pressing.</summary>
    Takeover,
    /// <summary>A Windows dialog opened (for example a Seamless Co-op error), so the DLL stopped pressing.</summary>
    Dialog,
    /// <summary>The DLL could not find the game's state (likely a game version it does not know) and pressed nothing.</summary>
    NoState,
    Timeout,
    Unsupported,
    Disabled,
    /// <summary>No RESULT line from the DLL: it did not load, or the game closed first.</summary>
    NoResult,
    /// <summary>The FromSoftware server block could not be proven in place, so the game was closed (fail closed).</summary>
    ServerBlockFailed,
}

/// <param name="CrashCode">The Windows error status the game exited with when it crashed during the boot (0xC0000005 and
/// the like); null when it did not crash. A crashed boot never reached the world: the launcher treats it as a failed trip.</param>
/// <param name="StarterExited">The program that starts the game (me3) exited and the game never came up: it refused
/// (me3 exits 0 even then, e.g. "require_steam"). A failed trip; its own output says why.</param>
public sealed record BootResult(BootOutcome Outcome, string Detail, uint? CrashCode = null, bool StarterExited = false);

/// <summary>Reads dscboot.log, which every process the DLL was loaded into appends to.</summary>
public static class BootLog
{
    /// <summary>The last RESULT line written by process <paramref name="pid"/>, or null.</summary>
    public static BootResult? FindResult(string logText, int pid)
    {
        var marker = $" pid={pid} RESULT ";
        BootResult? found = null;
        foreach (var raw in logText.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            var at = line.IndexOf(marker, StringComparison.Ordinal);
            if (at < 0) continue;
            var rest = line[(at + marker.Length)..];
            var word = rest.Split(' ', ':')[0];
            found = new BootResult(Parse(word), rest);
        }
        return found;
    }

    /// <summary>
    /// The latest STAGE line written by process <paramref name="pid"/> (boot, menus, loading, world), or null. Stages only
    /// move forward, so the last one is where the boot is.
    /// </summary>
    public static string? FindStage(string logText, int pid)
    {
        var marker = $" pid={pid} STAGE ";
        string? found = null;
        foreach (var raw in logText.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            var at = line.IndexOf(marker, StringComparison.Ordinal);
            if (at >= 0) found = line[(at + marker.Length)..].Split(' ')[0];
        }
        return found;
    }

    /// <summary>
    /// When process <paramref name="pid"/> first wrote each STAGE (boot, menus, loading, world), from the DLL's own
    /// timestamps (local time, millisecond precision). For the boot timeline in boot-times.tsv.
    /// </summary>
    public static IReadOnlyDictionary<string, DateTime> StageTimes(string logText, int pid)
    {
        var marker = $" pid={pid} STAGE ";
        var times = new Dictionary<string, DateTime>();
        foreach (var raw in logText.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            var at = line.IndexOf(marker, StringComparison.Ordinal);
            if (at < 0) continue;
            var stage = line[(at + marker.Length)..].Split(' ')[0];
            if (!times.ContainsKey(stage) && LineTime(line) is { } t) times[stage] = t;
        }
        return times;
    }

    /// <summary>The "yyyy-MM-dd HH:mm:ss.fff" stamp at the start of a dscboot.log line.</summary>
    public static DateTime? LineTime(string line) =>
        line.Length >= 23 && DateTime.TryParseExact(line[..23], "yyyy-MM-dd HH:mm:ss.fff", System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AssumeLocal, out var t) ? t : null;

    private static BootOutcome Parse(string word) => word switch
    {
        "ok" => BootOutcome.Ok,
        "takeover" => BootOutcome.Takeover,
        "dialog" => BootOutcome.Dialog,
        "no-state" => BootOutcome.NoState,
        "timeout" => BootOutcome.Timeout,
        "unsupported" => BootOutcome.Unsupported,
        "disabled" => BootOutcome.Disabled,
        "blocked" => BootOutcome.ServerBlockFailed,
        _ => BootOutcome.NoResult,
    };
}
