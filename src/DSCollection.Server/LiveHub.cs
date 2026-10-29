using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text.Json;
using DSCollection.Core.Online;

namespace DSCollection.Server;

/// <summary>
/// Open launcher WebSockets and in-memory presence. A player counts as online while at least
/// one launcher holds a live connection; presence is cleared when the last one closes.
/// </summary>
public sealed class LiveHub(Store store, ILogger<LiveHub> log)
{
    private sealed class Connection(WebSocket socket)
    {
        public WebSocket Socket { get; } = socket;
        public SemaphoreSlim SendLock { get; } = new(1, 1);
    }

    private readonly ConcurrentDictionary<string, ConcurrentDictionary<Guid, Connection>> _connections = new();
    private readonly ConcurrentDictionary<string, Presence> _presence = new();

    public bool IsOnline(string steamId) => _connections.TryGetValue(steamId, out var c) && !c.IsEmpty;

    /// <summary>Presence for a friend list entry: null when offline.</summary>
    public Presence? PresenceOf(string steamId) =>
        IsOnline(steamId)
            ? _presence.GetValueOrDefault(steamId)
              ?? new Presence(null, null, "", false, DateTimeOffset.UtcNow)
            : null;

    public async Task SetPresenceAsync(string steamId, PresenceUpdate update, CancellationToken ct)
    {
        _presence[steamId] = new Presence(update.Game, update.Area, update.CollectionVersion, update.InParty, DateTimeOffset.UtcNow);
        await NotifyFriendsAsync(steamId, ct);
    }

    /// <summary>Runs until the socket closes. The launcher only listens; anything it sends is ignored.</summary>
    public async Task RunAsync(string steamId, WebSocket socket, CancellationToken ct)
    {
        var id = Guid.NewGuid();
        var mine = _connections.GetOrAdd(steamId, _ => new());
        var cameOnline = mine.IsEmpty;
        mine[id] = new Connection(socket);
        if (cameOnline)
            await NotifyFriendsAsync(steamId, ct);

        var buffer = new byte[1024];
        try
        {
            while (socket.State == WebSocketState.Open && !ct.IsCancellationRequested)
            {
                var result = await socket.ReceiveAsync(buffer, ct);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
                    break;
                }
            }
        }
        catch (Exception e) when (e is WebSocketException or OperationCanceledException)
        {
            // Launcher went away without a close handshake.
        }
        finally
        {
            mine.TryRemove(id, out _);
            if (mine.IsEmpty)
            {
                _presence.TryRemove(steamId, out _);
                await NotifyFriendsAsync(steamId, CancellationToken.None);
            }
        }
    }

    /// <summary>Tells every online friend of <paramref name="steamId"/> about their current state.</summary>
    public async Task NotifyFriendsAsync(string steamId, CancellationToken ct)
    {
        var profile = store.GetUser(steamId);
        if (profile is null)
            return;
        var update = new Friend(profile, FriendState.Friends, PresenceOf(steamId));
        foreach (var friendId in store.AcceptedFriendIds(steamId))
            await SendAsync(friendId, new LiveEvent(LiveEventKind.FriendUpdated, Friend: update), ct);
    }

    /// <summary>Tells <paramref name="toSteamId"/> how they now relate to <paramref name="aboutSteamId"/>.</summary>
    public async Task NotifyRelationAsync(string toSteamId, string aboutSteamId, CancellationToken ct)
    {
        var state = store.GetFriendState(toSteamId, aboutSteamId);
        var profile = store.GetUser(aboutSteamId);
        var evt = state is null || profile is null
            ? new LiveEvent(LiveEventKind.FriendRemoved, SteamId: aboutSteamId)
            : new LiveEvent(LiveEventKind.FriendUpdated,
                Friend: new Friend(profile, state.Value, state == FriendState.Friends ? PresenceOf(aboutSteamId) : null));
        await SendAsync(toSteamId, evt, ct);
    }

    /// <summary>Sends to every launcher the player has open. Returns false when they have none.</summary>
    public async Task<bool> SendAsync(string steamId, LiveEvent evt, CancellationToken ct)
    {
        if (!_connections.TryGetValue(steamId, out var connections) || connections.IsEmpty)
            return false;

        var bytes = JsonSerializer.SerializeToUtf8Bytes(evt, ServerJson.Options);
        var sent = false;
        foreach (var connection in connections.Values)
        {
            await connection.SendLock.WaitAsync(ct);
            try
            {
                if (connection.Socket.State != WebSocketState.Open)
                    continue;
                await connection.Socket.SendAsync(bytes, WebSocketMessageType.Text, endOfMessage: true, ct);
                sent = true;
            }
            catch (WebSocketException e)
            {
                log.LogDebug(e, "Dropped live event for {SteamId}", steamId);
            }
            finally
            {
                connection.SendLock.Release();
            }
        }
        return sent;
    }
}
