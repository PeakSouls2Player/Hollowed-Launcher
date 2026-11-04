namespace DSCollection.Launcher.Model.Pvp;

/// <summary>
/// The PvP flow without a server: Quick Match finds stand-in players, custom lobbies fill and ready up on their own, and a
/// started match walks the loading steps and comes back to the lobby (no game is started). Used until a Collection server
/// is hosted, for screenshots, and by the tests. <see cref="Tick"/> advances it by half a second; with
/// <c>autoTick</c> a timer calls it.
/// </summary>
public sealed class PreviewPvpService : IPvpService
{
    static readonly string[] Names =
    [
        "AshenWanderer", "Hollow_Knight77", "PraiseTheSun", "Lordvessel", "GreatGreyWolf", "RingedKnight", "CinderLord",
        "Pyre_Witch", "DrangleicSoldier", "OnionBro", "Parry_God", "MoonlightBlade", "UndeadMerchant", "Pilgrim_of_Ash",
    ];

    readonly object _gate = new();
    readonly Random _rng;
    readonly Timer? _timer;
    int _tick, _nextName;
    string _localName;
    int _localTier, _localLevel;

    public event Action? Changed;

    public PvpStage Stage { get; private set; }
    public Search? Search { get; private set; }
    public Lobby? Lobby { get; private set; }
    public MatchLoad? Load { get; private set; }
    public bool Online => false;
    public int PlayersOnline { get; private set; } = 42;
    public string? Notice => null;

    /// <summary>Stand-ins have no voice: only their talking light flickers.</summary>
    public event Action<string, byte[]>? VoiceReceived { add { } remove { } }
    public void SendVoice(byte[] opus, bool teamOnly) { }

    public PreviewPvpService(string localName, int localTier, int localLevel, bool autoTick = true, int seed = 7)
    {
        _localName = localName;
        _localTier = localTier;
        _localLevel = localLevel;
        _rng = new Random(seed);
        if (autoTick) _timer = new Timer(_ => Tick(), null, 500, 500);
    }

    public void SetLocal(string name, int tier, int level)
    {
        lock (_gate) { _localName = name; _localTier = tier; _localLevel = level; }
    }

    public void Dispose() => _timer?.Dispose();

    const string LocalId = "local";

    LobbyPlayer LocalPlayer(int team, Loadout loadout, bool host) =>
        new(LocalId, _localName, team, loadout, host, host, _localTier, _localLevel, 0) { Look = loadout.Preset is { } p ? LookOf(p) : _localLook };

    PlayerLook? _localLook;

    static PlayerLook? LookOf(PresetClass preset) =>
        DSCollection.Core.Migration.ItemCatalog.Default is { } catalog ? PlayerLook.OfPreset(preset, catalog) : null;

    public void SetLocalLook(PlayerLook? look)
    {
        lock (_gate) _localLook = look;
        UpdateLocal(p => p.Loadout.IsOwn ? p with { Look = look } : p);
    }

    LobbyPlayer StandIn(int team, LobbySettings rules)
    {
        string name = Names[_nextName++ % Names.Length];
        var loadout = rules.Mode.Bosses ? RandomBoss()
            : rules.Loadouts == LoadoutRule.OwnOnly || (rules.Loadouts == LoadoutRule.Any && _rng.Next(2) == 0)
            ? Loadout.Own : new Loadout(PresetClasses.All[_rng.Next(PresetClasses.All.Count)].Id);
        // A stand-in's "own character" wears a random preset's gear, so the stage has someone to draw.
        var wears = loadout.Preset ?? PresetClasses.All[_rng.Next(PresetClasses.All.Count)];
        return new LobbyPlayer("p" + _nextName, name, team, loadout, false, false, Math.Clamp(_localTier + _rng.Next(-1, 2), 1, 10),
            loadout.IsOwn ? 80 + _rng.Next(70) : 120, 18 + _rng.Next(70))
        { Look = LookOf(wears) };
    }

    static string NewCode(Random rng)
    {
        const string letters = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
        return new string(Enumerable.Range(0, 6).Select(_ => letters[rng.Next(letters.Length)]).ToArray());
    }

    // ---- commands -------------------------------------------------------------------------------------------------

    public void QuickMatch(Playlist playlist, Loadout loadout)
    {
        lock (_gate)
        {
            var mode = playlist.Modes.Where(m => !m.NeedsEnginePatch).OrderBy(_ => _rng.Next()).First();
            Search = new Search(playlist, loadout, DateTime.UtcNow, 1, mode.Players, "Europe West");
            _searchMode = mode;
            Stage = PvpStage.Searching;
            Lobby = null;
            Load = null;
        }
        Changed?.Invoke();
    }

    MatchMode? _searchMode;

    public void CancelSearch()
    {
        lock (_gate) { if (Stage != PvpStage.Searching) return; Search = null; Stage = PvpStage.Idle; }
        Changed?.Invoke();
    }

    public void CreateLobby(LobbySettings settings, Loadout loadout)
    {
        lock (_gate)
        {
            Lobby = new Lobby(NewCode(_rng), settings, [LocalPlayer(0, loadout, host: true)], LobbyPhase.Gathering, LocalId);
            Stage = PvpStage.InLobby;
            Search = null;
            Load = null;
            _fillAt = _tick + 3;
        }
        Changed?.Invoke();
    }

    int _fillAt;

    public bool JoinLobby(string code, Loadout loadout)
    {
        code = code.Trim().ToUpperInvariant();
        if (code.Length != 6) return false;
        lock (_gate)
        {
            var rules = new LobbySettings { ModeId = "2v2", ArenaId = ArenaCatalog.All.FirstOrDefault()?.Id ?? ArenaCatalog.Random, Private = true };
            var host = StandIn(0, rules) with { Host = true, Ready = true };
            var players = new List<LobbyPlayer> { host, StandIn(1, rules) };
            var lobby = new Lobby(code, rules, players, LobbyPhase.Gathering, LocalId);
            players.Add(LocalPlayer(lobby.OpenTeam(), loadout, host: false));
            Lobby = lobby with { Players = players };
            Stage = PvpStage.InLobby;
            _fillAt = _tick + 4;
        }
        Changed?.Invoke();
        return true;
    }

    public void LeaveLobby()
    {
        lock (_gate) { Lobby = null; Load = null; Search = null; Stage = PvpStage.Idle; }
        Changed?.Invoke();
    }

    public void ChangeSettings(LobbySettings settings)
    {
        lock (_gate)
        {
            if (Lobby is not { IsHost: true, Phase: LobbyPhase.Gathering } lobby) return;
            var players = settings.ModeId != lobby.Settings.ModeId ? Lobby.Reseat(lobby.Players, settings.Mode) : lobby.Players;
            // Stand-ins beyond the new capacity leave; changed rules un-ready everyone but the host.
            players = players.Where(p => p.Team >= 0 || p.Id == LocalId).Take(settings.Mode.Players).Select(p => p with { Ready = p.Host || (p.Ready && settings == lobby.Settings) }).ToList();
            Lobby = lobby with { Settings = settings, Players = players };
            _fillAt = _tick + 3;
        }
        Changed?.Invoke();
    }

    public void SetLoadout(Loadout loadout) => UpdateLocal(p => p with { Loadout = loadout, Ready = p.Host, Look = loadout.Preset is { } pr ? LookOf(pr) : _localLook });
    public void SetReady(bool ready) => UpdateLocal(p => p with { Ready = ready || p.Host });

    public void SetTeam(int team)
    {
        lock (_gate)
        {
            if (Lobby is not { Phase: LobbyPhase.Gathering } lobby || lobby.Settings.Mode.FreeForAll) return;
            if (team < 0 || team >= lobby.Settings.Mode.Teams || lobby.OnTeam(team).Count() >= lobby.Settings.Mode.TeamSizes[team]) return;
        }
        UpdateLocal(p => p with { Team = team, Ready = p.Host });
    }

    public void SetMuted(string playerId, bool muted)
    {
        lock (_gate)
        {
            if (Lobby is not { } lobby) return;
            Lobby = lobby with { Players = lobby.Players.Select(p => p.Id == playerId ? p with { Muted = muted, Talking = p.Talking && !muted } : p).ToList() };
        }
        Changed?.Invoke();
    }

    void UpdateLocal(Func<LobbyPlayer, LobbyPlayer> change)
    {
        lock (_gate)
        {
            if (Lobby is not { Phase: LobbyPhase.Gathering } lobby) return;
            Lobby = lobby with { Players = lobby.Players.Select(p => p.Id == LocalId ? change(p) : p).ToList() };
        }
        Changed?.Invoke();
    }

    public void Start()
    {
        lock (_gate)
        {
            if (Lobby is not { IsHost: true, Phase: LobbyPhase.Gathering } lobby || lobby.StartBlocker() is not null) return;
            Lobby = lobby with { Phase = LobbyPhase.Countdown, Countdown = 5 };
            _countAt = _tick + 2;
        }
        Changed?.Invoke();
    }

    int _countAt, _stepAt;

    public void CancelLoad()
    {
        lock (_gate)
        {
            if (Stage != PvpStage.Loading || Lobby is not { } lobby) return;
            Load = null;
            Stage = PvpStage.InLobby;
            Lobby = lobby with { Phase = LobbyPhase.Gathering, Players = lobby.Players.Select(p => p with { Ready = p.Host }).ToList() };
        }
        Changed?.Invoke();
    }

    // ---- time ----------------------------------------------------------------------------------------------------

    /// <summary>Half a second passes: searches find players, lobbies fill and ready up, countdowns and loads advance.</summary>
    public void Tick()
    {
        bool changed;
        lock (_gate)
        {
            _tick++;
            changed = Stage switch
            {
                PvpStage.Searching => TickSearch(),
                PvpStage.InLobby => TickLobby(),
                PvpStage.Loading => TickLoad(),
                _ => false,
            };
            if (_tick % 8 == 0) { PlayersOnline = Math.Max(12, PlayersOnline + _rng.Next(-3, 4)); changed = true; }
        }
        if (changed) Changed?.Invoke();
    }

    bool TickSearch()
    {
        if (Search is not { } s || _searchMode is not { } mode) return false;
        if (s.Found < s.Needed)
        {
            if (_rng.Next(3) == 0) return false;
            Search = s with { Found = s.Found + 1 };
            return true;
        }
        // Everyone found: a public lobby with the rules of the playlist, every player ready, the countdown running.
        var rules = new LobbySettings { ModeId = mode.Id, ArenaId = ArenaCatalog.Random, Private = false, Loadouts = LoadoutRule.Any };
        var players = new List<LobbyPlayer>();
        var lobby = new Lobby(NewCode(_rng), rules, players, LobbyPhase.Countdown, LocalId) { Countdown = 5 };
        var host = StandIn(0, rules) with { Host = true, Ready = true };
        players.Add(host);
        players.Add(LocalPlayer(Seat(players, mode), s.Loadout, host: false) with { Ready = true });
        while (players.Count < mode.Players) players.Add(StandIn(Seat(players, mode), rules) with { Ready = true });
        Lobby = lobby with { Players = players };
        Search = null;
        Stage = PvpStage.InLobby;
        _countAt = _tick + 2;
        return true;
    }

    static int Seat(List<LobbyPlayer> players, MatchMode mode)
    {
        for (int t = 0; t < mode.Teams; t++)
            if (players.Count(p => p.Team == t) < mode.TeamSizes[t]) return t;
        return -1;
    }

    bool TickLobby()
    {
        if (Lobby is not { } lobby) return false;
        bool changed = false;
        // Voice: stand-ins start and stop talking now and then.
        if (lobby.Settings.Voice != VoiceChannel.Off && _rng.Next(3) == 0)
        {
            var others = lobby.Players.Where(p => p.Id != LocalId && !p.Muted).ToList();
            if (others.Count > 0)
            {
                var who = others[_rng.Next(others.Count)];
                lobby = lobby with { Players = lobby.Players.Select(p => p.Id == who.Id ? p with { Talking = !p.Talking } : p).ToList() };
                changed = true;
            }
        }
        if (lobby.Phase == LobbyPhase.Gathering && _tick >= _fillAt)
        {
            int open = lobby.OpenTeam();
            var notReady = lobby.Players.FirstOrDefault(p => !p.Ready && p.Id != LocalId);
            if (open >= 0 && !lobby.Settings.Mode.NeedsEnginePatch)
            {
                lobby = lobby with { Players = [.. lobby.Players, StandIn(open, lobby.Settings)] };
                _fillAt = _tick + 2 + _rng.Next(3);
                changed = true;
            }
            else if (notReady is not null)
            {
                lobby = lobby with { Players = lobby.Players.Select(p => p.Id == notReady.Id ? p with { Ready = true, Loadout = lobby.Settings.Allows(p.Loadout) ? p.Loadout : Fit(lobby.Settings) } : p).ToList() };
                _fillAt = _tick + 1 + _rng.Next(2);
                changed = true;
            }
            else if (!lobby.IsHost && lobby.StartBlocker() is null && lobby.Local?.Ready == true)
            {
                lobby = lobby with { Phase = LobbyPhase.Countdown, Countdown = 5 };
                _countAt = _tick + 2;
                changed = true;
            }
        }
        if (lobby.Phase == LobbyPhase.Countdown && _tick >= _countAt)
        {
            _countAt = _tick + 2;
            if (lobby.Countdown > 1) lobby = lobby with { Countdown = lobby.Countdown - 1 };
            else
            {
                lobby = lobby with { Phase = LobbyPhase.Loading, Countdown = 0 };
                var suits = ArenaCatalog.All.Where(a => a.Suits(lobby.Settings.Mode)).ToList();
                var arena = lobby.Settings.Arena ?? (suits.Count > 0 ? suits[_rng.Next(suits.Count)] : null);
                Load = new MatchLoad(lobby, arena, MatchLoadStep.Mounting);
                Stage = PvpStage.Loading;
                _stepAt = _tick + 3;
            }
            changed = true;
        }
        Lobby = lobby;
        return changed;
    }

    /// <summary>A stand-in's boss: one from the first game with bosses (a match runs one game).</summary>
    Loadout RandomBoss()
    {
        var pool = BossRoster.PlayableGames.Select(g => BossRoster.Of(g).ToList()).FirstOrDefault() ?? [];
        return pool.Count == 0 ? Loadout.Own : new Loadout(null, pool[_rng.Next(pool.Count)].Id);
    }

    Loadout Fit(LobbySettings rules) => rules.Mode.Bosses ? RandomBoss() : rules.Loadouts == LoadoutRule.OwnOnly ? Loadout.Own : new Loadout(PresetClasses.All[_rng.Next(PresetClasses.All.Count)].Id);

    bool TickLoad()
    {
        if (Load is not { } load || _tick < _stepAt) return false;
        _stepAt = _tick + 3;
        int i = Array.IndexOf(MatchLoadSteps.Order, load.Step);
        if (i >= 0 && i + 1 < MatchLoadSteps.Order.Length) { Load = load with { Step = MatchLoadSteps.Order[i + 1] }; return true; }
        if (load.Step != MatchLoadStep.Done)
        {
            Load = load with { Step = MatchLoadStep.Done, Problem = "Preview only: no game is started until a Collection server is hosted." };
            _stepAt = _tick + 6;
            return true;
        }
        // The preview's "match" ends here: back to the lobby, everyone un-readied.
        CancelLoadLocked();
        return true;
    }

    void CancelLoadLocked()
    {
        if (Lobby is not { } lobby) return;
        Load = null;
        Stage = PvpStage.InLobby;
        Lobby = lobby with { Phase = LobbyPhase.Gathering, Players = lobby.Players.Select(p => p with { Ready = p.Host }).ToList() };
        _fillAt = _tick + 3;
    }
}
