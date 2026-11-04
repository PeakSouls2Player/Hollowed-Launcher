using DSCollection.Launcher.Model.Pvp;
using DSCollection.Launcher.UI.Shell;
using Godot;

namespace DSCollection.Launcher.UI.Pvp;

/// <summary>Searching, the lobby (teams in their phantom colours, the arena, the rules, ready-up) and the start countdown.</summary>
public partial class PvpPage
{
    Label? _searchTime, _searchFound;
    HBoxContainer? _searchPips;
    Button? _cancelSearch, _readyButton, _firstSeat, _arenaButton;
    Label? _countdown, _blocker;
    readonly Dictionary<string, (AuraDot Light, Label Name)> _talkLights = new();

    // ---- searching ----------------------------------------------------------------------------------------------

    Control BuildSearch()
    {
        var center = new CenterContainer();
        var card = new PanelContainer { ThemeTypeVariation = "Card", CustomMinimumSize = new Vector2(640, 0) };
        center.AddChild(card);
        var v = Ui.VBox(14);
        card.AddChild(v);
        var s = _pvp.Search!;
        v.AddChild(Text("QUICK MATCH · " + s.Playlist.Name.ToUpperInvariant(), "Caption", null, 0));
        v.AddChild(new SearchSigil { CustomMinimumSize = new Vector2(0, 150), Reduce = ReduceMotion });
        v.AddChild(Display("Searching for worthy foes", 30, null, HorizontalAlignment.Center));
        _searchFound = Display("", 20, LauncherTheme.Accent, HorizontalAlignment.Center);
        v.AddChild(_searchFound);
        var pipsBox = new CenterContainer();
        _searchPips = Ui.HBox(8);
        pipsBox.AddChild(_searchPips);
        v.AddChild(pipsBox);
        _searchTime = Text("", "DimLabel");
        _searchTime.HorizontalAlignment = HorizontalAlignment.Center;
        v.AddChild(_searchTime);
        var buttons = new CenterContainer();
        _cancelSearch = new Button { Text = "Cancel", ThemeTypeVariation = "PrimaryButton", CustomMinimumSize = new Vector2(220, 50) };
        _cancelSearch.Pressed += _pvp.CancelSearch;
        buttons.AddChild(_cancelSearch);
        v.AddChild(buttons);
        return center;
    }

    void UpdateSearchLive()
    {
        if (_pvp.Search is not { } s || _searchTime == null || !IsInstanceValid(_searchTime)) return;
        var t = DateTime.UtcNow - s.Started;
        _searchTime!.Text = $"{(int)t.TotalMinutes}:{t.Seconds:00} · {s.Region} · bringing {s.Loadout}";
        _searchFound!.Text = $"{s.Found} of {s.Needed} players";
        if (_searchPips!.GetChildCount() != s.Needed)
        {
            _searchPips.QueueFreeChildren();
            for (int i = 0; i < s.Needed; i++) _searchPips.AddChild(new AuraDot { CustomMinimumSize = new Vector2(22, 22) });
        }
        int n = 0;
        foreach (var dot in _searchPips.GetChildren().OfType<AuraDot>())
        {
            bool found = n++ < s.Found;
            if (dot.Hollow == found) { dot.Hollow = !found; dot.Color = found ? Aura(PhantomAura.White) : LauncherTheme.AccentDim; dot.QueueRedraw(); }
        }
    }

    /// <summary>A slow-turning ring of runes around a small flame: the search's "working" mark.</summary>
    sealed partial class SearchSigil : Control
    {
        public bool Reduce;
        float _t;

        public override void _Process(double delta) { _t += (float)delta; QueueRedraw(); }

        public override void _Draw()
        {
            var c = Size / 2;
            float r = Math.Min(Size.X, Size.Y) * 0.42f;
            float spin = Reduce ? 0 : _t * 0.6f;
            DrawArc(c, r, 0, Mathf.Tau, 64, new Color(LauncherTheme.AccentDim, 0.6f), 1.5f, true);
            DrawArc(c, r * 0.78f, 0, Mathf.Tau, 64, new Color(LauncherTheme.AccentDim, 0.35f), 1f, true);
            for (int i = 0; i < 12; i++)
            {
                float a = spin + i * Mathf.Tau / 12;
                var p = c + new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * r * 0.89f;
                float glow = Reduce ? 0.6f : 0.35f + 0.65f * Mathf.Max(0, Mathf.Cos(a - _t * 2.2f));
                DrawCircle(p, 3.2f, new Color(LauncherTheme.Accent, glow));
            }
            float flick = Reduce ? 1 : 1 + 0.08f * Mathf.Sin(_t * 9) + 0.05f * Mathf.Sin(_t * 23);
            for (int i = 5; i >= 1; i--) DrawCircle(c, r * 0.1f * i * flick, new Color(1f, 0.62f, 0.25f, 0.06f));
            DrawCircle(c, r * 0.09f * flick, new Color(1f, 0.85f, 0.55f));
        }
    }

    // ---- the lobby ---------------------------------------------------------------------------------------------

    Control BuildLobby(Lobby lobby)
    {
        _talkLights.Clear();
        _firstSeat = null;
        var mode = lobby.Settings.Mode;
        var root = Ui.VBox(14);

        // Top line: code, privacy, mode.
        var top = Ui.HBox(18);
        var codeBox = Ui.VBox(0);
        codeBox.AddChild(Text(lobby.Settings.Private ? "PRIVATE LOBBY · CODE" : "PUBLIC LOBBY · CODE", "Caption"));
        var code = Display(lobby.Code, 34, LauncherTheme.Bone);
        code.AddThemeFontOverride("font", LauncherTheme.DisplayWide);
        codeBox.AddChild(code);
        top.AddChild(codeBox);
        var copy = new Button { Text = "Copy code", ThemeTypeVariation = "NavButton", SizeFlagsVertical = SizeFlags.ShrinkEnd };
        copy.Pressed += () => DisplayServer.ClipboardSet(lobby.Code);
        top.AddChild(copy);
        top.AddChild(Ui.Spacer());
        var modeBox = Ui.VBox(0);
        var modeCaption = Text(mode.FreeForAll ? "EVERY PLAYER ALONE" : $"{mode.Teams} TEAMS", "Caption", null, 0);
        modeCaption.HorizontalAlignment = HorizontalAlignment.Right;
        modeBox.AddChild(modeCaption);
        modeBox.AddChild(Display(mode.FreeForAll ? $"Free-for-all · {mode.Players}" : $"{mode.Name} · {mode.Short}", 30, null, HorizontalAlignment.Right));
        top.AddChild(modeBox);
        root.AddChild(top);

        var row = Ui.HBox(24);
        row.SizeFlagsVertical = SizeFlags.ExpandFill;
        root.AddChild(row);

        // Teams.
        var teamsScroll = new ScrollContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ExpandFill, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        teamsScroll.SizeFlagsStretchRatio = 1.9f;
        var teamsBox = Ui.VBox(12);
        teamsBox.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        teamsScroll.AddChild(teamsBox);
        row.AddChild(teamsScroll);
        if (mode.FreeForAll)
            teamsBox.AddChild(TeamBlock(lobby, -1, "EVERYONE FOR THEMSELVES", Aura(PhantomAura.Red), lobby.Players.Where(p => p.Team >= 0).ToList(), mode.Players));
        else
        {
            var grid = new GridContainer { Columns = mode.Teams <= 2 ? 2 : 2, SizeFlagsHorizontal = SizeFlags.ExpandFill };
            grid.AddThemeConstantOverride("h_separation", 12);
            grid.AddThemeConstantOverride("v_separation", 12);
            for (int t = 0; t < mode.Teams; t++)
            {
                var aura = mode.AuraOf(t);
                grid.AddChild(TeamBlock(lobby, t, $"{PhantomAuras.TeamName(aura).ToUpperInvariant()} TEAM", Aura(aura), lobby.OnTeam(t).ToList(), mode.TeamSizes[t]));
            }
            teamsBox.AddChild(grid);
        }
        var bench = lobby.Players.Where(p => p.Team < 0).ToList();
        if (bench.Count > 0)
            teamsBox.AddChild(Text("Waiting for a seat: " + string.Join(", ", bench.Select(p => p.Name)), "DimLabel"));

        // Arena and rules, scrolling on their own when the window is short.
        var rulesScroll = new ScrollContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ExpandFill, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, CustomMinimumSize = new Vector2(440, 0) };
        var rulesCard = BuildRules(lobby);
        rulesCard.SizeFlagsVertical = SizeFlags.Fill;
        rulesScroll.AddChild(rulesCard);
        row.AddChild(rulesScroll);

        // Bottom bar: loadout, voice, ready / start, leave.
        var bar = Ui.HBox(14);
        var loadoutBtn = new Button { Text = "Loadout: " + (lobby.Local?.Loadout.ToString() ?? "—"), ThemeTypeVariation = "NavButton", CustomMinimumSize = new Vector2(0, 50) };
        loadoutBtn.Pressed += OpenLoadoutPicker;
        bar.AddChild(loadoutBtn);
        bar.AddChild(BuildVoiceStrip(lobby));
        _blocker = Text("", "DimLabel");
        _blocker.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _blocker.HorizontalAlignment = HorizontalAlignment.Right;
        bar.AddChild(_blocker);
        var leave = new Button { Text = "Leave", ThemeTypeVariation = "NavButton", CustomMinimumSize = new Vector2(110, 50) };
        leave.Pressed += _pvp.LeaveLobby;
        bar.AddChild(leave);
        _readyButton = new Button { ThemeTypeVariation = "PrimaryButton", CustomMinimumSize = new Vector2(240, 54) };
        _readyButton.Pressed += () =>
        {
            if (_pvp.Lobby is not { } l) return;
            if (l.IsHost) _pvp.Start();
            else _pvp.SetReady(!(l.Local?.Ready ?? false));
        };
        bar.AddChild(_readyButton);
        root.AddChild(bar);

        // The start countdown sits over the lobby.
        var stack = new Control();
        root.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        stack.AddChild(root);
        if (lobby.Phase == LobbyPhase.Countdown)
        {
            var veil = new ColorRect { Color = new Color(0, 0, 0, 0.62f), MouseFilter = MouseFilterEnum.Stop };
            veil.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
            stack.AddChild(veil);
            var c = new CenterContainer();
            c.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
            var cv = Ui.VBox(4);
            cv.AddChild(Text("MATCH STARTS IN", "Caption"));
            _countdown = Display("", 120, LauncherTheme.Bone, HorizontalAlignment.Center);
            cv.AddChild(_countdown);
            cv.AddChild(Display(lobby.Settings.Arena?.Title ?? "Random arena", 26, LauncherTheme.Accent, HorizontalAlignment.Center));
            c.AddChild(cv);
            stack.AddChild(c);
        }
        else _countdown = null;
        return stack;
    }

    Control TeamBlock(Lobby lobby, int team, string title, Color aura, List<LobbyPlayer> players, int seats)
    {
        var panel = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        var sb = LauncherTheme.Box(new Color(aura.R * 0.08f, aura.G * 0.08f, aura.B * 0.08f, 0.82f), new Color(aura, 0.45f), 1, 2, 14);
        sb.BorderWidthLeft = 3;
        sb.ShadowColor = new Color(aura, 0.12f);
        sb.ShadowSize = 14;
        panel.AddThemeStyleboxOverride("panel", sb);
        var v = Ui.VBox(6);
        panel.AddChild(v);
        var head = Ui.HBox(10);
        head.AddChild(new AuraDot { Color = aura, CustomMinimumSize = new Vector2(18, 18), SizeFlagsVertical = SizeFlags.ShrinkCenter });
        head.AddChild(Text(title, "Caption", aura.Lightened(0.2f), 13));
        head.AddChild(Ui.Spacer());
        head.AddChild(Text($"{players.Count}/{seats}", "DimLabel"));
        // Switch to this team (not in free-for-all, not when full, not your own).
        if (team >= 0 && lobby.Phase == LobbyPhase.Gathering && lobby.Local is { } me && me.Team != team && players.Count < seats)
        {
            var sw = new Button { Text = "Join team", ThemeTypeVariation = "NavButton" };
            sw.Pressed += () => _pvp.SetTeam(team);
            head.AddChild(sw);
        }
        v.AddChild(head);
        foreach (var p in players) v.AddChild(PlayerRow(lobby, p, aura));
        for (int i = players.Count; i < seats; i++)
        {
            var empty = Ui.HBox(10);
            empty.CustomMinimumSize = new Vector2(0, 46);
            empty.AddChild(new AuraDot { Color = new Color(aura, 0.5f), Hollow = true, CustomMinimumSize = new Vector2(22, 22), SizeFlagsVertical = SizeFlags.ShrinkCenter });
            empty.AddChild(Text("Open seat", "ItalicLabel", LauncherTheme.TextDim, 16));
            v.AddChild(empty);
        }
        return panel;
    }

    Control PlayerRow(Lobby lobby, LobbyPlayer p, Color aura)
    {
        var row = Ui.HBox(10);
        row.CustomMinimumSize = new Vector2(0, 46);
        // In a free-for-all you see yourself as a white phantom and everyone else as red.
        if (lobby.Settings.Mode.FreeForAll && p.Id == lobby.LocalId) aura = Aura(PhantomAura.White);
        var light = new AuraDot { Color = aura, CustomMinimumSize = new Vector2(22, 22), SizeFlagsVertical = SizeFlags.ShrinkCenter };
        row.AddChild(light);
        var names = Ui.VBox(-2);
        names.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        var nameRow = Ui.HBox(8);
        var name = Display(p.Name, 19, p.Id == lobby.LocalId ? new Color("f4e2b8") : LauncherTheme.Bone);
        // Long names trim so four teams still fit beside the rules.
        name.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        name.CustomMinimumSize = new Vector2(110, 0);
        name.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        nameRow.AddChild(name);
        names.AddChild(nameRow);
        bool allowed = lobby.Settings.Allows(p.Loadout);
        string tags = (p.Host ? "Host · " : "") + (p.Id == lobby.LocalId ? "You · " : "");
        var sub = Text($"{tags}{p.Loadout} · SL {p.Level} · tier {p.Tier} · {p.PingMs} ms", "DimLabel", allowed ? null : LauncherTheme.Danger);
        sub.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        sub.CustomMinimumSize = new Vector2(110, 0);
        names.AddChild(sub);
        row.AddChild(names);
        if (p.Id != lobby.LocalId)
        {
            var mute = new Button { Text = p.Muted ? "Unmute" : "Mute", ThemeTypeVariation = "NavButton", SizeFlagsVertical = SizeFlags.ShrinkCenter };
            mute.AddThemeFontSizeOverride("font_size", 12);
            mute.TooltipText = p.Muted ? $"Hear {p.Name} again" : $"Stop hearing {p.Name}";
            mute.Pressed += () => _pvp.SetMuted(p.Id, !p.Muted);
            _firstSeat ??= mute;
            row.AddChild(mute);
        }
        // Ready: a lit check; not ready: a dim ring.
        var ready = Display(p.Ready ? "✓" : "○", 20, p.Ready ? LauncherTheme.Good : LauncherTheme.TextDim, HorizontalAlignment.Center);
        ready.CustomMinimumSize = new Vector2(26, 0);
        ready.TooltipText = p.Ready ? "Ready" : "Not ready";
        ready.MouseFilter = MouseFilterEnum.Pass;
        row.AddChild(ready);
        _talkLights[p.Id] = (light, name);
        return row;
    }

    /// <summary>The right column: the arena card and every rule; the host can change each, everyone else reads them.</summary>
    Control BuildRules(Lobby lobby)
    {
        var s = lobby.Settings;
        bool host = lobby.IsHost && lobby.Phase == LobbyPhase.Gathering;
        var card = new PanelContainer { ThemeTypeVariation = "Card", SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ExpandFill };
        var v = Ui.VBox(8);
        card.AddChild(v);

        var arena = s.Arena;
        var av = Ui.VBox(6);
        av.AddChild(PreviewRect(arena, new Vector2(0, 150)));
        var at = Ui.HBox(8);
        var title = Display(arena?.Title ?? "Random arena", 22);
        title.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        title.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        title.CustomMinimumSize = new Vector2(60, 0);
        at.AddChild(title);
        if (arena != null) at.AddChild(Text(arena.SizeName.ToUpperInvariant(), "Caption"));
        av.AddChild(at);
        av.AddChild(Text(arena == null ? "A different arena every round, picked to suit the player count." : $"{arena.Place} · {arena.Blurb}", "DimLabel", null, 0, wrap: true));
        if (host)
        {
            _arenaButton = Tile(av, false, pad: 10);
            _arenaButton.Pressed += OpenArenaPicker;
            v.AddChild(_arenaButton);
        }
        else { _arenaButton = null; v.AddChild(av); }

        v.AddChild(Text(host ? "RULES · YOU ARE THE HOST" : "RULES", "Caption"));
        var rules = new GridContainer { Columns = 2 };
        rules.AddThemeConstantOverride("h_separation", 10);
        rules.AddThemeConstantOverride("v_separation", 0);
        v.AddChild(rules);
        void Rule(string label, string value, Action<int>? step)
        {
            rules.AddChild(Text(label, "DimLabel"));
            if (step == null) { rules.AddChild(Text(value, "BodyLabel", null, 17)); return; }
            var r = Ui.HBox(4);
            r.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            var prev = new Button { Text = "‹", ThemeTypeVariation = "NavButton", CustomMinimumSize = new Vector2(30, 0) };
            prev.Pressed += () => step(-1);
            var val = new Button { Text = value, ThemeTypeVariation = "NavButton", SizeFlagsHorizontal = SizeFlags.ExpandFill, Alignment = HorizontalAlignment.Left };
            val.Pressed += () => step(1);
            var next = new Button { Text = "›", ThemeTypeVariation = "NavButton", CustomMinimumSize = new Vector2(30, 0) };
            next.Pressed += () => step(1);
            r.AddChild(prev); r.AddChild(val); r.AddChild(next);
            rules.AddChild(r);
        }
        Action<int>? H(Func<int, LobbySettings> change) => host ? d => _pvp.ChangeSettings(change(d)) : null;
        var modes = MatchModes.All;
        Rule("Mode", $"{s.Mode.Name} {s.Mode.Short}{(s.Mode.NeedsEnginePatch ? " (soon)" : "")}", H(d => s with { ModeId = Cycle(modes, s.Mode, d).Id }));
        Rule("Rounds", LobbySettings.RoundsText(s.RoundsToWin), H(d => s with { RoundsToWin = Cycle(LobbySettings.RoundChoices, s.RoundsToWin, d) }));
        Rule("Lives", LobbySettings.LivesText(s.Lives), H(d => s with { Lives = Cycle(LobbySettings.LivesChoices, s.Lives, d) }));
        Rule("Round time", LobbySettings.TimeText(s.RoundSeconds), H(d => s with { RoundSeconds = Cycle(LobbySettings.TimeChoices, s.RoundSeconds, d) }));
        Rule("Estus", LobbySettings.EstusText(s.Estus), H(d => s with { Estus = Cycle(LobbySettings.EstusChoices, s.Estus, d) }));
        Rule("Loadouts", LobbySettings.LoadoutText(s.Loadouts), H(d => s with { Loadouts = Cycle(Enum.GetValues<LoadoutRule>(), s.Loadouts, d) }));
        Rule("Bracket", LobbySettings.BracketText(s.TierBracket), H(d => s with { TierBracket = Cycle(LobbySettings.BracketChoices, s.TierBracket, d) }));
        if (!s.Mode.FreeForAll) Rule("Friendly fire", s.FriendlyFire ? "On" : "Off", H(_ => s with { FriendlyFire = !s.FriendlyFire }));
        Rule("Voice", LobbySettings.VoiceText(s.Voice), H(d => s with { Voice = Cycle(Enum.GetValues<VoiceChannel>(), s.Voice, d) }));
        Rule("Lobby", s.Private ? "Private (code only)" : "Public", H(_ => s with { Private = !s.Private }));
        v.AddChild(Text(s.Lives == 0
            ? "Unlimited lives: the fallen rise at their team's spawn. Most kills when time runs out takes the round."
            : "Out of lives: you rise as a see-through ghost and watch the rest of the round.", "DimLabel", LauncherTheme.TextDim, 0, wrap: true));
        return card;
    }

    static T Cycle<T>(IReadOnlyList<T> list, T current, int dir)
    {
        int i = Math.Max(0, list.ToList().IndexOf(current));
        return list[((i + dir) % list.Count + list.Count) % list.Count];
    }

    void UpdateLobbyLive()
    {
        if (_pvp.Lobby is not { } lobby || _pvp.Stage != PvpStage.InLobby) return;
        foreach (var p in lobby.Players)
            if (_talkLights.TryGetValue(p.Id, out var t) && IsInstanceValid(t.Light))
            {
                bool talking = p.Talking && !p.Muted && lobby.Settings.Voice != VoiceChannel.Off || p.Id == lobby.LocalId && _voice.Transmitting;
                t.Light.Scale = Vector2.One * (talking ? 1.25f : 1f);
                t.Light.PivotOffset = t.Light.Size / 2;
                t.Light.Modulate = p.Muted ? new Color(1, 1, 1, 0.35f) : Colors.White;
            }
        if (_countdown != null && IsInstanceValid(_countdown)) _countdown.Text = lobby.Countdown.ToString();
        if (_readyButton != null && IsInstanceValid(_readyButton))
        {
            string? blocker = lobby.StartBlocker();
            if (lobby.IsHost) { _readyButton.Text = "Start match"; _readyButton.Disabled = blocker != null || lobby.Phase != LobbyPhase.Gathering; }
            else { _readyButton.Text = lobby.Local?.Ready == true ? "Not ready" : "Ready up"; _readyButton.Disabled = lobby.Phase != LobbyPhase.Gathering; }
            if (_blocker != null)
                _blocker.Text = lobby.Phase == LobbyPhase.Countdown ? ""
                    : !lobby.IsHost && lobby.Local is { Ready: false } ? "Ready up when you are set."
                    : blocker ?? (lobby.IsHost ? "Everyone is ready." : "Waiting for the host to start.");
        }
    }
}
