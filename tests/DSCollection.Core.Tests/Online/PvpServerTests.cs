extern alias server;

using DSCollection.Core.Online;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;
using ServerProgram = server::Program;

namespace DSCollection.Core.Tests.Online;

/// <summary>The server's PvP socket end to end: lobbies, Quick Match, match starts and the voice relay.</summary>
public sealed class PvpServerTests : IDisposable
{
    const string A = "76561198000000011", B = "76561198000000012", C = "76561198000000013";

    readonly string _db = Path.Combine(Path.GetTempPath(), $"dsc-pvp-{Guid.NewGuid():N}.db");
    readonly WebApplicationFactory<ServerProgram> _factory;
    readonly List<IAsyncDisposable> _open = [];

    public PvpServerTests()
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
        foreach (var s in _open) s.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(2));
        _factory.Dispose();
    }

    sealed class Peer(PvpSocket socket, CancellationToken ct)
    {
        readonly IAsyncEnumerator<PvpIncoming> _reader = socket.ReadAllAsync(ct).GetAsyncEnumerator(ct);
        public PvpSocket Socket => socket;

        Task<bool>? _pending;

        public Task Send(PvpCommand c) => socket.SendAsync(c, ct);

        /// <summary>The next message that matches, skipping others; null if none arrives in time.</summary>
        public async Task<PvpIncoming?> Next(Func<PvpIncoming, bool> match, int ms = 5000)
        {
            var deadline = Task.Delay(ms, ct);
            while (true)
            {
                // A read that outlives one call is kept for the next: an enumerator allows one pending move.
                _pending ??= _reader.MoveNextAsync().AsTask();
                if (await Task.WhenAny(_pending, deadline) != _pending) return null;
                bool more = await _pending;
                _pending = null;
                if (!more) return null;
                if (match(_reader.Current)) return _reader.Current;
            }
        }

        public async Task<PvpLobbyState> Lobby(Func<PvpLobbyState, bool> match) =>
            (await Next(i => i.Event is { Kind: PvpEventKind.Lobby, Lobby: { } l } && match(l)))?.Event!.Lobby
            ?? throw new TimeoutException("No matching lobby update.");
    }

    readonly CancellationTokenSource _cts = new(TimeSpan.FromSeconds(30));

    async Task<Peer> Connect(string steamId)
    {
        var client = new CollectionServerClient(_factory.Server.BaseAddress, _factory.CreateClient(),
            async (uri, ct) => await _factory.Server.CreateWebSocketClient().ConnectAsync(uri, ct));
        await client.DevSignInAsync(steamId);
        var socket = await client.ConnectPvpAsync(_cts.Token);
        _open.Add(socket);
        return new Peer(socket, _cts.Token);
    }

    static PvpLoadout Own(int tier = 3) => new(null, tier, 60, new PvpLook(1, 2, 3, 4, 5, 6));

    [Fact]
    public async Task CustomLobby_CreateJoinReadyStart_EveryoneGetsTheMatch()
    {
        var a = await Connect(A);
        var b = await Connect(B);
        await a.Send(new PvpCommand(PvpCommandKind.Create, Loadout: Own(), Rules: new PvpRules(Arena: "ds3-pontiff")));
        var created = await a.Lobby(l => l.Seats.Count == 1);
        Assert.Matches("^[A-Z2-9]{6}$", created.Code);
        Assert.True(created.Seats[0].Host);

        await b.Send(new PvpCommand(PvpCommandKind.Join, Code: created.Code.ToLowerInvariant(), Loadout: Own()));
        var joined = await b.Lobby(l => l.Seats.Count == 2);
        Assert.Equal([0, 1], joined.Seats.Select(s => s.Team));
        Assert.Equal(new PvpLook(1, 2, 3, 4, 5, 6), joined.Seats[1].Loadout.Look);

        // Not ready yet: the host is refused.
        await a.Send(new PvpCommand(PvpCommandKind.Start));
        Assert.NotNull(await a.Next(i => i.Event is { Kind: PvpEventKind.Error }));

        await b.Send(new PvpCommand(PvpCommandKind.Ready, Ready: true));
        await a.Lobby(l => l.Seats.All(s => s.Ready));
        await a.Send(new PvpCommand(PvpCommandKind.Start));
        await b.Lobby(l => l.Phase == PvpPhase.Countdown);

        foreach (var p in new[] { a, b })
        {
            var start = (await p.Next(i => i.Event is { Kind: PvpEventKind.MatchStart }))?.Event!.Match;
            Assert.NotNull(start);
            Assert.Equal("ds3-pontiff", start.Arena);
            Assert.Equal(A, start.HostSteamId);
            Assert.Equal(PvpPhase.Started, start.Lobby.Phase);
        }
    }

    [Fact]
    public async Task HostLeaving_HandsTheLobbyOn()
    {
        var a = await Connect(A);
        var b = await Connect(B);
        await a.Send(new PvpCommand(PvpCommandKind.Create, Loadout: Own()));
        var code = (await a.Lobby(_ => true)).Code;
        await b.Send(new PvpCommand(PvpCommandKind.Join, Code: code, Loadout: Own()));
        await b.Lobby(l => l.Seats.Count == 2);

        await a.Send(new PvpCommand(PvpCommandKind.Leave));
        Assert.NotNull(await a.Next(i => i.Event is { Kind: PvpEventKind.Left }));
        var after = await b.Lobby(l => l.Seats.Count == 1);
        Assert.Equal(B, after.Seats[0].SteamId);
        Assert.True(after.Seats[0].Host);
    }

    [Fact]
    public async Task ModeChange_ReseatsAndUnreadies()
    {
        var a = await Connect(A);
        var b = await Connect(B);
        var c = await Connect(C);
        await a.Send(new PvpCommand(PvpCommandKind.Create, Loadout: Own(), Rules: new PvpRules(Mode: "duel")));
        var code = (await a.Lobby(_ => true)).Code;
        await b.Send(new PvpCommand(PvpCommandKind.Join, Code: code, Loadout: Own()));
        await b.Lobby(l => l.Seats.Count == 2);
        await c.Send(new PvpCommand(PvpCommandKind.Join, Code: code, Loadout: Own()));
        var full = await c.Lobby(l => l.Seats.Count == 3);
        Assert.Equal(-1, full.Seats[2].Team); // a duel has two seats: the third waits

        await b.Send(new PvpCommand(PvpCommandKind.Ready, Ready: true));
        await a.Lobby(l => l.Seats[1].Ready);
        await a.Send(new PvpCommand(PvpCommandKind.Rules, Rules: new PvpRules(Mode: "ffa4")));
        var ffa = await c.Lobby(l => l.Rules.Mode == "ffa4");
        Assert.Equal([0, 1, 2], ffa.Seats.Select(s => s.Team));
        Assert.False(ffa.Seats[1].Ready);
    }

    [Fact]
    public async Task QuickMatch_GroupsTwoDuelistsIntoAMatch()
    {
        var a = await Connect(A);
        var b = await Connect(B);
        await a.Send(new PvpCommand(PvpCommandKind.QuickMatch, Modes: ["duel"], Loadout: Own(3)));
        var searching = (await a.Next(i => i.Event is { Kind: PvpEventKind.Searching }))?.Event;
        Assert.Equal(1, searching?.Found);
        Assert.Equal(2, searching?.Needed);

        await b.Send(new PvpCommand(PvpCommandKind.QuickMatch, Modes: ["duel", "2v2"], Loadout: Own(4)));
        foreach (var p in new[] { a, b })
        {
            var start = (await p.Next(i => i.Event is { Kind: PvpEventKind.MatchStart }))?.Event!.Match;
            Assert.NotNull(start);
            Assert.Equal("duel", start.Lobby.Rules.Mode);
            Assert.Equal([0, 1], start.Lobby.Seats.Select(s => s.Team).Order());
        }
    }

    [Fact]
    public async Task QuickMatch_BossDuelsPairOnlyBossesOfOneGame()
    {
        var a = await Connect(A);
        var b = await Connect(B);
        var c = await Connect(C);
        PvpLoadout Boss(string id) => new(null, 3, 1, null, id);
        await a.Send(new PvpCommand(PvpCommandKind.QuickMatch, Modes: ["boss-duel"], Loadout: Boss("ds3:iudex-gundyr")));
        await b.Send(new PvpCommand(PvpCommandKind.QuickMatch, Modes: ["boss-duel"], Loadout: Boss("dsr:artorias")));
        Assert.Null(await a.Next(i => i.Event is { Kind: PvpEventKind.MatchStart }, ms: 1500));
        await c.Send(new PvpCommand(PvpCommandKind.QuickMatch, Modes: ["boss-duel"], Loadout: Boss("ds3:vordt")));
        var start = (await a.Next(i => i.Event is { Kind: PvpEventKind.MatchStart }))?.Event!.Match;
        Assert.NotNull(start);
        Assert.Equal([A, C], start.Lobby.Seats.Select(s => s.SteamId).Order());
    }

    [Fact]
    public async Task QuickMatch_RefusesModesTheEngineCannotHoldYet()
    {
        var a = await Connect(A);
        await a.Send(new PvpCommand(PvpCommandKind.QuickMatch, Modes: ["4v4", "ffa8"], Loadout: Own()));
        Assert.NotNull(await a.Next(i => i.Event is { Kind: PvpEventKind.Error }));
    }

    [Fact]
    public async Task Voice_ReachesEveryoneOrOnlyTheTeam()
    {
        var a = await Connect(A);
        var b = await Connect(B);
        var c = await Connect(C);
        await a.Send(new PvpCommand(PvpCommandKind.Create, Loadout: Own(), Rules: new PvpRules(Mode: "2v2")));
        var code = (await a.Lobby(_ => true)).Code;
        await b.Send(new PvpCommand(PvpCommandKind.Join, Code: code, Loadout: Own()));
        await b.Lobby(l => l.Seats.Count == 2);
        await c.Send(new PvpCommand(PvpCommandKind.Join, Code: code, Loadout: Own()));
        var seated = await c.Lobby(l => l.Seats.Count == 3);
        // Seats fill team by team: A and B on 0, C on 1.
        Assert.Equal([0, 0, 1], seated.Seats.Select(s => s.Team));

        await a.Socket.SendVoiceAsync(PvpVoice.Team, [1, 2, 3]);
        var heard = await b.Next(i => i.Voice != null);
        Assert.Equal(A, heard?.VoiceFrom);
        Assert.Equal([1, 2, 3], heard?.Voice);
        Assert.Null(await c.Next(i => i.Voice != null, ms: 500));

        await a.Socket.SendVoiceAsync(PvpVoice.Everyone, [9, 9]);
        Assert.Equal([9, 9], (await c.Next(i => i.Voice != null))?.Voice);
        Assert.Equal([9, 9], (await b.Next(i => i.Voice != null))?.Voice);
    }

    [Fact]
    public async Task Ping_IsAnsweredWithTheOnlineCount()
    {
        var a = await Connect(A);
        await Connect(B);
        await a.Send(new PvpCommand(PvpCommandKind.Ping, Sent: 12345, PingMs: 40));
        var pong = (await a.Next(i => i.Event is { Kind: PvpEventKind.Pong }))?.Event;
        Assert.Equal(12345, pong?.Sent);
        Assert.Equal(2, pong?.Online);
    }

    [Fact]
    public async Task Return_AfterAMatch_GathersTheSameSeatsAgain()
    {
        var a = await Connect(A);
        var b = await Connect(B);
        await a.Send(new PvpCommand(PvpCommandKind.Create, Loadout: Own(), Rules: new PvpRules(Arena: "ds3-pontiff")));
        var code = (await a.Lobby(_ => true)).Code;
        await b.Send(new PvpCommand(PvpCommandKind.Join, Code: code, Loadout: Own()));
        await b.Lobby(l => l.Seats.Count == 2);
        await b.Send(new PvpCommand(PvpCommandKind.Ready, Ready: true));
        await a.Lobby(l => l.Seats.All(s => s.Ready));
        await a.Send(new PvpCommand(PvpCommandKind.Start));
        Assert.NotNull(await b.Next(i => i.Event is { Kind: PvpEventKind.MatchStart }));

        // A guest's game closes first: the room gathers, the guest has to ready up again, and the host can start again later.
        await b.Send(new PvpCommand(PvpCommandKind.Return));
        var back = await a.Lobby(l => l.Phase == PvpPhase.Gathering);
        Assert.Equal([A, B], back.Seats.Select(s => s.SteamId));
        Assert.False(back.Seats[1].Ready);
        Assert.True(back.Seats[0].Ready);

        var c = await Connect(C);
        await c.Send(new PvpCommand(PvpCommandKind.Join, Code: code, Loadout: Own()));
        Assert.Equal(3, (await c.Lobby(l => l.Seats.Count == 3)).Seats.Count);
    }
}
