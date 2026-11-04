namespace DSCollection.Launcher.Model.Pvp;

public enum PvpStage { Idle, Searching, InLobby, Loading }

/// <summary>The steps between "match found" and standing in the arena; the loading screen shows them in order.</summary>
public enum MatchLoadStep { Mounting, Character, Starting, Joining, Entering, Done }

public static class MatchLoadSteps
{
    public static readonly MatchLoadStep[] Order = [MatchLoadStep.Mounting, MatchLoadStep.Character, MatchLoadStep.Starting, MatchLoadStep.Joining, MatchLoadStep.Entering];

    public static string Text(MatchLoadStep step) => step switch
    {
        MatchLoadStep.Mounting => "Raising the arena",
        MatchLoadStep.Character => "Preparing your loadout",
        MatchLoadStep.Starting => "Starting Dark Souls III",
        MatchLoadStep.Joining => "Joining the host's world",
        MatchLoadStep.Entering => "Entering the arena",
        _ => "Ready",
    };
}

/// <summary>A Quick Match search in progress.</summary>
public sealed record Search(Playlist Playlist, Loadout Loadout, DateTime Started, int Found, int Needed, string Region);

/// <summary>A match being loaded: the lobby it came from, the arena chosen for round one and the step reached.</summary>
public sealed record MatchLoad(Lobby Lobby, Arena? Arena, MatchLoadStep Step, string? Problem = null);

/// <summary>
/// PvP matchmaking as the launcher's PvP page sees it: Quick Match (random, by playlist) and custom lobbies (create, join by
/// code, rules, teams, ready-up, start). <see cref="Changed"/> may fire on any thread; the page marshals to its own.
/// The Collection server runs the real queue; <see cref="PreviewPvpService"/> plays the same flow offline with
/// stand-in players so the UI can be built and checked before a server is hosted.
/// </summary>
public interface IPvpService : IDisposable
{
    event Action? Changed;

    PvpStage Stage { get; }
    Search? Search { get; }
    Lobby? Lobby { get; }
    MatchLoad? Load { get; }

    /// <summary>False in the offline preview: the page says so.</summary>
    bool Online { get; }
    /// <summary>Players in queue / in matches right now, for the Quick Match cards.</summary>
    int PlayersOnline { get; }
    /// <summary>The server's last refusal or a connection problem, to show the player; null when all is well.</summary>
    string? Notice { get; }

    /// <summary>A voice packet (Opus) from another player in your lobby: their id and the packet. Muted players' never arrive.</summary>
    event Action<string, byte[]>? VoiceReceived;
    /// <summary>One Opus packet of your voice to your lobby: everyone, or only your team.</summary>
    void SendVoice(byte[] opus, bool teamOnly);

    void QuickMatch(Playlist playlist, Loadout loadout);
    void CancelSearch();
    void CreateLobby(LobbySettings settings, Loadout loadout);
    /// <summary>False when no lobby has that code.</summary>
    bool JoinLobby(string code, Loadout loadout);
    void LeaveLobby();

    void ChangeSettings(LobbySettings settings);
    void SetLoadout(Loadout loadout);
    void SetReady(bool ready);
    void SetTeam(int team);
    void SetMuted(string playerId, bool muted);
    /// <summary>Your character's look for everyone else's lobby stage (sent with your seat; a preset's comes from the preset).</summary>
    void SetLocalLook(PlayerLook? look);
    /// <summary>Host only: starts the countdown when <see cref="Pvp.Lobby.StartBlocker"/> is null.</summary>
    void Start();
    /// <summary>Back out of a match that is loading (the game is closed and the lobby kept).</summary>
    void CancelLoad();
}
