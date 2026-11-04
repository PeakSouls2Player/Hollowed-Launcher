using System.Net.WebSockets;
using System.Runtime.CompilerServices;
using System.Text.Json;

namespace DSCollection.Core.Online;

public sealed partial class CollectionServerClient
{
    /// <summary>Opens the PvP socket (matchmaking, lobby updates and voice). One per player: a second replaces the first.</summary>
    public async Task<PvpSocket> ConnectPvpAsync(CancellationToken ct = default)
    {
        var token = _token ?? throw new InvalidOperationException("Sign in first.");
        var uri = new UriBuilder(new Uri(_http.BaseAddress!, "pvp"))
        {
            Scheme = _http.BaseAddress!.Scheme == "https" ? "wss" : "ws",
            Query = "access_token=" + Uri.EscapeDataString(token),
        }.Uri;
        return new PvpSocket(await _connectWebSocket(uri, ct));
    }
}

/// <summary>Something the server sent on the PvP socket: an event, or a voice packet from another player.</summary>
public sealed record PvpIncoming(PvpEvent? Event, string? VoiceFrom = null, byte[]? Voice = null);

/// <summary>
/// The launcher's end of the PvP socket. Sends may come from any thread (they are serialised); read with
/// <see cref="ReadAllAsync"/> from one loop. Dispose closes it.
/// </summary>
public sealed class PvpSocket(WebSocket socket) : IAsyncDisposable
{
    readonly SemaphoreSlim _send = new(1, 1);

    public bool IsOpen => socket.State == WebSocketState.Open;

    public Task SendAsync(PvpCommand command, CancellationToken ct = default) =>
        SendRawAsync(JsonSerializer.SerializeToUtf8Bytes(command, ServerJson.Options), WebSocketMessageType.Text, ct);

    /// <summary>One Opus packet to the lobby: <see cref="PvpVoice.Everyone"/> or <see cref="PvpVoice.Team"/>.</summary>
    public Task SendVoiceAsync(byte channel, ReadOnlySpan<byte> opus, CancellationToken ct = default) =>
        opus.Length is 0 or > PvpVoice.MaxPacket ? Task.CompletedTask
            : SendRawAsync(PvpVoice.Outgoing(channel, opus), WebSocketMessageType.Binary, ct);

    async Task SendRawAsync(byte[] bytes, WebSocketMessageType type, CancellationToken ct)
    {
        await _send.WaitAsync(ct);
        try
        {
            if (socket.State == WebSocketState.Open) await socket.SendAsync(bytes, type, endOfMessage: true, ct);
        }
        finally { _send.Release(); }
    }

    /// <summary>Everything the server sends until the socket closes or <paramref name="ct"/> is cancelled.</summary>
    public async IAsyncEnumerable<PvpIncoming> ReadAllAsync([EnumeratorCancellation] CancellationToken ct = default)
    {
        var buffer = new byte[16 * 1024];
        using var message = new MemoryStream();
        while (socket.State == WebSocketState.Open)
        {
            WebSocketReceiveResult result;
            try { result = await socket.ReceiveAsync(buffer, ct); }
            catch (Exception e) when (e is OperationCanceledException or WebSocketException) { break; }
            if (result.MessageType == WebSocketMessageType.Close) break;
            message.Write(buffer, 0, result.Count);
            if (!result.EndOfMessage) continue;

            var bytes = message.GetBuffer().AsSpan(0, (int)message.Length);
            PvpIncoming? item = null;
            if (result.MessageType == WebSocketMessageType.Binary)
            {
                if (PvpVoice.ReadRelayed(bytes) is var (from, opus)) item = new PvpIncoming(null, from, opus);
            }
            else if (JsonSerializer.Deserialize<PvpEvent>(bytes, ServerJson.Options) is { } evt) item = new PvpIncoming(evt);
            message.SetLength(0);
            if (item != null) yield return item;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
        {
            try { await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None); }
            catch (WebSocketException) { }
        }
        socket.Dispose();
        _send.Dispose();
    }
}
