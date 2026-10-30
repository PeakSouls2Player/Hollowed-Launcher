using System.Diagnostics;

namespace DSCollection.Core.Launch;

public enum CloseOutcome
{
    /// <summary>The game was already gone.</summary>
    NotRunning,
    /// <summary>The game closed its window and exited on its own within the grace period.</summary>
    Exited,
    /// <summary>The save was quiet, the game kept running past the grace period and was ended.</summary>
    Ended,
    /// <summary>The game is still running: its save never went quiet, so it was not ended (nothing is risked).</summary>
    StillRunning,
}

public sealed record CloseResult(CloseOutcome Outcome, TimeSpan Took, string Detail);

/// <summary>
/// Closes a game that is standing at its title screen after a quit to title (the game saved on the way there), for the
/// trip to another game. A Souls game's own exit can take seconds (and DS3's sometimes hangs), and the player only waits
/// for the save, so: wait until the save file is quiet (unchanged and not open for writing), ask the window to close,
/// and end the process once the grace period is over. The process is never ended while the save may still be written.
/// </summary>
public static class GameCloser
{
    /// <summary>The save must stay unchanged this long to count as written.</summary>
    public static TimeSpan QuietFor { get; set; } = TimeSpan.FromMilliseconds(750);

    /// <summary>The longest wait for a quiet save. Past it the game is asked to close but never ended.</summary>
    public static TimeSpan SaveTimeout { get; set; } = TimeSpan.FromSeconds(15);

    /// <summary>How long the game gets to exit on its own after its window is asked to close.</summary>
    public static TimeSpan Grace { get; set; } = TimeSpan.FromSeconds(2);

    /// <param name="game">The game's process, at its title screen.</param>
    /// <param name="savePath">The save the game writes; null skips the wait for it, and then the game is never ended.</param>
    public static async Task<CloseResult> CloseAsync(Process game, string? savePath, CancellationToken ct = default)
    {
        var clock = Stopwatch.StartNew();
        if (HasExited(game)) return new(CloseOutcome.NotRunning, clock.Elapsed, "the game was not running");

        bool quiet = savePath != null && await SaveQuiet.WaitAsync(savePath, QuietFor, SaveTimeout, ct).ConfigureAwait(false);
        try { game.CloseMainWindow(); }
        catch (InvalidOperationException) { /* exited meanwhile */ }
        if (await WaitExitAsync(game, Grace, ct).ConfigureAwait(false))
            return new(CloseOutcome.Exited, clock.Elapsed, quiet ? "save written; the game exited" : "the game exited");
        if (!quiet)
            return new(CloseOutcome.StillRunning, clock.Elapsed,
                savePath == null ? "no save to watch, so the game is left to exit on its own" : $"{Path.GetFileName(savePath)} did not go quiet, so the game is left to exit on its own");

        try { game.Kill(); }
        catch (InvalidOperationException) { return new(CloseOutcome.Exited, clock.Elapsed, "save written; the game exited"); }
        catch (System.ComponentModel.Win32Exception e) { return new(CloseOutcome.StillRunning, clock.Elapsed, $"could not end the game: {e.Message}"); }
        await WaitExitAsync(game, TimeSpan.FromSeconds(10), ct).ConfigureAwait(false);
        return new(HasExited(game) ? CloseOutcome.Ended : CloseOutcome.StillRunning, clock.Elapsed, "save written; the game was ended at its title screen");
    }

    static async Task<bool> WaitExitAsync(Process p, TimeSpan timeout, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        try { await p.WaitForExitAsync(cts.Token).ConfigureAwait(false); return true; }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return HasExited(p); }
    }

    static bool HasExited(Process p)
    {
        try { return p.HasExited; }
        catch (InvalidOperationException) { return true; }
    }
}

/// <summary>Waits for a file to stop changing: same size and write time for a while, and openable without write sharing.</summary>
public static class SaveQuiet
{
    /// <returns>True once the file has been quiet for <paramref name="quietFor"/>; false at <paramref name="timeout"/> or when it does not exist.</returns>
    public static async Task<bool> WaitAsync(string path, TimeSpan quietFor, TimeSpan timeout, CancellationToken ct = default)
    {
        var clock = Stopwatch.StartNew();
        (long, DateTime)? last = null;
        var quietSince = TimeSpan.Zero;
        while (clock.Elapsed < timeout)
        {
            ct.ThrowIfCancellationRequested();
            var now = Probe(path);
            if (now is null) return false;
            if (now != last || !Unlocked(path))
            {
                last = now;
                quietSince = clock.Elapsed;
            }
            else if (clock.Elapsed - quietSince >= quietFor) return true;
            await Task.Delay(100, ct).ConfigureAwait(false);
        }
        return false;
    }

    static (long, DateTime)? Probe(string path)
    {
        try
        {
            var f = new FileInfo(path);
            return f.Exists ? (f.Length, f.LastWriteTimeUtc) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>No one has the file open for writing (FileShare.Read refuses a second opener that writes).</summary>
    static bool Unlocked(string path)
    {
        try
        {
            using var _ = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            return true;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }
}
