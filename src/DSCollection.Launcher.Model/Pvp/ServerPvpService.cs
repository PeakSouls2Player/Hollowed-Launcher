using DSCollection.Core.Online;

namespace DSCollection.Launcher.Model.Pvp;

/// <summary>
/// PvP against the Collection server: one socket (see <see cref="PvpSocket"/>) carries the commands, the lobby and
/// search updates, and voice. It reconnects on its own while the launcher runs; <see cref="Online"/> says whether it is
/// connected now. A started match stops at the first loading step with <see cref="Match"/> set: the match loader picks
/// it up from there.
/// </summary>
public sealed class ServerPvpService : IPvpService
{
    readonly Func<CancellationToken, Task<PvpSocket>> _connect;
    readonly CancellationTokenSource _stop = new();
    readonly object _gate = new();
    readonly HashSet<string> _muted = [];
    readonly Dictionary<string, long> _heardAt = [];
    readonly Timer _timer;
    PvpSocket? _socket;
    long _pingSentAt;
    int _rttMs;
    string _localName;
    int _tier, _level;
    PlayerLook? _localLook;
    Loadout _loadout = Loadout.Own;
    PvpLobbyState? _state;

    /// <summary>How long a player shows as talking after their last voice packet.</summary>
    const int TalkingMs = 300;

    public event Action? Changed;
    public event Action<string, byte[]>? VoiceReceived;

    public PvpStage Stage { get; private set; }
    public Search? Search { get; private set; }
    public Lobby? Lobby { get; private set; }
    public MatchLoad? Load { get; private set; }
    public bool Online { get; private set; }
    public int PlayersOnline { get; private set; }
    public string? Notice { get; private set; }
    /// <summary>The match the server started (arena, host to join), for the match loader; null otherwise.</summary>
    public PvpMatchStart? Match { get; private set; }
    public string LocalId { get; }

    /// <summary>Takes a started match into the game; null leaves the match at its first loading step (no game here).</summary>
    public IMatchLoader? Loader { get; set; }
    CancellationTokenSource? _loadCts;

    public ServerPvpService(Func<CancellationToken, Task<PvpSocket>> connect, string localSteamId, string name, int tier, int level)
    {
        _connect = connect;
        LocalId = localSteamId;
        _localName = name;
        _tier = tier;
        _level = level;
        _ = Task.Run(RunAsync);
        _timer = new Timer(_ => OnTimer(), null, 150, 150);
    }

    public void SetLocal(string name, int tier, int level)
    {
        lock (_gate) { _localName = name; _tier = tier; _level = level; }
    }

    // ---- connection ----------------------------------------------------------------------------------------------

    async Task RunAsync()
    {
        int backoff = 1;
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                await using var socket = await _connect(_stop.Token);
                lock (_gate) { _socket = socket; Notice = null; }
                Online = true;
                backoff = 1;
                Changed?.Invoke();
                await PingAsync();
                await foreach (var item in socket.ReadAllAsync(_stop.Token)) Receive(item);
            }
            catch (Exception e) when (e is not OperationCanceledException || !_stop.IsCancellationRequested)
            {
                lock (_gate) Notice = "Can't reach the Collection server. Retrying…";
            }
            bool wasOnline = Online;
            lock (_gate)
            {
                _socket = null;
                // A dropped socket leaves the lobby and the queue on the server; show that here too.
                _state = null; Lobby = null; Search = null; Load = null; Match = null; Stage = PvpStage.Idle;
            }
            Online = false;
            if (wasOnline) Changed?.Invoke();
            if (_stop.IsCancellationRequested) break;
            try { await Task.Delay(TimeSpan.FromSeconds(backoff), _stop.Token); } catch (OperationCanceledException) { break; }
            backoff = Math.Min(backoff * 2, 30);
        }
    }

    void Receive(PvpIncoming item)
    {
        if (item.Voice is { } opus && item.VoiceFrom is { } from)
        {
            bool started;
            lock (_gate)
            {
                if (_muted.Contains(from)) return;
                started = !_heardAt.ContainsKey(from);
                _heardAt[from] = Environment.TickCount64;
                if (started) RebuildLobby();
            }
            VoiceReceived?.Invoke(from, opus);
            if (started) Changed?.Invoke();
            return;
        }
        if (item.Event is not { } e) return;
        lock (_gate)
        {
            switch (e.Kind)
            {
                case PvpEventKind.Lobby when e.Lobby is { } state:
                    _state = state;
                    // The room gathers again (a match ended or was backed out of): the loading screen gives way to the lobby.
                    if (Stage == PvpStage.Loading && state.Phase == PvpPhase.Gathering)
                    {
                        Load = null; Match = null;
                        Interlocked.Exchange(ref _loadCts, null)?.Cancel();
                    }
                    RebuildLobby();
                    Search = null;
                    if (Stage != PvpStage.Loading || Load is null) Stage = PvpStage.InLobby;
                    Notice = null;
                    break;
                case PvpEventKind.Left:
                    _state = null; Lobby = null; Load = null; Match = null;
                    if (Stage != PvpStage.Searching) Stage = PvpStage.Idle;
                    break;
                case PvpEventKind.Searching when Search is { } s:
                    Search = s with { Found = e.Found ?? s.Found, Needed = e.Needed ?? s.Needed };
                    break;
                case PvpEventKind.MatchStart when e.Match is { } m:
                    _state = m.Lobby;
                    RebuildLobby();
                    Match = m;
                    Search = null;
                    Load = new MatchLoad(Lobby!, ArenaCatalog.ById(m.Arena), MatchLoadStep.Mounting,
                        Loader is null ? "The arena loader comes next: the server started the match, but no game is launched yet." : null);
                    Stage = PvpStage.Loading;
                    if (Loader is { } loader && MatchPlan.For(m, LocalId) is { } plan) _ = RunLoaderAsync(loader, plan, m.MatchId);
                    break;
                case PvpEventKind.Error:
                    Notice = e.Message;
                    // A refused search leaves nothing to wait for.
                    if (Stage == PvpStage.Searching && _state is null) { Search = null; Stage = PvpStage.Idle; }
                    break;
                case PvpEventKind.Pong:
                    if (e.Sent is { } sent) _rttMs = (int)Math.Clamp(Environment.TickCount64 - sent, 0, 9999);
                    if (e.Online is { } n) PlayersOnline = n;
                    break;
            }
        }
        Changed?.Invoke();
    }

    void RebuildLobby()
    {
        if (_state is not { } s) { Lobby = null; return; }
        long now = Environment.TickCount64;
        Lobby = PvpWire.FromWire(s, LocalId,
            id => _heardAt.TryGetValue(id, out var at) && now - at < TalkingMs,
            _muted.Contains);
        if (Load is { } load) Load = load with { Lobby = Lobby };
    }

    void OnTimer()
    {
        bool changed = false;
        lock (_gate)
        {
            long now = Environment.TickCount64;
            var quiet = _heardAt.Where(kv => now - kv.Value >= TalkingMs).Select(kv => kv.Key).ToList();
            foreach (var id in quiet) _heardAt.Remove(id);
            if (quiet.Count > 0) { RebuildLobby(); changed = true; }
        }
        if (changed) Changed?.Invoke();
        // A ping every five seconds keeps the seat's ping and the online count fresh.
        if (Environment.TickCount64 - Interlocked.Read(ref _pingSentAt) > 5000) _ = PingAsync();
    }

    async Task PingAsync()
    {
        long now = Environment.TickCount64;
        Interlocked.Exchange(ref _pingSentAt, now);
        await SendAsync(new PvpCommand(PvpCommandKind.Ping, Sent: now, PingMs: _rttMs));
    }

    async Task SendAsync(PvpCommand command)
    {
        PvpSocket? socket;
        lock (_gate) socket = _socket;
        if (socket is not { IsOpen: true }) return;
        try { await socket.SendAsync(command, _stop.Token); }
        catch (Exception e) when (e is System.Net.WebSockets.WebSocketException or OperationCanceledException or ObjectDisposedException) { }
    }

    void Send(PvpCommand command) => _ = SendAsync(command);

    PvpLoadout WireLoadout(Loadout loadout)
    {
        lock (_gate)
            return PvpWire.ToWire(loadout, _tier, loadout.Preset is { } p ? 120 : _level,
                loadout.Preset is { } preset && Core.Migration.ItemCatalog.Default is { } catalog ? PlayerLook.OfPreset(preset, catalog) : loadout.IsOwn ? _localLook : null);
    }

    // ---- commands ------------------------------------------------------------------------------------------------

    public void QuickMatch(Playlist playlist, Loadout loadout)
    {
        var modes = playlist.Modes.Where(m => !m.NeedsEnginePatch).ToList();
        lock (_gate)
        {
            _loadout = loadout;
            Search = new Search(playlist, loadout, DateTime.UtcNow, 1, modes.Count > 0 ? modes.Min(m => m.Players) : 2, "Collection server");
            Stage = PvpStage.Searching;
            Notice = Online ? null : Notice;
        }
        Send(new PvpCommand(PvpCommandKind.QuickMatch, Modes: modes.Select(m => m.Id).ToArray(), Loadout: WireLoadout(loadout)));
        Changed?.Invoke();
    }

    public void CancelSearch()
    {
        lock (_gate) { if (Stage != PvpStage.Searching) return; Search = null; Stage = PvpStage.Idle; }
        Send(new PvpCommand(PvpCommandKind.CancelSearch));
        Changed?.Invoke();
    }

    public void CreateLobby(LobbySettings settings, Loadout loadout)
    {
        lock (_gate) _loadout = loadout;
        Send(new PvpCommand(PvpCommandKind.Create, Loadout: WireLoadout(loadout), Rules: PvpWire.ToWire(settings)));
    }

    public bool JoinLobby(string code, Loadout loadout)
    {
        code = code.Trim().ToUpperInvariant();
        if (code.Length != 6) return false;
        lock (_gate) _loadout = loadout;
        Send(new PvpCommand(PvpCommandKind.Join, Code: code, Loadout: WireLoadout(loadout)));
        return true;
    }

    public void LeaveLobby()
    {
        lock (_gate) { _state = null; Lobby = null; Load = null; Match = null; Search = null; Stage = PvpStage.Idle; }
        Send(new PvpCommand(PvpCommandKind.Leave));
        Changed?.Invoke();
    }

    public void ChangeSettings(LobbySettings settings) => Send(new PvpCommand(PvpCommandKind.Rules, Rules: PvpWire.ToWire(settings)));

    public void SetLoadout(Loadout loadout)
    {
        lock (_gate) _loadout = loadout;
        if (Lobby != null) Send(new PvpCommand(PvpCommandKind.Loadout, Loadout: WireLoadout(loadout)));
    }

    public void SetReady(bool ready) => Send(new PvpCommand(PvpCommandKind.Ready, Ready: ready));
    public void SetTeam(int team) => Send(new PvpCommand(PvpCommandKind.Team, Team: team));

    public void SetMuted(string playerId, bool muted)
    {
        lock (_gate)
        {
            if (muted) { _muted.Add(playerId); _heardAt.Remove(playerId); }
            else _muted.Remove(playerId);
            RebuildLobby();
        }
        Changed?.Invoke();
    }

    public void SetLocalLook(PlayerLook? look)
    {
        Loadout loadout;
        lock (_gate)
        {
            if (_localLook?.Key == look?.Key) return;
            _localLook = look;
            loadout = _loadout;
        }
        // Your seat carries your look: resend it while you are in a lobby with your own character.
        if (Lobby is { Phase: LobbyPhase.Gathering } && loadout.IsOwn) Send(new PvpCommand(PvpCommandKind.Loadout, Loadout: WireLoadout(loadout)));
    }

    public void Start() => Send(new PvpCommand(PvpCommandKind.Start));

    /// <summary>Backing out of a match, or the match's game closing: the room gathers again with the same seats.</summary>
    public void CancelLoad()
    {
        Interlocked.Exchange(ref _loadCts, null)?.Cancel();
        lock (_gate)
        {
            if (_state is null) return;
            Load = null; Match = null;
            if (Stage == PvpStage.Loading) Stage = PvpStage.InLobby;
        }
        Send(new PvpCommand(PvpCommandKind.Return));
        Changed?.Invoke();
    }

    async Task RunLoaderAsync(IMatchLoader loader, MatchPlan plan, string matchId)
    {
        var cts = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        Interlocked.Exchange(ref _loadCts, cts)?.Cancel();
        // The step (and any problem) belongs to this match only: a later match or leaving the lobby wins.
        void Set(Func<MatchLoad, MatchLoad> change)
        {
            lock (_gate)
            {
                if (Match?.MatchId != matchId || Load is not { } load) return;
                Load = change(load);
            }
            Changed?.Invoke();
        }
        try
        {
            await Task.Yield();
            await loader.RunAsync(plan, new SyncProgress(step => Set(l => l with { Step = step })), cts.Token);
        }
        catch (MatchLoadException e) { Set(l => l with { Step = e.Step, Problem = e.Message }); }
        catch (OperationCanceledException) { }
        catch (Exception e) { Set(l => l with { Problem = "The match couldn't load: " + e.Message }); }
    }

    /// <summary>An IProgress that reports on the calling thread (Progress&lt;T&gt; posts to a context the service lacks).</summary>
    sealed class SyncProgress(Action<MatchLoadStep> report) : IProgress<MatchLoadStep>
    {
        public void Report(MatchLoadStep value) => report(value);
    }

    /// <summary>One Opus packet of your voice to the lobby (everyone, or your team).</summary>
    public void SendVoice(byte[] opus, bool teamOnly)
    {
        PvpSocket? socket;
        lock (_gate) socket = _state is null ? null : _socket;
        if (socket is not { IsOpen: true }) return;
        _ = SendVoiceAsync(socket, opus, teamOnly ? PvpVoice.Team : PvpVoice.Everyone);
    }

    async Task SendVoiceAsync(PvpSocket socket, byte[] opus, byte channel)
    {
        try { await socket.SendVoiceAsync(channel, opus, _stop.Token); }
        catch (Exception e) when (e is System.Net.WebSockets.WebSocketException or OperationCanceledException or ObjectDisposedException) { }
    }

    public void Dispose()
    {
        _timer.Dispose();
        _stop.Cancel();
    }
}
