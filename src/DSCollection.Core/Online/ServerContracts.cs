using System.Text.Json;
using System.Text.Json.Serialization;

namespace DSCollection.Core.Online;

// Wire types shared by the launcher client and DSCollection.Server. The server links this
// file directly, so it must stay BCL only and free of launcher types.

public sealed record SignInStart(string State, string BrowserUrl);

public sealed record SignInResult(string Token, Profile Profile);

/// <summary>A Collection player. SteamId is the identity; FriendCode is what people share to add each other.</summary>
public sealed record Profile(string SteamId, string DisplayName, string FriendCode);

public sealed record SetDisplayNameRequest(string DisplayName);

public sealed record FriendRequestBody(string FriendCode);

[JsonConverter(typeof(JsonStringEnumConverter<FriendState>))]
public enum FriendState { Friends, Incoming, Outgoing }

public sealed record Friend(Profile Profile, FriendState State, Presence? Presence);

/// <summary>What a player is doing right now. Game is null while they sit in the launcher.</summary>
public sealed record Presence(
    string? Game,
    string? Area,
    string CollectionVersion,
    bool InParty,
    DateTimeOffset UpdatedAt);

public sealed record PresenceUpdate(string? Game, string? Area, string CollectionVersion, bool InParty);

public sealed record InviteRequest(string ToSteamId, string PartyCode, string Game);

public sealed record Invite(Profile From, string PartyCode, string Game, DateTimeOffset SentAt);

/// <summary>One message on the live WebSocket. Exactly one payload field is set, matching Kind.</summary>
public sealed record LiveEvent(
    LiveEventKind Kind,
    Friend? Friend = null,
    Invite? Invite = null,
    string? SteamId = null);

[JsonConverter(typeof(JsonStringEnumConverter<LiveEventKind>))]
public enum LiveEventKind
{
    /// <summary>A friend's presence or friendship state changed; Friend is set.</summary>
    FriendUpdated,
    /// <summary>A friendship or request was removed; SteamId is set.</summary>
    FriendRemoved,
    /// <summary>Someone invited you to their party; Invite is set.</summary>
    InviteReceived,
}

public static class ServerJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };
}
