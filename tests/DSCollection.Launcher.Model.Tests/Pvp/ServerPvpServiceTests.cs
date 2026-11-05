extern alias server;

using DSCollection.Core.Online;
using DSCollection.Launcher.Model.Pvp;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using ServerProgram = server::Program;

namespace DSCollection.Launcher.Model.Tests.Pvp;

/// <summary>The launcher's live PvP service against a real Collection server in memory.</summary>
public sealed class ServerPvpServiceTests : IDisposable
{
    const string A = "76561198000000021", B = "76561198000000022";

    readonly string _db = Path.Combine(Path.GetTempPath(), $"dsc-pvp-svc-{Guid.NewGuid():N}.db");
    readonly WebApplicationFactory<ServerProgram> _factory;
    readonly List<ServerPvpService> _services = [];

    public ServerPvpServiceTests()
    {
        _factory = new WebApplicationFactory<ServerProgram>().WithWebHostBuilder(b =>
        {
            b.UseSetting("Collection:DatabasePath", _db);
            b.UseSetting("Collection:DevSignIn", "true");
            b.UseSetting("Collection:PvpCountdownSeconds", "1");
        });
    }

    public void Dispose()
    {
        foreach (var s in _services) s.Dispose();
        _factory.Dispose();
    }

    async Task<ServerPvpService> Player(string steamId, string name)
    {
        var client = new CollectionServerClient(_factory.Server.BaseAddress, _factory.CreateClient(),
            async (uri, ct) => await _factory.Server.CreateWebSocketClient().ConnectAsync(uri, ct));
        await client.DevSignInAsync(steamId);
        await client.SetDisplayNameAsync(name);
        var svc = new ServerPvpService(client.ConnectPvpAsync, steamId, name, 3, 80);
        _services.Add(svc);
        await Until(() => svc.Online);
        return svc;
    }

    static async Task Until(Func<bool> condition, int ms = 8000)
    {
        for (int waited = 0; waited < ms; waited += 25)
        {
            if (condition()) return;
            await Task.Delay(25);
        }
        Assert.Fail("Timed out.");
    }

    [Fact]
    public async Task Custom_lobby_runs_from_create_to_match_start()
    {
        var host = await Player(A, "Host");
        var guest = await Player(B, "Guest");
        var look = new PlayerLook(1, 2, 3, 4, 5, 6) { Face = DSCollection.Launcher.Model.Models.Appearance.Default };
        host.SetLocalLook(look);

        host.CreateLobby(new LobbySettings { ModeId = "duel", ArenaId = "ds3-high-wall", Lives = 3 }, Loadout.Own);
        await Until(() => host.Lobby != null);
        Assert.Equal(PvpStage.InLobby, host.Stage);
        Assert.True(host.Lobby!.IsHost);
        Assert.Equal(3, host.Lobby.Settings.Lives);

        Assert.True(guest.JoinLobby(host.Lobby.Code, new Loadout("knight")));
        await Until(() => host.Lobby?.Players.Count == 2 && guest.Lobby?.Players.Count == 2);
        // Each sees the other's look: the host's own face and gear, the guest's preset gear.
        Assert.Equal(look.Key, guest.Lobby!.Players.Single(p => p.Id == A).Look?.Key);
        Assert.Equal("knight", host.Lobby!.Players.Single(p => p.Id == B).Loadout.PresetId);
        Assert.Equal("Guest", host.Lobby.Players.Single(p => p.Id == B).Name);

        guest.SetReady(true);
        await Until(() => host.Lobby?.StartBlocker() is null);
        host.Start();
        await Until(() => host.Stage == PvpStage.Loading && guest.Stage == PvpStage.Loading);
        Assert.Equal("ds3-high-wall", guest.Match?.Arena);
        Assert.Equal(A, guest.Match?.HostSteamId);
        Assert.Equal(MatchLoadStep.Mounting, guest.Load?.Step);
    }

    [Fact]
    public async Task Quick_match_pairs_two_searchers()
    {
        var a = await Player(A, "Ann");
        var b = await Player(B, "Bea");
        var duels = MatchModes.Playlists.First(p => p.Id == "duels");
        a.QuickMatch(duels, Loadout.Own);
        Assert.Equal(PvpStage.Searching, a.Stage);
        b.QuickMatch(duels, new Loadout("brute"));
        await Until(() => a.Match != null && b.Match != null);
        Assert.Equal(a.Match!.MatchId, b.Match!.MatchId);
    }

    [Fact]
    public async Task Voice_arrives_and_lights_the_talker_until_muted()
    {
        var a = await Player(A, "Ann");
        var b = await Player(B, "Bea");
        var heard = new List<(string, byte[])>();
        b.VoiceReceived += (from, opus) => { lock (heard) heard.Add((from, opus)); };

        a.CreateLobby(new LobbySettings { ModeId = "duel" }, Loadout.Own);
        await Until(() => a.Lobby != null);
        b.JoinLobby(a.Lobby!.Code, Loadout.Own);
        await Until(() => b.Lobby?.Players.Count == 2 && a.Lobby?.Players.Count == 2);

        a.SendVoice([7, 7, 7], teamOnly: false);
        await Until(() => { lock (heard) return heard.Count == 1; });
        Assert.Equal(A, heard[0].Item1);
        Assert.True(b.Lobby!.Players.Single(p => p.Id == A).Talking);
        await Until(() => b.Lobby?.Players.Single(p => p.Id == A).Talking == false);

        b.SetMuted(A, true);
        Assert.True(b.Lobby!.Players.Single(p => p.Id == A).Muted);
        a.SendVoice([8], teamOnly: false);
        await Task.Delay(300);
        lock (heard) Assert.Single(heard);
    }

    [Fact]
    public async Task A_refused_join_shows_a_notice()
    {
        var a = await Player(A, "Ann");
        Assert.True(a.JoinLobby("ZZZZZZ", Loadout.Own));
        await Until(() => a.Notice != null);
        Assert.Contains("No lobby", a.Notice);
        Assert.False(a.JoinLobby("abc", Loadout.Own));
    }

    sealed class FakeLoader(MatchLoadStep reach, string? problem) : IMatchLoader
    {
        public MatchPlan? Plan;
        public async Task RunAsync(MatchPlan plan, IProgress<MatchLoadStep> progress, CancellationToken ct)
        {
            Plan = plan;
            foreach (var step in MatchLoadSteps.Order.TakeWhile(s => s <= reach)) { progress.Report(step); await Task.Yield(); }
            if (problem != null) throw new MatchLoadException(reach, problem);
        }
    }

    [Fact]
    public async Task A_started_match_runs_the_loader_and_shows_where_it_stopped()
    {
        var a = await Player(A, "Ann");
        var b = await Player(B, "Bea");
        var hostLoader = new FakeLoader(MatchLoadStep.Entering, null);
        var guestLoader = new FakeLoader(MatchLoadStep.Joining, "Joining isn't built yet.");
        a.Loader = hostLoader;
        b.Loader = guestLoader;

        a.CreateLobby(new LobbySettings { ModeId = "duel", ArenaId = "ds3-high-wall" }, Loadout.Own);
        await Until(() => a.Lobby != null);
        b.JoinLobby(a.Lobby!.Code, Loadout.Own);
        await Until(() => a.Lobby?.Players.Count == 2);
        b.SetReady(true);
        await Until(() => a.Lobby?.StartBlocker() is null);
        a.Start();

        await Until(() => a.Load?.Step == MatchLoadStep.Entering && b.Load?.Problem != null);
        Assert.Null(a.Load!.Problem);
        Assert.True(hostLoader.Plan!.IsHost);
        Assert.False(guestLoader.Plan!.IsHost);
        Assert.Equal(MatchLoadStep.Joining, b.Load!.Step);
        Assert.Equal("Joining isn't built yet.", b.Load.Problem);
    }

    [Fact]
    public async Task Backing_out_of_a_match_brings_both_players_back_to_the_lobby()
    {
        var host = await Player(A, "Host");
        var guest = await Player(B, "Guest");
        host.CreateLobby(new LobbySettings { ModeId = "duel", ArenaId = "ds3-high-wall" }, Loadout.Own);
        await Until(() => host.Lobby != null);
        guest.JoinLobby(host.Lobby!.Code, Loadout.Own);
        await Until(() => host.Lobby?.Players.Count == 2);
        guest.SetReady(true);
        await Until(() => host.Lobby?.StartBlocker() is null);
        host.Start();
        await Until(() => host.Stage == PvpStage.Loading && guest.Stage == PvpStage.Loading);

        guest.CancelLoad();
        await Until(() => host.Stage == PvpStage.InLobby && guest.Stage == PvpStage.InLobby);
        Assert.Null(host.Match);
        Assert.Equal(LobbyPhase.Gathering, host.Lobby!.Phase);
        Assert.False(host.Lobby.Players.Single(p => p.Id == B).Ready);
        Assert.Equal(2, guest.Lobby!.Players.Count);
    }
}
