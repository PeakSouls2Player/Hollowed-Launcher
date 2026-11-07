using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text.Json;
using DSCollection.Core.Online;

namespace DSCollection.Server;

/// <summary>
/// PvP matchmaking, in memory: custom lobbies (a 6-letter code, host rules, teams, ready-up, a start countdown) and the
/// Quick Match queue (players asking for any of a playlist's modes are grouped once enough are waiting within a few
/// difficulty tiers, the window widening the longer they wait). Each player holds one WebSocket at /pvp: JSON commands
/// in, lobby events out, and voice as binary frames relayed to the lobby (everyone, or the sender's team) and never kept.
/// <see cref="TickAsync"/> runs the queue and countdowns; <see cref="PvpTicker"/> calls it twice a second.
/// </summary>
public sealed class PvpHub(Store store, TimeProvider clock, ServerSettings settings, ILogger<PvpHub> log)
{
    sealed class Player(string steamId, WebSocket socket)
    {
        public string SteamId { get; } = steamId;
        public WebSocket Socket { get; } = socket;
        public SemaphoreSlim SendLock { get; } = new(1, 1);
        public string? Lobby;
        public int PingMs;
        public int VoiceBudget;
        public long VoiceSecond;
    }

    sealed class LobbyRoom(string code)
    {
        public string Code { get; } = code;
        public PvpRules Rules = new();
        public readonly List<PvpSeat> Seats = [];
        public PvpPhase Phase = PvpPhase.Gathering;
        public DateTimeOffset CountdownEnds;
        public string? Arena;
    }

    sealed record Waiting(string SteamId, string[] Modes, PvpLoadout Loadout, DateTimeOffset Since);

    readonly ConcurrentDictionary<string, Player> _players = new();
    readonly Dictionary<string, LobbyRoom> _lobbies = new();
    readonly List<Waiting> _queue = [];
    readonly object _gate = new();

    static readonly string[] Arenas =
        ["um-round-plaza", "um-dragon-ruins", "um-kiln-of-flame", "um-grand-roof", "ds3-pontiff", "ds3-high-wall", "ds3-archdragon-summit", "ds3-archdragon-terraces", "ds1-kiln", "ds1-painted-world", "ds1-anor-londo", "ds1-undead-burg", "ds1-artorias-coliseum"];

    /// <summary>Boss Mode's own big, contained arenas ("boss-&lt;game&gt;-..."): boss modes play only these, in the bosses' game.</summary>
    static readonly string[] BossArenas = ["boss-ds3-kiln", "boss-ds3-summit"];

    /// <summary>The arena a starting room plays: its chosen one, or a random one that suits its mode (and its bosses' game).</summary>
    static string PickArena(LobbyRoom r)
    {
        if (r.Rules.Arena != "random") return r.Rules.Arena;
        if (!PvpModeSizes.IsBossMode(r.Rules.Mode)) return Arenas[RandomNumberGenerator.GetInt32(Arenas.Length)];
        string game = r.Seats.Select(s => s.Loadout.BossId?.Split(':')[0]).FirstOrDefault(g => g != null) ?? "ds3";
        var pool = BossArenas.Where(a => a.StartsWith($"boss-{game}-", StringComparison.Ordinal)).ToArray();
        return pool.Length > 0 ? pool[RandomNumberGenerator.GetInt32(pool.Length)] : BossArenas[0];
    }

    public int Online => _players.Count;

    // ---- connection ----------------------------------------------------------------------------------------------

    public async Task RunAsync(string steamId, WebSocket socket, CancellationToken ct)
    {
        var me = new Player(steamId, socket);
        // One PvP socket per player: a second launcher replaces the first.
        if (_players.TryRemove(steamId, out var old)) await CloseAsync(old);
        _players[steamId] = me;
        var buffer = new byte[16 * 1024];
        try
        {
            while (socket.State == WebSocketState.Open && !ct.IsCancellationRequested)
            {
                var (type, data) = await ReceiveAsync(socket, buffer, ct);
                if (type == WebSocketMessageType.Close) break;
                if (type == WebSocketMessageType.Binary) await RelayVoiceAsync(me, data, ct);
                else if (JsonSerializer.Deserialize<PvpCommand>(data, ServerJson.Options) is { } cmd) await HandleAsync(me, cmd, ct);
            }
        }
        catch (Exception e) when (e is WebSocketException or OperationCanceledException or JsonException)
        {
            log.LogDebug(e, "PvP socket for {SteamId} ended", steamId);
        }
        finally
        {
            if (_players.TryGetValue(steamId, out var current) && current == me) _players.TryRemove(steamId, out _);
            lock (_gate) _queue.RemoveAll(w => w.SteamId == steamId);
            await LeaveAsync(me, CancellationToken.None, notify: false);
        }
    }

    static async Task<(WebSocketMessageType, byte[])> ReceiveAsync(WebSocket socket, byte[] buffer, CancellationToken ct)
    {
        using var ms = new MemoryStream();
        WebSocketReceiveResult r;
        do
        {
            r = await socket.ReceiveAsync(buffer, ct);
            ms.Write(buffer, 0, r.Count);
            if (ms.Length > 64 * 1024) throw new WebSocketException("Message too large.");
        } while (!r.EndOfMessage);
        return (r.MessageType, ms.ToArray());
    }

    static async Task CloseAsync(Player p)
    {
        try { await p.Socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "Replaced", CancellationToken.None); }
        catch (Exception e) when (e is WebSocketException or ObjectDisposedException) { }
    }

    // ---- commands ------------------------------------------------------------------------------------------------

    async Task HandleAsync(Player me, PvpCommand cmd, CancellationToken ct)
    {
        string? error = null;
        LobbyRoom? changed = null;
        lock (_gate)
        {
            switch (cmd.Kind)
            {
                case PvpCommandKind.Ping:
                    // The client measures its own round trip; seats carry it on the next lobby update.
                    if (cmd.PingMs is { } ms)
                    {
                        me.PingMs = Math.Clamp(ms, 0, 9999);
                        if (Mine(me) is { } pr) { int i = pr.Seats.FindIndex(s => s.SteamId == me.SteamId); if (i >= 0) pr.Seats[i] = pr.Seats[i] with { PingMs = me.PingMs }; }
                    }
                    break;
                case PvpCommandKind.QuickMatch when cmd.Modes is { Length: > 0 } modes && cmd.Loadout is { } l:
                    if (me.Lobby != null) { error = "Leave your lobby first."; break; }
                    var playable = modes.Where(m => PvpModeSizes.Teams.ContainsKey(m) && PvpModeSizes.Players(m) <= PvpModeSizes.EngineLimit).ToArray();
                    if (playable.Length == 0) { error = "None of those modes can be played yet."; break; }
                    _queue.RemoveAll(w => w.SteamId == me.SteamId);
                    _queue.Add(new Waiting(me.SteamId, playable, l, clock.GetUtcNow()));
                    break;
                case PvpCommandKind.CancelSearch:
                    _queue.RemoveAll(w => w.SteamId == me.SteamId);
                    break;
                case PvpCommandKind.Create when cmd.Loadout is { } l:
                    _queue.RemoveAll(w => w.SteamId == me.SteamId);
                    LeaveLocked(me);
                    var room = new LobbyRoom(NewCode()) { Rules = Clean(cmd.Rules ?? new PvpRules()) };
                    room.Seats.Add(new PvpSeat(me.SteamId, NameOf(me.SteamId), 0, l, true, true, me.PingMs));
                    _lobbies[room.Code] = room;
                    me.Lobby = room.Code;
                    changed = room;
                    break;
                case PvpCommandKind.Join when cmd.Code is { } code && cmd.Loadout is { } l:
                    if (!_lobbies.TryGetValue(code.Trim().ToUpperInvariant(), out var target)) { error = "No lobby with that code."; break; }
                    if (target.Phase != PvpPhase.Gathering) { error = "That lobby's match has already started."; break; }
                    if (target.Seats.Count >= PvpModeSizes.Players(target.Rules.Mode) + 4) { error = "That lobby is full."; break; }
                    _queue.RemoveAll(w => w.SteamId == me.SteamId);
                    LeaveLocked(me);
                    target.Seats.Add(new PvpSeat(me.SteamId, NameOf(me.SteamId), OpenTeam(target), l, false, false, me.PingMs));
                    me.Lobby = target.Code;
                    changed = target;
                    break;
                case PvpCommandKind.Leave:
                    _queue.RemoveAll(w => w.SteamId == me.SteamId);
                    changed = LeaveLocked(me);
                    break;
                case PvpCommandKind.Rules when cmd.Rules is { } rules && Mine(me) is { } r:
                    if (!IsHost(r, me) || r.Phase != PvpPhase.Gathering) { error = "Only the host can change the rules."; break; }
                    var clean = Clean(rules);
                    bool modeChanged = clean.Mode != r.Rules.Mode;
                    r.Rules = clean;
                    // New rules: everyone readies again; a new mode reseats the teams.
                    for (int i = 0; i < r.Seats.Count; i++) r.Seats[i] = r.Seats[i] with { Ready = r.Seats[i].Host };
                    if (modeChanged) Reseat(r);
                    changed = r;
                    break;
                case PvpCommandKind.Loadout when cmd.Loadout is { } l && Mine(me) is { } r:
                    UpdateSeat(r, me, s => s with { Loadout = l, Ready = s.Host });
                    changed = r;
                    break;
                case PvpCommandKind.Ready when cmd.Ready is { } ready && Mine(me) is { } r:
                    UpdateSeat(r, me, s => s with { Ready = ready || s.Host });
                    changed = r;
                    break;
                case PvpCommandKind.Team when cmd.Team is { } team && Mine(me) is { } r:
                    var sizes = PvpModeSizes.Teams[r.Rules.Mode];
                    if (PvpModeSizes.IsFreeForAll(r.Rules.Mode) || team < 0 || team >= sizes.Length || r.Seats.Count(s => s.Team == team) >= sizes[team])
                    { error = "That team is full."; break; }
                    UpdateSeat(r, me, s => s with { Team = team, Ready = s.Host });
                    changed = r;
                    break;
                case PvpCommandKind.Start when Mine(me) is { } r:
                    if (!IsHost(r, me)) { error = "Only the host can start."; break; }
                    if (Blocker(r) is { } why) { error = why; break; }
                    r.Phase = PvpPhase.Countdown;
                    r.CountdownEnds = clock.GetUtcNow().AddSeconds(settings.PvpCountdownSeconds);
                    changed = r;
                    break;
                case PvpCommandKind.Return when Mine(me) is { } r:
                    if (r.Phase == PvpPhase.Gathering) { changed = r; break; }
                    if (r.Phase == PvpPhase.Countdown && !IsHost(r, me)) { error = "Only the host can stop the countdown."; break; }
                    // Back from a match (or a countdown the host stops): same seats, a fresh ready-up, the arena picked again.
                    r.Phase = PvpPhase.Gathering;
                    r.Arena = null;
                    for (int i = 0; i < r.Seats.Count; i++) r.Seats[i] = r.Seats[i] with { Ready = r.Seats[i].Host };
                    changed = r;
                    break;
                default:
                    error = "That command needs a lobby, or is missing a field.";
                    break;
            }
        }
        if (cmd.Kind == PvpCommandKind.Ping)
            await SendAsync(me, new PvpEvent(PvpEventKind.Pong, Sent: cmd.Sent, Online: Online), ct);
        if (error != null) await SendAsync(me, new PvpEvent(PvpEventKind.Error, Message: error), ct);
        if (cmd.Kind == PvpCommandKind.Leave) await SendAsync(me, new PvpEvent(PvpEventKind.Left), ct);
        if (changed != null) await BroadcastAsync(changed, ct);
        if (cmd.Kind == PvpCommandKind.QuickMatch && error == null) await TickAsync(ct);
    }

    LobbyRoom? Mine(Player me) => me.Lobby != null && _lobbies.TryGetValue(me.Lobby, out var r) ? r : null;
    static bool IsHost(LobbyRoom r, Player me) => r.Seats.Any(s => s.SteamId == me.SteamId && s.Host);

    static void UpdateSeat(LobbyRoom r, Player me, Func<PvpSeat, PvpSeat> change)
    {
        int i = r.Seats.FindIndex(s => s.SteamId == me.SteamId);
        if (i >= 0 && r.Phase == PvpPhase.Gathering) r.Seats[i] = change(r.Seats[i]);
    }

    string NameOf(string steamId) => store.GetUser(steamId)?.DisplayName ?? "Unkindled";

    static PvpRules Clean(PvpRules r) => r with
    {
        Mode = PvpModeSizes.Teams.ContainsKey(r.Mode) ? r.Mode : "duel",
        Arena = r.Arena == "random" || Arenas.Contains(r.Arena) || BossArenas.Contains(r.Arena) ? r.Arena : "random",
        RoundsToWin = Math.Clamp(r.RoundsToWin, 1, 3),
        Lives = Math.Clamp(r.Lives, 0, 9),
        RoundSeconds = Math.Clamp(r.RoundSeconds, 0, 1800),
        Estus = Math.Clamp(r.Estus, 0, 15),
        TierBracket = Math.Clamp(r.TierBracket, 0, 9),
    };

    static string NewCode()
    {
        const string letters = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
        return string.Create(6, 0, (span, _) => { for (int i = 0; i < span.Length; i++) span[i] = letters[RandomNumberGenerator.GetInt32(letters.Length)]; });
    }

    static int OpenTeam(LobbyRoom r)
    {
        var sizes = PvpModeSizes.Teams[r.Rules.Mode];
        for (int t = 0; t < sizes.Length; t++)
            if (r.Seats.Count(s => s.Team == t) < sizes[t]) return t;
        return -1;
    }

    /// <summary>A new mode: players keep their team while it has room, the rest fill open seats in join order or wait.</summary>
    static void Reseat(LobbyRoom r)
    {
        var sizes = PvpModeSizes.Teams[r.Rules.Mode];
        var counts = new int[sizes.Length];
        var moved = new List<int>();
        for (int i = 0; i < r.Seats.Count; i++)
        {
            int t = r.Seats[i].Team;
            if (t >= 0 && t < sizes.Length && counts[t] < sizes[t]) counts[t]++;
            else moved.Add(i);
        }
        foreach (int i in moved)
        {
            int t = Enumerable.Range(0, sizes.Length).FirstOrDefault(k => counts[k] < sizes[k], -1);
            if (t >= 0) counts[t]++;
            r.Seats[i] = r.Seats[i] with { Team = t };
        }
    }

    /// <summary>Why the host cannot start, or null.</summary>
    static string? Blocker(LobbyRoom r)
    {
        var sizes = PvpModeSizes.Teams[r.Rules.Mode];
        if (sizes.Sum() > PvpModeSizes.EngineLimit) return "That mode needs more than six players in one world.";
        for (int t = 0; t < sizes.Length; t++)
            if (r.Seats.Count(s => s.Team == t) != sizes[t]) return "Teams are not full yet.";
        if (r.Seats.Any(s => s.Team >= 0 && !s.Ready)) return "Not everyone is ready.";
        var seated = r.Seats.Where(s => s.Team >= 0).ToList();
        if (PvpModeSizes.IsBossMode(r.Rules.Mode))
        {
            if (seated.Any(s => string.IsNullOrEmpty(s.Loadout.BossId))) return "Everyone needs to pick a boss.";
            // The game is the mode: bosses fight inside their own game, so one match runs one game.
            var games = seated.Select(s => s.Loadout.BossId!.Split(':')[0]).Distinct().ToList();
            if (games.Count > 1) return "Every boss must come from the same game.";
            if (r.Rules.Arena != "random" && !r.Rules.Arena.StartsWith($"boss-{games.FirstOrDefault() ?? "ds3"}-", StringComparison.Ordinal))
                return "Pick a boss arena from the bosses' own game.";
            return null;
        }
        if (BossArenas.Contains(r.Rules.Arena)) return "Boss arenas are for Boss Mode only.";
        if (seated.Any(s => !string.IsNullOrEmpty(s.Loadout.BossId))) return "Bosses fight only in Boss Mode.";
        if (r.Rules.Loadouts == "OwnOnly" && r.Seats.Any(s => s.Team >= 0 && s.Loadout.PresetId != null)) return "This lobby is for own characters only.";
        if (r.Rules.Loadouts == "PresetsOnly" && r.Seats.Any(s => s.Team >= 0 && s.Loadout.PresetId == null)) return "This lobby is for preset classes only.";
        return null;
    }

    LobbyRoom? LeaveLocked(Player me)
    {
        if (Mine(me) is not { } r) { me.Lobby = null; return null; }
        me.Lobby = null;
        bool wasHost = IsHost(r, me);
        r.Seats.RemoveAll(s => s.SteamId == me.SteamId);
        if (r.Seats.Count == 0) { _lobbies.Remove(r.Code); return null; }
        // The host left: the longest-seated player hosts. A countdown stops.
        if (wasHost) r.Seats[0] = r.Seats[0] with { Host = true, Ready = true };
        if (r.Phase == PvpPhase.Countdown) r.Phase = PvpPhase.Gathering;
        // Someone on the bench takes the free seat.
        for (int i = 0; i < r.Seats.Count; i++)
            if (r.Seats[i].Team < 0 && OpenTeam(r) is var t && t >= 0) r.Seats[i] = r.Seats[i] with { Team = t };
        return r;
    }

    async Task LeaveAsync(Player me, CancellationToken ct, bool notify)
    {
        LobbyRoom? r;
        lock (_gate) r = LeaveLocked(me);
        if (notify) await SendAsync(me, new PvpEvent(PvpEventKind.Left), ct);
        if (r != null) await BroadcastAsync(r, ct);
    }

    // ---- time ----------------------------------------------------------------------------------------------------

    /// <summary>Forms Quick Match lobbies, reports search progress, and runs countdowns into match starts.</summary>
    public async Task TickAsync(CancellationToken ct)
    {
        var lobbies = new List<LobbyRoom>();
        var starts = new List<(LobbyRoom Room, PvpMatchStart Start)>();
        var progress = new List<(string SteamId, int Found, int Needed)>();
        lock (_gate)
        {
            var now = clock.GetUtcNow();
            // Quick Match: the longest-waiting player's modes, biggest first; a group forms from those within reach.
            foreach (var first in _queue.OrderBy(w => w.Since).ToList())
            {
                if (!_queue.Contains(first)) continue;
                bool formed = false;
                foreach (var mode in first.Modes.OrderByDescending(PvpModeSizes.Players))
                {
                    int need = PvpModeSizes.Players(mode);
                    var group = _queue.Where(w => w.Modes.Contains(mode) && InReach(first, w, now) && SameBossGame(mode, first, w))
                        .OrderBy(w => w.Since).Take(need).ToList();
                    if (!group.Contains(first) || group.Count < need) continue;
                    var room = new LobbyRoom(NewCode()) { Rules = new PvpRules(Mode: mode, Private: false), Phase = PvpPhase.Countdown, CountdownEnds = now.AddSeconds(settings.PvpCountdownSeconds) };
                    var sizes = PvpModeSizes.Teams[mode];
                    for (int i = 0; i < group.Count; i++)
                    {
                        var w = group[i];
                        room.Seats.Add(new PvpSeat(w.SteamId, NameOf(w.SteamId), Balance(i, sizes), w.Loadout, true, i == 0,
                            _players.TryGetValue(w.SteamId, out var p) ? p.PingMs : 0));
                        if (p != null) p.Lobby = room.Code;
                        _queue.Remove(w);
                    }
                    _lobbies[room.Code] = room;
                    lobbies.Add(room);
                    formed = true;
                    break;
                }
                if (!formed)
                {
                    int best = first.Modes.Min(PvpModeSizes.Players);
                    int found = _queue.Count(w => w.Modes.Intersect(first.Modes).Any() && InReach(first, w, now));
                    progress.Add((first.SteamId, Math.Min(found, best), best));
                }
            }
            foreach (var r in _lobbies.Values.Where(r => r.Phase == PvpPhase.Countdown))
            {
                if (now >= r.CountdownEnds)
                {
                    r.Phase = PvpPhase.Started;
                    r.Arena = PickArena(r);
                    var host = r.Seats.First(s => s.Host).SteamId;
                    starts.Add((r, new PvpMatchStart(Guid.NewGuid().ToString("N")[..12], StateOf(r), r.Arena, host)));
                }
                else lobbies.Add(r);
            }
        }
        foreach (var (steamId, found, needed) in progress)
            if (_players.TryGetValue(steamId, out var p)) await SendAsync(p, new PvpEvent(PvpEventKind.Searching, Found: found, Needed: needed), ct);
        foreach (var r in lobbies.Distinct()) await BroadcastAsync(r, ct);
        foreach (var (r, start) in starts)
            foreach (var s in r.Seats)
                if (_players.TryGetValue(s.SteamId, out var p)) await SendAsync(p, new PvpEvent(PvpEventKind.MatchStart, Lobby: start.Lobby, Match: start), ct);
    }

    /// <summary>Boss Mode runs one game per match: every boss in a group comes from the first waiter's game ("ds3:...").</summary>
    static bool SameBossGame(string mode, Waiting first, Waiting other) =>
        !PvpModeSizes.IsBossMode(mode) || BossGame(first.Loadout) is { } g && g == BossGame(other.Loadout);

    static string? BossGame(PvpLoadout l) => l.BossId is { Length: > 0 } id ? id.Split(':')[0] : null;

    /// <summary>Within a few tiers of the longest waiter: 2 at first, one more every 30 s waited, open after 2 minutes.</summary>
    static bool InReach(Waiting first, Waiting other, DateTimeOffset now)
    {
        var waited = now - first.Since;
        if (waited > TimeSpan.FromMinutes(2)) return true;
        int reach = 2 + (int)(waited.TotalSeconds / 30);
        return Math.Abs(first.Loadout.Tier - other.Loadout.Tier) <= reach;
    }

    /// <summary>Seat i of a formed match: dealt round the teams so each fills evenly.</summary>
    static int Balance(int i, int[] sizes)
    {
        var counts = new int[sizes.Length];
        int team = 0;
        for (int k = 0; k <= i; k++)
        {
            team = Enumerable.Range(0, sizes.Length).Where(t => counts[t] < sizes[t]).OrderBy(t => counts[t]).First();
            counts[team]++;
        }
        return team;
    }

    // ---- sending -------------------------------------------------------------------------------------------------

    PvpLobbyState StateOf(LobbyRoom r) =>
        new(r.Code, r.Rules, r.Seats.ToList(), r.Phase,
            r.Phase == PvpPhase.Countdown ? Math.Max(0, (int)Math.Ceiling((r.CountdownEnds - clock.GetUtcNow()).TotalSeconds)) : 0);

    async Task BroadcastAsync(LobbyRoom r, CancellationToken ct)
    {
        PvpLobbyState state;
        List<string> to;
        lock (_gate) { state = StateOf(r); to = r.Seats.Select(s => s.SteamId).ToList(); }
        foreach (var id in to)
            if (_players.TryGetValue(id, out var p)) await SendAsync(p, new PvpEvent(PvpEventKind.Lobby, Lobby: state), ct);
    }

    async Task SendAsync(Player p, PvpEvent evt, CancellationToken ct) =>
        await SendRawAsync(p, JsonSerializer.SerializeToUtf8Bytes(evt, ServerJson.Options), WebSocketMessageType.Text, ct);

    async Task SendRawAsync(Player p, byte[] bytes, WebSocketMessageType type, CancellationToken ct)
    {
        await p.SendLock.WaitAsync(ct);
        try
        {
            if (p.Socket.State == WebSocketState.Open) await p.Socket.SendAsync(bytes, type, endOfMessage: true, ct);
        }
        catch (WebSocketException e) { log.LogDebug(e, "Dropped PvP message for {SteamId}", p.SteamId); }
        finally { p.SendLock.Release(); }
    }

    /// <summary>
    /// Relays a voice packet to the sender's lobby: everyone, or only the sender's team (the lobby's voice rule can
    /// narrow it further, or turn it off). At most ~60 packets a second per player; oversize packets are dropped.
    /// </summary>
    async Task RelayVoiceAsync(Player me, byte[] data, CancellationToken ct)
    {
        if (data.Length < 2 || data.Length - 1 > PvpVoice.MaxPacket) return;
        List<Player> to;
        lock (_gate)
        {
            if (Mine(me) is not { } r || r.Rules.Voice == "Off") return;
            var seat = r.Seats.FirstOrDefault(s => s.SteamId == me.SteamId);
            if (seat == null) return;
            bool teamOnly = data[0] == PvpVoice.Team || r.Rules.Voice == "Team";
            to = r.Seats.Where(s => s.SteamId != me.SteamId && (!teamOnly || s.Team == seat.Team && s.Team >= 0 && !PvpModeSizes.IsFreeForAll(r.Rules.Mode)))
                .Select(s => _players.GetValueOrDefault(s.SteamId)).OfType<Player>().ToList();
            // 60 packets in each clock second (20 ms frames are 50 a second).
            long second = clock.GetUtcNow().ToUnixTimeSeconds();
            if (me.VoiceSecond != second) { me.VoiceSecond = second; me.VoiceBudget = 60; }
            if (me.VoiceBudget-- <= 0) return;
        }
        var packet = PvpVoice.Relayed(me.SteamId, data.AsSpan(1));
        foreach (var p in to) await SendRawAsync(p, packet, WebSocketMessageType.Binary, ct);
    }
}

/// <summary>Runs <see cref="PvpHub.TickAsync"/> twice a second.</summary>
public sealed class PvpTicker(PvpHub hub, ILogger<PvpTicker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(500));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try { await hub.TickAsync(stoppingToken); }
            catch (Exception e) when (e is not OperationCanceledException) { log.LogWarning(e, "PvP tick failed"); }
        }
    }
}
