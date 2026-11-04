using DSCollection.Core.Model;

namespace DSCollection.Core.Online;

public enum SignInState { SignedOut, SigningIn, SignedIn }

/// <summary>How a game is launched from the Multiplayer tab.</summary>
public enum OnlineMode
{
    Offline,
    /// <summary>Yui's Seamless Co-op with the Collection password (party codes, invites).</summary>
    SeamlessCoop,
    /// <summary>The Collection's ds3os server: classic signs, messages and invasions (DS2, DS3).</summary>
    PrivateServer,
}

/// <summary>Inputs the launcher supplies to the multiplayer tab.</summary>
public sealed class MultiplayerHubOptions
{
    public required Uri ServerUrl { get; init; }
    public required string CollectionVersion { get; init; }

    /// <summary>Folder of game files the Collection installs; hashed into the co-op password.</summary>
    public required string ModRoot { get; init; }

    /// <summary>Folder holding each game's exe, for Seamless Co-op detection. Missing games count as not installed.</summary>
    public required IReadOnlyDictionary<Game, string> GameDirectories { get; init; }

    /// <summary>Each game's exe, for the private server mode (ds3os checks its version). Optional.</summary>
    public IReadOnlyDictionary<Game, string> GameExecutables { get; init; } = new Dictionary<Game, string>();

    /// <summary>ds3os Injector.dll in a writable folder (e.g. %LocalAppData%\DSCollection\ds3os). Null disables the private server.</summary>
    public string? Ds3osInjectorPath { get; init; }

    /// <summary>Where the sign-in token lives between launches (per Windows user).</summary>
    public Func<string?> LoadToken { get; init; } = () => null;
    public Action<string?> SaveToken { get; init; } = _ => { };

    /// <summary>Opens the Steam sign-in page in the player's browser.</summary>
    public required Action<string> OpenBrowser { get; init; }
}

/// <summary>
/// Everything the Multiplayer tab shows, kept current from the server's live stream.
/// UI-agnostic: <see cref="Changed"/> fires on any thread, so views marshal to their UI thread.
/// </summary>
public sealed class MultiplayerHub : IAsyncDisposable
{
    private static readonly Game[] AllGames = [Game.Dsr, Game.Ds2, Game.Ds3];

    private readonly MultiplayerHubOptions _options;
    private readonly CollectionServerClient _client;
    private readonly object _lock = new();
    private readonly Dictionary<string, Friend> _friends = new();
    private readonly List<Invite> _invites = new();
    private readonly Dictionary<Game, SeamlessCoopInstall?> _installs = new();
    private readonly Dictionary<Game, OnlineMode> _modes = new();
    private readonly HashSet<Game> _privateServerReady = new();
    private CancellationTokenSource? _listen;
    private Task? _listenLoop;
    private string? _password;

    public MultiplayerHub(MultiplayerHubOptions options, CollectionServerClient? client = null)
    {
        _options = options;
        _client = client ?? new CollectionServerClient(options.ServerUrl);
        RefreshInstalls();
    }

    public event Action? Changed;

    public SignInState SignInState { get; private set; }
    public Profile? Me { get; private set; }

    /// <summary>True while the live stream is connected, i.e. friends see you as online.</summary>
    public bool Connected { get; private set; }

    /// <summary>Last problem worth showing the player, cleared by the next success.</summary>
    public string? Error { get; private set; }

    public string? PartyCode { get; private set; }

    public string CollectionVersion => _options.CollectionVersion;

    /// <summary>Online friends first, then offline friends, requests to you, requests you sent.</summary>
    public IReadOnlyList<Friend> Friends
    {
        get
        {
            lock (_lock)
                return _friends.Values
                    .OrderBy(f => f.State switch
                    {
                        FriendState.Friends when f.Presence is not null => 0,
                        FriendState.Friends => 1,
                        FriendState.Incoming => 2,
                        _ => 3,
                    })
                    .ThenBy(f => f.Profile.DisplayName, StringComparer.CurrentCultureIgnoreCase)
                    .ToList();
        }
    }

    public IReadOnlyList<Invite> Invites
    {
        get { lock (_lock) return _invites.ToList(); }
    }

    // ---- Games ---------------------------------------------------------------------------

    public SeamlessCoopInstall? InstallFor(Game game) { lock (_lock) return _installs.GetValueOrDefault(game); }

    public OnlineMode ModeFor(Game game) { lock (_lock) return _modes.GetValueOrDefault(game); }

    public bool IsOnline(Game game) => ModeFor(game) != OnlineMode.Offline;

    /// <summary>Whether <paramref name="mode"/> can be picked for <paramref name="game"/> right now.</summary>
    public bool CanUse(Game game, OnlineMode mode)
    {
        lock (_lock)
            return mode switch
            {
                OnlineMode.Offline => true,
                OnlineMode.SeamlessCoop => _installs.GetValueOrDefault(game) is not null,
                OnlineMode.PrivateServer => _privateServerReady.Contains(game),
                _ => false,
            };
    }

    /// <summary>
    /// Re-checks every game for Seamless Co-op and for a ds3os-supported exe; games that lose
    /// their mode drop back to offline.
    /// </summary>
    public void RefreshInstalls()
    {
        lock (_lock)
        {
            var injector = _options.Ds3osInjectorPath is { } path && File.Exists(path);
            foreach (var game in AllGames)
            {
                _installs[game] = _options.GameDirectories.TryGetValue(game, out var dir)
                    ? SeamlessCoopInstall.Detect(game, dir)
                    : null;

                if (injector && game != Game.Dsr
                    && _options.GameExecutables.TryGetValue(game, out var exe) && File.Exists(exe)
                    && SafeCheckExe(game, exe))
                    _privateServerReady.Add(game);
                else
                    _privateServerReady.Remove(game);

                var mode = _modes.GetValueOrDefault(game);
                if ((mode == OnlineMode.SeamlessCoop && _installs[game] is null)
                    || (mode == OnlineMode.PrivateServer && !_privateServerReady.Contains(game)))
                    _modes.Remove(game);
            }
        }
        RaiseChanged();
    }

    /// <summary>Picks how a game plays. Returns false (and changes nothing) when that mode isn't available.</summary>
    public bool SetMode(Game game, OnlineMode mode)
    {
        if (!CanUse(game, mode))
            return false;
        lock (_lock)
            _modes[game] = mode;
        RaiseChanged();
        return true;
    }

    /// <summary>Seamless Co-op on or off. Kept for callers that only know co-op.</summary>
    public bool SetOnline(Game game, bool online) =>
        SetMode(game, online ? OnlineMode.SeamlessCoop : OnlineMode.Offline);

    /// <summary>
    /// The co-op session for launching <paramref name="game"/>, or null unless the game is set to
    /// Seamless Co-op. Hashes the mod files the first time, so call it off the UI thread.
    /// </summary>
    public SeamlessCoopSession? CreateSession(Game game)
    {
        SeamlessCoopInstall? install;
        lock (_lock)
            install = _modes.GetValueOrDefault(game) == OnlineMode.SeamlessCoop ? _installs.GetValueOrDefault(game) : null;
        if (install is null)
            return null;
        return new SeamlessCoopSession(install, Online.PartyCode.Apply(Password(), PartyCode));
    }

    /// <summary>
    /// Everything needed to start <paramref name="game"/> in its current mode, as a delegate for
    /// GameBooter: null means launch offline as usual. For the private server this asks the
    /// Collection server for admission first, so call it right before launching. Throws
    /// <see cref="CollectionServerException"/> or <see cref="InvalidOperationException"/> with a
    /// message safe to show the player.
    /// </summary>
    public async Task<Func<System.Diagnostics.Process>?> PrepareLaunchAsync(Game game, CancellationToken ct = default)
    {
        switch (ModeFor(game))
        {
            case OnlineMode.SeamlessCoop:
                var session = await Task.Run(() => CreateSession(game), ct).ConfigureAwait(false);
                return session is null ? null : session.Launch;

            case OnlineMode.PrivateServer:
                if (SignInState != SignInState.SignedIn)
                    throw new InvalidOperationException("Sign in with Steam to use the private server.");
                if (!OperatingSystem.IsWindows())
                    throw new PlatformNotSupportedException("The private server needs Windows.");
                var password = await Task.Run(Password, ct).ConfigureAwait(false);
                var join = await _client.JoinDs3osAsync(game, password, ct).ConfigureAwait(false);
                var exe = _options.GameExecutables[game];
                var launcher = new Ds3osLauncher(_options.Ds3osInjectorPath!);
                return () => OperatingSystem.IsWindows()
                    ? launcher.Launch(game, exe, join)
                    : throw new PlatformNotSupportedException("The private server needs Windows.");

            default:
                return null;
        }
    }

    /// <summary>The save file a game uses in its current mode, for the launcher's save sync.</summary>
    public string SavePathFor(Game game, string retailSavePath) => ModeFor(game) switch
    {
        OnlineMode.SeamlessCoop => SeamlessCoopSession.CoopSavePath(retailSavePath),
        OnlineMode.PrivateServer => Ds3osLauncher.SavePath(retailSavePath),
        _ => retailSavePath,
    };

    private string Password() =>
        _password ??= CollectionPassword.FromModFiles(_options.CollectionVersion, _options.ModRoot);

    private static bool SafeCheckExe(Game game, string exe)
    {
        try { return Ds3osLauncher.CheckExe(game, exe) is not null; }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    // ---- Party ---------------------------------------------------------------------------

    public string CreateParty()
    {
        PartyCode = Online.PartyCode.New();
        RaiseChanged();
        _ = PublishPresenceAsync(null, null);
        return PartyCode;
    }

    /// <summary>Joins a party by code. Returns false and leaves the party unchanged when the code is invalid.</summary>
    public bool JoinParty(string code)
    {
        var normalized = Online.PartyCode.Normalize(code);
        if (normalized is null)
            return false;
        PartyCode = normalized;
        RaiseChanged();
        _ = PublishPresenceAsync(null, null);
        return true;
    }

    /// <summary>Back to the open Collection pool.</summary>
    public void LeaveParty()
    {
        PartyCode = null;
        RaiseChanged();
        _ = PublishPresenceAsync(null, null);
    }

    public void AcceptInvite(Invite invite)
    {
        lock (_lock)
            _invites.Remove(invite);
        JoinParty(invite.PartyCode);
        if (Enum.TryParse<Game>(invite.Game, out var game))
            SetOnline(game, true);
    }

    public void DismissInvite(Invite invite)
    {
        lock (_lock)
            _invites.Remove(invite);
        RaiseChanged();
    }

    // ---- Sign-in -------------------------------------------------------------------------

    /// <summary>Signs back in with the saved token, if any, and starts the live stream.</summary>
    public async Task StartAsync(CancellationToken ct = default)
    {
        var token = _options.LoadToken();
        if (token is null)
            return;
        _client.Token = token;
        await Try(async () =>
        {
            Me = await _client.GetMeAsync(ct);
            await OnSignedInAsync(ct);
        }, onUnauthorized: SignOut);
    }

    public async Task SignInWithSteamAsync(CancellationToken ct = default)
    {
        SignInState = SignInState.SigningIn;
        RaiseChanged();
        await Try(async () =>
        {
            var start = await _client.StartSteamSignInAsync(ct);
            _options.OpenBrowser(start.BrowserUrl);
            var result = await _client.CompleteSteamSignInAsync(start, ct: ct);
            _options.SaveToken(result.Token);
            Me = result.Profile;
            await OnSignedInAsync(ct);
        });
        if (SignInState == SignInState.SigningIn)
        {
            SignInState = SignInState.SignedOut;
            RaiseChanged();
        }
    }

    public void SignOut()
    {
        StopListening();
        _client.SignOut();
        _options.SaveToken(null);
        lock (_lock)
        {
            _friends.Clear();
            _invites.Clear();
        }
        Me = null;
        SignInState = SignInState.SignedOut;
        Connected = false;
        RaiseChanged();
    }

    // ---- PvP ------------------------------------------------------------------------------

    /// <summary>Opens the PvP socket (Arena matchmaking and voice) as the signed-in player.</summary>
    public Task<PvpSocket> ConnectPvpAsync(CancellationToken ct = default) =>
        SignInState == SignInState.SignedIn ? _client.ConnectPvpAsync(ct) : throw new InvalidOperationException("Sign in first.");

    // ---- Friends -------------------------------------------------------------------------

    public Task SetDisplayNameAsync(string name, CancellationToken ct = default) =>
        Try(async () => Me = await _client.SetDisplayNameAsync(name, ct));

    public Task AddFriendAsync(string friendCode, CancellationToken ct = default) =>
        Try(async () => Upsert(await _client.AddFriendAsync(friendCode, ct)));

    public Task AcceptFriendAsync(Friend friend, CancellationToken ct = default) =>
        Try(async () => Upsert(await _client.AcceptFriendAsync(friend.Profile.SteamId, ct)));

    public Task RemoveFriendAsync(Friend friend, CancellationToken ct = default) =>
        Try(async () =>
        {
            await _client.RemoveFriendAsync(friend.Profile.SteamId, ct);
            lock (_lock)
                _friends.Remove(friend.Profile.SteamId);
        });

    /// <summary>Invites an online friend into your party, creating one first if you're not in one.</summary>
    public Task InviteAsync(Friend friend, Game game, CancellationToken ct = default) =>
        Try(async () =>
        {
            var code = PartyCode ?? CreateParty();
            await _client.InviteAsync(friend.Profile.SteamId, code, game.ToString(), ct);
        });

    /// <summary>Tell friends what you're doing. Game null = in the launcher.</summary>
    public Task PublishPresenceAsync(Game? game, string? area, CancellationToken ct = default) =>
        SignInState != SignInState.SignedIn
            ? Task.CompletedTask
            : Try(() => _client.UpdatePresenceAsync(
                new PresenceUpdate(game?.ToString(), area, _options.CollectionVersion, PartyCode is not null), ct));

    /// <summary>Applies one live event. Public so views and tests can feed events directly.</summary>
    public void Apply(LiveEvent evt)
    {
        lock (_lock)
        {
            switch (evt.Kind)
            {
                case LiveEventKind.FriendUpdated when evt.Friend is not null:
                    _friends[evt.Friend.Profile.SteamId] = evt.Friend;
                    break;
                case LiveEventKind.FriendRemoved when evt.SteamId is not null:
                    _friends.Remove(evt.SteamId);
                    break;
                case LiveEventKind.InviteReceived when evt.Invite is not null:
                    _invites.RemoveAll(i => i.From.SteamId == evt.Invite.From.SteamId);
                    _invites.Add(evt.Invite);
                    break;
            }
        }
        RaiseChanged();
    }

    public async ValueTask DisposeAsync()
    {
        StopListening();
        if (_listenLoop is not null)
            await _listenLoop.ConfigureAwait(false);
        _client.Dispose();
    }

    // ---- Plumbing ------------------------------------------------------------------------

    private async Task OnSignedInAsync(CancellationToken ct)
    {
        var friends = await _client.GetFriendsAsync(ct);
        lock (_lock)
        {
            _friends.Clear();
            foreach (var f in friends)
                _friends[f.Profile.SteamId] = f;
        }
        SignInState = SignInState.SignedIn;
        StartListening();
        await PublishPresenceAsync(null, null, ct);
    }

    private void Upsert(Friend friend)
    {
        lock (_lock)
            _friends[friend.Profile.SteamId] = friend;
    }

    private void StartListening()
    {
        StopListening();
        _listen = new CancellationTokenSource();
        _listenLoop = ListenLoopAsync(_listen.Token);
    }

    private void StopListening()
    {
        _listen?.Cancel();
        _listen = null;
    }

    /// <summary>Keeps the live stream open, reconnecting with backoff (2s up to 60s).</summary>
    private async Task ListenLoopAsync(CancellationToken ct)
    {
        var delay = TimeSpan.FromSeconds(2);
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var stream = _client.ListenAsync(ct, onConnected: () =>
                {
                    delay = TimeSpan.FromSeconds(2);
                    SetConnected(true);
                });
                await foreach (var evt in stream.ConfigureAwait(false))
                    Apply(evt);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (CollectionServerException e) when (e.Status == System.Net.HttpStatusCode.Unauthorized)
            {
                SignOut();
                break;
            }
            catch (Exception)
            {
                // Server unreachable; retry below.
            }

            SetConnected(false);
            try { await Task.Delay(delay, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
            delay = TimeSpan.FromSeconds(Math.Min(60, delay.TotalSeconds * 2));

            // Friends' presence may have changed while we were away.
            try
            {
                var friends = await _client.GetFriendsAsync(ct).ConfigureAwait(false);
                lock (_lock)
                {
                    _friends.Clear();
                    foreach (var f in friends)
                        _friends[f.Profile.SteamId] = f;
                }
            }
            catch (Exception) when (!ct.IsCancellationRequested)
            {
            }
        }
        SetConnected(false);
    }

    private void SetConnected(bool connected)
    {
        if (Connected == connected)
            return;
        Connected = connected;
        RaiseChanged();
    }

    private async Task Try(Func<Task> action, Action? onUnauthorized = null)
    {
        try
        {
            await action().ConfigureAwait(false);
            Error = null;
        }
        catch (CollectionServerException e) when (e.Status == System.Net.HttpStatusCode.Unauthorized && onUnauthorized is not null)
        {
            onUnauthorized();
            Error = e.Message;
        }
        catch (CollectionServerException e)
        {
            Error = e.Message;
        }
        catch (HttpRequestException)
        {
            Error = "Can't reach the Collection server.";
        }
        catch (OperationCanceledException)
        {
        }
        RaiseChanged();
    }

    private void RaiseChanged() => Changed?.Invoke();
}
