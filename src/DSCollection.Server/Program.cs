using DSCollection.Core.Online;
using DSCollection.Server;

var builder = WebApplication.CreateBuilder(args);
// Settings are read from DI, not at build time, so tests can override them.
builder.Services.AddSingleton(sp =>
    sp.GetRequiredService<IConfiguration>().GetSection("Collection").Get<ServerSettings>() ?? new ServerSettings());
builder.Services.AddSingleton(sp => new Store(sp.GetRequiredService<ServerSettings>().DatabasePath));
builder.Services.AddSingleton(sp => new Ds3osAdmissions(sp.GetRequiredService<ServerSettings>().DatabasePath));
builder.Services.AddSingleton<LiveHub>();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<PlayerCounter>();
builder.Services.AddSingleton<PendingSignIns>();
builder.Services.AddSingleton<PvpHub>();
builder.Services.AddHostedService<PvpTicker>();
builder.Services.AddHttpClient<ISteamOpenIdVerifier, SteamOpenIdVerifier>();
builder.Services.ConfigureHttpJsonOptions(o =>
{
    o.SerializerOptions.DefaultIgnoreCondition = ServerJson.Options.DefaultIgnoreCondition;
});

var app = builder.Build();
app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(30) });

app.MapGet("/", () => "DSCollection server");

// ---- Sign-in -------------------------------------------------------------------------

static string CallbackUrl(ServerSettings settings, string state) =>
    $"{settings.PublicBaseUrl.TrimEnd('/')}/auth/steam/callback?state={state}";

app.MapPost("/auth/steam/start", (PendingSignIns pending, ServerSettings settings) =>
{
    var state = pending.Start();
    return new SignInStart(state, SteamOpenIdVerifier.BuildLoginUrl(CallbackUrl(settings, state), settings.PublicBaseUrl));
});

app.MapGet("/auth/steam/callback", async (HttpRequest request, string state, PendingSignIns pending,
    ISteamOpenIdVerifier verifier, Store store, ServerSettings settings, CancellationToken ct) =>
{
    if (!pending.IsPending(state))
        return Results.Content(Page("This sign-in link has expired. Start again from the launcher."), "text/html", statusCode: 400);

    var openId = request.Query.ToDictionary(q => q.Key, q => q.Value.ToString());
    var steamId = await verifier.VerifyAsync(openId, CallbackUrl(settings, state), ct);
    if (steamId is null)
        return Results.Content(Page("Steam could not confirm this sign-in. Try again from the launcher."), "text/html", statusCode: 400);

    var profile = store.GetOrCreateUser(steamId);
    pending.Complete(state, new SignInResult(store.IssueToken(steamId), profile));
    return Results.Content(Page($"Signed in as {System.Net.WebUtility.HtmlEncode(profile.DisplayName)}. You can close this tab and return to the launcher."), "text/html");
});

app.MapGet("/auth/steam/poll", (string state, PendingSignIns pending) =>
    pending.Poll(state) switch
    {
        (false, _) => Results.NotFound(),
        (true, null) => Results.Accepted(),
        (true, var result) => Results.Ok(result),
    });

// Local testing only: sign in as any SteamID64 without Steam.
app.MapPost("/auth/dev", (DevSignInRequest body, Store store, ServerSettings settings) =>
{
    if (!settings.DevSignIn)
        return Results.NotFound();
    if (body.SteamId.Length != 17 || !body.SteamId.All(char.IsAsciiDigit))
        return Results.BadRequest("SteamId must be a SteamID64.");
    var profile = store.GetOrCreateUser(body.SteamId);
    return Results.Ok(new SignInResult(store.IssueToken(body.SteamId), profile));
});

// ---- Live player count (anonymous, no sign-in) ----------------------------------------

static string Address(HttpContext http) => http.Connection.RemoteIpAddress?.ToString() ?? "";

app.MapGet("/players", (PlayerCounter counter) => counter.Snapshot());

// Each open launcher beats every 30 s; the reply is the count, so one call does both.
app.MapPost("/players/heartbeat", (HttpContext http, PlayerHeartbeat body, PlayerCounter counter) =>
    counter.Beat(body, Address(http)) ? Results.Ok(counter.Snapshot()) : Results.BadRequest());

app.MapPost("/players/leave", (PlayerLeave body, PlayerCounter counter) =>
{
    counter.Leave(body.InstallId);
    return Results.NoContent();
});

// ---- Signed-in API -------------------------------------------------------------------

var api = app.MapGroup("").AddEndpointFilter(async (context, next) =>
{
    var http = context.HttpContext;
    var token = http.Request.Headers.Authorization.ToString() is var header && header.StartsWith("Bearer ", StringComparison.Ordinal)
        ? header["Bearer ".Length..]
        : http.Request.Query["access_token"].ToString();
    var steamId = token.Length > 0 ? http.RequestServices.GetRequiredService<Store>().SteamIdForToken(token) : null;
    if (steamId is null)
        return Results.Unauthorized();
    http.Items[Caller.Key] = steamId;
    return await next(context);
});

api.MapGet("/me", (HttpContext http, Store store) => store.GetUser(Caller.Of(http)));

api.MapPut("/me/name", async (HttpContext http, SetDisplayNameRequest body, Store store, LiveHub hub, CancellationToken ct) =>
{
    var name = body.DisplayName.Trim();
    if (name.Length is < 2 or > 32 || name.Any(char.IsControl))
        return Results.BadRequest("Display name must be 2 to 32 characters.");
    store.SetDisplayName(Caller.Of(http), name);
    await hub.NotifyFriendsAsync(Caller.Of(http), ct);
    return Results.Ok(store.GetUser(Caller.Of(http)));
});

api.MapGet("/friends", (HttpContext http, Store store, LiveHub hub) =>
    store.GetFriends(Caller.Of(http))
        .Select(f => new Friend(f.Other, f.State, f.State == FriendState.Friends ? hub.PresenceOf(f.Other.SteamId) : null))
        .ToList());

api.MapPost("/friends/requests", async (HttpContext http, FriendRequestBody body, Store store, LiveHub hub, CancellationToken ct) =>
{
    var me = Caller.Of(http);
    var other = store.GetUserByFriendCode(body.FriendCode);
    if (other is null)
        return Results.NotFound("No Collection player has that friend code.");
    if (other.SteamId == me)
        return Results.BadRequest("That's your own friend code.");

    var state = store.RequestFriend(me, other.SteamId);
    await hub.NotifyRelationAsync(other.SteamId, me, ct);
    return Results.Ok(new Friend(other, state, state == FriendState.Friends ? hub.PresenceOf(other.SteamId) : null));
});

api.MapPost("/friends/{steamId}/accept", async (HttpContext http, string steamId, Store store, LiveHub hub, CancellationToken ct) =>
{
    var me = Caller.Of(http);
    if (!store.Accept(me, steamId))
        return Results.NotFound("No pending request from that player.");
    await hub.NotifyRelationAsync(steamId, me, ct);
    return Results.Ok(new Friend(store.GetUser(steamId)!, FriendState.Friends, hub.PresenceOf(steamId)));
});

api.MapDelete("/friends/{steamId}", async (HttpContext http, string steamId, Store store, LiveHub hub, CancellationToken ct) =>
{
    var me = Caller.Of(http);
    if (!store.Remove(me, steamId))
        return Results.NotFound();
    await hub.NotifyRelationAsync(steamId, me, ct);
    return Results.NoContent();
});

api.MapPut("/presence", async (HttpContext http, PresenceUpdate body, LiveHub hub, CancellationToken ct) =>
{
    await hub.SetPresenceAsync(Caller.Of(http), body, ct);
    return Results.NoContent();
});

api.MapPost("/invites", async (HttpContext http, InviteRequest body, Store store, LiveHub hub, CancellationToken ct) =>
{
    var me = Caller.Of(http);
    if (store.GetFriendState(me, body.ToSteamId) != FriendState.Friends)
        return Results.NotFound("You can only invite friends.");
    if (body.PartyCode.Length is 0 or > 16 || body.Game.Length is 0 or > 8)
        return Results.BadRequest();

    var invite = new Invite(store.GetUser(me)!, body.PartyCode, body.Game, DateTimeOffset.UtcNow);
    return await hub.SendAsync(body.ToSteamId, new LiveEvent(LiveEventKind.InviteReceived, Invite: invite), ct)
        ? Results.Accepted()
        : Results.Conflict("That friend isn't online.");
});

api.Map("/live", async (HttpContext http, LiveHub hub) =>
{
    if (!http.WebSockets.IsWebSocketRequest)
        return Results.BadRequest("WebSocket required.");
    using var socket = await http.WebSockets.AcceptWebSocketAsync();
    await hub.RunAsync(Caller.Of(http), socket, http.RequestAborted);
    return Results.Empty;
});

// PvP matchmaking and voice relay: one socket per player, see PvpHub.
api.Map("/pvp", async (HttpContext http, PvpHub hub) =>
{
    if (!http.WebSockets.IsWebSocketRequest)
        return Results.BadRequest("WebSocket required.");
    using var socket = await http.WebSockets.AcceptWebSocketAsync();
    await hub.RunAsync(Caller.Of(http), socket, http.RequestAborted);
    return Results.Empty;
});

Ds3osEndpoints.Map(app, api);

app.Run();

static string Page(string message) =>
    $"<!doctype html><meta charset=utf-8><title>DSCollection</title><body style=\"font-family:sans-serif;background:#111;color:#ddd;padding:3em\"><p>{message}</p>";

public sealed class ServerSettings
{
    /// <summary>Address players' browsers reach this server on; Steam sends them back here.</summary>
    public string PublicBaseUrl { get; set; } = "http://localhost:5080";
    public string DatabasePath { get; set; } = "dscollection.db";
    /// <summary>Enables POST /auth/dev. Never turn on for a public server.</summary>
    public bool DevSignIn { get; set; }
    /// <summary>Private ds3os game servers; see Ds3osEndpoints.</summary>
    public Ds3osSettings Ds3os { get; set; } = new();
    /// <summary>Seconds between a PvP lobby's start (or a Quick Match forming) and the match loading.</summary>
    public int PvpCountdownSeconds { get; set; } = 5;
}

public sealed record DevSignInRequest(string SteamId);

internal static class Caller
{
    public const string Key = "steamId";
    public static string Of(HttpContext http) => (string)http.Items[Key]!;
}

public partial class Program;
