using DSCollection.Core.Model;

namespace DSCollection.Core.Overlay;

/// <summary>
/// The launcher's steps of a cross-game trip, in the order <see cref="OverlayTravel"/> runs them.
/// The launcher implements them with its save sync and <c>GameBooter</c>; each throws on failure.
/// </summary>
public interface ITravelSteps
{
    /// <summary>The game is at its title screen and has saved: close it and wait until it exited.</summary>
    Task CloseGameAsync(Game game, CancellationToken ct);

    /// <summary>Read the game's save back into the shared character.</summary>
    Task SyncFromAsync(Game game, CancellationToken ct);

    /// <summary>Write the shared character into the target game's save and mark that slot last played.</summary>
    Task WriteToAsync(Game game, CancellationToken ct);

    /// <summary>Start the target game and boot it to the bonfire (<c>AutoBootSettings.WarpBonfire</c>).</summary>
    Task BootAsync(Game game, int bonfireId, CancellationToken ct);
}

public enum TravelOutcome
{
    Arrived,
    /// <summary>Nothing happened: the bonfire is not lit, or a trip is already running.</summary>
    Rejected,
    /// <summary>The game could not quit to its title; the player is still in the world.</summary>
    QuitFailed,
    /// <summary>The game did not reach its title in time; nothing was closed or written.</summary>
    TitleTimeout,
    /// <summary>A launcher step failed after the old game closed. The character is safe in the last save that was written.</summary>
    Failed,
}

public sealed record TravelResult(TravelOutcome Outcome, string Message);

/// <summary>
/// Runs a cross-game trip asked for from the in-game overlay:
/// quit to title (the game saves) → close → sync back → write the target save → boot at the bonfire.
/// Nothing is closed or written until the game confirms it is at the title, so a failed quit
/// leaves the player where they were. Same-game travel never reaches the launcher: the overlay
/// opens the game's own Travel menu.
/// </summary>
public sealed class OverlayTravel : IDisposable
{
    private readonly IOverlayLink _link;
    private readonly ITravelSteps _steps;
    private readonly Func<Game, int, bool> _isLit;
    private readonly object _gate = new();
    private TaskCompletionSource<OverlayEvent>? _quitAnswer;
    private Task<TravelResult>? _running;

    /// <param name="isLit">Whether the character has lit that bonfire; trips anywhere else are refused.</param>
    public OverlayTravel(IOverlayLink link, ITravelSteps steps, Func<Game, int, bool> isLit)
    {
        _link = link;
        _steps = steps;
        _isLit = isLit;
        _link.Received += OnReceived;
    }

    public TimeSpan TitleTimeout { get; init; } = TimeSpan.FromSeconds(60);

    public event Action<string>? Status;

    /// <summary>The trip started by the last overlay request, if any.</summary>
    public Task<TravelResult>? Running => _running;

    private void OnReceived(OverlayEvent message)
    {
        switch (message)
        {
            case OverlayEvent.TravelRequested request when _link.ConnectedGame is { } from:
                lock (_gate)
                {
                    if (_running is { IsCompleted: false })
                    {
                        _ = _link.SendAsync(OverlayProtocol.Toast("Already travelling"));
                        return;
                    }
                    _running = TravelAsync(from, request.Game, request.BonfireId);
                }
                break;
            case OverlayEvent.AtTitle or OverlayEvent.QuitFailed:
                _quitAnswer?.TrySetResult(message);
                break;
        }
    }

    /// <param name="allowSameGame">A trip to another bonfire of the game being played, by the same route (quit, read back,
    /// write, boot with the warp): for the launcher's Bonfires page over the game. Picks from the game's own overlay
    /// stay refused, since that game's own Travel menu warps without a reboot.</param>
    public async Task<TravelResult> TravelAsync(Game from, Game to, int bonfireId, CancellationToken ct = default, bool allowSameGame = false)
    {
        if (to == from && !allowSameGame)
            return await RejectAsync("Use the game's own Travel menu for this game", ct).ConfigureAwait(false);
        if (!_isLit(to, bonfireId))
            return await RejectAsync("That bonfire is not lit for this character", ct).ConfigureAwait(false);

        if (_link.CanQuitToTitle)
        {
            Report($"Travelling from {from} to {to}, bonfire {bonfireId}: quitting to the title screen");
            var answer = new TaskCompletionSource<OverlayEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
            _quitAnswer = answer;
            await _link.SendAsync(OverlayProtocol.Quitout(), ct).ConfigureAwait(false);
            var done = await Task.WhenAny(answer.Task, Task.Delay(TitleTimeout, ct)).ConfigureAwait(false);
            _quitAnswer = null;
            if (done != answer.Task)
            {
                await _link.SendAsync(OverlayProtocol.Toast("Travel stopped: the game did not reach the title screen"), ct).ConfigureAwait(false);
                return Result(TravelOutcome.TitleTimeout, "The game did not reach its title screen in time; nothing was changed.");
            }
            if (answer.Task.Result is OverlayEvent.QuitFailed)
            {
                await _link.SendAsync(OverlayProtocol.Toast("Travel stopped: this game build cannot quit from the overlay"), ct).ConfigureAwait(false);
                return Result(TravelOutcome.QuitFailed, "The game could not quit to its title; the player is still in the world.");
            }
        }
        // A game whose overlay has no quit call (DS2, DSR with game calls off: real run 2026-11-03, "calls" empty) never
        // answers a quitout, and the trip sat under the curtain for TitleTimeout before failing. It is closed in the world
        // instead: the close waits for its save to be quiet, then asks its window to close (Alt+F4), as GameCloser does.
        else Report($"Travelling from {from} to {to}, bonfire {bonfireId}: {from} cannot quit to its title from the overlay; closing it in the world once its save is quiet");

        var step = "closing the game";
        try
        {
            Report($"{from}{(_link.CanQuitToTitle ? " saved" : "")}; {step}");
            await _steps.CloseGameAsync(from, ct).ConfigureAwait(false);
            step = $"reading the {from} save";
            Report(step);
            await _steps.SyncFromAsync(from, ct).ConfigureAwait(false);
            step = $"writing the {to} save";
            Report(step);
            await _steps.WriteToAsync(to, ct).ConfigureAwait(false);
            step = $"starting {to}";
            Report(step);
            await _steps.BootAsync(to, bonfireId, ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return Result(TravelOutcome.Failed, $"Travel failed while {step}: {e.Message}");
        }
        return Result(TravelOutcome.Arrived, $"Arrived in {to} at bonfire {bonfireId}");
    }

    private async Task<TravelResult> RejectAsync(string why, CancellationToken ct)
    {
        await _link.SendAsync(OverlayProtocol.Toast(why), ct).ConfigureAwait(false);
        return Result(TravelOutcome.Rejected, why);
    }

    private TravelResult Result(TravelOutcome outcome, string message)
    {
        Report(message);
        return new TravelResult(outcome, message);
    }

    private void Report(string message) => Status?.Invoke(message);

    public void Dispose() => _link.Received -= OnReceived;
}
