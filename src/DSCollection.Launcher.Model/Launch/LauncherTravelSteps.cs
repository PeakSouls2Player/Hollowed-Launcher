using System.Diagnostics;
using DSCollection.Core.Launch;
using DSCollection.Core.Model;
using DSCollection.Core.Overlay;

namespace DSCollection.Launcher.Model.Launch;

/// <summary>
/// The launcher's side of a trip from a running game to another one (<see cref="OverlayTravel"/>): once the game has quit
/// to its title and saved, close it fast (<see cref="GameCloser"/>), read its save back into the one character, then run
/// the launcher's normal launch of the target game, whose own steps write its save and boot it.
/// </summary>
public sealed class LauncherTravelSteps(
    Func<Game, string?> savePathOf,
    IPostExitStep readBack,
    Func<Game, LaunchRequest> requestFor,
    Func<Game, CancellationToken, Task<bool>> launch) : ITravelSteps
{
    /// <summary>How long a game whose save never went quiet gets to exit on its own before the trip stops.</summary>
    public TimeSpan ExitTimeout { get; init; } = TimeSpan.FromSeconds(20);

    public event Action<string>? Status;

    public async Task CloseGameAsync(Game game, CancellationToken ct)
    {
        foreach (var p in Process.GetProcessesByName(GameProcesses.ProcessName(game)))
        {
            using (p)
            {
                var r = await GameCloser.CloseAsync(p, savePathOf(game), ct).ConfigureAwait(false);
                Status?.Invoke($"{GameInfo.Of(game).Short}: {r.Detail} ({r.Took.TotalMilliseconds:0} ms)");
                if (r.Outcome != CloseOutcome.StillRunning) continue;
                using var wait = CancellationTokenSource.CreateLinkedTokenSource(ct);
                wait.CancelAfter(ExitTimeout);
                try { await p.WaitForExitAsync(wait.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    throw new InvalidOperationException($"{GameInfo.Of(game).Name} is still running; quit it from its menu, then travel again");
                }
            }
        }
        // A process that was just ended can stay listed for a moment while others still hold it (me3, the launcher), and
        // the target's save write refuses while any process of this game is listed (real DS3 -> DS2 trip, 2026-11-03:
        // "Dark Souls III is running; quit it first" right after "the game was ended at its title screen").
        var listed = Stopwatch.StartNew();
        while (IsListed(game))
        {
            if (listed.Elapsed > ExitTimeout)
                throw new InvalidOperationException($"{GameInfo.Of(game).Name} is still running; quit it from its menu, then travel again");
            await Task.Delay(200, ct).ConfigureAwait(false);
        }
        if (listed.ElapsedMilliseconds >= 200) Status?.Invoke($"{GameInfo.Of(game).Short}: process gone after {listed.ElapsedMilliseconds} ms");
    }

    static bool IsListed(Game game)
    {
        var found = Process.GetProcessesByName(GameProcesses.ProcessName(game));
        foreach (var p in found) p.Dispose();
        return found.Length > 0;
    }

    public async Task SyncFromAsync(Game game, CancellationToken ct)
    {
        var r = await readBack.RunAsync(requestFor(game), ct).ConfigureAwait(false);
        Status?.Invoke($"{readBack.Name}: {r.Message}");
        if (!r.Ok) throw new InvalidOperationException(r.Message);
    }

    /// <summary>Nothing here: the target's launch writes its save in its own save-sync step, right before it starts.</summary>
    public Task WriteToAsync(Game game, CancellationToken ct) => Task.CompletedTask;

    /// <summary>The launcher's normal launch of <paramref name="game"/> (save write, then boot). Bonfire warps are not in the boot yet: the game continues at its last bonfire.</summary>
    public async Task BootAsync(Game game, int bonfireId, CancellationToken ct)
    {
        if (!await launch(game, ct).ConfigureAwait(false))
            throw new InvalidOperationException($"{GameInfo.Of(game).Name} did not start");
    }
}
