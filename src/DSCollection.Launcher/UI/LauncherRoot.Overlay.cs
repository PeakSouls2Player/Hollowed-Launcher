using System.Runtime.InteropServices;
using DSCollection.Core.Launch;
using DSCollection.Core.Model;
using DSCollection.Core.Overlay;
using DSCollection.Launcher.Model;
using DSCollection.Launcher.Model.Launch;
using DSCollection.Launcher.UI.Shell;
using DSCollection.Launcher.UI.Shell.Pad;
using Godot;

namespace DSCollection.Launcher.UI;

/// <summary>
/// The launcher as the in-game overlay (Steam/Discord style): it serves \\.\pipe\DSCollection.Overlay and tells
/// dscboot.dll it can be the overlay, so F1 in the game brings this window up, borderless and on top, exactly over
/// the game window while the game keeps running behind. "Back to game" (F1, Esc, the pad's View button or the button
/// in the corner) hands the foreground back and minimises the launcher. Protocol: docs/research/overlay.md.
/// </summary>
public partial class LauncherRoot
{
    OverlayHost? _overlay;
    // Trips from the running game to another one (Travel while the launcher is over a game, or the overlay's own Travel).
    OverlayTravel? _travel;
    LauncherTravelSteps? _travelSteps;
    bool _closingAtTitle;
    bool _inGame, _overlayPreview;
    // The window as it was before it went over the game.
    DisplayServer.WindowMode _savedMode;
    Vector2I _savedPosition, _savedSize;
    bool _savedBorderless, _savedOnTop;
    ColorRect _gameVeil = null!;
    Button _backToGame = null!;
    Button _photoMode = null!;
    // Over a game the launcher opens where the player left it last time (Character > Equipment the first time), never
    // on Home; Start on Settings goes back to the last page outside Settings.
    // DSC_INGAME_PAGE=<page> (automated runs): the first opening over the game shows that page instead.
    string _inGamePage = System.Environment.GetEnvironmentVariable("DSC_INGAME_PAGE") is { Length: > 0 } p0 && Array.Exists(Pages, p => p == p0) ? p0 : "Character", _inGameMain = "Character";
    // Pages whose work waits for the launcher (they write the saves a running game holds): covered while over a game.
    readonly List<Control> _inGameCovers = [];
    SettingsPage? _settingsPage;

    /// <summary>True while the launcher is up over a running game.</summary>
    public bool InGame => _inGame;

    /// <summary>The overlay is on: Settings (ui.json InGameOverlay) or DSC_OVERLAY=1 for one run.</summary>
    bool OverlayEnabled => _ui.InGameOverlay || PlayInLauncher || System.Environment.GetEnvironmentVariable("DSC_OVERLAY") == "1";

    /// <summary>
    /// The boot settings for a game started with the overlay on: the [overlay] section and the launcher's fonts.
    /// </summary>
    AutoBootSettings BootSettingsFor(Game game)
    {
        int cap = FpsSettings.Normalize(FrameRateCapFor(game));
        var settings = AutoBootSettings.DefaultFor(game) with { Fps = new FpsSettings { Cap = cap } };
        // Settings, Performance: the frame rate readout over the game (dscboot [perf]); off unless turned on.
        if (_ui.PerformanceHud)
            settings = settings with { PerfHud = new PerfHudSettings { Enabled = true, Detail = _ui.PerformanceDetail, Target = cap } };
        // Play inside the launcher (LauncherRoot.Embed.cs): the DLL keeps the adopted game seeing itself as the foreground app.
        settings = settings with { Embed = PlayInLauncher };
        // The minimap's look (Settings, Minimap), the same in every game.
        settings = settings with { Minimap = _ui.Minimap };
        // Photo mode (F9 in the world): shots go to the launcher's gallery (Journey > Gallery).
        settings = settings with { Photo = new DSCollection.Core.Photos.PhotoSettings { Directory = DSCollection.Core.Photos.PhotoGallery.DefaultRoot } };
        if (!OverlayEnabled) return settings;
        string fonts = ProjectSettings.GlobalizePath("res://Assets/Fonts");
        return settings with { Overlay = WithCrossSession(game, new OverlaySettings { Enabled = true, FontDirectory = Directory.Exists(fonts) ? fonts : null }) };
    }

    /// <summary>Called once from _Ready, after the pages and the curtain exist.</summary>
    void SetUpOverlay()
    {
        // Darkens the world backdrop while the game is behind: above the backdrop, under the pages.
        // The heavy tint (72 %) with a soft vignette: the edges and the band under the top bar sit a little darker, so the
        // pages read as lifted off the live game rather than pasted on it. The centre keeps the plain tint.
        _gameVeil = new ColorRect
        {
            Color = new Color(0, 0, 0, 0),
            MouseFilter = MouseFilterEnum.Ignore,
            Visible = false,
            Material = new ShaderMaterial { Shader = new Shader { Code = VeilShader } },
        };
        _gameVeil.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(_gameVeil);
        MoveChild(_gameVeil, _backdrop.GetIndex() + 1);

        _backToGame = new Button
        {
            Text = "Back to game",
            ThemeTypeVariation = "GameButton",
            Visible = false,
            FocusMode = FocusModeEnum.None,
            MouseDefaultCursorShape = CursorShape.PointingHand,
            SizeFlagsVertical = SizeFlags.ShrinkCenter,
            TooltipText = "F1 or Esc on the keyboard, B or View on a pad. The game never stops while this is up.",
        };
        _backToGame.CustomMinimumSize = new Vector2(0, 38);
        _backToGame.AddThemeFontOverride("font", LauncherTheme.Display);
        _backToGame.AddThemeFontSizeOverride("font_size", 13);
        _backToGame.AddThemeColorOverride("font_color", LauncherTheme.Bone);
        _backToGame.AddThemeColorOverride("font_hover_color", LauncherTheme.Bone);
        var chipNormal = LauncherTheme.Box(new Color(0.06f, 0.05f, 0.04f, 0.85f), LauncherTheme.AccentDim, 1, 19, 0);
        chipNormal.ContentMarginLeft = 16; chipNormal.ContentMarginRight = 18;
        var chipHover = LauncherTheme.Box(new Color(0.13f, 0.1f, 0.06f, 0.92f), LauncherTheme.Accent, 1, 19, 0);
        chipHover.ContentMarginLeft = 16; chipHover.ContentMarginRight = 18;
        _backToGame.AddThemeStyleboxOverride("normal", chipNormal);
        _backToGame.AddThemeStyleboxOverride("hover", chipHover);
        _backToGame.AddThemeStyleboxOverride("pressed", chipHover);
        _backToGame.Pressed += BackToGame;
        // In the top bar, right of the character: the button's glyph (B on a pad, Esc on keys) beside it, as in the prompt bar.
        var chip = Ui.HBox(8);
        // Photo mode, beside it: the launcher steps away and the game starts photo mode (native photo.h). The way in for
        // pad players, who have no F9.
        _photoMode = new Button
        {
            Text = "Photo mode",
            ThemeTypeVariation = "GameButton",
            FocusMode = FocusModeEnum.None,
            MouseDefaultCursorShape = CursorShape.PointingHand,
            SizeFlagsVertical = SizeFlags.ShrinkCenter,
            TooltipText = "Back to the game in photo mode (F9 in the game): filters, no Collection overlay, shots saved to Journey > Gallery. The game keeps running.",
            CustomMinimumSize = new Vector2(0, 38),
        };
        _photoMode.AddThemeFontOverride("font", LauncherTheme.Display);
        _photoMode.AddThemeFontSizeOverride("font_size", 13);
        _photoMode.AddThemeColorOverride("font_color", LauncherTheme.Bone);
        _photoMode.AddThemeColorOverride("font_hover_color", LauncherTheme.Bone);
        _photoMode.AddThemeStyleboxOverride("normal", chipNormal);
        _photoMode.AddThemeStyleboxOverride("hover", chipHover);
        _photoMode.AddThemeStyleboxOverride("pressed", chipHover);
        _photoMode.Pressed += PhotoMode;
        chip.AddChild(_photoMode);
        chip.AddChild(new PadGlyph(PadButton.B));
        chip.AddChild(_backToGame);
        _nav.AttachBackToGame(chip);

        // Respec, Appearance and restore points write the saves the running game holds: they wait for the launcher.
        InGameCover("Respec", "Respec waits for the launcher",
            "Points move between games, while no world holds your character. Close the game or Travel, and Respec opens here again.");
        InGameCover("Appearance", "Appearance waits for the launcher",
            "A world's look is written into its save, and the running game keeps its own copy until it closes. Change it from the launcher between games.");
        InGameCover("Saves", "Restore points wait for the launcher",
            "Rewinding the character replaces the save the running game is using. Close the game or Travel, then pick a restore point here.");
        _settingsPage = _pages.OfType<SettingsPage>().FirstOrDefault();

        var keys = new OverlayKeys { Root = this };
        AddChild(keys);
        // First child: it sees unhandled input last, so Esc goes back to the game only when no page used it.
        MoveChild(keys, 0);

        if (OverlayEnabled)
        {
            // One host for the pipe (it is single-instance). While dsc boot --overlay's test host has it, this one
            // waits and takes it over when that one exits.
            _overlay = new OverlayHost { AdvertiseLauncherOverlay = true };
            _overlay.Received += e =>
            {
                if (e is OverlayEvent.LauncherOverlayRequested) PerfProbe.OverlayReceived();
                Callable.From(() => OnOverlayEvent(e)).CallDeferred();
            };
            _overlay.Dropped += why => GD.Print($"Inventory: live batch dropped ({why})");
            // The lit bonfires of all three games for the game's own travel list (LauncherRoot.CrossTravel.cs).
            WireDestinations();
            _overlay.Start();
            GD.Print("Overlay: serving the in-game overlay pipe");

            var steps = new LauncherTravelSteps(
                g => SaveSyncRecord.Load(_characters.Directory, g)?.SavePath ?? _settings.For(g).SavePath,
                _readBack,
                g => new LaunchRequest(g, _settings.For(g).SavePath, null, null),
                (g, _) => OnMainThread(() => LaunchIntoAsync(g)));
            steps.Status += line => GD.Print($"Travel: {line}");
            _travelSteps = steps;
            // Bonfire warps are not in the boot yet (the target continues at its last bonfire), so every trip is allowed;
            // the overlay's destination list is the launcher's own.
            _travel = new OverlayTravel(new QuitAnswers(_overlay), steps, (_, _) => true);
            _travel.Status += line => GD.Print($"Travel: {line}");
        }

        // DSC_OVERLAY_PREVIEW=1 shows the in-game state without a game (for screenshots): over the current window.
        // DSC_OVERLAY_PREVIEW=embed: as with Play inside the launcher (the launcher stops drawing while the "game" is shown).
        // DSC_OVERLAY_PREVIEW_CYCLES=n: come up and go away n times (perf runs, LauncherRoot.OverlayPreview.cs).
        if (DevHooks.Enabled && System.Environment.GetEnvironmentVariable("DSC_OVERLAY_PREVIEW") is "1" or "embed"
            && int.TryParse(System.Environment.GetEnvironmentVariable("DSC_OVERLAY_PREVIEW_CYCLES"), out int cycles) && cycles > 0)
        {
            _overlayPreview = true;
            _previewEmbed = System.Environment.GetEnvironmentVariable("DSC_OVERLAY_PREVIEW") == "embed";
            PreviewCycles(cycles);
        }
        else if (DevHooks.Enabled && System.Environment.GetEnvironmentVariable("DSC_OVERLAY_PREVIEW") == "1")
        {
            _overlayPreview = true;
            GetTree().CreateTimer(1.5).Timeout += () =>
            {
                // DSC_OVERLAY_PREVIEW_FRAME=<png>: a game screenshot stands in for the live game picture.
                if (System.Environment.GetEnvironmentVariable("DSC_OVERLAY_PREVIEW_FRAME") is { Length: > 0 } frame
                    && Image.LoadFromFile(frame) is { } picture)
                    _liveGame.Texture = ImageTexture.CreateFromImage(picture);
                var pos = DisplayServer.WindowGetPosition();
                var size = DisplayServer.WindowGetSize();
                ShowOverGame(new OverlayEvent.LauncherOverlayRequested(pos.X, pos.Y, size.X, size.Y, 0));
            };
        }
    }

    void OnOverlayEvent(OverlayEvent e)
    {
        switch (e)
        {
            case OverlayEvent.Hello hello:
                GD.Print($"Overlay: {hello.Game} connected (pid {hello.ProcessId}, calls {string.Join(",", hello.Calls)})");
                break;
            case OverlayEvent.Equipped equipped:
                // What the player has on in the running game, on every change: Equipment shows it live.
                _inventory.ShowLive(equipped.Game, equipped.Ids);
                break;
            case OverlayEvent.Inventory carried:
                // What the player carries in the running game (held and the game's own box), on every change.
                _inventory.ShowLiveInventory(carried.Game, carried.Items, carried.BoxKnown);
                break;
            case OverlayEvent.LauncherOverlayRequested request:
                GD.Print($"Overlay: the game asks for the launcher ({request.Width}x{request.Height}, embedded: {Embedded}, in game: {_inGame})");
                PerfProbe.OverlayOpening(Embedded ? "embedded" : "window over the game");
                ShowOverGame(request);
                break;
            case OverlayEvent.PanelChanged { Open: false }:
                // The DLL closed it (Back to game answered, or the player alt-tabbed into the game).
                LeaveGame(minimise: true);
                break;
            case OverlayEvent.SelfTestInput press when System.Environment.GetEnvironmentVariable("DSC_SELFTEST") == "1":
                SelfTestPress(press);
                break;
            case OverlayEvent.OpenCodex codex:
                OpenCodex(codex.Query);
                break;
            case OverlayEvent.OpenLauncher:
                RaiseLauncher();
                break;
            case OverlayEvent.LeftToTitle:
                // Quit Game in the game's own menu: it saved and stands at its title. Close it; its exit brings the
                // launcher back to the bonfire and reads the save back, as any end of play does.
                _ = CloseGameAtTitleAsync();
                break;
            case OverlayEvent.TravelRequested travel:
                // The same trip as Travel on Home while over the game, to the picked bonfire (LauncherRoot.CrossTravel.cs).
                OnTravelRequested(travel);
                break;
        }
    }

    async System.Threading.Tasks.Task CloseGameAtTitleAsync()
    {
        if (_overlay?.ConnectedGame is not { } game || _travelSteps is not { } steps || _closingAtTitle) return;
        _closingAtTitle = true;
        GD.Print($"Overlay: {game} quit to its title screen from its own menu; closing it");
        try { await steps.CloseGameAsync(game, default); }
        catch (Exception ex) { GD.PushWarning($"Overlay: {game} was left at its title screen ({ex.Message})"); }
        finally { _closingAtTitle = false; }
    }

    /// <summary>
    /// dscboot's launcher self-test (DSC_SELFTEST=1): the press goes through Godot's input as a real one would, so the same
    /// handlers close the launcher (OverlayKeys for F1 / Esc / View, the Home pad handler for B, the Back to game button).
    /// </summary>
    void SelfTestPress(OverlayEvent.SelfTestInput press)
    {
        GD.Print($"Overlay: self-test press {press.Kind} {press.Value}");
        InputEvent? down = press.Kind switch
        {
            "key" when Enum.TryParse<Key>(press.Value, ignoreCase: true, out var key) => new InputEventKey { Keycode = key, PhysicalKeycode = key, Pressed = true },
            "pad" when press.Value.Equals("B", StringComparison.OrdinalIgnoreCase) => new InputEventJoypadButton { ButtonIndex = JoyButton.B, Pressed = true },
            "pad" when press.Value.Equals("Back", StringComparison.OrdinalIgnoreCase) => new InputEventJoypadButton { ButtonIndex = JoyButton.Back, Pressed = true },
            _ => null,
        };
        if (press is { Kind: "action", Value: "back_to_game" })
        {
            _backToGame.EmitSignal(BaseButton.SignalName.Pressed);
            return;
        }
        if (down == null) return;
        Input.ParseInputEvent(down);
        var up = (InputEvent)down.Duplicate();
        switch (up)
        {
            case InputEventKey k: k.Pressed = false; break;
            case InputEventJoypadButton b: b.Pressed = false; break;
        }
        GetTree().CreateTimer(0.08).Timeout += () => Input.ParseInputEvent(up);
    }

    int _selfTestShots;

    /// <summary>DSC_SELFTEST_SHOTS=&lt;dir&gt;: the launcher as it looks over the game, 0.3 s after it came up.</summary>
    void SelfTestShot()
    {
        if (System.Environment.GetEnvironmentVariable("DSC_SELFTEST_SHOTS") is not { Length: > 0 } dir) return;
        int n = ++_selfTestShots;
        // DSC_SELFTEST_TOUR=Character,quick,Map,Codex: the n-th time the launcher comes up over the game it shows that
        // page (or the quick menu) for its shot, so one self-test run pictures several screens over a live game.
        if (DevHooks.Enabled && System.Environment.GetEnvironmentVariable("DSC_SELFTEST_TOUR")?.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries) is { Length: > 0 } tour)
        {
            string stop = tour[(n - 1) % tour.Length];
            Callable.From(() =>
            {
                if (!_inGame) return;
                if (stop.Equals("quick", StringComparison.OrdinalIgnoreCase)) OpenQuickMenu();
                else if (Array.FindIndex(Pages, p => p.Equals(stop, StringComparison.OrdinalIgnoreCase)) is int at and >= 0) GoTo(at, instant: true);
            }).CallDeferred();
        }
        GetTree().CreateTimer(System.Environment.GetEnvironmentVariable("DSC_SELFTEST_TOUR") is { Length: > 0 } ? 0.9 : 0.3).Timeout += () =>
        {
            if (!_inGame) return;
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, $"overlay-{n:00}.png");
            var error = GetViewport().GetTexture().GetImage().SavePng(path);
            GD.Print($"Overlay: self-test shot {path} ({error})");
        };
    }

    /// <summary>Runs <paramref name="work"/> on the main thread (travel steps run on the thread pool) and gives its result.</summary>
    Task<bool> OnMainThread(Func<Task<bool>> work)
    {
        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        async void Run()
        {
            try { done.SetResult(await work()); }
            catch (Exception e) { done.SetException(e); }
        }
        Callable.From(Run).CallDeferred();
        return done.Task;
    }

    /// <summary>
    /// The overlay link as <see cref="OverlayTravel"/> sees it: only the game's answers to a quit (at_title, quit_failed).
    /// Travel requests go through <see cref="OnOverlayEvent"/>, so a trip always runs under the launcher's curtain.
    /// </summary>
    sealed class QuitAnswers : IOverlayLink
    {
        readonly OverlayHost _host;

        public QuitAnswers(OverlayHost host)
        {
            _host = host;
            _host.Received += e =>
            {
                if (e is OverlayEvent.AtTitle or OverlayEvent.QuitFailed) Received?.Invoke(e);
            };
        }

        public event Action<OverlayEvent>? Received;
        public Game? ConnectedGame => _host.ConnectedGame;
        public bool CanQuitToTitle => _host.CanQuitToTitle;
        public Task SendAsync(string text, CancellationToken ct = default) => _host.SendAsync(text, ct);
    }

    /// <summary>Puts the window borderless and on top exactly over the game window, in front.</summary>
    void ShowOverGame(OverlayEvent.LauncherOverlayRequested at)
    {
        if (at.Width <= 0 || at.Height <= 0) return;
        // Inside the launcher there is no window to put on top: the game parks and the pages slide in.
        if (Embedded)
        {
            ShowLauncherOverEmbedded();
            return;
        }
        if (!_inGame)
        {
            _savedMode = DisplayServer.WindowGetMode();
            _savedPosition = DisplayServer.WindowGetPosition();
            _savedSize = DisplayServer.WindowGetSize();
            _savedBorderless = DisplayServer.WindowGetFlag(DisplayServer.WindowFlags.Borderless);
            _savedOnTop = DisplayServer.WindowGetFlag(DisplayServer.WindowFlags.AlwaysOnTop);
        }
        _inGame = true;
        _overGameAt = Time.GetTicksMsec();

        PerfProbe.Timed("overlay: window over the game", () =>
        {
            if (DisplayServer.WindowGetMode() != DisplayServer.WindowMode.Windowed)
                DisplayServer.WindowSetMode(DisplayServer.WindowMode.Windowed);
            DisplayServer.WindowSetFlag(DisplayServer.WindowFlags.Borderless, true);
            DisplayServer.WindowSetFlag(DisplayServer.WindowFlags.AlwaysOnTop, true);
            DisplayServer.WindowSetPosition(new Vector2I(at.X, at.Y));
            DisplayServer.WindowSetSize(new Vector2I(at.Width, at.Height));
            DisplayServer.WindowMoveToForeground();
            GetWindow().GrabFocus();
        });

        PerfProbe.Timed("overlay: in-game look", () => SetInGameLook(true));
        // As inside the launcher (ShowLauncherOverEmbedded): a short drop and a fade, an overlay rather than a curtain.
        _chrome.Position = new Vector2(_chrome.Position.X, _ui.ReduceMotion ? 0 : -24);
        _chrome.Modulate = new Color(1, 1, 1, 0);
        _chromeTween?.Kill();
        var tween = _chromeTween = CreateTween().SetParallel();
        tween.TweenProperty(_chrome, "position:y", 0f, OverGameFade).SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.Out);
        tween.TweenProperty(_chrome, "modulate:a", 1f, OverGameFade);
        if (PerfProbe.OverlayMode) tween.Finished += PerfProbe.OverlaySettled;
    }

    /// <summary>Back to game: let the game take the foreground, tell the DLL, put the window back and get out of the way.</summary>
    void BackToGame()
    {
        if (!_inGame) return;
        if (Embedded)
        {
            BackToEmbeddedGame();
            return;
        }
        if (OperatingSystem.IsWindows() && _overlay?.GameProcessId is int pid and > 0)
            AllowSetForegroundWindow(pid);
        _ = _overlay?.SendAsync(OverlayProtocol.OverlayClose());
        LeaveGame(minimise: !_overlayPreview);
    }

    /// <summary>Photo mode: ask the game for it, then go back to the game (the DLL starts it once the launcher has gone).</summary>
    void PhotoMode()
    {
        if (!_inGame || _overlay == null) return;
        _ = _overlay.SendAsync(DSCollection.Core.Overlay.OverlayProtocol.Photo(true));
        BackToGame();
    }

    void LeaveGame(bool minimise)
    {
        if (!_inGame) return;
        // Inside the launcher the window never changes: the DLL closed the overlay (the game is shown again), or the
        // game is gone (travel arrived elsewhere, EmbedWatcher ends the embedding).
        // Play inside the launcher with a game that was never adopted (real DS3 run 2026-10-30: "not adopted; showing
        // the game anyway") is the window-over-the-game case below: returning here kept the launcher borderless and
        // always on top over the game, with no way back.
        if (Embedded)
        {
            BackToEmbeddedGame(tellGame: false);
            return;
        }
        PerfProbe.OverlayClosing();
        _inGame = false;
        SetInGameLook(false);

        DisplayServer.WindowSetFlag(DisplayServer.WindowFlags.AlwaysOnTop, _savedOnTop);
        DisplayServer.WindowSetFlag(DisplayServer.WindowFlags.Borderless, _savedBorderless);
        if (_savedMode is DisplayServer.WindowMode.Windowed or DisplayServer.WindowMode.Minimized)
        {
            DisplayServer.WindowSetSize(_savedSize);
            DisplayServer.WindowSetPosition(_savedPosition);
        }
        else DisplayServer.WindowSetMode(_savedMode);
        if (minimise) DisplayServer.WindowSetMode(DisplayServer.WindowMode.Minimized);
    }

    void RaiseLauncher()
    {
        if (DisplayServer.WindowGetMode() == DisplayServer.WindowMode.Minimized)
            DisplayServer.WindowSetMode(DisplayServer.WindowMode.Windowed);
        DisplayServer.WindowMoveToForeground();
    }

    /// <summary>How dark the live game is under the pages while the launcher is up over it (Michael, 2026-10-30: heavy).</summary>
    const float OverGameTint = 0.72f;

    /// <summary>Fade in and out over the game: quick, an overlay, not a curtain.</summary>
    const float OverGameFade = 0.18f;

    void SetInGameLook(bool on)
    {
        // The pages show the world being played: Codex, Bosses, Map and the rest open on it.
        var game = on ? OverlayGame() : null;
        if (game is Game g && g != _world)
        {
            PerfProbe.Timed("overlay look: SetWorld", () => SetWorld(g));
            // The page already up (opened before the game asked) follows the world too.
            if (_page >= 0) PerfProbe.Timed("overlay look: ShowWorldOn", () => ShowWorldOn(_pages[_page]));
        }
        var shown = game ?? _world;
        PerfProbe.Timed("overlay look: nav", () => _nav.SetInGame(on, BarName(shown), WorldStyle.For(shown).Glow));
        PerfProbe.Timed("overlay look: home", () => _home.InGame = on);
        // Equipment draws the shared character on the running game's body (only the body: the save read is unchanged).
        if (on && game is Game body) _inventory.ShowBodyOf(body);
        _backToGame.Visible = on;
        foreach (var cover in _inGameCovers) cover.Visible = on;
        if (_settingsPage != null) PerfProbe.Timed("overlay look: settings", () => _settingsPage.InGame = on);
        // An overlay over the running game (Steam / Discord style): the live game picture is the only background, sharp
        // under a heavy plain tint. No world backdrop (art, video, embers), no Home hub render, translucent panels.
        // The launcher's music is already out for the whole game (AudioDirector.SetGameActive): opening or closing
        // this never brings it back.
        _backdrop.Visible = !on;
        if (on)
            foreach (var title in GetChildren().OfType<TitleScreen>()) title.Dismiss();
        _liveGame.Visible = on || (Embedded && !_gameStage.Visible);
        if (on)
            foreach (var view in _home.GetChildren().OfType<CharacterView>()) view.Visible = false;
        // Inside the launcher the hub comes back once the pages have slid away (BackToEmbeddedGame).
        else if (!Embedded)
            foreach (var view in _home.GetChildren().OfType<CharacterView>()) view.Visible = true;
        if (on) PerfProbe.Timed("overlay look: recap", PutRecapAside);
        // DSC_PERF_SKIP_OVERLAY_LOOK=1 (perf runs only): without the panels' see-through look, to time what it costs.
        if (!(PerfProbe.Enabled && System.Environment.GetEnvironmentVariable("DSC_PERF_SKIP_OVERLAY_LOOK") == "1"))
            PerfProbe.Timed("overlay look: theme", () => LauncherTheme.SetOverlayLook(Theme, on, this));
        if (on) SelfTestShot();
        _gameVeil.Visible = true;
        var tween = CreateTween();
        tween.TweenProperty(_gameVeil, "color:a", on ? OverGameTint : 0f, OverGameFade);
        if (!on) tween.TweenCallback(Callable.From(() => _gameVeil.Visible = _inGame));
        // Over the game there is no Home: the launcher opens where the player left it (a preview stays on DSC_PAGE for
        // screenshots). Back on the launcher it rests on Home again, as before the game.
        if (on && !(_overlayPreview && System.Environment.GetEnvironmentVariable("DSC_PAGE") is { Length: > 0 })) PerfProbe.Timed($"overlay look: page {_inGamePage}", () => GoToPage(_inGamePage));
        if (!on && _page > 0) PerfProbe.Timed("overlay look: back to Home", () => GoTo(0, instant: true));
    }

    /// <summary>The running game's name as the top bar has room for it.</summary>
    static string BarName(Game game) => game switch
    {
        Game.Ds2 => "Dark Souls II",
        Game.Dsr => "Dark Souls",
        _ => "Dark Souls III",
    };

    void ShowWorldOn(Control page)
    {
        if (page == _bosses) _bosses.Show(_world);
        if (page == _bonfires) _bonfires.Show(_world);
        if (page == _merchants) _merchants.Show(_world);
        if (page == _map) _map.Show(_world);
        if (page == _codex) _codex.Show(_world);
        if (page == _journeyPage) _journeyPage.Show(_world);
    }

    /// <summary>The game behind the launcher: the one on the pipe, the one inside the launcher, or one running.</summary>
    Game? OverlayGame()
    {
        if (_overlay?.ConnectedGame is Game connected) return connected;
        if (_embedGame is Game embedded) return embedded;
        // DSC_OVERLAY_GAME=ds3|ds2|dsr names the game of a preview (screenshots without a game).
        if (_overlayPreview && Enum.TryParse<Game>(System.Environment.GetEnvironmentVariable("DSC_OVERLAY_GAME"), true, out var preview)) return preview;
        return _overlayPreview ? null : RunningGame();
    }

    /// <summary>Over a game, a page that has no place there (Home, Online) is the page the overlay opens on instead.</summary>
    int InGameRedirect(int index)
    {
        if (!_inGame || !NavBar.HiddenInGame.Contains(Pages[index])) return index;
        int to = Array.IndexOf(Pages, _inGamePage);
        return to >= 0 && !NavBar.HiddenInGame.Contains(_inGamePage) ? to : Array.IndexOf(Pages, "Character");
    }

    /// <summary>Remembers the page shown over the game, for the next time F1 brings the launcher up.</summary>
    void NoteInGamePage(int index)
    {
        if (!_inGame) return;
        _inGamePage = Pages[index];
        if (NavBar.GroupOf(Pages[index]) != "System") _inGameMain = Pages[index];
    }

    /// <summary>A card over a page whose work waits for the launcher, shown only while the launcher is over a game.</summary>
    void InGameCover(string pageName, string title, string body)
    {
        int index = Array.IndexOf(Pages, pageName);
        if (index < 0 || index >= _pages.Count) return;
        var cover = new PanelContainer { MouseFilter = MouseFilterEnum.Stop, Visible = false };
        cover.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        cover.AddThemeStyleboxOverride("panel", new StyleBoxFlat { BgColor = new Color(0.01f, 0.01f, 0.01f, 0.55f) });
        var center = new CenterContainer();
        cover.AddChild(center);
        var card = new PanelContainer { CustomMinimumSize = new Vector2(600, 0) };
        var box = LauncherTheme.Box(new Color(0.06f, 0.05f, 0.04f, 0.9f), LauncherTheme.Border, 1, 6, 0);
        box.SetContentMarginAll(32);
        box.BorderWidthLeft = 3;
        box.BorderColor = LauncherTheme.AccentDim;
        card.AddThemeStyleboxOverride("panel", box);
        center.AddChild(card);
        var col = Ui.VBox(14);
        card.AddChild(col);
        var kicker = Ui.Label("WHILE YOU PLAY", "Caption");
        kicker.AddThemeColorOverride("font_color", LauncherTheme.Accent);
        col.AddChild(kicker);
        var head = Ui.Label(title, "TitleLabel");
        head.AddThemeFontSizeOverride("font_size", 28);
        col.AddChild(head);
        var text = Ui.Label(body, "BodyLabel");
        text.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        col.AddChild(text);
        var row = Ui.HBox(10);
        row.AddChild(new PadGlyph(PadButton.B));
        var back = new Button { Text = "Back to game", ThemeTypeVariation = "PrimaryButton", MouseDefaultCursorShape = CursorShape.PointingHand };
        back.Pressed += BackToGame;
        row.AddChild(back);
        col.AddChild(row);
        _pages[index].AddChild(cover);
        _inGameCovers.Add(cover);
    }

    const string VeilShader = """
        shader_type canvas_item;
        void fragment() {
            vec2 d = (UV - vec2(0.5)) * vec2(1.0, 1.2);
            float edge = smoothstep(0.3, 0.8, length(d));
            float top = 1.0 - smoothstep(0.0, 0.14, UV.y);
            float a = COLOR.a * (1.0 + 0.2 * edge + 0.12 * top);
            COLOR = vec4(0.012, 0.010, 0.008, clamp(a, 0.0, 0.93));
        }
        """;

    [DllImport("user32.dll")]
    static extern bool AllowSetForegroundWindow(int processId);

    /// <summary>
    /// F1 and the pad's View button go back to the game whatever has focus; Esc only when nothing else used it.
    /// Also notices a dropped pipe (the game exited or crashed) and closes the host with the launcher.
    /// </summary>
    sealed partial class OverlayKeys : Node
    {
        public LauncherRoot Root = null!;
        double _check;

        public override void _Input(InputEvent e)
        {
            if (!Root._inGame || !e.IsPressed() || e.IsEcho() || Root.JustCameUp) return;
            if (e is InputEventKey { Keycode: Key.F1 } or InputEventJoypadButton { ButtonIndex: JoyButton.Back })
            {
                Root.BackToGame();
                GetViewport().SetInputAsHandled();
            }
        }

        public override void _UnhandledInput(InputEvent e)
        {
            if (Root._inGame && !Root.JustCameUp && e is InputEventKey { Keycode: Key.Escape, Pressed: true, Echo: false })
            {
                Root.BackToGame();
                GetViewport().SetInputAsHandled();
            }
        }

        public override void _Process(double delta)
        {
            if ((_check += delta) < 1) return;
            _check = 0;
            if (Root._inGame && !Root._overlayPreview && Root._overlay is { ConnectedGame: null })
                Root.LeaveGame(minimise: false);
        }

        public override void _ExitTree()
        {
            if (Root._overlay is { } host) _ = host.DisposeAsync().AsTask();
        }
    }
}
