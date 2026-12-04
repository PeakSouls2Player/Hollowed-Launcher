using DSCollection.Core.Model;
using DSCollection.Core.Saves;
using DSCollection.Launcher.Model;
using DSCollection.Launcher.Model.Health;
using DSCollection.Launcher.Model.Launch.Classic;
using DSCollection.Launcher.Model.Setup;
using DSCollection.Launcher.UI.Shell.Pad;
using Godot;

namespace DSCollection.Launcher.UI.Shell;

/// <summary>
/// The first-run setup wizard: a full-screen, controller-first walk through Welcome, Games, Steam, Mods, How you play,
/// Your character and Ready. The checks and repairs are <see cref="FirstRunSetup"/> (the health check's lines included),
/// run off the main thread; the safe repairs are applied by themselves and listed as "fixed for you". The owner
/// (LauncherRoot.Setup.cs) carries out the play-mode and character choices and what happens on finish.
/// Pad: A select, B back, Y check again, X the focused row's other action (a missing game's Steam page). Up/down move.
/// </summary>
public partial class SetupWizard : Control
{
    public event Action<PlayMode>? PlayModeChosen;
    /// <summary>A character of DS3's Collection save was chosen; the owner calls <see cref="CharacterDone"/> or <see cref="CharacterFailed"/>.</summary>
    public event Action<string, CharacterSummary>? CharacterChosen;
    /// <summary>"Create your hero here": the owner opens the launcher's character creator over the wizard and calls
    /// <see cref="CharacterDone"/> when it made one.</summary>
    public event Action? CreateRequested;
    /// <summary>The wizard closed. True: no character yet in Cross Mode, so the journey begins in Lothric.</summary>
    public event Action<bool>? Finished;

    /// <summary>What the checks read; asked on every scan (the settings may have changed).</summary>
    public Func<SetupEnvironment>? Environment { get; set; }
    /// <summary>The character step's state; asked on every scan.</summary>
    public Func<SetupCharacter>? ReadCharacter { get; set; }
    /// <summary>"Start Steam now" (Windows): brings Steam up outside the launcher's process tree; returns a log line.</summary>
    public Func<Task<string?>>? StartSteam { get; set; }
    /// <summary>Apply the repairs without asking (off in screenshot runs: they would touch the PC).</summary>
    public bool AutoRepair { get; set; } = true;
    public bool ReduceMotion { get; set; }
    /// <summary>True while a layer over the wizard (the character creator) has the input.</summary>
    public Func<bool>? Paused { get; set; }
    public PlayMode Mode { get; set; } = PlayMode.Collection;
    public bool ModeChosen { get; set; }
    /// <summary>Whether the launcher's desktop shortcut is already there (Ready shows it as done); null hides the row.</summary>
    public Func<bool>? ShortcutPresent { get; set; }
    /// <summary>Ready's "Desktop shortcut" row: on by default; read by the owner when <see cref="Finished"/> fires.</summary>
    public bool WantsDesktopShortcut { get; private set; } = true;

    static readonly SetupStep[] Steps = [SetupStep.Welcome, SetupStep.Games, SetupStep.Steam, SetupStep.Mods, SetupStep.PlayMode, SetupStep.Character, SetupStep.Ready];
    static readonly Color Ok = new("8fae6b");
    static readonly Color Warn = new("d6a64a");

    SetupStep _step = SetupStep.Welcome;
    SetupReport? _report;
    SetupCharacter? _character;
    readonly List<string> _fixed = [];
    string? _note;
    bool _scanning, _closing, _busy, _preview;
    int _scanId;

    Control _card = null!;
    VBoxContainer _rail = null!;
    MarginContainer _bodyHost = null!;
    Control? _body;
    HBoxContainer _hints = null!;
    Button _back = null!, _next = null!;
    Label _stepCaption = null!;
    readonly Dictionary<Button, Action> _xActions = [];
    Button? _shortcutRow;

    public override void _Ready()
    {
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        MouseFilter = MouseFilterEnum.Stop;
        Visible = false;

        // The world's backdrop glows through, darkened to a hearth.
        AddChild(new Scrim(0.9f));
        AddChild(new Vignette { AnchorRight = 1, AnchorBottom = 1, MouseFilter = MouseFilterEnum.Ignore });

        var center = new CenterContainer { AnchorRight = 1, AnchorBottom = 1, MouseFilter = MouseFilterEnum.Ignore };
        AddChild(center);
        var row = Ui.HBox(0);
        center.AddChild(row);

        // ---- the rail: logotype and the seven steps
        // Wide enough for the longest step in its bold "current" look, so the dialog never shifts between steps.
        var railPanel = new PanelContainer { CustomMinimumSize = new Vector2(320, 700) };
        railPanel.AddThemeStyleboxOverride("panel", MenuStyle.Panel(0.98f, false, 0));
        row.AddChild(railPanel);
        var railCol = Ui.VBox(6);
        railPanel.AddChild(Ui.Margin(railCol, 26, 30, 22, 24));
        var mark = new Label { Text = "DARK SOULS" };
        mark.AddThemeFontOverride("font", LauncherTheme.Wordmark);
        mark.SetMeta("keep_caps", true);
        mark.AddThemeFontSizeOverride("font_size", 30);
        mark.AddThemeColorOverride("font_color", LauncherTheme.Bone);
        railCol.AddChild(mark);
        var sub = new Label { Text = "HOLLOWED COLLECTION" };
        sub.AddThemeFontOverride("font", LauncherTheme.WordmarkWide);
        sub.SetMeta("keep_caps", true);
        sub.AddThemeFontSizeOverride("font_size", 11);
        sub.AddThemeColorOverride("font_color", LauncherTheme.Accent);
        railCol.AddChild(sub);
        railCol.AddChild(Ui.Margin(Ui.Rule(230), 0, 10, 0, 14));
        _rail = Ui.VBox(4);
        railCol.AddChild(_rail);
        railCol.AddChild(Ui.Spacer(horizontal: false));
        railCol.AddChild(Ui.Label("You can run setup again from Options.", "DimLabel"));

        // ---- the card: caption, the step's body, the footer
        var card = new PanelContainer { CustomMinimumSize = new Vector2(880, 700) };
        card.AddThemeStyleboxOverride("panel", MenuStyle.Panel(0.98f, true, 0));
        _card = card;
        row.AddChild(card);
        var col = Ui.VBox(0);
        card.AddChild(Ui.Margin(col, 40, 30, 40, 22));
        _stepCaption = Ui.Label("", "Caption");
        col.AddChild(_stepCaption);
        _bodyHost = new MarginContainer { SizeFlagsVertical = SizeFlags.ExpandFill, ClipContents = true };
        col.AddChild(_bodyHost);

        var foot = Ui.HBox(14);
        col.AddChild(Ui.Margin(foot, 0, 12, 0, 0));
        _hints = Ui.HBox(18);
        _hints.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        foot.AddChild(_hints);
        _back = new Button { Text = "BACK", ThemeTypeVariation = "NavButton", MouseDefaultCursorShape = CursorShape.PointingHand,
            CustomMinimumSize = new Vector2(120, 46) };  // the pad focus frame needs room round the word
        _back.Pressed += Back;
        foot.AddChild(_back);
        _next = new Button { Text = "BEGIN", ThemeTypeVariation = "PrimaryButton", MouseDefaultCursorShape = CursorShape.PointingHand, CustomMinimumSize = new Vector2(200, 46) };
        _next.AddThemeFontSizeOverride("font_size", 16);
        _next.Pressed += Next;
        foot.AddChild(_next);
        foreach (var b in new[] { _back, _next }) Focusable(b);
    }

    // ================================================================== open, scan, close

    /// <summary>Opens on Welcome and starts the checks in the background.</summary>
    public void Open()
    {
        _closing = _busy = _preview = false;
        _step = SetupStep.Welcome;
        _note = null;
        Visible = true;
        Modulate = new Color(1, 1, 1, 0);
        var tween = CreateTween().SetParallel();
        tween.TweenProperty(this, "modulate:a", 1f, ReduceMotion ? 0.2f : 0.7f).SetTrans(Tween.TransitionType.Sine);
        if (!ReduceMotion)
        {
            _card.PivotOffset = _card.Size / 2;
            _card.Scale = new Vector2(0.975f, 0.975f);
            tween.TweenProperty(_card, "scale", Vector2.One, 0.7f).SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.Out);
        }
        Go(SetupStep.Welcome, 0);
        Rescan();
    }

    /// <summary>Shows sample results without reading or touching anything (screenshots).</summary>
    public void Preview(SetupReport report, SetupCharacter character, IEnumerable<string> fixedLines, SetupStep step)
    {
        Open();
        _preview = true;
        _scanId++;
        _scanning = false;
        _report = report;
        _character = character;
        _fixed.Clear();
        _fixed.AddRange(fixedLines);
        Go(step, 0);
    }

    void Rescan()
    {
        if (_preview || Environment is not { } envOf) return;
        _scanning = true;
        int id = ++_scanId;
        RefreshRail();
        var env = envOf();
        var readCharacter = ReadCharacter;
        bool repair = AutoRepair;
        Task.Run(() =>
        {
            SetupReport? report = null;
            SetupCharacter? character = null;
            var fixedNow = new List<string>();
            string? error = null;
            try
            {
                report = FirstRunSetup.Scan(env);
                if (repair && report.Repairs.Count > 0)
                {
                    fixedNow.AddRange(FirstRunSetup.Repair(env, report));
                    report = FirstRunSetup.Scan(env);
                }
                character = readCharacter?.Invoke();
            }
            catch (Exception ex) { error = ex.Message; }
            Callable.From(() =>
            {
                if (!IsInstanceValid(this) || id != _scanId) return;
                _scanning = false;
                if (report != null) _report = report;
                if (character != null) _character = character;
                foreach (var f in fixedNow) if (!_fixed.Contains(f)) _fixed.Add(f);
                if (error != null) _note = $"The checks could not finish: {error}";
                Go(_step, 0, keepFocus: true);
            }).CallDeferred();
        });
    }

    /// <summary>Cross Mode with no hero and none to choose: the journey starts with character creation in DS3.</summary>
    bool NeedsLothric => Mode == PlayMode.Collection && _character is not { HasCharacter: true } and not { CanChoose: true };

    void Finish()
    {
        if (_closing) return;
        _closing = true;
        bool lothric = NeedsLothric;
        var t = CreateTween();
        t.TweenProperty(this, "modulate:a", 0f, ReduceMotion ? 0.15f : 0.6f).SetTrans(Tween.TransitionType.Sine);
        t.TweenCallback(Callable.From(() =>
        {
            Visible = false;
            Finished?.Invoke(lothric);
        }));
    }

    public void CharacterDone(string name)
    {
        _busy = false;
        _note = $"{name} now travels between all three worlds.";
        _character = _character is { } c ? c with { State = Model.OneCharacter.OneCharacterState.Ready, Name = name } : null;
        Go(SetupStep.Character, 0);
    }

    public void CharacterFailed(string why)
    {
        _busy = false;
        _note = why;
        Go(SetupStep.Character, 0, keepFocus: true);
    }

    // ================================================================== navigation

    void Next()
    {
        if (_closing || _busy) return;
        int i = Array.IndexOf(Steps, _step);
        if (_step == SetupStep.Ready) { Finish(); return; }
        // Choosing how to play is part of the flow: Continue on that page takes the mode shown as chosen.
        if (_step == SetupStep.PlayMode && !ModeChosen) ChooseMode(Mode, advance: false);
        Go(Steps[i + 1], +1);
    }

    void Back()
    {
        if (_closing || _busy || _step == SetupStep.Welcome) return;
        Go(Steps[Array.IndexOf(Steps, _step) - 1], -1);
    }

    void ChooseMode(PlayMode mode, bool advance)
    {
        Mode = mode;
        ModeChosen = true;
        PlayModeChosen?.Invoke(mode);
        if (advance) Go(SetupStep.Character, +1);
        else RefreshRail();
    }

    void Go(SetupStep step, int dir, bool keepFocus = false)
    {
        bool changed = step != _step;
        _step = step;
        if (changed) _note = null;
        int at = Array.IndexOf(Steps, step);
        _stepCaption.Text = step == SetupStep.Welcome ? "FIRST-TIME SETUP" : $"Step {at} of {Steps.Length - 1}  ·  {Name(step)}";
        _xActions.Clear();

        var old = _body;
        if (old != null)
        {
            if (dir == 0) old.QueueFree();
            else Ui.LeavePage(old, ReduceMotion, dir > 0 ? -28 : 28).Finished += old.QueueFree;
        }
        var body = Ui.VBox(12);
        body.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _body = body;
        _bodyHost.AddChild(body);
        Build(step, body);
        if (dir != 0) Ui.EnterPage(body, ReduceMotion, dir > 0 ? 28 : -28);

        _back.Visible = step != SetupStep.Welcome;
        _next.Text = step switch
        {
            SetupStep.Welcome => "BEGIN",
            SetupStep.Ready => NeedsLothric ? "BEGIN IN LOTHRIC" : "ENTER THE COLLECTION",
            SetupStep.PlayMode => ModeChosen ? "Continue" : $"Play {PlayModeChooser.Title(Mode)}",
            _ => "Continue",
        };
        // Ready refuses only when nothing can be played; the reason is on the page.
        _next.Disabled = step == SetupStep.Ready && _report is { CanFinish: false };
        RefreshRail();
        RefreshHints();
        if (!keepFocus || GetViewport().GuiGetFocusOwner() is not { } f || !IsAncestorOf(f) || !f.IsVisibleInTree())
            Callable.From(FocusDefault).CallDeferred();
    }

    void FocusDefault()
    {
        if (!Visible) return;
        // The first row that needs the player, else the primary button.
        var target = _body is { } b ? Focusables(b).FirstOrDefault(c => c.HasMeta("setup_attention")) : null;
        (target ?? (_next.Disabled ? (Control)_back : _next)).GrabFocus();
    }

    static string Name(SetupStep s) => s switch
    {
        SetupStep.Welcome => "Welcome",
        SetupStep.Games => "Your games",
        SetupStep.Steam => "Steam",
        SetupStep.Mods => "Mods",
        SetupStep.PlayMode => "How you play",
        SetupStep.Character => "Your character",
        _ => "Ready",
    };

    // ================================================================== the rail

    void RefreshRail()
    {
        foreach (var c in _rail.GetChildren()) c.QueueFree();
        int current = Array.IndexOf(Steps, _step);
        for (int i = 1; i < Steps.Length; i++)
        {
            var s = Steps[i];
            var line = Ui.HBox(12);
            bool here = i == current;
            HealthStatus? status = StatusOf(s);
            var icon = new TextureRect
            {
                Texture = LauncherTheme.Diamond(here ? 14 : 10, status is { } st ? Tint(st) : here ? LauncherTheme.Accent : LauncherTheme.AccentDim),
                StretchMode = TextureRect.StretchModeEnum.KeepCentered,
                CustomMinimumSize = new Vector2(18, 34),
            };
            line.AddChild(icon);
            var label = new Label { Text = Name(s), VerticalAlignment = VerticalAlignment.Center };
            label.AddThemeFontOverride("font", LauncherTheme.DisplayWide);
            label.AddThemeFontSizeOverride("font_size", here ? 15 : 13);
            label.AddThemeColorOverride("font_color", here ? LauncherTheme.Bone : i < current ? LauncherTheme.Text : LauncherTheme.TextDim);
            line.AddChild(label);
            if (here)
            {
                var bar = new ColorRect { Color = LauncherTheme.Accent, CustomMinimumSize = new Vector2(3, 22), SizeFlagsVertical = SizeFlags.ShrinkCenter };
                line.AddChild(Ui.Spacer());
                line.AddChild(bar);
            }
            _rail.AddChild(line);
        }
    }

    /// <summary>A step's mark on the rail: null while it is still unknown (checking, or not reached).</summary>
    HealthStatus? StatusOf(SetupStep s)
    {
        if (s is SetupStep.Games or SetupStep.Steam or SetupStep.Mods)
            return _report == null || _scanning && _report == null ? null : _report.StatusOf(s);
        if (s == SetupStep.PlayMode) return ModeChosen ? HealthStatus.Ok : null;
        if (s == SetupStep.Character)
            return Mode == PlayMode.Classic || _character is { HasCharacter: true } ? HealthStatus.Ok : _character == null ? null : HealthStatus.Warn;
        if (s == SetupStep.Ready) return _report is { } r ? (r.CanFinish ? HealthStatus.Ok : HealthStatus.Fail) : null;
        return null;
    }

    // ================================================================== the pages

    void Build(SetupStep step, VBoxContainer body)
    {
        switch (step)
        {
            case SetupStep.Welcome: BuildWelcome(body); break;
            case SetupStep.Games: BuildGames(body); break;
            case SetupStep.Steam: BuildSteam(body); break;
            case SetupStep.Mods: BuildMods(body); break;
            case SetupStep.PlayMode: BuildPlayMode(body); break;
            case SetupStep.Character: BuildCharacter(body); break;
            default: BuildReady(body); break;
        }
        if (_note is { } note)
        {
            var n = Ui.Label(note, "ItalicLabel");
            n.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            n.AddThemeColorOverride("font_color", note.Contains("could not", StringComparison.OrdinalIgnoreCase) || note.Contains("not in ", StringComparison.Ordinal) ? LauncherTheme.Danger : LauncherTheme.Accent);
            body.AddChild(n);
        }
    }

    static void Heading(VBoxContainer body, string title, string intro)
    {
        var h = new Label { Text = title };
        h.AddThemeFontOverride("font", LauncherTheme.DisplayWide);
        h.AddThemeFontSizeOverride("font_size", 34);
        h.AddThemeColorOverride("font_color", LauncherTheme.Bone);
        body.AddChild(Ui.Margin(h, 0, 6, 0, 0));
        var p = Ui.Label(intro, "ItalicLabel");
        p.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        p.AddThemeFontSizeOverride("font_size", 19);
        body.AddChild(p);
        body.AddChild(Ui.Margin(Ui.Rule(520), 0, 2, 0, 6));
    }

    void BuildWelcome(VBoxContainer body)
    {
        body.AddChild(Ui.Spacer(horizontal: false));
        Heading(body, "KINDLE THE FIRST FLAME",
            "Before your journey, the launcher readies everything: it finds your three games, checks Steam and the Collection's mods, " +
            "fixes what it can by itself, and sets up the one character you will carry between Lordran, Drangleic and Lothric.");
        var list = Ui.VBox(10);
        foreach (var (head, text) in new[]
        {
            ("Your games", "Dark Souls Remastered, Dark Souls II: Scholar of the First Sin and Dark Souls III, in any Steam library."),
            ("Steam", "Only proves you own the games. Offline mode is fine; nothing touches FromSoftware's servers."),
            ("Mods", "The Collection's mod pack, Mod Engine 3 and the server block, checked and repaired."),
            ("Your character", "Choose how you play, then the hero who walks all three worlds."),
        })
            list.AddChild(Point(head, text));
        body.AddChild(Ui.Margin(list, 0, 8, 0, 0));
        body.AddChild(Ui.Spacer(horizontal: false));
        var time = Ui.Label(_scanning ? "Looking over your PC in the background…" : "About a minute. Nothing is started or changed without saying so.", "DimLabel");
        body.AddChild(time);
    }

    void BuildGames(VBoxContainer body)
    {
        Heading(body, "YOUR GAMES", "Found in your Steam libraries. A missing game only stays dark on Home; you can play the others.");
        if (Pending(body)) return;
        foreach (var g in _report!.Games)
        {
            var info = GameInfo.Of(g.Game);
            string detail = g.Found ? $"{g.Folder}" : g.Detail;
            string chip = g.Status switch { HealthStatus.Ok => "FOUND", HealthStatus.Warn => "LOOK", _ => "MISSING" };
            var row = Row(g.Name, detail, g.Status, chip, () => PickFolder(g.Game));
            row.TooltipText = g.Found ? $"{g.Where}. Press to choose another folder." : "Press to choose its folder.";
            if (!g.Found)
            {
                row.SetMeta("setup_attention", true);
                _xActions[row] = () => OS.ShellOpen($"https://store.steampowered.com/app/{info.SteamAppId}/");
            }
            body.AddChild(row);
        }
        foreach (var g in _report.Games.Where(g => g.Status != HealthStatus.Ok && g.Fix != null))
            body.AddChild(Fix(g.Fix!, GameInfo.Of(g.Game).Label));
        FixedFor(body, SetupStep.Games);
        if (_report.Libraries.Count > 0)
            body.AddChild(OneLine(Ui.Label($"Searched: {string.Join("  ·  ", _report.Libraries)}", "DimLabel")));
    }

    void BuildSteam(VBoxContainer body)
    {
        Heading(body, "STEAM", "Steam only proves you own the games. Offline mode is fine, and the Collection never goes near FromSoftware's servers.");
        if (Pending(body)) return;
        var s = _report!.Steam;
        string chip = !s.Installed ? "NOT INSTALLED" : !s.Running ? "CLOSED" : s.Status == HealthStatus.Ok ? "READY" : "LOOK";
        Action? press = null;
        if (!s.Installed) press = () => OS.ShellOpen("https://store.steampowered.com/about/");
        else if (!s.Running && StartSteam is { } start) press = () => _ = StartSteamAsync(start);
        var row = Row("Steam", s.Detail, s.Status, chip, press);
        if (s.Status != HealthStatus.Ok) row.SetMeta("setup_attention", true);
        row.TooltipText = !s.Installed ? "Press to get Steam." : !s.Running ? "Press to start Steam now (optional)." : "";
        body.AddChild(row);
        if (s.Fix != null) body.AddChild(Fix(s.Fix));
        FixedFor(body, SetupStep.Steam);
        if (s.Installed && !s.Running)
            body.AddChild(Ui.Label("No need to open it yourself: Travel brings Steam up quietly when a game needs it.", "DimLabel"));
    }

    async Task StartSteamAsync(Func<Task<string?>> start)
    {
        if (_busy) return;
        _busy = true;
        _note = "Starting Steam in the background…";
        Go(SetupStep.Steam, 0, keepFocus: true);
        string? line;
        try { line = await start(); }
        catch (Exception ex) { line = ex.Message; }
        if (!IsInstanceValid(this)) return;
        _busy = false;
        _note = line ?? "Steam is up.";
        Rescan();
    }

    void BuildMods(VBoxContainer body)
    {
        Heading(body, "MODS", "The Collection's mod pack, Mod Engine 3 and the block that keeps every game off FromSoftware's servers.");
        if (Pending(body)) return;
        var mods = _report!.Mods;
        bool packMissing = mods.Any(m => m.Status == HealthStatus.Fail && m.Area == "Mods") && Core.Launch.BundledMods.Root == null;
        if (packMissing)
        {
            string here = Path.Combine(Path.GetDirectoryName(OS.GetExecutablePath()) ?? ".", "mods");
            var row = Row("The mods pack is not installed", $"Extract DSCollection-mods into the launcher's folder, so {here} exists.", HealthStatus.Fail, "MISSING",
                () => OS.ShellOpen(Path.GetDirectoryName(OS.GetExecutablePath()) ?? "."));
            row.SetMeta("setup_attention", true);
            row.TooltipText = "Press to open the launcher's folder.";
            body.AddChild(row);
        }
        var scroll = new ScrollContainer { SizeFlagsVertical = SizeFlags.ExpandFill, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        var list = Ui.VBox(8);
        list.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        scroll.AddChild(list);
        foreach (var m in mods.OrderByDescending(m => m.Status))
        {
            string chip = m.Status switch { HealthStatus.Ok => "READY", HealthStatus.Warn => "LOOK", _ => "NEEDS FIXING" };
            Action? open = m.Open is { } o && (Directory.Exists(o) || File.Exists(o)) ? () => OS.ShellOpen(Directory.Exists(o) ? o : Path.GetDirectoryName(o) ?? o) : null;
            var row = Row(m.Title, m.Detail, m.Status, chip, open, compact: true);
            if (m.Status != HealthStatus.Ok) { row.SetMeta("setup_attention", true); row.TooltipText = m.Fix ?? ""; }
            list.AddChild(row);
        }
        body.AddChild(scroll);
        foreach (var m in mods.Where(m => m.Status != HealthStatus.Ok && m.Fix != null).Take(2))
            body.AddChild(Fix(m.Fix!, m.Title));
        FixedFor(body, SetupStep.Mods);
    }

    void BuildPlayMode(VBoxContainer body)
    {
        Heading(body, "HOW WILL YOU PLAY?", "You can change this any time from Home or Options.");
        var pair = Ui.HBox(18);
        pair.SizeFlagsVertical = SizeFlags.ExpandFill;
        foreach (var mode in new[] { PlayMode.Collection, PlayMode.Classic })
        {
            var b = new Button
            {
                ThemeTypeVariation = "SlotButton", CustomMinimumSize = new Vector2(370, 300), SizeFlagsHorizontal = SizeFlags.ExpandFill,
                MouseDefaultCursorShape = CursorShape.PointingHand, ToggleMode = true, ButtonPressed = ModeChosen && Mode == mode,
            };
            Focusable(b);
            var inner = Ui.VBox(8);
            inner.MouseFilter = MouseFilterEnum.Ignore;
            inner.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
            inner.OffsetLeft = 24; inner.OffsetRight = -24; inner.OffsetTop = 22; inner.OffsetBottom = -18;
            var t = new Label { Text = PlayModeChooser.Title(mode), MouseFilter = MouseFilterEnum.Ignore };
            t.AddThemeFontOverride("font", LauncherTheme.DisplayWide);
            t.AddThemeFontSizeOverride("font_size", 24);
            t.AddThemeColorOverride("font_color", mode == Mode ? LauncherTheme.Bone : LauncherTheme.Text);
            inner.AddChild(t);
            var tag = Ui.Label(PlayModeChooser.Tagline(mode), "ItalicLabel");
            tag.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            tag.MouseFilter = MouseFilterEnum.Ignore;
            inner.AddChild(tag);
            inner.AddChild(Ui.Margin(Ui.Rule(300), 0, 2, 0, 2));
            string[] points = mode == PlayMode.Collection
                ? ["One hero carried between all three games: level, gear, spells and souls.", "Straight into the world: no logos, no title screen.", "Online only with other Collection players."]
                : ["Each game as it shipped, with its own characters.", "No mods: started through Steam like normal.", "Your Cross Mode hero waits until you switch back."];
            foreach (var p in points)
            {
                var l = Ui.Label("◆  " + p, "BodyLabel");
                l.AutowrapMode = TextServer.AutowrapMode.WordSmart;
                l.MouseFilter = MouseFilterEnum.Ignore;
                l.AddThemeFontSizeOverride("font_size", 16);
                inner.AddChild(l);
            }
            if (mode == PlayMode.Collection)
            {
                var rec = Ui.Label("RECOMMENDED", "Caption");
                rec.AddThemeColorOverride("font_color", LauncherTheme.Accent);
                rec.MouseFilter = MouseFilterEnum.Ignore;
                inner.AddChild(Ui.Spacer(horizontal: false));
                inner.AddChild(rec);
            }
            b.AddChild(inner);
            var m = mode;
            b.Pressed += () => ChooseMode(m, advance: true);
            b.FocusEntered += () => { if (!ModeChosen) { Mode = m; _next.Text = $"Play {PlayModeChooser.Title(m)}"; } };
            if (mode == Mode) b.SetMeta("setup_attention", true);
            pair.AddChild(b);
        }
        body.AddChild(pair);
    }

    void BuildCharacter(VBoxContainer body)
    {
        if (Mode == PlayMode.Classic)
        {
            Heading(body, "YOUR CHARACTERS", "In Classic each game keeps its own characters: pick or create one on the game's title screen, as usual.");
            body.AddChild(Ui.Label("Switch to Cross Mode any time to carry one hero between the worlds.", "DimLabel"));
            return;
        }
        Heading(body, "YOUR CHARACTER", "One hero carries their souls, gear and spells into Lordran, Drangleic and Lothric. Their journey begins in Dark Souls III.");
        if (Pending(body)) return;
        var c = _character!;
        if (c.HasCharacter)
        {
            body.AddChild(Row(c.Name is { Length: > 0 } n ? n : "Your character", "Ready to travel between all three worlds.", HealthStatus.Ok, "CHOSEN", null));
            return;
        }
        if (c.State == Model.OneCharacter.OneCharacterState.Broken)
        {
            body.AddChild(Row("Your character could not be read", c.Problem ?? "", HealthStatus.Fail, "LOOK", null));
            body.AddChild(Fix("Restore it from System > Restore Points, or make a new one in Lothric."));
            return;
        }
        if (c.CanChoose)
        {
            body.AddChild(OneLine(Ui.Label("CHOOSE FROM YOUR COLLECTION SAVE  ·  " + c.Save!.Split('\\', '/')[^1], "Caption")));
            foreach (var s in c.Candidates)
            {
                var bits = new List<string>();
                if (s.StartingClass is { Length: > 0 } cls) bits.Add(cls);
                bits.Add($"Soul Level {s.SoulLevel}");
                if (s.PlayTimeSeconds is int t) bits.Add(Roster.PlayTime(t));
                var summary = s;
                var row = Row(s.Name.Length > 0 ? s.Name : "Unnamed", s.Problem ?? string.Join("  ·  ", bits), s.Problem == null ? HealthStatus.Ok : HealthStatus.Warn,
                    $"Slot {s.MenuPosition}", s.Problem == null ? () => Choose(c.Save!, summary) : null, neutral: true);
                if (s.Problem != null) row.Disabled = true;
                body.AddChild(row);
            }
            body.AddChild(Row("Create a new hero here", "Name, class and look, made in the launcher.", HealthStatus.Ok, "NEW HERO", RequestCreate, compact: true, neutral: true));
            return;
        }
        var create = Row("Create your hero here", "Choose a name, a class and a look. They begin at the Cemetery of Ash and travel to all three worlds.",
            HealthStatus.Ok, "NEW HERO", RequestCreate, neutral: true);
        create.SetMeta("setup_attention", true);
        body.AddChild(create);
        body.AddChild(Row("Or begin in Lothric", "Your first Travel opens Dark Souls III's own character creation; choose your hero here when you return.",
            HealthStatus.Ok, "IN GAME", Next, compact: true, neutral: true));
    }

    /// <summary>A layer over the wizard closed: the wizard takes the focus back on its current step.</summary>
    public void Resume() { if (Visible && !_closing) Go(_step, 0); }

    void RequestCreate()
    {
        if (_busy) return;
        if (_preview) { CharacterDone("Ashen One"); return; }
        CreateRequested?.Invoke();
    }

    void Choose(string save, CharacterSummary c)
    {
        if (_busy) return;
        _busy = true;
        _note = $"Making {c.Name} the shared character…";
        if (_preview) { CharacterDone(c.Name); return; }
        Go(SetupStep.Character, 0, keepFocus: true);
        CharacterChosen?.Invoke(save, c);
    }

    void BuildReady(VBoxContainer body)
    {
        bool ok = _report is not { CanFinish: false };
        Heading(body, ok ? "THE BONFIRE IS LIT" : "NOT QUITE READY",
            ok ? "Everything the Collection needs is in place. Rest a moment, then begin." : "The launcher needs at least one game and Steam before it can begin.");
        var list = Ui.VBox(8);
        foreach (var s in Steps.Skip(1).SkipLast(1))
        {
            var st = StatusOf(s) ?? HealthStatus.Warn;
            var line = Ui.HBox(12);
            line.AddChild(new TextureRect { Texture = LauncherTheme.Diamond(12, Tint(st)), StretchMode = TextureRect.StretchModeEnum.KeepCentered, CustomMinimumSize = new Vector2(16, 26) });
            var name = Ui.Label(Name(s), "HeaderSmall");
            name.CustomMinimumSize = new Vector2(190, 0);
            line.AddChild(name);
            var d = Ui.Label(Summary(s), "DimLabel");
            d.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            d.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
            line.AddChild(d);
            list.AddChild(line);
        }
        body.AddChild(list);
        if (ok && ShortcutPresent is { } present)
        {
            bool there = present();
            var row = there
                ? Row("Desktop shortcut", "The sun on your desktop opens the launcher.", HealthStatus.Ok, "ON YOUR DESKTOP", null, compact: true)
                : Row("Desktop shortcut", WantsDesktopShortcut ? "Put the sun on your desktop, so the launcher is one click away." : "No shortcut. Press to put one on your desktop.",
                    HealthStatus.Ok, WantsDesktopShortcut ? "ADD" : "SKIP", () =>
                    {
                        WantsDesktopShortcut = !WantsDesktopShortcut;
                        Go(SetupStep.Ready, 0);
                        // After Go's own deferred FocusDefault: the rebuilt row keeps the focus.
                        Callable.From(() => { if (_shortcutRow is { } r && IsInstanceValid(r)) r.GrabFocus(); }).CallDeferred();
                    }, compact: true, neutral: true);
            _shortcutRow = row;
            body.AddChild(Ui.Margin(row, 0, 10, 0, 0));
        }
        if (_fixed.Count > 0)
        {
            body.AddChild(Ui.Margin(Ui.Label($"FIXED FOR YOU  ·  {_fixed.Count}", "Caption"), 0, 10, 0, 0));
            foreach (var f in _fixed.Take(5)) body.AddChild(FixedLine(f));
        }
    }

    string Summary(SetupStep s)
    {
        if (_report is not { } r) return "Checking…";
        return s switch
        {
            SetupStep.Games => r.Games.Count(g => g.Found) switch
            {
                3 => "All three games found.",
                0 => "No game found.",
                int n => $"{n} of 3 found; missing {string.Join(", ", r.Games.Where(g => !g.Found).Select(g => GameInfo.Of(g.Game).Label))}.",
            },
            SetupStep.Steam => r.Steam.Detail,
            SetupStep.Mods => r.Mods.All(m => m.Status == HealthStatus.Ok) ? "Mods pack, Mod Engine 3 and the server block are ready."
                : $"{r.Mods.Count(m => m.Status == HealthStatus.Fail)} to fix, {r.Mods.Count(m => m.Status == HealthStatus.Warn)} to look at.",
            SetupStep.PlayMode => PlayModeChooser.Title(Mode) + ": " + PlayModeChooser.Tagline(Mode) + ".",
            SetupStep.Character => Mode == PlayMode.Classic ? "Each game keeps its own characters."
                : _character is { HasCharacter: true } c ? $"{c.Name} travels between all three worlds."
                : _character is { CanChoose: true } ch ? $"Not chosen yet: {ch.Candidates.Count(x => x.Problem == null)} in your Collection save; choose on the Your character step."
                : "Created on your first trip to Lothric.",
            _ => "",
        };
    }

    // ================================================================== pieces

    /// <summary>"Checking…" while the first scan runs. True when the page has nothing more to show yet.</summary>
    bool Pending(VBoxContainer body)
    {
        bool waiting = _report == null || _step == SetupStep.Character && _character == null && Mode == PlayMode.Collection;
        if (!waiting) return false;
        var l = Ui.Label(_scanning ? "Looking over your PC…" : "Not checked yet.", "ItalicLabel");
        body.AddChild(Ui.Margin(l, 0, 12, 0, 0));
        body.AddChild(new Ember { CustomMinimumSize = new Vector2(0, 60) });
        return true;
    }

    static Control Point(string head, string text)
    {
        var line = Ui.HBox(14);
        line.AddChild(new TextureRect { Texture = LauncherTheme.Diamond(9, LauncherTheme.Accent), StretchMode = TextureRect.StretchModeEnum.KeepCentered, CustomMinimumSize = new Vector2(12, 26), SizeFlagsVertical = SizeFlags.ShrinkBegin });
        var col = Ui.VBox(0);
        col.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        var h = Ui.Label(head, "HeaderSmall");
        h.AddThemeFontSizeOverride("font_size", 18);
        col.AddChild(h);
        var t = Ui.Label(text, "DimLabel");
        t.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        col.AddChild(t);
        line.AddChild(col);
        return line;
    }

    Button Row(string title, string detail, HealthStatus status, string chip, Action? press, bool compact = false, bool neutral = false)
    {
        var b = new Button
        {
            ThemeTypeVariation = "SlotButton", CustomMinimumSize = new Vector2(0, compact ? 62 : 76),
            MouseDefaultCursorShape = press != null ? CursorShape.PointingHand : CursorShape.Arrow,
        };
        Focusable(b);
        var inner = Ui.HBox(16);
        inner.MouseFilter = MouseFilterEnum.Ignore;
        inner.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        inner.OffsetLeft = 18; inner.OffsetRight = -20;
        Color tint = neutral ? LauncherTheme.Accent : Tint(status);
        inner.AddChild(new TextureRect { Texture = LauncherTheme.Diamond(14, tint), StretchMode = TextureRect.StretchModeEnum.KeepCentered, CustomMinimumSize = new Vector2(18, 0), MouseFilter = MouseFilterEnum.Ignore });
        var text = Ui.VBox(0);
        text.MouseFilter = MouseFilterEnum.Ignore;
        text.Alignment = BoxContainer.AlignmentMode.Center;
        text.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        var name = Ui.Label(title, "HeaderSmall");
        name.AddThemeFontSizeOverride("font_size", compact ? 17 : 21);
        name.AddThemeColorOverride("font_color", LauncherTheme.Bone);
        name.MouseFilter = MouseFilterEnum.Ignore;
        text.AddChild(name);
        var d = Ui.Label(detail, "DimLabel");
        d.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        d.ClipText = true;
        d.MouseFilter = MouseFilterEnum.Ignore;
        text.AddChild(d);
        inner.AddChild(text);
        var c = Ui.Label(chip, "Caption", HorizontalAlignment.Right);
        c.AddThemeColorOverride("font_color", tint);
        c.MouseFilter = MouseFilterEnum.Ignore;
        inner.AddChild(c);
        b.AddChild(inner);
        if (press != null) b.Pressed += () => { if (!_busy) press(); };
        b.FocusEntered += RefreshHints;
        return b;
    }

    /// <summary>A label that never widens the card: one line, cut with an ellipsis.</summary>
    static Label OneLine(Label l)
    {
        l.ClipText = true;
        l.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        l.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        return l;
    }

    static Label Fix(string text, string? what = null)
    {
        var f = Ui.Label((what == null ? "Fix: " : $"Fix ({what}): ") + text, "ItalicLabel");
        f.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        return f;
    }

    void FixedFor(VBoxContainer body, SetupStep step)
    {
        // The repair lines name what they touched; show the ones that belong to this page.
        string[] keys = step switch
        {
            SetupStep.Games => ["DS3:", "DS2:", "DS1:", "DSR:", "now plays from", "remembered", "old folder"],
            SetupStep.Steam => ["Steam's record"],
            _ => ["forgot", "Moved "],
        };
        foreach (var f in _fixed.Where(f => keys.Any(k => f.Contains(k, StringComparison.Ordinal)) && (step != SetupStep.Games || !f.Contains("save", StringComparison.OrdinalIgnoreCase))))
            body.AddChild(FixedLine(f));
    }

    static Control FixedLine(string text)
    {
        var line = Ui.HBox(10);
        line.AddChild(new TextureRect { Texture = LauncherTheme.Diamond(9, Ok), StretchMode = TextureRect.StretchModeEnum.KeepCentered, CustomMinimumSize = new Vector2(12, 22), SizeFlagsVertical = SizeFlags.ShrinkBegin });
        // A line that names its game first ("DS3: remembered...") reads "Fixed (DS3): remembered...", not two prefixes in a row.
        var named = System.Text.RegularExpressions.Regex.Match(text, @"^(DS3|DS2|DS1|DSR): ");
        var l = Ui.Label(named.Success ? $"Fixed ({named.Groups[1].Value}): {text[named.Length..]}" : "Fixed: " + text, "DimLabel");
        l.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        l.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        l.AddThemeColorOverride("font_color", Ok);
        line.AddChild(l);
        return line;
    }

    static void Focusable(Button b)
    {
        b.FocusMode = FocusModeEnum.All;
        // Its own focus edge: the shell's focus frame draws under this full-screen layer.
        b.AddThemeStyleboxOverride("focus", LauncherTheme.Box(new Color(0, 0, 0, 0), LauncherTheme.Accent, 2, 3, 6));
        b.SetMeta("pad_skip", true);
    }

    static Color Tint(HealthStatus s) => s switch { HealthStatus.Ok => Ok, HealthStatus.Warn => Warn, _ => LauncherTheme.Danger };

    void PickFolder(Game game)
    {
        if (_preview || Environment is not { } envOf) return;
        var info = GameInfo.Of(game);
        var dialog = new FileDialog
        {
            FileMode = FileDialog.FileModeEnum.OpenDir, Access = FileDialog.AccessEnum.Filesystem, UseNativeDialog = true,
            Title = $"Choose the {info.Name} folder",
        };
        var env = envOf();
        string common = Path.Combine(env.Settings.SteamRoot, "steamapps", "common");
        if (Directory.Exists(common)) dialog.CurrentDir = common;
        AddChild(dialog);
        dialog.DirSelected += dir =>
        {
            string? problem = FirstRunSetup.UseFolder(env, game, dir);
            _note = problem ?? $"{info.Label} will play from {dir}.";
            dialog.QueueFree();
            Rescan();
        };
        dialog.Canceled += dialog.QueueFree;
        dialog.PopupCentered(new Vector2I(900, 600));
    }

    // ================================================================== prompts and input

    void RefreshHints()
    {
        if (_hints == null) return;
        foreach (var c in _hints.GetChildren()) c.QueueFree();
        void Hint(PadButton b, string text)
        {
            var h = Ui.HBox(6);
            h.AddChild(new PadGlyph(b));
            h.AddChild(Ui.Label(text, "DimLabel"));
            _hints.AddChild(h);
        }
        Hint(PadButton.A, "Select");
        if (_step != SetupStep.Welcome) Hint(PadButton.B, "Back");
        if (_step is SetupStep.Games or SetupStep.Steam or SetupStep.Mods) Hint(PadButton.Y, "Check again");
        if (GetViewport()?.GuiGetFocusOwner() is Button f && _xActions.ContainsKey(f)) Hint(PadButton.X, "Steam store page");
    }

    public override void _Input(InputEvent e)
    {
        if (!Visible || _closing || e is InputEventMouse || Paused?.Invoke() == true) return;
        if (e.IsActionPressed("ui_cancel")) Back();
        else if (e.IsActionPressed("pad_y")) { if (_step is SetupStep.Games or SetupStep.Steam or SetupStep.Mods && !_scanning) { _note = null; Rescan(); Go(_step, 0, keepFocus: true); } }
        else if (e.IsActionPressed("pad_x")) { if (GetViewport().GuiGetFocusOwner() is Button f && _xActions.TryGetValue(f, out var x)) x(); }
        else if (e.IsActionPressed("ui_accept"))
        {
            // The GUI presses the focused button; with nothing of ours focused, land on the primary one first.
            if (GetViewport().GuiGetFocusOwner() is not Button { } b || !IsAncestorOf(b)) FocusDefault();
            else return;
        }
        else if (e.IsActionPressed("ui_up") || e.IsActionPressed("ui_down") || e.IsActionPressed("ui_left") || e.IsActionPressed("ui_right"))
            Move(e.IsActionPressed("ui_up") || e.IsActionPressed("ui_left") ? -1 : 1, e.IsActionPressed("ui_left") || e.IsActionPressed("ui_right"));
        else if (!e.IsPressed()) return;
        // Modal: nothing reaches the pages behind (the bumpers, F1, Settings).
        GetViewport().SetInputAsHandled();
    }

    void Move(int step, bool sideways)
    {
        var all = (_body is { } b ? Focusables(b) : []).Where(c => c is not Button { Disabled: true }).ToList();
        var foot = new List<Control>();
        if (_back.Visible) foot.Add(_back);
        if (!_next.Disabled) foot.Add(_next);
        var focus = GetViewport().GuiGetFocusOwner();
        // Left/right walk the footer (and the two play-mode cards); up/down walk the page's rows, then the footer.
        var order = sideways && (focus == null || foot.Contains(focus) || all.Count == 0) ? foot : all.Concat(foot).ToList();
        if (order.Count == 0) return;
        int at = focus == null ? -1 : order.IndexOf(focus);
        var next = order[at < 0 ? (step > 0 ? 0 : order.Count - 1) : Math.Clamp(at + step, 0, order.Count - 1)];
        next.GrabFocus();
        if (next.GetParent()?.GetParent() is ScrollContainer sc) sc.EnsureControlVisible(next);
    }

    static List<Control> Focusables(Node root)
    {
        var list = new List<Control>();
        foreach (var child in root.GetChildren())
        {
            if (child is not Control c || !c.Visible) continue;
            if (c is Button && c.FocusMode == FocusModeEnum.All) list.Add(c);
            else list.AddRange(Focusables(c));
        }
        return list;
    }

    // ================================================================== small visuals

    /// <summary>A soft dark edge around the screen.</summary>
    sealed partial class Vignette : Control
    {
        public override void _Draw()
        {
            const int bands = 18;
            for (int i = 0; i < bands; i++)
            {
                float a = 0.05f * (1 - (float)i / bands);
                float inset = i * 14;
                var r = new Rect2(inset, inset, Size.X - inset * 2, Size.Y - inset * 2);
                DrawRect(r, new Color(0, 0, 0, a), filled: false, width: 14);
            }
        }
    }

    /// <summary>Three embers breathing while the checks run.</summary>
    sealed partial class Ember : Control
    {
        double _t;
        public override void _Process(double delta) { _t += delta; QueueRedraw(); }
        public override void _Draw()
        {
            for (int i = 0; i < 3; i++)
            {
                float a = 0.25f + 0.75f * (0.5f + 0.5f * Mathf.Sin((float)_t * 3f - i * 0.9f));
                var c = new Vector2(24 + i * 22, Size.Y / 2);
                DrawColoredPolygon([c + new Vector2(0, -6), c + new Vector2(6, 0), c + new Vector2(0, 6), c + new Vector2(-6, 0)], new Color(LauncherTheme.Accent, a));
            }
        }
    }
}
