using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Journey;
using DSCollection.Launcher.Model.Progress;
using DSCollection.Launcher.UI.Shell;
using Godot;

namespace DSCollection.Launcher.UI.Journey;

/// <summary>
/// The journey across the three worlds: trilogy totals, where the character died and which lords cost the most
/// (Overview), every session, kill and bonfire in order (Timeline), and the cross-game Achievements. Everything comes
/// from <see cref="JourneyBook"/>, which the shell feeds each time it reads the saves. Typographic, like the Bosses page.
/// </summary>
public partial class JourneyPage : Control
{
    readonly Roster _roster;
    readonly JourneyBook _book;
    enum View { Overview, Timeline, Achievements }
    View _view = View.Overview;
    Game? _timelineWorld;
    /// <summary>The world shown, or null for the whole trilogy.</summary>
    Game? _world;
    readonly Dictionary<View, Button> _tabs = new();
    readonly Dictionary<Game, Button> _worldTabs = new();
    Button _trilogyTab = null!;

    /// <summary>The player picked a world here (the shell follows it, like the other pages).</summary>
    public event Action<Game>? WorldFocused;
    Label _who = null!, _since = null!;
    HBoxContainer _strip = null!;
    VBoxContainer _body = null!;
    ScrollContainer _scroll = null!;
    bool _dirty;

    public JourneyPage(Roster roster, JourneyBook book)
    {
        _roster = roster;
        _book = book;
    }

    public JourneyPage() : this(null!, null!) { }

    public override void _Ready()
    {
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        var col = Ui.VBox(16);
        var margin = Ui.Margin(col, 96, 30, 96, 28);
        margin.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(margin);

        // Which world, like the Bosses page's switcher, plus the whole trilogy.
        var worlds = Ui.HBox(28);
        var worldGroup = new ButtonGroup();
        Button WorldTab(string text, Game? g)
        {
            var b = new Button { Text = text, ThemeTypeVariation = "NavButton", ToggleMode = true, ButtonGroup = worldGroup, MouseDefaultCursorShape = CursorShape.PointingHand };
            b.Pressed += () => { SetWorld(g); if (g is { } gg) WorldFocused?.Invoke(gg); };
            if (g is { } emblem) GameEmblem.OnButton(b, emblem, 20, dimIdle: true);
            worlds.AddChild(b);
            return b;
        }
        _trilogyTab = WorldTab("THE TRILOGY", null);
        foreach (var style in WorldStyle.All) _worldTabs[style.Game] = WorldTab(style.Title, style.Game);
        col.AddChild(worlds);

        var head = Ui.HBox(28);
        var titles = Ui.VBox(0);
        titles.AddChild(Ui.Label("THE JOURNEY", "Caption"));
        _who = Ui.Label("", "TitleLabel");
        titles.AddChild(_who);
        _since = Ui.Label("", "ItalicLabel");
        titles.AddChild(_since);
        head.AddChild(titles);
        head.AddChild(Ui.Spacer());
        col.AddChild(head);

        _strip = Ui.HBox(14);
        col.AddChild(_strip);

        var tabs = Ui.HBox(28);
        var group = new ButtonGroup();
        foreach (var v in Enum.GetValues<View>())
        {
            var view = v;
            var b = new Button { Text = v.ToString().ToUpperInvariant(), ThemeTypeVariation = "NavButton", ToggleMode = true, ButtonGroup = group, MouseDefaultCursorShape = CursorShape.PointingHand };
            b.Pressed += () => { _view = view; Rebuild(); };
            _tabs[v] = b;
            tabs.AddChild(b);
        }
        col.AddChild(tabs);
        col.AddChild(Ui.Rule(1400));

        _scroll = new ScrollContainer { SizeFlagsVertical = SizeFlags.ExpandFill, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        _body = Ui.VBox(22);
        _body.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _scroll.AddChild(_body);
        col.AddChild(_scroll);

        // DSC_JOURNEY_VIEW=Timeline|Achievements opens on that tab (screenshots).
        if (Enum.TryParse<View>(System.Environment.GetEnvironmentVariable("DSC_JOURNEY_VIEW"), true, out var start)) _view = start;
        // DSC_JOURNEY_WORLD=dsr|ds2|ds3|trilogy opens on that world (screenshots); otherwise the shell's world.
        if (System.Environment.GetEnvironmentVariable("DSC_JOURNEY_WORLD") is { Length: > 0 } w)
        {
            _pinnedWorld = true;
            _world = Achievements.GameOf(w);
        }
        _tabs[_view].SetPressedNoSignal(true);
        PressWorldTab();
        _book.Changed += MarkDirty;
        _roster.Changed += MarkDirty;
        VisibilityChanged += () => { if (Visible && _dirty) Rebuild(); };
        Rebuild();
    }

    public override void _ExitTree()
    {
        _book.Changed -= MarkDirty;
        _roster.Changed -= MarkDirty;
    }

    // The book changes on a worker thread; redraw on the main thread, and only when the page is shown.
    void MarkDirty() => Callable.From(() => { _dirty = true; if (IsVisibleInTree()) Rebuild(); }).CallDeferred();

    bool _pinnedWorld;

    /// <summary>Follows the world chosen on Home (the trilogy view stays one click away).</summary>
    public void Show(Game game)
    {
        if (_pinnedWorld) return;
        if (_world == game && _body != null && !_dirty) return;
        _world = game;
        PressWorldTab();
        Rebuild();
    }

    void SetWorld(Game? game)
    {
        _world = game;
        PressWorldTab();
        Rebuild();
    }

    void PressWorldTab()
    {
        if (_trilogyTab == null) return;
        if (_world is { } g && _worldTabs.TryGetValue(g, out var b)) b.SetPressedNoSignal(true);
        else _trilogyTab.SetPressedNoSignal(true);
        // In one world the first tab is its progress and the achievements are the game's own.
        _tabs[View.Overview].Text = _world == null ? "OVERVIEW" : "PROGRESS";
        _tabs[View.Achievements].Text = _world == null ? "ACHIEVEMENTS" : "STEAM ACHIEVEMENTS";
    }

    void Rebuild()
    {
        if (_body == null) return;
        _dirty = false;
        if (_world is { } world) { RebuildWorld(world); return; }
        var t = _book.Trilogy();
        var j = _book.Journal;
        var achievements = _book.AchievementStates();
        _who.Text = $"{_roster.Home?.Character.Name ?? "Your character"}'s journey";
        int worlds = j.Worlds.Count(w => w.Value.FirstSeen != null);
        _since.Text = j.Started is { } s
            ? $"Recorded since {s.LocalDateTime:d MMMM yyyy}  ·  {Plural(t.Sessions, "session")} across {Plural(worlds, "world")}"
            : "Nothing recorded yet: the journey begins the first time the launcher reads your saves.";

        _strip.QueueFreeChildren();
        _strip.AddChild(Stat("TIME PLAYED", JourneyBook.Clock(t.PlaySeconds)));
        _strip.AddChild(Stat("DEATHS", t.Deaths.ToString("N0")));
        _strip.AddChild(Stat("LORDS FELLED", $"{t.BossesFelled} / {t.BossesTotal}"));
        _strip.AddChild(Stat("SOULS EARNED", (t.SoulsEstimated ? "~" : "") + Short(t.SoulsEarned), t.SoulsEstimated ? "Lordran's souls are estimated: its save keeps no soul memory." : null));
        _strip.AddChild(Stat("BONFIRES LIT", t.BonfiresLit.ToString("N0"), "Lordran counts the 21 bonfires of its warp menu."));
        _strip.AddChild(Stat("ACHIEVEMENTS", $"{achievements.Count(a => a.Unlocked)} / {achievements.Count}"));

        _body.QueueFreeChildren();
        switch (_view)
        {
            case View.Overview: BuildOverview(); break;
            case View.Timeline: BuildTimeline(); break;
            default: BuildAchievements(achievements); break;
        }
        _scroll.ScrollVertical = 0;
        Ui.EnterPage(_body, reduceMotion: true);
    }

    // ------------------------------------------------------------------ One world

    void RebuildWorld(Game game)
    {
        var diagSw = System.Diagnostics.Stopwatch.StartNew(); // DIAGNOSTIC
        var style = WorldStyle.For(game);
        var loaded = _roster.Of(game);
        var live = loaded?.Character;
        var t = _book.Totals(game);
        var progress = WorldProgress.Of(game, loaded);
        var done = _book.Completion(game, live, progress);
        var steam = _book.SteamStates(game, live);
        PerfProbe.Note("diag journey data", diagSw.Elapsed.TotalMilliseconds); diagSw.Restart(); // DIAGNOSTIC
        _who.Text = $"{live?.Name ?? _roster.Home?.Character.Name ?? "Your character"} in {style.Realm}";
        _since.Text = live == null
            ? $"No {style.Title} save found yet: the figures fill in once the launcher can read one."
            : $"Read from the save  ·  soul level {live.SoulLevel}{(live.NewGamePlus is > 0 ? $"  ·  NG+{live.NewGamePlus}" : "")}{(t.LastPlayed is { } lp ? $"  ·  last played {lp.LocalDateTime:d MMM yyyy}" : "")}";

        _strip.QueueFreeChildren();
        _strip.AddChild(Stat("COMPLETED", $"{done.Share * 100:0}%", "Lords felled count for half, bonfires lit and the Steam achievements the save can show for a quarter each."));
        _strip.AddChild(Stat("LORDS FELLED", $"{done.BossesFelled} / {done.BossesTotal}"));
        _strip.AddChild(Stat("BONFIRES LIT", $"{done.BonfiresLit} / {done.BonfiresTotal}", game == Game.Dsr ? "Lordran's save keeps the 21 warp-menu bonfires." : null));
        _strip.AddChild(Stat("STEAM ACHIEVEMENTS", $"{steam.Count(s => s.Status == SteamStatus.Earned)} / {steam.Count}",
            "Read from the save, so Steam need not be online. Some cannot be seen in the save; they are marked."));
        _strip.AddChild(Stat("DEATHS", (live?.Deaths ?? t.Deaths).ToString("N0")));
        _strip.AddChild(Stat("TIME PLAYED", JourneyBook.Clock(live?.PlayTimeSeconds ?? t.PlaySeconds)));

        _body.QueueFreeChildren();
        switch (_view)
        {
            case View.Overview: BuildWorldProgress(game, progress, done, steam, live); break;
            case View.Timeline: BuildTimeline(); break;
            default: BuildSteam(steam); break;
        }
        _scroll.ScrollVertical = 0;
        Ui.EnterPage(_body, reduceMotion: true);
        PerfProbe.Note("diag journey ui", diagSw.Elapsed.TotalMilliseconds); // DIAGNOSTIC
    }

    void BuildWorldProgress(Game game, WorldProgress progress, WorldCompletion done, IReadOnlyList<SteamAchievementState> steam, GameCharacter? live)
    {
        var colour = Tint(game);
        _body.AddChild(new Bar { Share = (float)done.Share, Colour = colour, CustomMinimumSize = new Vector2(0, 6), SizeFlagsHorizontal = SizeFlags.ExpandFill });

        var cols = Ui.HBox(36);
        cols.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _body.AddChild(cols);

        // Lords, area by area in map order (WorldProgress, as on the World map's checklist).
        var lords = Ui.VBox(6);
        lords.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        lords.SizeFlagsStretchRatio = 1.2f;
        lords.AddChild(Ui.Label("LORDS", "Caption"));
        foreach (var area in progress.Areas.Where(a => a.Bosses.Count > 0))
        {
            lords.AddChild(AreaHead(area.Area, area.Bosses.Count(b => b.Felled), area.Bosses.Count, colour));
            foreach (var b in area.Bosses)
                lords.AddChild(Entry(b.Name, b.Felled, b.Dlc ? "DLC" : b.Optional ? "OPTIONAL" : null));
        }
        cols.AddChild(lords);

        var right = Ui.VBox(22);
        right.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        cols.AddChild(right);

        // Achievements closest to done, then the bonfires.
        var reach = Ui.VBox(8);
        reach.AddChild(Ui.Label("STEAM ACHIEVEMENTS WITHIN REACH", "Caption"));
        var next = steam.Where(s => s.Status == SteamStatus.NotYet && s.Goal > 0 && s.Def.Rule != "all")
            .OrderByDescending(s => s.Fraction).ThenByDescending(s => s.Def.GlobalPercent).Take(4).ToList();
        if (next.Count == 0) reach.AddChild(Ui.Label("Nothing left that the save can show.", "ItalicLabel"));
        foreach (var s in next)
            reach.AddChild(BarRow(s.Def.Title, s.Def.Description, (float)s.Fraction, s.Goal > 1 ? $"{s.Progress:N0} / {s.Goal:N0}" : $"{s.Def.GlobalPercent:0.#}% of players", LauncherTheme.AccentDim.Lightened(0.25f), plainCaption: true));
        right.AddChild(reach);

        var fires = Ui.VBox(6);
        fires.AddChild(Ui.Label("BONFIRES", "Caption"));
        if (game == Game.Dsr) fires.AddChild(Ui.Label("Lordran's save keeps the 21 bonfires of the warp menu.", "DimLabel"));
        foreach (var area in progress.Areas.Where(a => a.Bonfires.Count > 0))
        {
            int lit = area.Bonfires.Count(b => b.Lit);
            fires.AddChild(AreaHead(area.Area, lit, area.Bonfires.Count, colour));
            var names = new HFlowContainer();
            names.AddThemeConstantOverride("h_separation", 16);
            foreach (var b in area.Bonfires)
            {
                bool on = b.Lit;
                var l = Ui.Label(b.Bonfire.Name, on ? "ValueLabel" : "DimLabel");
                l.AddThemeColorOverride("font_color", on ? LauncherTheme.Bone : new Color(LauncherTheme.TextDim, 0.55f));
                names.AddChild(l);
            }
            fires.AddChild(names);
        }
        right.AddChild(Invasions(game, live));
        right.AddChild(fires);

        _body.AddChild(Ui.Label("Lords and bonfires come from the save's own flags. Lords felled count for half of the completion, bonfires lit and the Steam achievements the save can show for a quarter each.", "DimLabel"));
    }

    /// <summary>The four invasion results, from the save where it keeps them; the rest wait for the Collection's server.</summary>
    static Control Invasions(Game game, GameCharacter? live)
    {
        var box = Ui.VBox(6);
        box.AddChild(Ui.Label("INVASIONS", "Caption"));
        var p = live?.Pvp;
        var grid = new GridContainer { Columns = 2 };
        grid.AddThemeConstantOverride("h_separation", 22);
        grid.AddThemeConstantOverride("v_separation", 4);
        void Row(string what, int? n)
        {
            var k = Ui.Label(what, "ValueLabel");
            k.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            grid.AddChild(k);
            var v = Ui.Label(n is { } x ? x.ToString("N0") : "not in the save", n != null ? "BodyLabel" : "DimLabel", HorizontalAlignment.Right);
            if (n != null) v.AddThemeColorOverride("font_color", LauncherTheme.Bone);
            grid.AddChild(v);
        }
        Row("Invaded and won", p?.InvasionsWon);
        Row("Invaded and lost", p?.InvasionsLost);
        Row("Invaded, and drove them out", p?.DefendedWon);
        Row("Invaded, and fell", p?.DefendedLost);
        if (p?.CoopSuccesses is { } coop) Row("Co-op as a summon, completed", coop);
        box.AddChild(grid);
        box.AddChild(Ui.Label(game == Game.Ds3
            ? "Lothric's save counts hosts and invaders felled. Deaths in an invasion are not kept, so the Collection's own server will count those."
            : $"{WorldStyle.For(game).Realm}'s save keeps no invasion counts. The Collection's own server will count them for invasions played through it.", "DimLabel"));
        ((Label)box.GetChild(box.GetChildCount() - 1)).AutowrapMode = TextServer.AutowrapMode.WordSmart;
        return box;
    }

    static Control AreaHead(string area, int have, int of, Color colour)
    {
        var row = Ui.HBox(10);
        row.AddChild(new TextureRect { Texture = LauncherTheme.Diamond(8, have == of ? LauncherTheme.Accent : new Color(colour, 0.6f)), StretchMode = TextureRect.StretchModeEnum.KeepCentered });
        var name = Ui.Label(area.ToUpperInvariant(), "Caption");
        name.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        if (have == of) name.AddThemeColorOverride("font_color", LauncherTheme.Bone);
        row.AddChild(name);
        row.AddChild(Ui.Label($"{have} / {of}", "DimLabel", HorizontalAlignment.Right));
        return row;
    }

    static Control Entry(string name, bool done, string? tag)
    {
        var row = Ui.HBox(10);
        var spacer = new Control { CustomMinimumSize = new Vector2(18, 0) };
        row.AddChild(spacer);
        var n = Ui.Label(name, done ? "BodyLabel" : "ValueLabel");
        n.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        n.AddThemeColorOverride("font_color", done ? LauncherTheme.Bone : new Color(LauncherTheme.Text, 0.55f));
        row.AddChild(n);
        if (tag != null)
        {
            var c = Ui.Label(tag, "Caption");
            c.AddThemeFontSizeOverride("font_size", 10);
            row.AddChild(c);
        }
        var mark = Ui.Label(done ? "FELLED" : "", "Caption", HorizontalAlignment.Right);
        mark.CustomMinimumSize = new Vector2(64, 0);
        mark.AddThemeFontSizeOverride("font_size", 10);
        mark.AddThemeColorOverride("font_color", LauncherTheme.Accent);
        row.AddChild(mark);
        return row;
    }

    void BuildSteam(IReadOnlyList<SteamAchievementState> all)
    {
        if (all.Count == 0)
        {
            _body.AddChild(Ui.Label($"No Steam achievement list found ({SteamAchievements.RelativePath}).", "DimLabel"));
            return;
        }
        int earned = all.Count(s => s.Status == SteamStatus.Earned), possible = all.Count(s => s.Status == SteamStatus.Possible), hidden = all.Count(s => s.Status == SteamStatus.NotTracked);
        _body.AddChild(Ui.Label($"{earned} earned{(possible > 0 ? $"  ·  {possible} hang on which ending you chose" : "")}  ·  {all.Count - earned - possible - hidden} to go  ·  {hidden} the save cannot show yet", "ItalicLabel"));
        var grid = new GridContainer { Columns = 3, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        grid.AddThemeConstantOverride("h_separation", 12);
        grid.AddThemeConstantOverride("v_separation", 12);
        // Earned (newest first), the ending ones, then the closest to done, then the ones the save cannot show.
        foreach (var s in all.OrderBy(s => s.Status switch { SteamStatus.Earned => 0, SteamStatus.Possible => 1, SteamStatus.NotYet => 2, _ => 3 })
                     .ThenByDescending(s => s.EarnedAt).ThenByDescending(s => s.Fraction).ThenByDescending(s => s.Def.GlobalPercent))
            grid.AddChild(SteamCard(s));
        _body.AddChild(grid);
        _body.AddChild(Ui.Label("Each game's own achievements, read from its save, so Steam need not be online. Rarity is the share of Steam players who have each one.", "DimLabel"));
    }

    static Control SteamCard(SteamAchievementState s)
    {
        bool earned = s.Status == SteamStatus.Earned;
        var card = new PanelContainer { ThemeTypeVariation = earned ? "CardFelled" : "CardDim", CustomMinimumSize = new Vector2(420, 120), SizeFlagsHorizontal = SizeFlags.ExpandFill };
        if (s.Status == SteamStatus.NotTracked) card.Modulate = new Color(1, 1, 1, 0.7f);
        var col = Ui.VBox(4);
        card.AddChild(col);
        var top = Ui.HBox(8);
        var name = Ui.Label(s.Def.Title, "BodyLabel");
        name.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        name.ClipText = true;
        name.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        name.AddThemeColorOverride("font_color", earned ? LauncherTheme.Bone : new Color(LauncherTheme.Text, 0.6f));
        top.AddChild(name);
        var rarity = Ui.Label($"{s.Def.GlobalPercent:0.#}%", "Caption");
        rarity.TooltipText = "Share of Steam players who have it.";
        rarity.MouseFilter = MouseFilterEnum.Pass;
        rarity.AddThemeColorOverride("font_color", new Color(LauncherTheme.TextDim, 0.8f));
        top.AddChild(rarity);
        if (earned) top.AddChild(new TextureRect { Texture = LauncherTheme.Diamond(12, LauncherTheme.Accent), StretchMode = TextureRect.StretchModeEnum.KeepCentered });
        col.AddChild(top);
        var desc = Ui.Label(s.Def.Description, "DimLabel");
        desc.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        desc.SizeFlagsVertical = SizeFlags.ExpandFill;
        col.AddChild(desc);
        if (s.Def.Note.Length > 0)
        {
            var note = Ui.Label((s.Def.StandIn ? "Stand-in: " : "") + s.Def.NoteText, "DimLabel");
            note.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            note.AddThemeFontSizeOverride("font_size", 12);
            note.AddThemeColorOverride("font_color", new Color(LauncherTheme.TextDim, 0.7f));
            col.AddChild(note);
        }
        switch (s.Status)
        {
            case SteamStatus.Earned:
                col.AddChild(Ui.Label(s.EarnedAt is { } at ? $"EARNED · RECORDED {at.LocalDateTime:d MMM yyyy}".ToUpperInvariant() : "EARNED", "Caption"));
                break;
            case SteamStatus.Possible:
                col.AddChild(Ui.Label("AN ENDING WAS REACHED · THE SAVE DOES NOT SAY WHICH", "Caption"));
                break;
            case SteamStatus.NotTracked:
                var n = Ui.Label("NOT IN THE SAVE", "Caption");
                n.AddThemeColorOverride("font_color", new Color(LauncherTheme.TextDim, 0.7f));
                col.AddChild(n);
                break;
            default:
                var p = Ui.HBox(10);
                p.AddChild(new Bar { Share = (float)s.Fraction, Colour = LauncherTheme.AccentDim.Lightened(0.2f), CustomMinimumSize = new Vector2(0, 3), SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ShrinkCenter });
                var c = Ui.Label(s.Goal > 1 ? $"{s.Progress:N0} / {s.Goal:N0}" : "NOT YET", "Caption");
                c.AddThemeColorOverride("font_color", new Color(LauncherTheme.TextDim, 0.8f));
                p.AddChild(c);
                col.AddChild(p);
                break;
        }
        return card;
    }

    // ------------------------------------------------------------------ Overview

    void BuildOverview()
    {
        var worlds = Ui.HBox(14);
        foreach (var style in WorldStyle.All) worlds.AddChild(WorldCard(style, _book.Totals(style.Game)));
        _body.AddChild(worlds);

        var middle = Ui.HBox(36);
        middle.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _body.AddChild(middle);

        var rhythm = Ui.VBox(8);
        rhythm.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        rhythm.SizeFlagsStretchRatio = 1.6f;
        var days = _book.PlayByDay(30);
        var rhythmHead = Ui.HBox(12);
        rhythmHead.AddChild(Ui.Label("THE LAST THIRTY DAYS", "Caption"));
        rhythmHead.AddChild(Ui.Spacer());
        foreach (var style in WorldStyle.All)
        {
            rhythmHead.AddChild(new TextureRect { Texture = LauncherTheme.Diamond(8, Tint(style.Game)), StretchMode = TextureRect.StretchModeEnum.KeepCentered });
            rhythmHead.AddChild(Ui.Label(style.Realm.ToUpperInvariant(), "Caption"));
        }
        rhythm.AddChild(rhythmHead);
        rhythm.AddChild(new PlayChart { Days = days, CustomMinimumSize = new Vector2(0, 150), SizeFlagsHorizontal = SizeFlags.ExpandFill });
        long month = days.Sum(d => d.Total);
        int active = days.Count(d => d.Total > 0);
        rhythm.AddChild(Ui.Label(month > 0
            ? $"{JourneyBook.Clock(month)} over {Plural(active, "day")} of play  ·  longest day {JourneyBook.Clock(days.Max(d => d.Total))}"
            : "No sessions in the last thirty days.", "DimLabel"));
        middle.AddChild(rhythm);

        var reach = Ui.VBox(8);
        reach.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        reach.AddChild(Ui.Label("WITHIN REACH", "Caption"));
        var closest = _book.ClosestAchievements(4);
        if (closest.Count == 0) reach.AddChild(Ui.Label("Fell a lord or light a bonfire to start on the achievements.", "ItalicLabel"));
        foreach (var a in closest)
            reach.AddChild(BarRow(a.Def.Title, a.Def.Description, (float)a.Fraction, $"{a.Progress:N0} / {a.Goal:N0}", LauncherTheme.AccentDim.Lightened(0.25f), plainCaption: true));
        middle.AddChild(reach);

        var lower = Ui.HBox(36);
        lower.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _body.AddChild(lower);

        var deaths = Ui.VBox(8);
        deaths.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        deaths.AddChild(Ui.Label("WHERE YOU FELL", "Caption"));
        var areas = _book.DeathsByArea();
        if (areas.Count == 0)
            deaths.AddChild(Ui.Label("No deaths recorded in an area yet. Each session's deaths are put against the area you were pushing into.", "ItalicLabel"));
        int top = areas.Count > 0 ? areas[0].Deaths : 1;
        foreach (var a in areas.Take(10)) deaths.AddChild(BarRow(a.Area, WorldStyle.For(a.Game).Realm, a.Deaths, top, Tint(a.Game)));
        if (_book.CarriedDeaths() is > 0 and var carried)
            deaths.AddChild(Ui.Label($"{carried:N0} deaths from before the journal began have no area.", "DimLabel"));
        lower.AddChild(deaths);

        var hardest = Ui.VBox(8);
        hardest.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        hardest.AddChild(Ui.Label("THE HARDEST LORDS", "Caption"));
        var bosses = _book.HardestBosses();
        if (bosses.Count == 0)
            hardest.AddChild(Ui.Label("Lords you fell from now on are listed here with the deaths their area cost you.", "ItalicLabel"));
        int worst = bosses.Count > 0 ? Math.Max(1, bosses[0].Deaths) : 1;
        foreach (var b in bosses.Take(10))
            hardest.AddChild(BarRow(b.Name, b.Flawless ? $"{b.Area}  ·  CLEAN KILL" : b.Area, b.Deaths, worst, LauncherTheme.Accent));
        lower.AddChild(hardest);

        _body.AddChild(Ui.Label("Saves only keep running totals, so the launcher compares each read with the last. Deaths are counted per session against the lord felled in it, or else the area you were pushing into.", "DimLabel"));
    }

    static Control WorldCard(WorldStyle style, WorldTotals t)
    {
        var card = new PanelContainer { ThemeTypeVariation = t.Sessions > 0 || t.PlaySeconds > 0 ? "CardFelled" : "CardDim", SizeFlagsHorizontal = SizeFlags.ExpandFill };
        var col = Ui.VBox(4);
        card.AddChild(col);
        var title = Ui.Label(style.Title, "Caption");
        title.AddThemeColorOverride("font_color", style.Glow.Lerp(LauncherTheme.Bone, 0.45f));
        col.AddChild(title);
        col.AddChild(Ui.Label(style.Realm, "HeaderMedium"));
        if (t.PlaySeconds == 0 && t.Sessions == 0)
        {
            col.AddChild(Ui.Label("Not yet visited", "ItalicLabel"));
            return card;
        }
        var grid = new GridContainer { Columns = 2 };
        grid.AddThemeConstantOverride("h_separation", 22);
        void Row(string k, string v) { grid.AddChild(Ui.Label(k, "DimLabel")); grid.AddChild(Ui.Label(v, "ValueLabel")); }
        Row("Played", t.Sessions > 0 ? $"{JourneyBook.Clock(t.PlaySeconds)}  ({Plural(t.Sessions, "session")})" : $"{JourneyBook.Clock(t.PlaySeconds)}, before the journal");
        Row("Deaths", t.Deaths.ToString("N0"));
        Row("Lords", $"{t.BossesFelled} of {t.BossesTotal}");
        Row("Souls", t.SoulsEarned == 0 && t.Game == Game.Dsr && t.Sessions == 0 ? "counted from your next session" : (t.SoulsEstimated ? "~" : "") + t.SoulsEarned.ToString("N0"));
        Row("Bonfires", t.BonfiresLit.ToString("N0"));
        Row("Highest", $"SL {t.HighestSoulLevel}{(t.HighestNewGamePlus > 0 ? $", NG+{t.HighestNewGamePlus}" : "")}");
        if (t.LastPlayed is { } lp) Row("Last played", lp.LocalDateTime.ToString("d MMM yyyy"));
        col.AddChild(grid);
        return card;
    }

    static Control BarRow(string name, string caption, int value, int max, Color colour) =>
        BarRow(name, caption, max <= 0 ? 0 : (float)value / max, value.ToString("N0"), colour);

    static Control BarRow(string name, string caption, float share, string valueText, Color colour, bool plainCaption = false)
    {
        var row = Ui.VBox(2);
        var top = Ui.HBox(10);
        var n = Ui.Label(name, "BodyLabel");
        n.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        n.ClipText = true;
        n.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        top.AddChild(n);
        top.AddChild(Ui.Label(valueText, "ValueLabel", HorizontalAlignment.Right));
        row.AddChild(top);
        row.AddChild(new Bar { Share = share, Colour = colour, CustomMinimumSize = new Vector2(0, 4), SizeFlagsHorizontal = SizeFlags.ExpandFill });
        var c = plainCaption ? Ui.Label(caption, "DimLabel") : Ui.Label(caption.ToUpperInvariant(), "Caption");
        if (!plainCaption) c.AddThemeFontSizeOverride("font_size", 10);
        c.ClipText = true;
        c.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        row.AddChild(c);
        return row;
    }

    // ------------------------------------------------------------------ Timeline

    void BuildTimeline()
    {
        var filters = Ui.HBox(22);
        var group = new ButtonGroup();
        void Filter(string label, Game? g)
        {
            var b = new Button { Text = label, ThemeTypeVariation = "NavButton", ToggleMode = true, ButtonGroup = group, ButtonPressed = _timelineWorld == g, MouseDefaultCursorShape = CursorShape.PointingHand };
            b.AddThemeFontSizeOverride("font_size", 13);
            b.Pressed += () => { _timelineWorld = g; Rebuild(); };
            filters.AddChild(b);
        }
        Filter("ALL WORLDS", null);
        foreach (var s in WorldStyle.All) Filter(s.Realm.ToUpperInvariant(), s.Game);

        if (_world == null) _body.AddChild(filters);
        var events = _book.Timeline(_world ?? _timelineWorld);
        if (events.Count == 0)
        {
            _body.AddChild(Ui.Label("The timeline fills in as you play: every session, lord, bonfire and achievement, newest first.", "ItalicLabel"));
            return;
        }
        DateTime? day = null;
        VBoxContainer? list = null;
        foreach (var e in events.Take(400))
        {
            var local = e.At.LocalDateTime;
            if (day != local.Date)
            {
                day = local.Date;
                _body.AddChild(Ui.Label(local.ToString("dddd d MMMM yyyy").ToUpperInvariant(), "Caption"));
                list = Ui.VBox(6);
                _body.AddChild(list);
            }
            list!.AddChild(EventRow(e));
        }
        if (events.Count > 400) _body.AddChild(Ui.Label($"{events.Count - 400:N0} older entries not shown.", "DimLabel"));
    }

    static Control EventRow(JourneyEvent e)
    {
        var row = Ui.HBox(14);
        var time = Ui.Label(e.At.LocalDateTime.ToString("HH:mm"), "DimLabel");
        time.CustomMinimumSize = new Vector2(48, 0);
        row.AddChild(time);
        var colour = e.Game is { } g ? Tint(g) : LauncherTheme.Accent;
        bool major = e.Kind is JourneyEventKind.Boss or JourneyEventKind.Achievement or JourneyEventKind.NewGamePlus;
        row.AddChild(new TextureRect { Texture = LauncherTheme.Diamond(major ? 12 : 8, major ? LauncherTheme.Accent : new Color(colour, 0.7f)), StretchMode = TextureRect.StretchModeEnum.KeepCentered, CustomMinimumSize = new Vector2(14, 0) });
        var realm = Ui.Label(e.Game is { } gg ? WorldStyle.For(gg).Realm.ToUpperInvariant() : "", "Caption");
        realm.CustomMinimumSize = new Vector2(104, 0);
        realm.AddThemeFontSizeOverride("font_size", 10);
        realm.AddThemeColorOverride("font_color", colour.Lerp(LauncherTheme.TextDim, 0.4f));
        row.AddChild(realm);
        var text = Ui.Label(e.Text, major ? "BodyLabel" : "ValueLabel");
        text.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        text.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        if (major) text.AddThemeColorOverride("font_color", LauncherTheme.Bone);
        else text.AddThemeColorOverride("font_color", LauncherTheme.Text);
        row.AddChild(text);
        return row;
    }

    // ------------------------------------------------------------------ Achievements

    static readonly (string Group, string Title)[] Groups =
        [("trilogy", "ACROSS THE TRILOGY"), ("lothric", "LOTHRIC"), ("drangleic", "DRANGLEIC"), ("lordran", "LORDRAN"), ("journey", "THE ROAD")];

    void BuildAchievements(IReadOnlyList<AchievementState> all)
    {
        if (all.Count == 0)
        {
            _body.AddChild(Ui.Label("Achievement data is missing from this install. Reinstall the launcher to restore it.", "DimLabel"));
            return;
        }
        foreach (var (group, title) in Groups)
        {
            var items = all.Where(a => a.Def.Group == group).ToList();
            if (items.Count == 0) continue;
            var head = Ui.HBox(12);
            head.AddChild(Ui.Label(title, "Caption"));
            head.AddChild(Ui.Label($"{items.Count(a => a.Unlocked)} / {items.Count}", "DimLabel"));
            _body.AddChild(head);
            var grid = new GridContainer { Columns = 3, SizeFlagsHorizontal = SizeFlags.ExpandFill };
            grid.AddThemeConstantOverride("h_separation", 12);
            grid.AddThemeConstantOverride("v_separation", 12);
            // Earned first (newest first), then the closest to done.
            foreach (var a in items.OrderByDescending(a => a.Unlocked).ThenByDescending(a => a.UnlockedAt).ThenByDescending(a => a.Fraction))
                grid.AddChild(AchievementCard(a));
            _body.AddChild(grid);
        }
    }

    static Control AchievementCard(AchievementState a)
    {
        var card = new PanelContainer { ThemeTypeVariation = a.Unlocked ? "CardFelled" : "CardDim", CustomMinimumSize = new Vector2(420, 112), SizeFlagsHorizontal = SizeFlags.ExpandFill };
        var col = Ui.VBox(4);
        card.AddChild(col);
        var top = Ui.HBox(8);
        var name = Ui.Label(a.Def.Title, "BodyLabel");
        name.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        name.AddThemeColorOverride("font_color", a.Unlocked ? LauncherTheme.Bone : new Color(LauncherTheme.Text, 0.6f));
        top.AddChild(name);
        if (a.Unlocked) top.AddChild(new TextureRect { Texture = LauncherTheme.Diamond(12, LauncherTheme.Accent), StretchMode = TextureRect.StretchModeEnum.KeepCentered });
        col.AddChild(top);
        var desc = Ui.Label(a.Def.Description, "DimLabel");
        desc.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        desc.SizeFlagsVertical = SizeFlags.ExpandFill;
        col.AddChild(desc);
        if (a.Unlocked)
        {
            col.AddChild(Ui.Label($"EARNED {a.UnlockedAt!.Value.LocalDateTime:d MMM yyyy}".ToUpperInvariant(), "Caption"));
        }
        else
        {
            var p = Ui.HBox(10);
            var bar = new Bar { Share = (float)a.Fraction, Colour = LauncherTheme.AccentDim.Lightened(0.2f), CustomMinimumSize = new Vector2(0, 3), SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ShrinkCenter };
            p.AddChild(bar);
            var n = Ui.Label($"{a.Progress:N0} / {a.Goal:N0}", "Caption");
            n.AddThemeColorOverride("font_color", new Color(LauncherTheme.TextDim, 0.8f));
            p.AddChild(n);
            col.AddChild(p);
        }
        return card;
    }

    // ------------------------------------------------------------------ bits

    static Control Stat(string caption, string value, string? tooltip = null)
    {
        var card = new PanelContainer { ThemeTypeVariation = "CardDim", SizeFlagsHorizontal = SizeFlags.ExpandFill, TooltipText = tooltip ?? "" };
        var col = Ui.VBox(0);
        card.AddChild(col);
        col.AddChild(Ui.Label(caption, "Caption"));
        var v = Ui.Label(value, "HeaderMedium");
        v.AddThemeFontSizeOverride("font_size", 28);
        v.AddThemeColorOverride("font_color", LauncherTheme.Bone);
        col.AddChild(v);
        return card;
    }

    /// <summary>One colour per world that stays apart in charts (the backdrop glows are all firelight orange).</summary>
    static Color Tint(Game game) => game switch
    {
        Game.Ds2 => new Color("6fb3a6"),   // Drangleic: sea-teal
        Game.Dsr => new Color("8d97d4"),   // Lordran: moonlight
        _ => new Color("e0894a"),          // Lothric: ember
    };

    static string Short(long n) => n >= 10_000_000 ? $"{n / 1_000_000.0:0.#}M" : n >= 100_000 ? $"{n / 1000.0:0}k" : n.ToString("N0");

    static string Plural(int n, string word) => n == 1 ? $"1 {word}" : $"{n:N0} {word}s";

    /// <summary>Thirty days of play as stacked columns, one colour per world, with the week starts marked.</summary>
    sealed partial class PlayChart : Control
    {
        public IReadOnlyList<PlayDay> Days = [];

        public override void _Draw()
        {
            if (Days.Count == 0) return;
            const float labelH = 18;
            const float axis = 30;
            float h = Size.Y - labelH, slot = (Size.X - axis) / Days.Count, bar = Math.Max(2, slot * 0.62f);
            long max = Math.Max(3600, Days.Max(d => d.Total));
            // Hour guides.
            for (long hr = 3600; hr <= max; hr += max > 6 * 3600 ? 3 * 3600 : 3600)
            {
                float y = h - h * hr / max;
                DrawLine(new Vector2(axis, y), new Vector2(Size.X, y), new Color(1, 1, 1, 0.05f));
                DrawString(LauncherTheme.Serif, new Vector2(0, y + 4), $"{hr / 3600}h", HorizontalAlignment.Left, axis, 12, new Color(LauncherTheme.TextDim, 0.7f));
            }
            DrawLine(new Vector2(axis, h), new Vector2(Size.X, h), new Color(LauncherTheme.Accent, 0.25f));
            for (int i = 0; i < Days.Count; i++)
            {
                var d = Days[i];
                float x = axis + i * slot + (slot - bar) / 2, y = h;
                foreach (var style in WorldStyle.All)
                {
                    if (!d.Seconds.TryGetValue(style.Game, out var s) || s <= 0) continue;
                    float bh = Math.Max(2, h * s / max);
                    DrawRect(new Rect2(x, y - bh, bar, bh), new Color(Tint(style.Game), 0.85f));
                    y -= bh;
                }
                if (d.Total > 0) DrawRect(new Rect2(x, y - 1, bar, 1), LauncherTheme.Bone);
                bool today = i == Days.Count - 1;
                if (today || d.Day.DayOfWeek == DayOfWeek.Monday)
                    DrawString(LauncherTheme.Serif, new Vector2(axis + i * slot + slot / 2 - 40, Size.Y - 2), today ? "today" : d.Day.ToString("d MMM"),
                        HorizontalAlignment.Center, 80, 12, new Color(LauncherTheme.TextDim, today ? 1f : 0.75f));
            }
        }
    }

    /// <summary>A thin progress line: dim track, coloured fill, soft end.</summary>
    sealed partial class Bar : Control
    {
        public float Share;
        public Color Colour = LauncherTheme.Accent;

        public override void _Draw()
        {
            DrawRect(new Rect2(Vector2.Zero, Size), new Color(1, 1, 1, 0.06f));
            float w = Size.X * Math.Clamp(Share, 0, 1);
            if (w <= 0) return;
            DrawRect(new Rect2(0, 0, w, Size.Y), new Color(Colour, 0.85f));
            DrawRect(new Rect2(Math.Max(0, w - 2), 0, 2, Size.Y), LauncherTheme.Bone);
        }
    }
}
