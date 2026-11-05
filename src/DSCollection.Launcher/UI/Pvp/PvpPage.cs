using DSCollection.Core.Online;
using DSCollection.Launcher.Model.Pvp;
using DSCollection.Launcher.UI.Shell;
using DSCollection.Launcher.UI.Shell.Pad;
using Godot;

namespace DSCollection.Launcher.UI.Pvp;

/// <summary>
/// Online &gt; PvP: arena matchmaking. Two ways in, like a shooter's multiplayer menu: Quick Match (pick a playlist, the
/// server finds the players) and Custom Games (a lobby with a code, where the host picks the mode, arena and rules).
/// Every match runs in Dark Souls III's engine on the arenas BonfireArena built; players bring their own shared character
/// or a preset class. Teams wear the games' phantom colours. The page draws whatever <see cref="IPvpService"/> says:
/// <see cref="ServerPvpService"/> once a Collection server is configured (DSC_SERVER) and you are signed in under
/// Co-op, otherwise <see cref="PreviewPvpService"/> with stand-in players, and the header says which.
/// </summary>
public partial class PvpPage : Control
{
    enum Tab { Quick, Custom }

    readonly Roster _roster;
    readonly MultiplayerHub? _hub;
    IPvpService _pvp = null!;
    readonly VoiceChat _voice = new();
    readonly VoicePlayback _voices = new();
    VoiceEncoder? _encoder;

    Tab _tab = Tab.Quick;
    Loadout _loadout = Loadout.Own;
    Playlist _playlist = MatchModes.Playlists[0];
    LobbySettings _draft = new() { ModeId = "duel", ArenaId = ArenaCatalog.Random };
    bool _refreshQueued;
    PvpStage _shownStage = (PvpStage)(-1);
    string _shownKey = "";

    Control _body = null!;
    Label _status = null!;
    HBoxContainer _tabs = null!;
    readonly Dictionary<Tab, Button> _tabButtons = new();

    /// <summary>Reduced motion (Settings): no slides or pulses.</summary>
    public bool ReduceMotion { get; set; }

    public PvpPage(Roster roster, MultiplayerHub? hub = null)
    {
        _roster = roster;
        _hub = hub;
    }

    public PvpPage() : this(null!) { }

    /// <summary>Screenshot views (DSC_PVP) always use the preview, so they show the same thing every run.</summary>
    static bool ScreenshotView => !string.IsNullOrEmpty(System.Environment.GetEnvironmentVariable("DSC_PVP"));
    static bool ServerConfigured => System.Environment.GetEnvironmentVariable("DSC_SERVER") is { Length: > 0 };

    /// <summary>Live when a server is configured and you are signed in; the preview otherwise.</summary>
    bool WantLive => !ScreenshotView && ServerConfigured && _hub is { SignInState: SignInState.SignedIn, Me: not null };

    IMatchLoader? _loader;

    /// <summary>The arena loader live matches load with (the launcher's DS3 boot); without one a match stops at its first step.</summary>
    public void UseLoader(IMatchLoader? loader)
    {
        _loader = loader;
        if (_pvp is ServerPvpService live) live.Loader = loader;
    }

    /// <summary>The match's game closed (any thread): back to the lobby, which gathers again.</summary>
    public void MatchOver() => Callable.From(() => { if (_pvp.Stage == PvpStage.Loading) _pvp.CancelLoad(); }).CallDeferred();

    IPvpService MakeService()
    {
        var (name, tier, level) = LocalIdentity();
        if (WantLive && _hub?.Me is { } me)
            return new ServerPvpService(_hub.ConnectPvpAsync, me.SteamId, me.DisplayName is { Length: > 0 } d ? d : name, tier, level) { Loader = _loader };
        // Screenshot views hold still: the preview only moves when the view's set-up ticks it.
        return new PreviewPvpService(name, tier, level, autoTick: !ScreenshotView);
    }

    void UseService(IPvpService service)
    {
        if (_pvp != null)
        {
            _pvp.Changed -= QueueRefresh;
            _pvp.VoiceReceived -= _voices.Enqueue;
            _pvp.Dispose();
        }
        _voices.Clear();
        _pvp = service;
        _pvp.Changed += QueueRefresh;
        _pvp.VoiceReceived += _voices.Enqueue;
        _pvp.SetLocalLook(LocalLook());
    }

    /// <summary>Signing in or out under Co-op switches between the live service and the preview (not mid-lobby).</summary>
    void OnHubChanged() => Callable.From(() =>
    {
        if (!IsInstanceValid(this) || _pvp == null) return;
        bool live = _pvp is ServerPvpService;
        if (live == WantLive) return;
        if (live && _pvp.Stage != PvpStage.Idle && _hub?.SignInState == SignInState.SignedIn) return;
        UseService(MakeService());
        _shownKey = "";
        Refresh();
    }).CallDeferred();

    void OnMicFrame(float[] mono)
    {
        if (_pvp.Lobby is null) return;
        _encoder ??= new VoiceEncoder((int)AudioServer.GetMixRate());
        foreach (var packet in _encoder.Encode(mono)) _pvp.SendVoice(packet, teamOnly: false);
    }

    public override void _Ready()
    {
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        UseService(MakeService());
        if (_roster != null) _roster.Changed += OnRosterChanged;
        if (_hub != null) _hub.Changed += OnHubChanged;
        AddChild(_voice);
        AddChild(_voices);
        _voice.FrameCaptured += OnMicFrame;
        _voice.TransmitEnded += () => _encoder?.Reset();

        var col = Ui.VBox(14);
        var margin = Ui.Margin(col, 96, 30, 96, 24);
        margin.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(margin);

        var header = Ui.HBox(18);
        var titles = Ui.VBox(0);
        titles.AddChild(Ui.Label("PLAY TOGETHER · PVP", "Caption"));
        titles.AddChild(Ui.Label("The Arena", "TitleLabel"));
        titles.AddChild(Ui.Label("Duels, team fights and free-for-alls in Dark Souls III, only ever against other Collection players.", "ItalicLabel"));
        header.AddChild(titles);
        header.AddChild(Ui.Spacer());
        var right = Ui.VBox(6);
        right.SizeFlagsVertical = SizeFlags.ShrinkEnd;
        _status = Ui.Label("", "Caption", HorizontalAlignment.Right);
        right.AddChild(_status);
        _tabs = Ui.HBox(22);
        _tabs.Alignment = BoxContainer.AlignmentMode.End;
        foreach (var (tab, label) in new[] { (Tab.Quick, "Quick Match"), (Tab.Custom, "Custom Games") })
        {
            var b = new Button { Text = label, ThemeTypeVariation = "NavButton", ToggleMode = true, CustomMinimumSize = new Vector2(150, 0) };
            b.Pressed += () => SetTab(tab);
            _tabButtons[tab] = b;
            _tabs.AddChild(b);
        }
        right.AddChild(_tabs);
        header.AddChild(right);
        col.AddChild(header);
        col.AddChild(Ui.Rule(1400));

        _body = new Control { SizeFlagsVertical = SizeFlags.ExpandFill, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        col.AddChild(_body);

        // DSC_PVP=quick|custom|search|lobby|host|load opens that view at start (screenshots, like DSC_PAGE).
        ApplyStartView(System.Environment.GetEnvironmentVariable("DSC_PVP"));
        Refresh();
    }

    public override void _ExitTree()
    {
        _pvp.Changed -= QueueRefresh;
        _pvp.VoiceReceived -= _voices.Enqueue;
        if (_roster != null) _roster.Changed -= OnRosterChanged;
        if (_hub != null) _hub.Changed -= OnHubChanged;
        _pvp.Dispose();
    }

    void OnRosterChanged()
    {
        var (name, tier, level) = LocalIdentity();
        if (_pvp is PreviewPvpService preview) preview.SetLocal(name, tier, level);
        if (_pvp is ServerPvpService live) live.SetLocal(name, tier, level);
        _pvp.SetLocalLook(LocalLook());
        QueueRefresh();
    }

    /// <summary>The shared character's name, tier and DS3 soul level ("Ashen One", tier 1, SL 1 before any is made).</summary>
    (string Name, int Tier, int Level) LocalIdentity()
    {
        var home = _roster?.Home?.Character;
        int tier = 1;
        try
        {
            if (_roster != null) tier = DSCollection.Launcher.Model.Difficulty.BonfireBrowser.TierOf(_roster.Of).Tier;
        }
        catch (Exception ex) { GD.PushWarning($"PvP: no character tier ({ex.Message})"); }
        return (home?.Name is { Length: > 0 } n ? n : "Ashen One", Math.Clamp(tier, 1, 10), home?.SoulLevel ?? 1);
    }

    /// <summary>Your shared character's gear as DS3 rows and face: what everyone else's lobby stage draws for you.</summary>
    PlayerLook? LocalLook()
    {
        if (_roster?.Home is not { } home) return null;
        var draft = new DSCollection.Launcher.Model.Inventory.LoadoutDraft(home.Character, DSCollection.Launcher.UI.Render.CharacterAssets.Rules);
        int? Row(DSCollection.Launcher.Model.Inventory.SlotKind kind) =>
            DSCollection.Launcher.UI.Render.CharacterAssets.Ds3Row(draft.Game, draft[new DSCollection.Launcher.Model.Inventory.EquipSlot(kind, 0)]);
        var face = DSCollection.Launcher.Model.Models.Appearance.Of(home.Character);
        return new PlayerLook(Row(DSCollection.Launcher.Model.Inventory.SlotKind.Head), Row(DSCollection.Launcher.Model.Inventory.SlotKind.Chest),
            Row(DSCollection.Launcher.Model.Inventory.SlotKind.Hands), Row(DSCollection.Launcher.Model.Inventory.SlotKind.Legs),
            Row(DSCollection.Launcher.Model.Inventory.SlotKind.RightHand), Row(DSCollection.Launcher.Model.Inventory.SlotKind.LeftHand),
            face?.Female ?? false) { Face = face };
    }

    void QueueRefresh()
    {
        if (_refreshQueued) return;
        _refreshQueued = true;
        Callable.From(() => { _refreshQueued = false; if (IsInstanceValid(this)) Refresh(); }).CallDeferred();
    }

    void SetTab(Tab tab)
    {
        _tab = tab;
        _shownKey = "";
        Refresh();
    }

    /// <summary>Rebuilds the view for the service's stage. A view with the same key is updated in place (timers, talking lights).</summary>
    void Refresh()
    {
        _status.Text = _pvp.Notice is { } notice ? notice.ToUpperInvariant()
            : _pvp.Online ? $"{_pvp.PlayersOnline} PLAYERS ONLINE"
            : _pvp is ServerPvpService ? "CONNECTING TO THE COLLECTION SERVER…"
            : ServerConfigured && !ScreenshotView ? $"PREVIEW · SIGN IN UNDER CO-OP TO PLAY ONLINE · {_pvp.PlayersOnline} STAND-INS"
            : $"PREVIEW · NO COLLECTION SERVER YET · {_pvp.PlayersOnline} STAND-INS";
        _tabs.Visible = _pvp.Stage == PvpStage.Idle;
        foreach (var (tab, b) in _tabButtons) b.SetPressedNoSignal(tab == _tab);

        if (_pvp.Stage is PvpStage.Idle or PvpStage.InLobby) SyncBossLoadout();
        string key = _pvp.Stage switch
        {
            PvpStage.Idle => $"idle:{_tab}:{_playlist.Id}:{_loadout}:{_draft}",
            PvpStage.Searching => "search",
            PvpStage.InLobby => LobbyKey(_pvp.Lobby!),
            PvpStage.Loading => "load:" + _pvp.Load!.Lobby.Code,
            _ => "",
        };
        if (key == _shownKey && _pvp.Stage == _shownStage) { UpdateLive(); return; }
        bool stageChanged = _pvp.Stage != _shownStage;
        _shownStage = _pvp.Stage;
        _shownKey = key;

        var focusPath = GetViewport().GuiGetFocusOwner() is { } f && IsAncestorOf(f) ? _body.GetPathTo(f) : null;
        _body.QueueFreeChildren();
        Control view = _pvp.Stage switch
        {
            PvpStage.Searching => BuildSearch(),
            PvpStage.InLobby => BuildLobby(_pvp.Lobby!),
            PvpStage.Loading => BuildLoading(_pvp.Load!),
            _ => _tab == Tab.Quick ? BuildQuick() : BuildCustom(),
        };
        view.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _body.AddChild(view);
        if (stageChanged && IsVisibleInTree()) Ui.EnterPage(view, ReduceMotion, 18);
        UpdateLive();
        // Keep the pad on the same control when a view is rebuilt in place (a lobby that filled a seat).
        if (focusPath != null && !stageChanged)
            Callable.From(() => { if (_body.GetNodeOrNull<Control>(focusPath) is { } again && again.IsVisibleInTree()) again.GrabFocus(); else PadFocus?.GrabFocus(); }).CallDeferred();
        else if (IsVisibleInTree() && PadInput.Device == InputDevice.Pad)
            Callable.From(() => PadFocus?.GrabFocus()).CallDeferred();
    }

    /// <summary>What a lobby view is built from; talking lights and the countdown update without a rebuild.</summary>
    static string LobbyKey(Lobby l) =>
        $"lobby:{l.Code}:{l.Phase == LobbyPhase.Countdown}:{l.Settings}:" + string.Join(",", l.Players.Select(p => $"{p.Id}/{p.Team}/{p.Ready}/{p.Loadout}/{p.Muted}"));

    void UpdateLive()
    {
        UpdateSearchLive();
        UpdateLobbyLive();
    }

    public override void _Process(double delta)
    {
        if (_pvp?.Stage == PvpStage.Searching) UpdateSearchLive();
        UpdateVoiceLive();
    }

    // ---- shared pieces ------------------------------------------------------------------------------------------

    static Color Aura(PhantomAura aura) { var (r, g, b) = PhantomAuras.Rgb(aura); return new Color(r, g, b); }

    /// <summary>A clickable card: a flat button whose content ignores the mouse, with a gold edge when selected.</summary>
    static Button Tile(Control content, bool selected, Color? edge = null, float pad = 16)
    {
        var b = new Button { ToggleMode = false, FocusMode = FocusModeEnum.All, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        var accent = edge ?? LauncherTheme.Accent;
        b.AddThemeStyleboxOverride("normal", LauncherTheme.Box(new Color(0.05f, 0.045f, 0.035f, selected ? 0.9f : 0.72f), selected ? accent : LauncherTheme.Border, selected ? 2 : 1, 2, pad));
        b.AddThemeStyleboxOverride("hover", LauncherTheme.Box(new Color(0.09f, 0.075f, 0.055f, 0.92f), selected ? accent : new Color(accent, 0.6f), selected ? 2 : 1, 2, pad));
        b.AddThemeStyleboxOverride("pressed", LauncherTheme.Box(new Color(0.12f, 0.09f, 0.06f, 0.95f), accent, 2, 2, pad));
        b.AddThemeStyleboxOverride("focus", LauncherTheme.Box(new Color(0, 0, 0, 0), new Color(accent, 0.9f), 1, 2, pad));
        b.AddThemeStyleboxOverride("disabled", LauncherTheme.Box(new Color(0.04f, 0.035f, 0.03f, 0.5f), new Color(1, 1, 1, 0.04f), 1, 2, pad));
        var m = Ui.Margin(content, (int)pad, (int)pad, (int)pad, (int)pad);
        m.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        m.MouseFilter = MouseFilterEnum.Ignore;
        IgnoreMouse(content);
        b.AddChild(m);
        // A button does not size to its children: follow the content's minimum height.
        void Fit() { if (IsInstanceValid(b)) b.CustomMinimumSize = new Vector2(b.CustomMinimumSize.X, m.GetCombinedMinimumSize().Y); }
        m.MinimumSizeChanged += Fit;
        Callable.From(Fit).CallDeferred();
        return b;
    }

    static void IgnoreMouse(Node n)
    {
        if (n is Control c && n is not BaseButton) c.MouseFilter = MouseFilterEnum.Ignore;
        foreach (var child in n.GetChildren()) IgnoreMouse(child);
    }

    static Label Text(string text, string variation, Color? color = null, int size = 0, bool wrap = false)
    {
        var l = Ui.Label(text, variation);
        if (color is { } c) l.AddThemeColorOverride("font_color", c);
        if (size > 0) l.AddThemeFontSizeOverride("font_size", size);
        if (wrap) { l.AutowrapMode = TextServer.AutowrapMode.WordSmart; l.CustomMinimumSize = new Vector2(80, 0); }
        return l;
    }

    static Label Display(string text, int size, Color? color = null, HorizontalAlignment align = HorizontalAlignment.Left)
    {
        var l = new Label { Text = text, HorizontalAlignment = align, VerticalAlignment = VerticalAlignment.Center };
        l.AddThemeFontOverride("font", LauncherTheme.Display);
        l.AddThemeFontSizeOverride("font_size", size);
        l.AddThemeColorOverride("font_color", color ?? LauncherTheme.Bone);
        return l;
    }

    static readonly Dictionary<string, Texture2D?> Previews = new();

    /// <summary>The arena's survey plate (data/pvp/previews), cached; null when the build has none.</summary>
    static Texture2D? Preview(Arena? arena)
    {
        if (arena?.PreviewPath is not { } path) return null;
        if (Previews.TryGetValue(path, out var tex)) return tex;
        var img = Image.LoadFromFile(path);
        return Previews[path] = img == null ? null : ImageTexture.CreateFromImage(img);
    }

    static Control PreviewRect(Arena? arena, Vector2 min)
    {
        var frame = new PanelContainer { CustomMinimumSize = min, ClipContents = true };
        frame.AddThemeStyleboxOverride("panel", LauncherTheme.Box(new Color(0.03f, 0.025f, 0.02f, 1), LauncherTheme.Border, 1, 2, 0));
        if (Preview(arena) is { } tex)
            frame.AddChild(new TextureRect { Texture = tex, ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCovered });
        else
        {
            // Random arena: a die of the arenas' sigils.
            var c = new CenterContainer();
            var v = Ui.VBox(2);
            v.AddChild(Display("?", 64, LauncherTheme.AccentDim, HorizontalAlignment.Center));
            v.AddChild(Text(arena == null ? "A new arena every round" : "No preview", "DimLabel", null, 0));
            c.AddChild(v);
            frame.AddChild(c);
        }
        return frame;
    }

    /// <summary>A row of small aura dots: one per player, coloured by team, for mode cards.</summary>
    static Control TeamDots(MatchMode mode)
    {
        var row = Ui.HBox(10);
        for (int t = 0; t < mode.Teams; t++)
        {
            var team = Ui.HBox(3);
            var color = mode.FreeForAll ? Aura(PhantomAura.Red) : Aura(mode.AuraOf(t));
            for (int i = 0; i < mode.TeamSizes[t]; i++) team.AddChild(new AuraDot { Color = color, CustomMinimumSize = new Vector2(12, 12) });
            row.AddChild(team);
        }
        return row;
    }

    /// <summary>A phantom-aura dot: a soft glow around a bright core.</summary>
    sealed partial class AuraDot : Control
    {
        public Color Color = Colors.White;
        public bool Hollow;

        public override void _Draw()
        {
            var c = Size / 2;
            float r = Math.Min(Size.X, Size.Y) / 2;
            for (int i = 4; i >= 1; i--) DrawCircle(c, r * (0.55f + i * 0.12f), new Color(Color, Hollow ? 0.04f : 0.09f));
            if (Hollow) DrawArc(c, r * 0.5f, 0, Mathf.Tau, 20, new Color(Color, 0.7f), 1.2f, true);
            else DrawCircle(c, r * 0.5f, Color.Lightened(0.15f));
        }
    }
}
