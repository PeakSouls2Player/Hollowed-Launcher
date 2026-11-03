using System.Runtime.InteropServices;
using DSCollection.Core.Launch;
using DSCollection.Core.Model;
using DSCollection.Core.Overlay;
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
    bool _inGame, _overlayPreview;
    // The window as it was before it went over the game.
    DisplayServer.WindowMode _savedMode;
    Vector2I _savedPosition, _savedSize;
    bool _savedBorderless, _savedOnTop;
    ColorRect _gameVeil = null!;
    Button _backToGame = null!;

    /// <summary>True while the launcher is up over a running game.</summary>
    public bool InGame => _inGame;

    /// <summary>The overlay is on: Settings (ui.json InGameOverlay) or DSC_OVERLAY=1 for one run.</summary>
    bool OverlayEnabled => _ui.InGameOverlay || PlayInLauncher || System.Environment.GetEnvironmentVariable("DSC_OVERLAY") == "1";

    /// <summary>
    /// The boot settings for a game started with the overlay on: the [overlay] section and the launcher's fonts.
    /// </summary>
    AutoBootSettings BootSettingsFor(Game game)
    {
        var settings = AutoBootSettings.DefaultFor(game) with { Fps = new FpsSettings { Cap = FpsSettings.Normalize(_ui.FrameRateCap) } };
        // Play inside the launcher (LauncherRoot.Embed.cs): the DLL keeps the adopted game seeing itself as the foreground app.
        settings = settings with { Embed = PlayInLauncher };
        // DS2 crashed with a stack overflow (0xC00000FD) about a second into its first load each time both the FPS unlock
        // (its own IDXGISwapChain::Present hook) and the overlay (which hooks Present at that moment) were in it: real
        // runs 2026-11-03, pids 11316 and 12156. DS2 boots with only one of them reached the world (8308: overlay, 29500:
        // neither). Until the two hooks chain safely, DS2 keeps 60 FPS (no unlock DLL) while the overlay is on.
        if (game == Game.Ds2 && OverlayEnabled && settings.Fps.Unlocked)
        {
            GD.Print($"Boot: DS2 keeps 60 FPS while the in-game overlay is on (cap {settings.Fps.Cap} not applied: the FPS unlock and the overlay's Present hook crash DS2 together)");
            settings = settings with { Fps = new FpsSettings { Cap = FpsSettings.Native } };
        }
        if (!OverlayEnabled) return settings;
        string fonts = ProjectSettings.GlobalizePath("res://Assets/Fonts");
        return settings with { Overlay = new OverlaySettings { Enabled = true, FontDirectory = Directory.Exists(fonts) ? fonts : null } };
    }

    /// <summary>Called once from _Ready, after the pages and the curtain exist.</summary>
    void SetUpOverlay()
    {
        // Darkens the world backdrop while the game is behind: above the backdrop, under the pages.
        _gameVeil = new ColorRect { Color = new Color(0, 0, 0, 0), MouseFilter = MouseFilterEnum.Ignore, Visible = false };
        _gameVeil.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(_gameVeil);
        MoveChild(_gameVeil, _backdrop.GetIndex() + 1);

        _backToGame = new Button
        {
            Text = "‹  Back to game    F1 · B",
            ThemeTypeVariation = "GameButton",
            Visible = false,
            MouseDefaultCursorShape = CursorShape.PointingHand,
            TooltipText = "F1 or Esc on the keyboard, B or View on a pad",
        };
        // Top-right corner of the top bar, over the character's name there (pages below keep their whole width):
        // solid, so the name does not show through.
        _backToGame.SetAnchorsPreset(LayoutPreset.TopRight);
        _backToGame.GrowHorizontal = GrowDirection.Begin;
        _backToGame.OffsetLeft = _backToGame.OffsetRight = -24;
        _backToGame.OffsetTop = _backToGame.OffsetBottom = 10;
        _backToGame.CustomMinimumSize = new Vector2(0, 44);
        _backToGame.AddThemeFontSizeOverride("font_size", 15);
        _backToGame.AddThemeStyleboxOverride("normal", LauncherTheme.Box(new Color("100e0b"), LauncherTheme.AccentDim, 1, 1, 14));
        _backToGame.AddThemeStyleboxOverride("hover", LauncherTheme.Box(new Color("1c160e"), LauncherTheme.Accent, 1, 1, 14));
        _backToGame.Pressed += BackToGame;
        AddChild(_backToGame);
        MoveChild(_backToGame, _curtain.GetIndex());

        var keys = new OverlayKeys { Root = this };
        AddChild(keys);
        // First child: it sees unhandled input last, so Esc goes back to the game only when no page used it.
        MoveChild(keys, 0);

        if (OverlayEnabled)
        {
            // One host for the pipe (it is single-instance). While dsc boot --overlay's test host has it, this one
            // waits and takes it over when that one exits.
            _overlay = new OverlayHost { AdvertiseLauncherOverlay = true };
            _overlay.Received += e => Callable.From(() => OnOverlayEvent(e)).CallDeferred();
            _overlay.Start();
            GD.Print("Overlay: serving the in-game overlay pipe");

            var steps = new LauncherTravelSteps(
                g => SaveSyncRecord.Load(_characters.Directory, g)?.SavePath ?? _settings.For(g).SavePath,
                _readBack,
                g => new LaunchRequest(g, _settings.For(g).SavePath, null, null),
                (g, _) => OnMainThread(() => LaunchIntoAsync(g)));
            steps.Status += line => GD.Print($"Travel: {line}");
            // Bonfire warps are not in the boot yet (the target continues at its last bonfire), so every trip is allowed;
            // the overlay's destination list is the launcher's own.
            _travel = new OverlayTravel(new QuitAnswers(_overlay), steps, (_, _) => true);
            _travel.Status += line => GD.Print($"Travel: {line}");
        }

        // DSC_OVERLAY_PREVIEW=1 shows the in-game state without a game (for screenshots): over the current window.
        if (DevHooks.Enabled && System.Environment.GetEnvironmentVariable("DSC_OVERLAY_PREVIEW") == "1")
        {
            _overlayPreview = true;
            GetTree().CreateTimer(1.5).Timeout += () =>
            {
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
            case OverlayEvent.LauncherOverlayRequested request:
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
            case OverlayEvent.TravelRequested travel:
                // The same trip as Travel on Home while over the game: quit to title, close fast, read back, launch.
                // (Bonfire warps are not in the boot yet: the target continues at its last bonfire.)
                GD.Print($"Overlay: travel to {travel.Game} bonfire {travel.BonfireId} asked");
                if (travel.Game == _overlay?.ConnectedGame)
                    _ = _overlay?.SendAsync(OverlayProtocol.Toast("Use the game's own Travel menu for this game"));
                else
                    _ = TravelAsync(travel.Game);
                break;
        }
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
        GetTree().CreateTimer(0.3).Timeout += () =>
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

        if (DisplayServer.WindowGetMode() != DisplayServer.WindowMode.Windowed)
            DisplayServer.WindowSetMode(DisplayServer.WindowMode.Windowed);
        DisplayServer.WindowSetFlag(DisplayServer.WindowFlags.Borderless, true);
        DisplayServer.WindowSetFlag(DisplayServer.WindowFlags.AlwaysOnTop, true);
        DisplayServer.WindowSetPosition(new Vector2I(at.X, at.Y));
        DisplayServer.WindowSetSize(new Vector2I(at.Width, at.Height));
        DisplayServer.WindowMoveToForeground();
        GetWindow().GrabFocus();

        SetInGameLook(true);
        _chrome.Modulate = new Color(1, 1, 1, 0);
        CreateTween().TweenProperty(_chrome, "modulate:a", 1f, OverGameFade);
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
        _nav.InGame = on;
        _home.InGame = on;
        _backToGame.Visible = on;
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
        LauncherTheme.SetOverlayLook(Theme, on);
        if (on) SelfTestShot();
        _gameVeil.Visible = true;
        var tween = CreateTween();
        tween.TweenProperty(_gameVeil, "color:a", on ? OverGameTint : 0f, OverGameFade);
        if (!on) tween.TweenCallback(Callable.From(() => _gameVeil.Visible = _inGame));
        // Home is the hub over the game (TRAVEL, BACK TO GAME); a preview stays on DSC_PAGE for screenshots.
        if (on && !(_overlayPreview && System.Environment.GetEnvironmentVariable("DSC_PAGE") is { Length: > 0 })) GoToPage("Home");
    }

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
