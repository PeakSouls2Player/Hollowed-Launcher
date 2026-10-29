using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Runtime.CompilerServices;
using System.Text.Json;

namespace DSCollection.Core.Online;

/// <summary>Thrown when the Collection server refuses a request; Message is safe to show the player.</summary>
public sealed class CollectionServerException(HttpStatusCode status, string message) : Exception(message)
{
    public HttpStatusCode Status { get; } = status;
}

/// <summary>
/// Launcher client for DSCollection.Server: Steam sign-in, profile, friends, presence, invites
/// and the live event stream. BCL only and UI-agnostic; callers marshal to their UI thread.
/// </summary>
public sealed partial class CollectionServerClient : IDisposable
{
    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly Func<Uri, CancellationToken, Task<WebSocket>> _connectWebSocket;
    private string? _token;

    /// <param name="baseAddress">Server root, e.g. https://play.example.com/.</param>
    /// <param name="http">Optional client to use; one is created when omitted.</param>
    /// <param name="connectWebSocket">Optional WebSocket connector (tests); defaults to ClientWebSocket.</param>
    public CollectionServerClient(Uri baseAddress, HttpClient? http = null,
        Func<Uri, CancellationToken, Task<WebSocket>>? connectWebSocket = null)
    {
        _ownsHttp = http is null;
        _http = http ?? new HttpClient();
        _http.BaseAddress ??= baseAddress;
        _connectWebSocket = connectWebSocket ?? ConnectClientWebSocketAsync;
    }

    /// <summary>The sign-in token. Store it (per Windows user) and set it again on the next start.</summary>
    public string? Token
    {
        get => _token;
        set
        {
            _token = value;
            _http.DefaultRequestHeaders.Authorization = value is null ? null : new AuthenticationHeaderValue("Bearer", value);
        }
    }

    public bool IsSignedIn => _token is not null;

    // ---- Sign-in ---------------------------------------------------------------------

    /// <summary>
    /// Starts Steam sign-in. Open <see cref="SignInStart.BrowserUrl"/> in the player's browser,
    /// then await <see cref="CompleteSteamSignInAsync"/>.
    /// </summary>
    public Task<SignInStart> StartSteamSignInAsync(CancellationToken ct = default) =>
        SendAsync<SignInStart>(HttpMethod.Post, "auth/steam/start", null, ct);

    /// <summary>Waits until the player finishes in the browser, then signs this client in.</summary>
    public async Task<SignInResult> CompleteSteamSignInAsync(SignInStart start, TimeSpan? pollInterval = null,
        CancellationToken ct = default)
    {
        var interval = pollInterval ?? TimeSpan.FromSeconds(2);
        while (true)
        {
            using var response = await _http.GetAsync($"auth/steam/poll?state={Uri.EscapeDataString(start.State)}", ct);
            if (response.StatusCode == HttpStatusCode.NotFound)
                throw new CollectionServerException(response.StatusCode, "Sign-in expired. Please try again.");
            if (response.StatusCode == HttpStatusCode.OK)
                return Adopt(await ReadAsync<SignInResult>(response, ct));
            await EnsureSuccessAsync(response, ct);
            await Task.Delay(interval, ct);
        }
    }

    /// <summary>Signs in as any SteamID64 on a server with DevSignIn enabled (local testing).</summary>
    public async Task<SignInResult> DevSignInAsync(string steamId, CancellationToken ct = default) =>
        Adopt(await SendAsync<SignInResult>(HttpMethod.Post, "auth/dev", new { steamId }, ct));

    public void SignOut() => Token = null;

    // ---- Profile and friends -----------------------------------------------------------

    public Task<Profile> GetMeAsync(CancellationToken ct = default) =>
        SendAsync<Profile>(HttpMethod.Get, "me", null, ct);

    public Task<Profile> SetDisplayNameAsync(string displayName, CancellationToken ct = default) =>
        SendAsync<Profile>(HttpMethod.Put, "me/name", new SetDisplayNameRequest(displayName), ct);

    /// <summary>Friends plus pending requests both ways. Presence is null for offline friends.</summary>
    public Task<List<Friend>> GetFriendsAsync(CancellationToken ct = default) =>
        SendAsync<List<Friend>>(HttpMethod.Get, "friends", null, ct);

    /// <summary>Adds by friend code. Accepts straight away if they had already asked you.</summary>
    public Task<Friend> AddFriendAsync(string friendCode, CancellationToken ct = default) =>
        SendAsync<Friend>(HttpMethod.Post, "friends/requests", new FriendRequestBody(friendCode), ct);

    public Task<Friend> AcceptFriendAsync(string steamId, CancellationToken ct = default) =>
        SendAsync<Friend>(HttpMethod.Post, $"friends/{Uri.EscapeDataString(steamId)}/accept", null, ct);

    /// <summary>Removes a friend, declines a request or cancels one you sent.</summary>
    public Task RemoveFriendAsync(string steamId, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Delete, $"friends/{Uri.EscapeDataString(steamId)}", null, ct);

    // ---- Presence and invites ----------------------------------------------------------

    /// <summary>Call on launcher start, game launch, area change and game exit. Game null = in the launcher.</summary>
    public Task UpdatePresenceAsync(PresenceUpdate presence, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Put, "presence", presence, ct);

    /// <summary>Invites an online friend to your party. Throws with status Conflict when they're offline.</summary>
    public Task InviteAsync(string friendSteamId, string partyCode, string game, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, "invites", new InviteRequest(friendSteamId, partyCode, game), ct);

    /// <summary>
    /// Live friend updates and invites for as long as the launcher runs. Holding this open is
    /// what shows you as online. Ends when the server closes or <paramref name="ct"/> is cancelled;
    /// call again to reconnect. <paramref name="onConnected"/> runs once the socket is open.
    /// </summary>
    public async IAsyncEnumerable<LiveEvent> ListenAsync([EnumeratorCancellation] CancellationToken ct = default,
        Action? onConnected = null)
    {
        var token = _token ?? throw new InvalidOperationException("Sign in first.");
        var uri = new UriBuilder(new Uri(_http.BaseAddress!, "live"))
        {
            Scheme = _http.BaseAddress!.Scheme == "https" ? "wss" : "ws",
            Query = "access_token=" + Uri.EscapeDataString(token),
        }.Uri;

        using var socket = await _connectWebSocket(uri, ct);
        onConnected?.Invoke();
        var buffer = new byte[16 * 1024];
        using var message = new MemoryStream();
        while (socket.State == WebSocketState.Open)
        {
            WebSocketReceiveResult result;
            try
            {
                result = await socket.ReceiveAsync(buffer, ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            if (result.MessageType == WebSocketMessageType.Close)
                break;

            message.Write(buffer, 0, result.Count);
            if (!result.EndOfMessage)
                continue;

            var evt = JsonSerializer.Deserialize<LiveEvent>(message.GetBuffer().AsSpan(0, (int)message.Length), ServerJson.Options);
            message.SetLength(0);
            if (evt is not null)
                yield return evt;
        }

        if (socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
        {
            try { await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None); }
            catch (WebSocketException) { }
        }
    }

    public void Dispose()
    {
        if (_ownsHttp)
            _http.Dispose();
    }

    // ---- Plumbing ----------------------------------------------------------------------

    private SignInResult Adopt(SignInResult result)
    {
        Token = result.Token;
        return result;
    }

    private async Task<T> SendAsync<T>(HttpMethod method, string path, object? body, CancellationToken ct)
    {
        using var response = await SendRawAsync(method, path, body, ct);
        return await ReadAsync<T>(response, ct);
    }

    private async Task SendAsync(HttpMethod method, string path, object? body, CancellationToken ct)
    {
        using var response = await SendRawAsync(method, path, body, ct);
    }

    private async Task<HttpResponseMessage> SendRawAsync(HttpMethod method, string path, object? body, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
            request.Content = JsonContent.Create(body, body.GetType(), options: ServerJson.Options);
        var response = await _http.SendAsync(request, ct);
        try
        {
            await EnsureSuccessAsync(response, ct);
            return response;
        }
        catch
        {
            response.Dispose();
            throw;
        }
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response, CancellationToken ct) =>
        await response.Content.ReadFromJsonAsync<T>(ServerJson.Options, ct)
        ?? throw new CollectionServerException(response.StatusCode, "The server sent an empty reply.");

    private static async Task EnsureSuccessAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.IsSuccessStatusCode)
            return;
        var text = (await response.Content.ReadAsStringAsync(ct)).Trim().Trim('"');
        throw new CollectionServerException(response.StatusCode, response.StatusCode switch
        {
            HttpStatusCode.Unauthorized => "You're signed out. Please sign in with Steam again.",
            _ when text.Length is > 0 and < 200 => text,
            _ => $"The server refused the request ({(int)response.StatusCode}).",
        });
    }

    private static async Task<WebSocket> ConnectClientWebSocketAsync(Uri uri, CancellationToken ct)
    {
        var socket = new ClientWebSocket();
        try
        {
            await socket.ConnectAsync(uri, ct);
            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }
}
