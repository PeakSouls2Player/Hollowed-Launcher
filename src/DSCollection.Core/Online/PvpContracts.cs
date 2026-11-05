using System.Text.Json.Serialization;

namespace DSCollection.Core.Online;

// PvP wire types shared by the launcher and DSCollection.Server (linked into the server: BCL only).
// One WebSocket per player at /pvp: text messages are JSON PvpCommand (launcher -> server) and PvpEvent
// (server -> launcher); binary messages are voice (see PvpVoice).

/// <summary>Team sizes of every match mode, by id; the launcher's MatchModes must agree (a test checks).</summary>
public static class PvpModeSizes
{
    public static readonly IReadOnlyDictionary<string, int[]> Teams = new Dictionary<string, int[]>
    {
        ["duel"] = [1, 1], ["2v2"] = [2, 2], ["3v3"] = [3, 3], ["4v4"] = [4, 4],
        ["2v2v2"] = [2, 2, 2], ["3v3v3"] = [3, 3, 3], ["2v2v2v2"] = [2, 2, 2, 2],
        ["ffa4"] = [1, 1, 1, 1], ["ffa5"] = [1, 1, 1, 1, 1], ["ffa6"] = [1, 1, 1, 1, 1, 1],
        ["ffa7"] = [1, 1, 1, 1, 1, 1, 1], ["ffa8"] = [1, 1, 1, 1, 1, 1, 1, 1],
        ["boss-duel"] = [1, 1], ["boss-2v2"] = [2, 2],
    };

    /// <summary>DS3 keeps at most six players in a world; bigger modes cannot start yet.</summary>
    public const int EngineLimit = 6;

    public static bool IsFreeForAll(string mode) => mode.StartsWith("ffa", StringComparison.Ordinal);

    /// <summary>Boss Mode: every seat brings a boss (BossId "ds3:iudex-gundyr"), all from the same game.</summary>
    public static bool IsBossMode(string mode) => mode.StartsWith("boss-", StringComparison.Ordinal);
    public static int Players(string mode) => Teams.TryGetValue(mode, out var t) ? t.Sum() : 0;
}

/// <summary>A custom lobby's rules (the launcher's LobbySettings on the wire). Enums travel as their names.</summary>
public sealed record PvpRules(
    string Mode = "duel", string Arena = "random", int RoundsToWin = 2, int Lives = 1, int RoundSeconds = 180, int Estus = 3,
    string Loadouts = "Any", int TierBracket = 0, bool FriendlyFire = false, bool Private = true, string Voice = "All");

/// <summary>A player's face: FaceParam parts and six colours as 0xRRGGBB (skin, hair, eye L, eye R, brow, beard).</summary>
public sealed record PvpFace(int Face, int Hair, int EyeL, int EyeR, int Brow, int Beard, int[] Colors, bool Female);

/// <summary>What the lobby stage draws for a player: DS3 rows of armour and weapons, and their face.</summary>
public sealed record PvpLook(int? Head, int? Chest, int? Hands, int? Legs, int? Right, int? Left, bool Female = false, PvpFace? Face = null);

/// <summary>What a player brings: PresetId and BossId null = their own character; BossId = a Boss Mode boss.</summary>
public sealed record PvpLoadout(string? PresetId, int Tier, int Level, PvpLook? Look, string? BossId = null);

/// <summary>One player in a lobby. Team -1 = waiting for a seat.</summary>
public sealed record PvpSeat(string SteamId, string Name, int Team, PvpLoadout Loadout, bool Ready, bool Host, int PingMs);

[JsonConverter(typeof(JsonStringEnumConverter<PvpPhase>))]
public enum PvpPhase { Gathering, Countdown, Started }

public sealed record PvpLobbyState(string Code, PvpRules Rules, IReadOnlyList<PvpSeat> Seats, PvpPhase Phase, int Countdown);

/// <summary>A match begins: everyone loads <see cref="Arena"/> and joins <see cref="HostSteamId"/>'s world.</summary>
public sealed record PvpMatchStart(string MatchId, PvpLobbyState Lobby, string Arena, string HostSteamId);

[JsonConverter(typeof(JsonStringEnumConverter<PvpCommandKind>))]
public enum PvpCommandKind { QuickMatch, CancelSearch, Create, Join, Leave, Rules, Loadout, Ready, Team, Start, Ping, Return }

/// <summary>
/// Launcher -> server. Only the fields its Kind needs are set. Return: the match is over (or was backed out of), the room
/// gathers again with the same seats, everyone but the host unready.
/// </summary>
public sealed record PvpCommand(
    PvpCommandKind Kind,
    string[]? Modes = null,
    PvpLoadout? Loadout = null,
    PvpRules? Rules = null,
    string? Code = null,
    bool? Ready = null,
    int? Team = null,
    long? Sent = null,
    /// <summary>Ping only: the client's last measured round trip, shown on its seat.</summary>
    int? PingMs = null);

[JsonConverter(typeof(JsonStringEnumConverter<PvpEventKind>))]
public enum PvpEventKind
{
    /// <summary>Your lobby changed (or you joined one); Lobby is set.</summary>
    Lobby,
    /// <summary>You left, or the lobby closed.</summary>
    Left,
    /// <summary>Quick Match progress; Found and Needed are set.</summary>
    Searching,
    /// <summary>A match starts; Match is set.</summary>
    MatchStart,
    /// <summary>A command was refused; Message says why.</summary>
    Error,
    /// <summary>Reply to Ping; Sent echoes the client's time, Online is the PvP player count.</summary>
    Pong,
}

/// <summary>Server -> launcher.</summary>
public sealed record PvpEvent(
    PvpEventKind Kind,
    PvpLobbyState? Lobby = null,
    PvpMatchStart? Match = null,
    int? Found = null,
    int? Needed = null,
    string? Message = null,
    long? Sent = null,
    int? Online = null);

/// <summary>
/// Voice on the PvP socket, as binary messages. Launcher -> server: [1 byte channel: 0 everyone, 1 team][Opus packet].
/// Server -> launcher: [1 byte sender id length][sender SteamId, ASCII][Opus packet]. The server relays and never keeps them.
/// </summary>
public static class PvpVoice
{
    public const byte Everyone = 0, Team = 1;
    /// <summary>Largest Opus packet relayed (a 20 ms frame at voice bitrates is ~60-120 bytes).</summary>
    public const int MaxPacket = 1000;

    public static byte[] Outgoing(byte channel, ReadOnlySpan<byte> opus)
    {
        var b = new byte[1 + opus.Length];
        b[0] = channel;
        opus.CopyTo(b.AsSpan(1));
        return b;
    }

    public static byte[] Relayed(string sender, ReadOnlySpan<byte> opus)
    {
        var id = System.Text.Encoding.ASCII.GetBytes(sender);
        var b = new byte[1 + id.Length + opus.Length];
        b[0] = (byte)id.Length;
        id.CopyTo(b, 1);
        opus.CopyTo(b.AsSpan(1 + id.Length));
        return b;
    }

    public static (string Sender, byte[] Opus)? ReadRelayed(ReadOnlySpan<byte> b)
    {
        if (b.Length < 2 || b[0] == 0 || b.Length < 1 + b[0]) return null;
        return (System.Text.Encoding.ASCII.GetString(b.Slice(1, b[0])), b[(1 + b[0])..].ToArray());
    }
}
