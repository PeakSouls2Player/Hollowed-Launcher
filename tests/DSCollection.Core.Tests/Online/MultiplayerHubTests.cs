extern alias server;

using DSCollection.Core.Model;
using DSCollection.Core.Online;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;
using ServerProgram = server::Program;

namespace DSCollection.Core.Tests.Online;

public sealed class MultiplayerHubTests : IDisposable
{
    private const string Alice = "76561198000000011";
    private const string Bob = "76561198000000012";

    private readonly string _db = Path.Combine(Path.GetTempPath(), $"dsc-hub-{Guid.NewGuid():N}.db");
    private readonly WebApplicationFactory<ServerProgram> _factory;
    private readonly string _modRoot = CollectionPasswordTests.TempDir();
    private readonly string _ds3Dir = CollectionPasswordTests.TempDir();

    public MultiplayerHubTests()
    {
        _factory = new WebApplicationFactory<ServerProgram>().WithWebHostBuilder(b =>
        {
            b.UseSetting("Collection:DatabasePath", _db);
            b.UseSetting("Collection:DevSignIn", "true");
        });
        File.WriteAllText(Path.Combine(_modRoot, "regulation.bin"), "collection");
        var mod = SeamlessCoopGame.Ds3;
        Directory.CreateDirectory(Path.Combine(_ds3Dir, mod.ModFolder));
        File.WriteAllText(Path.Combine(_ds3Dir, mod.LauncherExe), "");
        File.WriteAllText(Path.Combine(_ds3Dir, mod.ModFolder, mod.DllName), "");
        File.WriteAllText(Path.Combine(_ds3Dir, mod.ModFolder, mod.SettingsIni), "[PASSWORD]\ncooppassword = \n");
    }

    public void Dispose() => _factory.Dispose();

    private CollectionServerClient Client() =>
        new(_factory.Server.BaseAddress, _factory.CreateClient(),
            async (uri, ct) => await _factory.Server.CreateWebSocketClient().ConnectAsync(uri, ct));

    private MultiplayerHub Hub(string? token = null) =>
        new(new MultiplayerHubOptions
        {
            ServerUrl = _factory.Server.BaseAddress,
            CollectionVersion = "0.1.0",
            ModRoot = _modRoot,
            GameDirectories = new Dictionary<Game, string> { [Game.Ds3] = _ds3Dir },
            LoadToken = () => token,
            OpenBrowser = _ => { },
        }, Client());

    private async Task<string> TokenFor(string steamId)
    {
        using var c = Client();
        return (await c.DevSignInAsync(steamId)).Token;
    }

    [Fact]
    public void OnlineNeedsSeamlessCoopInstalled()
    {
        var hub = Hub();
        Assert.False(hub.SetOnline(Game.Ds2, true));
        Assert.False(hub.IsOnline(Game.Ds2));
        Assert.True(hub.SetOnline(Game.Ds3, true));
        Assert.Null(hub.InstallFor(Game.Dsr));
    }

    [Fact]
    public void CreateSession_UsesCollectionPasswordAndParty()
    {
        var hub = Hub();
        Assert.Null(hub.CreateSession(Game.Ds3));

        hub.SetOnline(Game.Ds3, true);
        var open = hub.CreateSession(Game.Ds3)!;
        Assert.StartsWith("DSCollection-010-", open.Password);

        Assert.False(hub.JoinParty("nope"));
        Assert.True(hub.JoinParty("abc-234"));
        Assert.Equal(open.Password + "-ABC234", hub.CreateSession(Game.Ds3)!.Password);

        hub.LeaveParty();
        Assert.Equal(open.Password, hub.CreateSession(Game.Ds3)!.Password);
    }

    [Fact]
    public async Task ModesPickSaveFileAndLaunch()
    {
        await using var hub = Hub();
        Assert.Null(await hub.PrepareLaunchAsync(Game.Ds3));
        Assert.Equal("DS30000.sl2", hub.SavePathFor(Game.Ds3, "DS30000.sl2"));

        Assert.True(hub.SetMode(Game.Ds3, OnlineMode.SeamlessCoop));
        Assert.Equal("DS30000.dscol", hub.SavePathFor(Game.Ds3, "DS30000.sl2"));
        Assert.NotNull(await hub.PrepareLaunchAsync(Game.Ds3));

        // No injector or supported exe configured, and never for DSR.
        Assert.False(hub.CanUse(Game.Ds3, OnlineMode.PrivateServer));
        Assert.False(hub.SetMode(Game.Dsr, OnlineMode.PrivateServer));
        Assert.Equal(OnlineMode.SeamlessCoop, hub.ModeFor(Game.Ds3));
    }

    [Fact]
    public void PrivateServerNeedsASupportedExe()
    {
        var injector = Path.Combine(CollectionPasswordTests.TempDir(), "Injector.dll");
        File.WriteAllText(injector, "");
        var exe = Path.Combine(_ds3Dir, "DarkSoulsIII.exe");
        File.WriteAllText(exe, "not the real game");
        var hub = new MultiplayerHub(new MultiplayerHubOptions
        {
            ServerUrl = _factory.Server.BaseAddress,
            CollectionVersion = "0.1.0",
            ModRoot = _modRoot,
            GameDirectories = new Dictionary<Game, string>(),
            GameExecutables = new Dictionary<Game, string> { [Game.Ds3] = exe },
            Ds3osInjectorPath = injector,
            OpenBrowser = _ => { },
        }, Client());
        Assert.False(hub.CanUse(Game.Ds3, OnlineMode.PrivateServer));
    }

    [Fact]
    public async Task StartWithBadTokenSignsOut()
    {
        await using var hub = Hub("not-a-token");
        await hub.StartAsync();
        Assert.Equal(SignInState.SignedOut, hub.SignInState);
        Assert.NotNull(hub.Error);
    }

    [Fact]
    public async Task FriendsPresenceAndInvitesFlowThroughTheHub()
    {
        await using var alice = Hub(await TokenFor(Alice));
        await using var bob = Hub(await TokenFor(Bob));
        await alice.StartAsync();
        await bob.StartAsync();
        Assert.Equal(SignInState.SignedIn, alice.SignInState);

        await alice.AddFriendAsync(bob.Me!.FriendCode);
        await WaitUntil(() => bob.Friends.SingleOrDefault()?.State == FriendState.Incoming);
        await bob.AcceptFriendAsync(bob.Friends.Single());
        await WaitUntil(() => alice.Friends.SingleOrDefault()?.State == FriendState.Friends);

        await WaitUntil(() => alice.Connected && bob.Connected);
        await alice.PublishPresenceAsync(Game.Ds3, "High Wall of Lothric");
        await WaitUntil(() => bob.Friends.Single().Presence?.Area == "High Wall of Lothric");

        await alice.InviteAsync(alice.Friends.Single(), Game.Ds3);
        Assert.NotNull(alice.PartyCode);
        await WaitUntil(() => bob.Invites.Count == 1);

        bob.AcceptInvite(bob.Invites.Single());
        Assert.Equal(alice.PartyCode, bob.PartyCode);
        Assert.True(bob.IsOnline(Game.Ds3));
        Assert.Empty(bob.Invites);
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        for (var i = 0; i < 200; i++)
        {
            if (condition())
                return;
            await Task.Delay(25);
        }
        throw new TimeoutException();
    }
}
