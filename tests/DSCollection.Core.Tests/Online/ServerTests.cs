extern alias server;

using System.Net;
using DSCollection.Core.Online;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;
using ServerProgram = server::Program;
using SteamVerifier = server::DSCollection.Server.ISteamOpenIdVerifier;

namespace DSCollection.Core.Tests.Online;

/// <summary>Runs the real server in memory and drives it through the launcher client.</summary>
public sealed class ServerTests : IDisposable
{
    private const string Alice = "76561198000000001";
    private const string Bob = "76561198000000002";

    private readonly string _db = Path.Combine(Path.GetTempPath(), $"dsc-server-{Guid.NewGuid():N}.db");
    private readonly WebApplicationFactory<ServerProgram> _factory;

    public ServerTests()
    {
        _factory = new WebApplicationFactory<ServerProgram>().WithWebHostBuilder(b =>
        {
            b.UseSetting("Collection:DatabasePath", _db);
            b.UseSetting("Collection:DevSignIn", "true");
            b.UseSetting("Collection:PublicBaseUrl", "http://localhost");
            b.ConfigureServices(s => s.Replace(ServiceDescriptor.Singleton<SteamVerifier>(new FakeSteam(Bob))));
        });
    }

    public void Dispose() => _factory.Dispose();

    private CollectionServerClient NewClient() =>
        new(_factory.Server.BaseAddress, _factory.CreateClient(),
            async (uri, ct) => await _factory.Server.CreateWebSocketClient().ConnectAsync(uri, ct));

    private async Task<CollectionServerClient> SignedIn(string steamId)
    {
        var client = NewClient();
        await client.DevSignInAsync(steamId);
        return client;
    }

    [Fact]
    public async Task SignedOutCallsAreRefused()
    {
        using var client = NewClient();
        var e = await Assert.ThrowsAsync<CollectionServerException>(() => client.GetMeAsync());
        Assert.Equal(HttpStatusCode.Unauthorized, e.Status);
    }

    [Fact]
    public async Task SteamSignInFlow_PollsUntilCallbackCompletes()
    {
        using var client = NewClient();
        var start = await client.StartSteamSignInAsync();
        Assert.StartsWith("https://steamcommunity.com/openid/login?", start.BrowserUrl);

        var completing = client.CompleteSteamSignInAsync(start, TimeSpan.FromMilliseconds(20));
        await Task.Delay(100);
        Assert.False(completing.IsCompleted);

        // Steam redirects the browser back; the fake verifier accepts it as Bob.
        using var browser = _factory.CreateClient();
        var callback = await browser.GetAsync($"auth/steam/callback?state={start.State}&openid.mode=id_res");
        Assert.Equal(HttpStatusCode.OK, callback.StatusCode);

        var result = await completing;
        Assert.Equal(Bob, result.Profile.SteamId);
        Assert.Equal(Bob, (await client.GetMeAsync()).SteamId);
    }

    [Fact]
    public async Task FriendRequestAcceptAndRemove()
    {
        using var alice = await SignedIn(Alice);
        using var bob = await SignedIn(Bob);
        var bobCode = (await bob.GetMeAsync()).FriendCode;

        var sent = await alice.AddFriendAsync(bobCode.ToLowerInvariant());
        Assert.Equal(FriendState.Outgoing, sent.State);
        Assert.Equal(FriendState.Incoming, Assert.Single(await bob.GetFriendsAsync()).State);

        await bob.AcceptFriendAsync(Alice);
        Assert.Equal(FriendState.Friends, Assert.Single(await alice.GetFriendsAsync()).State);

        await alice.RemoveFriendAsync(Bob);
        Assert.Empty(await bob.GetFriendsAsync());
    }

    [Fact]
    public async Task MutualRequestsBecomeFriends()
    {
        using var alice = await SignedIn(Alice);
        using var bob = await SignedIn(Bob);
        await alice.AddFriendAsync((await bob.GetMeAsync()).FriendCode);
        var back = await bob.AddFriendAsync((await alice.GetMeAsync()).FriendCode);
        Assert.Equal(FriendState.Friends, back.State);
    }

    [Fact]
    public async Task BadFriendCodeAndOwnCodeAreRefused()
    {
        using var alice = await SignedIn(Alice);
        var missing = await Assert.ThrowsAsync<CollectionServerException>(() => alice.AddFriendAsync("ZZZZZZZZ"));
        Assert.Equal(HttpStatusCode.NotFound, missing.Status);
        var own = await Assert.ThrowsAsync<CollectionServerException>(async () =>
            await alice.AddFriendAsync((await alice.GetMeAsync()).FriendCode));
        Assert.Equal(HttpStatusCode.BadRequest, own.Status);
    }

    [Fact]
    public async Task DisplayNameIsValidated()
    {
        using var alice = await SignedIn(Alice);
        Assert.Equal("Solaire", (await alice.SetDisplayNameAsync("  Solaire ")).DisplayName);
        await Assert.ThrowsAsync<CollectionServerException>(() => alice.SetDisplayNameAsync("x"));
    }

    [Fact]
    public async Task LiveStream_ShowsPresenceAndDeliversInvites()
    {
        using var alice = await SignedIn(Alice);
        using var bob = await SignedIn(Bob);
        await alice.AddFriendAsync((await bob.GetMeAsync()).FriendCode);
        await bob.AcceptFriendAsync(Alice);

        // Offline friends can't be invited.
        var offline = await Assert.ThrowsAsync<CollectionServerException>(() => alice.InviteAsync(Bob, "ABC234", "Ds3"));
        Assert.Equal(HttpStatusCode.Conflict, offline.Status);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var bobEvents = Pump(bob, cts.Token);
        _ = Pump(alice, cts.Token);

        // Holding the live stream open is what makes each of them show as online.
        await WaitUntil(async () => (await bob.GetFriendsAsync()).Single().Presence is not null);
        await WaitUntil(async () => (await alice.GetFriendsAsync()).Single().Presence is not null);

        await alice.UpdatePresenceAsync(new PresenceUpdate("Ds3", "Firelink Shrine", "0.1.0", InParty: true));
        var seen = await NextMatching(bobEvents, e => e.Friend?.Presence?.Area == "Firelink Shrine", cts.Token);
        Assert.Equal(Alice, seen.Friend!.Profile.SteamId);
        Assert.Equal("Ds3", (await bob.GetFriendsAsync()).Single().Presence!.Game);

        await alice.InviteAsync(Bob, "ABC234", "Ds3");
        var invite = await NextMatching(bobEvents, e => e.Kind == LiveEventKind.InviteReceived, cts.Token);
        Assert.Equal("ABC234", invite.Invite!.PartyCode);
        Assert.Equal(Alice, invite.Invite.From.SteamId);

        // Closing Alice's launcher shows her offline to Bob.
        cts.Cancel();
    }

    [Fact]
    public async Task ClosingTheLauncherGoesOffline()
    {
        using var alice = await SignedIn(Alice);
        using var bob = await SignedIn(Bob);
        await alice.AddFriendAsync((await bob.GetMeAsync()).FriendCode);
        await bob.AcceptFriendAsync(Alice);

        using var aliceCts = new CancellationTokenSource();
        _ = Pump(alice, aliceCts.Token);
        await WaitUntil(async () => (await bob.GetFriendsAsync()).Single().Presence is not null);

        aliceCts.Cancel();
        await WaitUntil(async () => (await bob.GetFriendsAsync()).Single().Presence is null);
    }

    private static System.Threading.Channels.ChannelReader<LiveEvent> Pump(CollectionServerClient client, CancellationToken ct)
    {
        var channel = System.Threading.Channels.Channel.CreateUnbounded<LiveEvent>();
        _ = Task.Run(async () =>
        {
            try
            {
                await foreach (var e in client.ListenAsync(ct))
                    channel.Writer.TryWrite(e);
            }
            catch (OperationCanceledException) { }
            finally { channel.Writer.TryComplete(); }
        }, CancellationToken.None);
        return channel.Reader;
    }

    private static async Task<LiveEvent> NextMatching(System.Threading.Channels.ChannelReader<LiveEvent> events,
        Func<LiveEvent, bool> match, CancellationToken ct)
    {
        await foreach (var e in events.ReadAllAsync(ct))
            if (match(e))
                return e;
        throw new InvalidOperationException("Live stream ended.");
    }

    private static async Task WaitUntil(Func<Task<bool>> condition)
    {
        for (var i = 0; i < 100; i++)
        {
            if (await condition())
                return;
            await Task.Delay(50);
        }
        throw new TimeoutException();
    }

    private sealed class FakeSteam(string steamId) : SteamVerifier
    {
        public Task<string?> VerifyAsync(IReadOnlyDictionary<string, string> p, string expectedReturnTo, CancellationToken ct) =>
            Task.FromResult<string?>(p.GetValueOrDefault("openid.mode") == "id_res" ? steamId : null);
    }
}
