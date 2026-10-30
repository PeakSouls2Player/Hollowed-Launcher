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
            Text = "‹  Back to game",
            ThemeTypeVariation = "GameButton",
            Visible = false,
            MouseDefaultCursorShape = CursorShape.PointingHand,
            TooltipText = "F1, Esc or the View button",
        };
        // Bottom-right corner, growing up and left from it.
        _backToGame.SetAnchorsPreset(LayoutPreset.BottomRight);
        _backToGame.GrowHorizontal = GrowDirection.Begin;
        _backToGame.GrowVertical = GrowDirection.Begin;
        _backToGame.OffsetLeft = _backToGame.OffsetRight = -28;
        // Above the button prompts strip (LauncherRoot.Pad.cs).
        _backToGame.OffsetTop = _backToGame.OffsetBottom = -24 - PromptBar.Height;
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
        if (System.Environment.GetEnvironmentVariable("DSC_OVERLAY_PREVIEW") == "1")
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
        if (PlayInLauncher && _gameHost != null)
        {
            if (Embedded) BackToEmbeddedGame(tellGame: false);
            else
            {
                _inGame = false;
                SetInGameLook(false);
            }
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

    void SetInGameLook(bool on)
    {
        _nav.InGame = on;
        _home.InGame = on;
        _backToGame.Visible = on;
        // The game is behind: the world backdrop goes dark and the launcher's music stops.
        _gameVeil.Visible = true;
        var tween = CreateTween();
        // Over the live picture of an adopted game (LauncherRoot.Embed.cs) lighter, so the game reads through.
        tween.TweenProperty(_gameVeil, "color:a", on ? (Embedded ? 0.55f : 0.82f) : 0f, on ? 0.25f : 0.15f);
        if (!on) tween.TweenCallback(Callable.From(() => _gameVeil.Visible = _inGame));
        int music = AudioServer.GetBusIndex("Music");
        if (music >= 0) AudioServer.SetBusMute(music, on || _ui.MusicVolume <= 0.001f);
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
