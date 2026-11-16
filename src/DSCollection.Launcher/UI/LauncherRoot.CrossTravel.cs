using DSCollection.Core.Difficulty;
using DSCollection.Core.Model;
using DSCollection.Core.Overlay;
using DSCollection.Launcher.Model.Difficulty;
using DSCollection.Launcher.Model.Journey;
using DSCollection.Launcher.Model.Launch;
using DSCollection.Launcher.Model.Launch.Classic;
using DSCollection.Launcher.Model.MenuStyle;
using Godot;

namespace DSCollection.Launcher.UI;

/// <summary>
/// Travel to any lit bonfire of the three games from inside a game (Michael, 2026-11-04: "I'm in DS1, I want to teleport
/// to Majula: the game saves and exits, our load screen, DS2 boots, the player arrives in Majula").
/// - The game's overlay gets the lit bonfires of all three games (the <c>dest</c> lines), at connect and when a save changes.
/// - A <c>travel &lt;game&gt; &lt;id&gt;</c> from the game sets the boot's warp to that bonfire (<see cref="WithBonfireWarp"/>),
///   then runs the trip: quit to title or a quiet-save close, the curtain, read back, write, boot, reveal at the bonfire.
///   A bonfire the save has not lit, or one the boot cannot warp to, lands at the last bonfire and the game says why.
/// - A bonfire of the same game picked on the launcher's Bonfires page over it takes the same route (the launcher cannot
///   drive that game's own warp); the game's own Travel menu stays the way for same-game warps from inside it.
/// Collection play only: Classic plays the games' own characters.
/// </summary>
public partial class LauncherRoot
{
    static TierTable? _tierTable;
    static TierTable Tiers => _tierTable ??= LoadTiers();

    static TierTable LoadTiers()
    {
        try { return TierTable.Load(); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or FormatException)
        {
            GD.PushWarning($"Cross travel: the bonfire table could not be read ({ex.Message})");
            return TierTable.Load("", "");
        }
    }

    // Built on the main thread when the saves change, read by the pipe's thread when the game says hello.
    volatile IReadOnlyList<OverlayDestination> _destinations = [];

    void WireDestinations()
    {
        if (_overlay == null) return;
        _overlay.DestinationProvider = () => _destinations;
        UpdateDestinations();
        BuildMenuStyles();
        _roster.Changed += () => Callable.From(UpdateDestinations).CallDeferred();
    }

    int _destinationsRun;

    /// <summary>
    /// Works the destinations out again on a worker: it reads each game's save (JourneySource), 20-25 ms that sat in a
    /// start-up frame and in the frame after every save read. The roster's lit bonfires, the fallback, are taken here on
    /// the main thread; the newest run wins.
    /// </summary>
    void UpdateDestinations()
    {
        int run = ++_destinationsRun;
        if (_settings.PlayMode == PlayMode.Classic)
        {
            _destinations = [];
            if (_overlay?.ConnectedGame != null) _ = _overlay.SendStateAsync();
            return;
        }
        var fallback = new[] { Game.Ds3, Game.Ds2, Game.Dsr }.ToDictionary(g => g, g => _roster.Of(g)?.Character.BonfiresLit);
        var settings = _settings;
        string directory = _characters.Directory;
        _ = Task.Run(() => CrossGameDestinations.From(Tiers, game => LitForTravel(game, settings, directory, fallback.GetValueOrDefault(game))))
            .ContinueWith(t => Callable.From(() =>
            {
                if (run != _destinationsRun || !IsInstanceValid(this)) return;
                if (t.IsCompletedSuccessfully) _destinations = t.Result;
                else GD.PushWarning($"Cross travel: the destinations could not be worked out ({t.Exception?.GetBaseException().Message})");
                if (_overlay?.ConnectedGame != null) _ = _overlay.SendStateAsync();
            }).CallDeferred());
    }

    /// <summary>
    /// The bonfires lit in the slot a trip to <paramref name="game"/> boots: the shared slot of its sync record (Collection
    /// play), else the configured or first slot (JourneySource). Not the roster's character, which is the configured or
    /// first slot: on 2026-11-05 that was DS2 slot 1 (Michael's own, Far Fire lit) while the trip booted the shared
    /// slot 5, where the game itself shows "Light bonfire".
    /// </summary>
    /// <summary>
    /// The last bonfire of the character a trip to <paramref name="game"/> boots (the sync record's shared slot, as
    /// <see cref="LitForTravel"/>), else the roster's. Not the roster's first: on 2026-11-06 that was DSR slot 1 (Undead
    /// Burg) and the loading screen said "Undead Parish" while the game loaded MP in slot 6 at Firelink.
    /// </summary>
    int? SharedLastBonfire(Game game)
    {
        try { return JourneySource.Read(game, _settings, _characters.Directory)?.LastBonfire ?? _roster.Of(game)?.Character.LastBonfire; }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            GD.PushWarning($"Travel: {game}'s last bonfire could not be read ({ex.Message})");
            return null;
        }
    }

    IReadOnlyCollection<int>? LitForTravel(Game game) => LitForTravel(game, _settings, _characters.Directory, _roster.Of(game)?.Character.BonfiresLit);

    static IReadOnlyCollection<int>? LitForTravel(Game game, DSCollection.Launcher.Model.LauncherSettings settings, string directory, IReadOnlyCollection<int>? fromRoster)
    {
        try { return JourneySource.Read(game, settings, directory)?.BonfiresLit ?? fromRoster; }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            GD.PushWarning($"Cross travel: {game}'s lit bonfires could not be read ({ex.Message})");
            return null;
        }
    }

    void OnTravelRequested(OverlayEvent.TravelRequested travel)
    {
        GD.Print($"Overlay: travel to {travel.Game} bonfire {travel.BonfireId} asked");
        if (travel.Game == _overlay?.ConnectedGame)
        {
            _ = _overlay?.SendAsync(OverlayProtocol.Toast("Use the game's own Travel menu for this game"));
            return;
        }
        _warp = _warpLitFromSave = null;
        if (_settings.PlayMode != PlayMode.Classic)
        {
            var pick = CrossGameDestinations.Resolve(Tiers, travel.Game, travel.BonfireId, LitForTravel(travel.Game));
            if (pick.Bonfire is { } bonfire)
            {
                _warp = (travel.Game, bonfire);
                _warpLitFromSave = _warp;
                GD.Print($"Cross travel: {travel.Game} {bonfire.Name} ({bonfire.Area}), id {bonfire.Id}: the boot warps there");
            }
            else if (pick.Refused && pick.Fallback is { } why)
            {
                // Refused: no trip. The game the player is in neither saves nor quits; the overlay says why.
                GD.Print($"Cross travel refused: {why}");
                _ = _overlay?.SendAsync(OverlayProtocol.Toast(char.ToUpperInvariant(why[0]) + why[1..]));
                return;
            }
        }
        _ = TravelAsync(travel.Game, fromGame: true);
    }

    /// <summary>
    /// Tells the boot this is the shared character (Collection play) and where it sits on the load screen, so the game's
    /// own Travel menu shows the DS1 / DS2 / DS3 pages only for it (dscboot.ini [overlay] cross_mode / shared_slot).
    /// </summary>
    OverlaySettings WithCrossSession(Game game, OverlaySettings overlay) =>
        CrossGameDestinations.Session(overlay, _settings.PlayMode, game, SaveSyncRecord.Load(_characters.Directory, game)?.Slot,
            MenuStyleCache.DefaultRoot) with { BonfireArtDirectory = DSCollection.Launcher.Model.Hubs.BonfireArt.RootDirectory };

    /// <summary>
    /// The games' own menu looks for the travel pages, cut from the installs into the cache once and again after a game
    /// update (MenuStyleCache). Off the main thread; a game boots fine before it is done (dscboot then draws plain).
    /// </summary>
    void BuildMenuStyles()
    {
        var settings = _settings;
        Task.Run(() =>
        {
            var notes = new List<string>();
            MenuStyleCache.BuildAll(settings, MenuStyleCache.DefaultRoot, notes);
            MenuFontCache.BuildAll(settings, MenuStyleCache.DefaultRoot, notes);
            MenuSoundCache.BuildAll(settings, MenuStyleCache.DefaultRoot, notes);
            // DS2's travel grid shows another game's areas and bonfires with the Codex's own pictures.
            MenuPictureCache.BuildAll(DSCollection.Core.Wiki.WikiLibrary.Load(), DSCollection.Core.Difficulty.TierTable.Load(),
                MenuStyleCache.DefaultRoot, notes);
            foreach (var note in notes) GD.Print($"Menu style: {note}");
        });
    }

    /// <summary>A bonfire of the running game is picked (Bonfires page) and the trip route can reach it: its overlay is linked.</summary>
    bool SameGameWarpPossible(Game game) =>
        _warp is { } w && w.Game == game && _settings.PlayMode != PlayMode.Classic && _travel != null && _overlay?.ConnectedGame == game;
}
