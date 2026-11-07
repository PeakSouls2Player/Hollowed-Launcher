using DSCollection.Core.Model;
using DSCollection.Launcher.Model;
using DSCollection.Launcher.Model.Journey;
using DSCollection.Launcher.UI.Journey;
using Godot;

namespace DSCollection.Launcher.UI;

/// <summary>
/// The welcome-back card: the save is kept as it was right before each trip (<see cref="RecapBaselineStep"/>) and
/// compared with the save the game left once it has exited. The card comes up when the player is back in the
/// launcher with no game running; trips from game to game collect until then and show together.
/// </summary>
public partial class LauncherRoot
{
    SessionRecaps _recaps = null!;
    SessionRecapCard _recapCard = null!;

    static readonly IReadOnlySet<JourneyEventKind> AchievementKind = new HashSet<JourneyEventKind> { JourneyEventKind.Achievement };

    /// <summary>Called from _Ready right after the journey's step, so the trip starts from the save as just written.</summary>
    void InstallRecapStep()
    {
        _recaps = new SessionRecaps();
        _launcher.AddStep(new RecapBaselineStep(_recaps, g => IsClassic(g) ? null : JourneySource.Read(g, _settings, _characters.Directory)));
    }

    /// <summary>Called from _Ready once the pages exist (the card sits over them, under the curtain).</summary>
    void AddRecapCard()
    {
        _recapCard = new SessionRecapCard { ReduceMotion = _ui.ReduceMotion };
        AddChild(_recapCard);
        _recapCard.Closed += () => _ = Task.Run(_recaps.MarkSeen);
        _recapCard.JourneyRequested += () => GoToPage("Journey");
        // Back from the game in the launcher's window (the embedded game closed after the read-back): the next read shows it.
        _roster.Changed += () => Callable.From(() => PerfProbe.Timed("diag ShowRecapIfBack", ShowRecapIfBack)).CallDeferred(); // DIAGNOSTIC

        // DSC_PREVIEW_RECAP=1 (one trip) or =2 (a trip chain) shows sample trips without touching recap.json (screenshots).
        if (DevHooks.Enabled && System.Environment.GetEnvironmentVariable("DSC_PREVIEW_RECAP") is { Length: > 0 } preview)
        {
            GetTree().CreateTimer(1.5).Timeout += () => _recapCard.Open(PreviewTrips(preview == "2"));
            return;
        }
        if (AutomatedRun) return;
        // The launcher was closed while a game ran (or the last one never saw the game exit): finish those trips now,
        // unless the game is still running (its own exit, through the overlay's relaunch, finishes it).
        GetTree().CreateTimer(2.0).Timeout += () => _ = CatchUpTripsAsync();
    }

    async Task CatchUpTripsAsync()
    {
        if (RunningGame() is null)
            foreach (var g in _recaps.Away()) await FinishTripAsync(g, show: false);
        ShowRecapIfBack();
    }

    /// <summary>After a game exited and its save was read back: the trip's recap, then the card if the player is back.</summary>
    void RecapAfterTrip(Game game) => _ = FinishTripAsync(game, show: true);

    async Task FinishTripAsync(Game game, bool show)
    {
        try
        {
            await Task.Run(() =>
            {
                if (IsClassic(game) || JourneySource.Read(game, _settings, _characters.Directory) is not { } c) return;
                // The journey sees the same read first, so the trip's achievements are on its timeline.
                _journey.Observe(c);
                _journey.Save();
                var earned = _journey.Timeline(game, AchievementKind)
                    .Select(e => (e.At, Title: _journey.AchievementList.All.FirstOrDefault(a => a.Id == e.Ref)?.Title))
                    .Where(e => e.Title != null).Select(e => (e.At, e.Title!));
                _recaps.Return(c, earned);
            });
        }
        catch (Exception ex) { GD.PushWarning($"recap: {ex.Message}"); }
        if (show) Callable.From(ShowRecapIfBack).CallDeferred();
    }

    /// <summary>Shows the unseen trips when nothing else holds the screen: no game running, no travel, no curtain or chooser.</summary>
    /// <summary>
    /// The launcher comes up over a running game: a card from an earlier trip, still up from before the game started, goes
    /// away unseen (it comes back once the session is over), so Esc and B reach Back to game (DS2 slot 2026-11-04: the
    /// card took the B press).
    /// </summary>
    void PutRecapAside()
    {
        if (!_recapCard.Visible) return;
        _recapCard.Visible = false;
        GD.Print("Recap: put aside while the launcher is over a game");
    }

    void ShowRecapIfBack()
    {
        // Not while a game is still running or adopted: "returned from" over a live game (the launcher up over it) is wrong,
        // and its Esc was taken by the card instead of going back to the game (embedded DS2 fake run 2026-11-03).
        if (!IsInstanceValid(this) || _recapCard.Visible || _launching || _inGame || GameSessionActive || _curtain.Visible || _chooser.Visible) return;
        // The unseen list first: it is in memory, while asking which game runs reads the whole process list (5-15 ms),
        // and after almost every save read there is no recap to show.
        var unseen = _recaps.Unseen();
        if (unseen.Count == 0) return;
        if (RunningGame() is not null) return;
        _recapCard.ReduceMotion = _ui.ReduceMotion;
        _recapCard.Open(unseen);
        _audio.Move();
    }

    static IReadOnlyList<SessionRecap> PreviewTrips(bool chain)
    {
        var now = DateTimeOffset.Now;
        var ds3 = new SessionRecap
        {
            Game = Game.Ds3, Name = "Ashen One", Left = now.AddMinutes(-74), Returned = now, PlaySeconds = 74 * 60 + 12,
            Souls = 48_210, LevelFrom = 31, LevelTo = 35, Deaths = 7,
            Bosses = ["Vordt of the Boreal Valley", "Curse-rotted Greatwood"], Bonfires = ["Road of Sacrifices", "Halfway Fortress"], BonfiresLit = 3,
            Achievements = ["Champion of Lothric's walls"],
        };
        if (!chain) return [ds3];
        var ds2 = new SessionRecap
        {
            Game = Game.Ds2, Name = "Ashen One", Left = now.AddMinutes(-140), Returned = now.AddMinutes(-76), PlaySeconds = 61 * 60,
            Souls = 22_900, LevelFrom = 29, LevelTo = 31, Deaths = 4, Bosses = ["The Last Giant"], Bonfires = ["Cardinal Tower"], BonfiresLit = 1,
        };
        return [ds2, ds3 with { Left = now.AddMinutes(-74) }];
    }
}
