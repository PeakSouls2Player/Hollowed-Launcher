using DSCollection.Core.Model;
using DSCollection.Core.Online;
using Godot;

namespace DSCollection.Launcher.Multiplayer;

/// <summary>
/// The launcher's Multiplayer tab: sign-in, per-game online switch, party codes, invites and
/// the friends list. Fills its parent; all state lives in <see cref="MultiplayerHub"/>.
/// Call <see cref="Initialize"/> before adding it to the tree, or it falls back to a local test server.
/// </summary>
public partial class MultiplayerTab : Control
{
    private static readonly (Game Game, string Name, string NexusUrl)[] Games =
    [
        (Game.Dsr, "Dark Souls Remastered", "https://www.nexusmods.com/darksoulsremastered/mods/899"),
        (Game.Ds2, "Dark Souls II: Scholar of the First Sin", "https://www.nexusmods.com/darksouls2/search/?gsearch=seamless+co-op"),
        (Game.Ds3, "Dark Souls III", "https://www.nexusmods.com/darksouls3/mods/1895"),
    ];

    private static readonly (OnlineMode Mode, string Label, string Unavailable)[] Modes =
    [
        (OnlineMode.Offline, "Offline", ""),
        (OnlineMode.SeamlessCoop, "Co-op (Seamless)", "Install Seamless Co-op for this game first."),
        (OnlineMode.PrivateServer, "Private server", "Needs the Collection's ds3os files and the latest game version from Steam."),
    ];

    private MultiplayerHub? _hub;
    private bool _refreshQueued;

    private Label _status = null!;
    private Label _error = null!;
    private VBoxContainer _account = null!;
    private VBoxContainer _games = null!;
    private VBoxContainer _party = null!;
    private VBoxContainer _invites = null!;
    private VBoxContainer _friends = null!;
    private LineEdit _joinCode = null!;
    private LineEdit _friendCode = null!;

    /// <summary>The hub, for the launcher's Play button: await Hub.PrepareLaunchAsync(game) is null when the game is offline; save sync uses Hub.SavePathFor.</summary>
    public MultiplayerHub Hub => _hub ?? throw new InvalidOperationException("Not initialized.");

    public void Initialize(MultiplayerHubOptions options) => _hub = new MultiplayerHub(options);

    /// <summary>
    /// The party stage (set before the tab enters the tree): you and your co-op partners standing in your own gear, the
    /// others as white phantoms, with open seats up to Seamless Co-op's six. Party members join it once the Collection
    /// server reports them; until then it is you and five open seats.
    /// </summary>
    public DSCollection.Launcher.UI.Pvp.PartyLineup? Lineup { get; set; }

    /// <summary>Seamless Co-op's world holds six players.</summary>
    private const int CoopSeats = 6;

    private Control PartyStage(float height)
    {
        var box = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        box.AddThemeConstantOverride("separation", 6);
        box.AddChild(new Label { Text = "YOUR PARTY", ThemeTypeVariation = "Caption" });
        if (Lineup is { } lineup)
        {
            lineup.GetParent()?.RemoveChild(lineup);
            lineup.StageHeight = height;
            lineup.AvailableWidth = 1100;
            var seats = new List<DSCollection.Launcher.UI.Pvp.PartyLineup.Seat?> { lineup.You(_hub?.PartyCode is { } code ? $"Host · party {code}" : "Host") };
            while (seats.Count < CoopSeats) seats.Add(null);
            lineup.Show([new DSCollection.Launcher.UI.Pvp.PartyLineup.Group(null, new Color(0.86f, 0.88f, 0.92f), seats)]);
            box.AddChild(lineup);
        }
        return box;
    }

    public override void _Ready()
    {
        _hub ??= new MultiplayerHub(LocalTestOptions());
        SetAnchorsPreset(LayoutPreset.FullRect);
        // No Collection server set up yet (multiplayer is paused for launch): a finished page that says so, not the
        // sign-in and party controls pointing at a test server on this PC. The hub still runs so travel stays offline.
        if (!ServerConfigured)
        {
            BuildComingSoon();
            _ = _hub.StartAsync();
            return;
        }
        BuildLayout();
        _hub.Changed += QueueRefresh;
        Refresh();
        _ = _hub.StartAsync();
    }

    public override void _ExitTree()
    {
        if (_hub is null)
            return;
        _hub.Changed -= QueueRefresh;
        _ = _hub.DisposeAsync().AsTask();
    }

    // ---- Layout --------------------------------------------------------------------------

    private void BuildLayout()
    {
        var margin = new MarginContainer();
        margin.SetAnchorsPreset(LayoutPreset.FullRect);
        foreach (var side in new[] { "left", "right", "top", "bottom" })
            margin.AddThemeConstantOverride($"margin_{side}", side is "left" or "right" ? 96 : side == "top" ? 36 : 28);
        AddChild(margin);

        var root = new VBoxContainer();
        root.AddThemeConstantOverride("separation", 18);
        margin.AddChild(root);

        // Same header as the launcher's other pages: caption, title, one italic line.
        var header = new HBoxContainer();
        var titles = new VBoxContainer();
        titles.AddThemeConstantOverride("separation", 0);
        titles.AddChild(new Label { Text = "PLAY TOGETHER", ThemeTypeVariation = "Caption" });
        titles.AddChild(new Label { Text = "Online", ThemeTypeVariation = "TitleLabel" });
        titles.AddChild(new Label { Text = "Co-op and the private server, only ever with other Collection players on the same version.", ThemeTypeVariation = "ItalicLabel" });
        header.AddChild(titles);
        header.AddChild(new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill });
        _status = new Label { ThemeTypeVariation = "Caption", SizeFlagsVertical = SizeFlags.ShrinkBegin, MouseFilter = MouseFilterEnum.Pass };
        header.AddChild(_status);
        root.AddChild(header);

        _error = new Label { Modulate = new Color(1f, 0.55f, 0.45f), AutowrapMode = TextServer.AutowrapMode.WordSmart, Visible = false };
        root.AddChild(_error);
        root.AddChild(PartyStage(220));

        var columns = new HBoxContainer { SizeFlagsVertical = SizeFlags.ExpandFill };
        columns.AddThemeConstantOverride("separation", 24);
        root.AddChild(columns);

        var left = Column(columns);
        _account = Section(left, "Account");
        _games = Section(left, "Play online");
        _party = Section(left, "Party");
        _invites = Section(left, "Invites");

        var right = Column(columns);
        var friendsBox = Section(right, "Friends");
        var add = new HBoxContainer();
        _friendCode = new LineEdit { PlaceholderText = "Friend code", SizeFlagsHorizontal = SizeFlags.ExpandFill, MaxLength = 8 };
        _friendCode.TextSubmitted += _ => AddFriend();
        add.AddChild(_friendCode);
        add.AddChild(MakeButton("Add friend", AddFriend));
        friendsBox.AddChild(add);
        _friends = new VBoxContainer();
        friendsBox.AddChild(_friends);

        _joinCode = new LineEdit { PlaceholderText = "Party code", MaxLength = 7, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _joinCode.TextSubmitted += _ => JoinParty();
    }

    /// <summary>True when a Collection server is configured (DSC_SERVER); the default is a test server on this PC.</summary>
    private static bool ServerConfigured => System.Environment.GetEnvironmentVariable("DSC_SERVER") is { Length: > 0 };

    private void BuildComingSoon()
    {
        var margin = new MarginContainer();
        margin.SetAnchorsPreset(LayoutPreset.FullRect);
        foreach (var side in new[] { "left", "right", "top", "bottom" })
            margin.AddThemeConstantOverride($"margin_{side}", side is "left" or "right" ? 96 : side == "top" ? 36 : 28);
        AddChild(margin);
        var root = new VBoxContainer();
        root.AddThemeConstantOverride("separation", 0);
        margin.AddChild(root);
        // The page's words and the servers card side by side, the party stage across the full width below.
        var top = new HBoxContainer();
        top.AddThemeConstantOverride("separation", 40);
        root.AddChild(top);
        var head = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        head.AddThemeConstantOverride("separation", 0);
        top.AddChild(head);
        head.AddChild(new Label { Text = "PLAY TOGETHER", ThemeTypeVariation = "Caption" });
        head.AddChild(new Label { Text = "Online", ThemeTypeVariation = "TitleLabel" });
        head.AddChild(new Label { Text = "Co-op and invasions, only ever with other Collection players.", ThemeTypeVariation = "ItalicLabel" });
        var card = new PanelContainer { ThemeTypeVariation = "Card", CustomMinimumSize = new Vector2(600, 0), SizeFlagsVertical = SizeFlags.ShrinkBegin };
        top.AddChild(card);
        var col = new VBoxContainer();
        col.AddThemeConstantOverride("separation", 10);
        card.AddChild(col);
        col.AddChild(new Label { Text = "THE COLLECTION'S OWN SERVERS", ThemeTypeVariation = "Caption" });
        col.AddChild(new Label { Text = "Not yet open", ThemeTypeVariation = "HeaderLarge" });
        foreach (var text in new[]
        {
            "Online play will run on servers of the Collection's own, never FromSoftware's, so a shared character can never touch the official network.",
            "Until they open, every world plays offline. Nothing about your character changes when they do: the same save travels online.",
        })
            col.AddChild(new Label { Text = text, ThemeTypeVariation = "BodyLabel", AutowrapMode = TextServer.AutowrapMode.WordSmart, CustomMinimumSize = new Vector2(540, 0) });
        var rule = new ColorRect { Color = new Color(0.79f, 0.65f, 0.36f, 0.25f), CustomMinimumSize = new Vector2(0, 1) };
        col.AddChild(rule);
        col.AddChild(new Label { Text = "Co-op  ·  Party codes  ·  Friends  ·  Private invasions", ThemeTypeVariation = "ItalicLabel" });

        root.AddChild(new Control { CustomMinimumSize = new Vector2(0, 28) });
        root.AddChild(PartyStage(230));
    }

    private static VBoxContainer Column(Container parent)
    {
        var scroll = new ScrollContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
        };
        parent.AddChild(scroll);
        var column = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        column.AddThemeConstantOverride("separation", 20);
        scroll.AddChild(column);
        return column;
    }

    private static VBoxContainer Section(VBoxContainer column, string title)
    {
        var panel = new PanelContainer();
        column.AddChild(panel);
        var inner = new MarginContainer();
        foreach (var side in new[] { "left", "right", "top", "bottom" })
            inner.AddThemeConstantOverride($"margin_{side}", 12);
        panel.AddChild(inner);
        var box = new VBoxContainer();
        box.AddThemeConstantOverride("separation", 8);
        inner.AddChild(box);
        box.AddChild(new Label { Text = title.ToUpperInvariant(), ThemeTypeVariation = "Caption" });
        var body = new VBoxContainer();
        body.AddThemeConstantOverride("separation", 6);
        box.AddChild(body);
        return body;
    }

    // ---- Refresh -------------------------------------------------------------------------

    private void QueueRefresh()
    {
        if (_refreshQueued)
            return;
        _refreshQueued = true;
        Callable.From(Refresh).CallDeferred();
    }

    private void Refresh()
    {
        _refreshQueued = false;
        var hub = Hub;

        _status.Text = (hub.SignInState, hub.Connected) switch
        {
            (SignInState.SignedIn, true) => "ONLINE",
            (SignInState.SignedIn, false) => "CONNECTING…",
            (SignInState.SigningIn, _) => "SIGNING IN…",
            _ => "SIGNED OUT",
        };
        _status.TooltipText = $"Collection {hub.CollectionVersion}";
        _error.Text = hub.Error ?? "";
        _error.Visible = hub.Error is not null;

        RefreshAccount(hub);
        RefreshGames(hub);
        RefreshParty(hub);
        RefreshInvites(hub);
        RefreshFriends(hub);
    }

    private void RefreshAccount(MultiplayerHub hub)
    {
        Clear(_account);
        if (hub.Me is not { } me)
        {
            _account.AddChild(Wrap("Sign in with Steam to see friends and send invites. Co-op through party codes works without it."));
            var signIn = MakeButton(hub.SignInState == SignInState.SigningIn ? "Waiting for browser…" : "Sign in with Steam",
                () => _ = hub.SignInWithSteamAsync());
            signIn.Disabled = hub.SignInState == SignInState.SigningIn;
            _account.AddChild(signIn);
            return;
        }

        var nameRow = new HBoxContainer();
        var name = new LineEdit { Text = me.DisplayName, MaxLength = 32, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        name.TextSubmitted += text => _ = hub.SetDisplayNameAsync(text);
        nameRow.AddChild(name);
        nameRow.AddChild(MakeButton("Sign out", hub.SignOut));
        _account.AddChild(nameRow);

        var codeRow = new HBoxContainer();
        codeRow.AddChild(new Label { Text = $"Your friend code: {me.FriendCode}", SizeFlagsHorizontal = SizeFlags.ExpandFill });
        codeRow.AddChild(MakeButton("Copy", () => DisplayServer.ClipboardSet(me.FriendCode)));
        _account.AddChild(codeRow);
    }

    private void RefreshGames(MultiplayerHub hub)
    {
        Clear(_games);
        foreach (var (game, title, nexus) in Games)
        {
            var row = new HBoxContainer();
            row.AddChild(new Label { Text = title, SizeFlagsHorizontal = SizeFlags.ExpandFill });
            if (hub.InstallFor(game) is null)
            {
                var get = new LinkButton { Text = "Get Seamless Co-op", TooltipText = "Install it next to the game, then press Re-check." };
                get.Pressed += () => OS.ShellOpen(nexus);
                row.AddChild(get);
            }

            var mode = new OptionButton { CustomMinimumSize = new Vector2(190, 0) };
            foreach (var (option, label, unavailable) in Modes)
            {
                mode.AddItem(label, (int)option);
                var index = mode.ItemCount - 1;
                if (!hub.CanUse(game, option))
                {
                    mode.SetItemDisabled(index, true);
                    mode.SetItemTooltip(index, game == Game.Dsr && option == OnlineMode.PrivateServer
                        ? "No private server exists for Dark Souls Remastered yet."
                        : unavailable);
                }
                if (hub.ModeFor(game) == option)
                    mode.Select(index);
            }
            mode.ItemSelected += index => hub.SetMode(game, (OnlineMode)mode.GetItemId((int)index));
            row.AddChild(mode);
            _games.AddChild(row);
        }
        _games.AddChild(MakeButton("Re-check installs", hub.RefreshInstalls));
        _games.AddChild(Wrap("Co-op uses party codes and invites. The private server has the classic online: signs, messages and invasions. Either way you only meet Collection players on the same version."));
    }

    private void RefreshParty(MultiplayerHub hub)
    {
        _joinCode.GetParent()?.RemoveChild(_joinCode);
        Clear(_party);
        if (hub.PartyCode is { } code)
        {
            var row = new HBoxContainer();
            row.AddChild(new Label { Text = $"Party code: {code[..3]}-{code[3..]}", SizeFlagsHorizontal = SizeFlags.ExpandFill });
            row.AddChild(MakeButton("Copy", () => DisplayServer.ClipboardSet(code)));
            row.AddChild(MakeButton("Leave", hub.LeaveParty));
            _party.AddChild(row);
            _party.AddChild(Wrap("Only people with this code see your sessions."));
            return;
        }

        _party.AddChild(Wrap("You're in the open Collection pool. Make a party to play only with friends."));
        _party.AddChild(MakeButton("Create party", () => hub.CreateParty()));
        var join = new HBoxContainer();
        join.AddChild(_joinCode);
        join.AddChild(MakeButton("Join", JoinParty));
        _party.AddChild(join);
    }

    private void RefreshInvites(MultiplayerHub hub)
    {
        Clear(_invites);
        var invites = hub.Invites;
        // The section's panel (body -> box -> margin -> panel). One more level up is the whole left column.
        _invites.GetParent().GetParent().GetParent<Control>().Visible = invites.Count > 0;
        foreach (var invite in invites)
        {
            var row = new HBoxContainer();
            row.AddChild(new Label { Text = $"{invite.From.DisplayName} invited you to {GameName(invite.Game)}", SizeFlagsHorizontal = SizeFlags.ExpandFill });
            row.AddChild(MakeButton("Join", () => hub.AcceptInvite(invite)));
            row.AddChild(MakeButton("Dismiss", () => hub.DismissInvite(invite)));
            _invites.AddChild(row);
        }
    }

    private void RefreshFriends(MultiplayerHub hub)
    {
        Clear(_friends);
        var signedIn = hub.SignInState == SignInState.SignedIn;
        _friendCode.Editable = signedIn;
        if (!signedIn)
        {
            _friends.AddChild(Wrap("Sign in to see your friends."));
            return;
        }
        var friends = hub.Friends;
        if (friends.Count == 0)
            _friends.AddChild(Wrap("No friends yet. Share your friend code, or add theirs above."));

        foreach (var friend in friends)
        {
            var row = new HBoxContainer();
            var text = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            text.AddChild(new Label { Text = friend.Profile.DisplayName });
            text.AddChild(new Label { Text = Describe(friend), Modulate = new Color(1, 1, 1, 0.6f) });
            row.AddChild(text);

            switch (friend.State)
            {
                case FriendState.Friends when friend.Presence is not null:
                    var invite = new MenuButton { Text = "Invite", Flat = false };
                    foreach (var (game, title, _) in Games)
                        invite.GetPopup().AddItem(title, (int)game);
                    invite.GetPopup().IdPressed += id => _ = hub.InviteAsync(friend, (Game)(int)id);
                    row.AddChild(invite);
                    row.AddChild(MakeButton("Remove", () => _ = hub.RemoveFriendAsync(friend)));
                    break;
                case FriendState.Friends:
                    row.AddChild(MakeButton("Remove", () => _ = hub.RemoveFriendAsync(friend)));
                    break;
                case FriendState.Incoming:
                    row.AddChild(MakeButton("Accept", () => _ = hub.AcceptFriendAsync(friend)));
                    row.AddChild(MakeButton("Decline", () => _ = hub.RemoveFriendAsync(friend)));
                    break;
                case FriendState.Outgoing:
                    row.AddChild(MakeButton("Cancel", () => _ = hub.RemoveFriendAsync(friend)));
                    break;
            }
            _friends.AddChild(row);
        }
    }

    // ---- Actions and helpers -------------------------------------------------------------

    private void JoinParty()
    {
        if (Hub.JoinParty(_joinCode.Text))
            _joinCode.Text = "";
        else
            _joinCode.PlaceholderText = "That code isn't valid";
    }

    private void AddFriend()
    {
        var code = _friendCode.Text.Trim();
        if (code.Length == 0)
            return;
        _friendCode.Text = "";
        _ = Hub.AddFriendAsync(code);
    }

    private string Describe(Friend friend) => friend.State switch
    {
        FriendState.Incoming => "Wants to be friends",
        FriendState.Outgoing => "Request sent",
        _ when friend.Presence is null => "Offline",
        _ when friend.Presence.Game is null => "In the launcher" + VersionNote(friend.Presence),
        _ => $"Playing {GameName(friend.Presence.Game)}"
             + (friend.Presence.Area is { } area ? $" · {area}" : "")
             + (friend.Presence.InParty ? " · in a party" : "")
             + VersionNote(friend.Presence),
    };

    private string VersionNote(Presence presence) =>
        presence.CollectionVersion.Length > 0 && presence.CollectionVersion != Hub.CollectionVersion
            ? $" · on Collection {presence.CollectionVersion}, can't play together"
            : "";

    private static string GameName(string game) =>
        Enum.TryParse<Game>(game, out var g) ? Games.First(x => x.Game == g).Name : game;

    private static Button MakeButton(string text, Action onPressed)
    {
        var button = new Button { Text = text };
        button.Pressed += onPressed;
        return button;
    }

    private static Label Wrap(string text) =>
        new() { Text = text, AutowrapMode = TextServer.AutowrapMode.WordSmart, Modulate = new Color(1, 1, 1, 0.75f) };

    private static void Clear(Node node)
    {
        foreach (var child in node.GetChildren())
        {
            node.RemoveChild(child);
            child.QueueFree();
        }
    }

    /// <summary>Standalone run (F6 on this scene): local dev server, no mod or game folders.</summary>
    private static MultiplayerHubOptions LocalTestOptions()
    {
        var tokenFile = Path.Combine(OS.GetUserDataDir(), "multiplayer.token");
        var modRoot = Path.Combine(OS.GetUserDataDir(), "mod");
        Directory.CreateDirectory(modRoot);
        return new MultiplayerHubOptions
        {
            ServerUrl = new Uri(System.Environment.GetEnvironmentVariable("DSC_SERVER") ?? "http://localhost:5080/"),
            CollectionVersion = DSCollection.Launcher.UI.LauncherRoot.CollectionVersion,
            ModRoot = modRoot,
            GameDirectories = new Dictionary<Game, string>(),
            LoadToken = () => File.Exists(tokenFile) ? File.ReadAllText(tokenFile) : null,
            SaveToken = token =>
            {
                if (token is null) File.Delete(tokenFile);
                else File.WriteAllText(tokenFile, token);
            },
            OpenBrowser = url => OS.ShellOpen(url),
        };
    }
}
