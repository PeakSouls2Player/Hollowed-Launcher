using System.Diagnostics;
using DSCollection.Core.Launch;
using DSCollection.Core.Model;
using Godot;

namespace DSCollection.Launcher.UI;

/// <summary>
/// "Play inside the launcher" (Settings, ui.json PlayInLauncher; DSC_EMBED=1 for one run). The launcher goes borderless
/// fullscreen and adopts the game's window as an owned window of its own (<see cref="GameWindowHost"/>), frameless and
/// fitted over it, as soon as it appears during the hidden boot. dscboot keeps it cloaked under the travel curtain until
/// the world is loaded. It has no taskbar button or window of its own, so there is no fullscreen-over-fullscreen, no
/// topmost window and no minimise/restore. F1, or "Open launcher" in the game's start menu on a pad: dscboot cloaks the game (it keeps running) and
/// the launcher's pages slide in over a live, full-resolution picture of it under a plain dark tint (the game never pauses); Back to game slides
/// them away and the game is shown again.
/// While the game is shown the launcher stops rendering and ignores input; the game has the keyboard and the pad.
/// </summary>
public partial class LauncherRoot
{
    GameWindowHost? _gameHost;
    Game? _embedGame;
    DateTime _embedSince;
    bool _embedWatching;
    // The booting game's process, found during the boot. Its window is adopted only when the boot reaches the world:
    // touching the window earlier undid DS2's transparent hidden boot (real run 4), and dscboot keeps the game hidden
    // until the launcher has adopted it (embed::WaitForLauncher).
    int _pendingPid;
    DisplayServer.WindowMode _embedSavedMode;
    bool _embedSavedModeKept;
    ColorRect _gameStage = null!;
    TextureRect _liveGame = null!;
    ImageTexture? _liveTexture;
    byte[] _livePixels = [];
    // DSC_EMBED_ATTACH=<dsr|ds2|ds3> (tests with dsc boot --embed): adopt that game's next window without a Travel and
    // reveal it when its dscboot.log reaches STAGE world. Nothing is written to any save.
    string? _attachLog;
    // When the launcher last came up over the game. The F1 (or View) that asked for it can reach the launcher too as it
    // takes the foreground; the first F1 of a session then closed it again 0.35 s later (real DS3 run 3).
    ulong _overGameAt;
    bool JustCameUp => Time.GetTicksMsec() - _overGameAt < 600;
    long _attachLogFrom;

    /// <summary>The setting is on and can work here (Windows, the boot DLL, skip-title boot on).</summary>
    bool PlayInLauncher =>
        OperatingSystem.IsWindows() && _ui.AutoBoot &&
        (_ui.PlayInLauncher || System.Environment.GetEnvironmentVariable("DSC_EMBED") == "1");

    /// <summary>A game window lives inside the launcher now.</summary>
    bool Embedded => OperatingSystem.IsWindows() && _gameHost is { Game: not 0 };

    /// <summary>Called once from _Ready, after the overlay is set up.</summary>
    void SetUpEmbed()
    {
        // Behind everything: the live game picture when the pages are up over it, black bars when the game is shown.
        // Full resolution, filtered linearly, under a plain dark tint (_gameVeil): no blur, no pixelation.
        _liveGame = new TextureRect
        {
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCovered,
            TextureFilter = TextureFilterEnum.Linear,
            MouseFilter = MouseFilterEnum.Ignore,
            Visible = false,
        };
        _liveGame.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(_liveGame);
        MoveChild(_liveGame, _backdrop.GetIndex() + 1);

        _gameStage = new ColorRect { Color = Colors.Black, MouseFilter = MouseFilterEnum.Stop, Visible = false };
        _gameStage.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(_gameStage);

        var watcher = new EmbedWatcher { Root = this };
        AddChild(watcher);
        // Last in the tree root: sees input first, and swallows it while the game has the screen.
        Callable.From(() => GetTree().Root.AddChild(new EmbedInputSink { Root = this })).CallDeferred();

        if (System.Environment.GetEnvironmentVariable("DSC_EMBED_ATTACH") is { Length: > 0 } attach &&
            Enum.TryParse<Game>(attach, ignoreCase: true, out var attachGame) && PlayInLauncher)
        {
            _attachLog = Path.Combine(GameBooter.DefaultWorkDir, "dscboot.log");
            _attachLogFrom = File.Exists(_attachLog) ? new FileInfo(_attachLog).Length : 0;
            GetTree().CreateTimer(1.0).Timeout += () => StartEmbedding(attachGame);
        }
    }

    /// <summary>A Collection boot starts: go fullscreen and watch for the game's window.</summary>
    void StartEmbedding(Game game)
    {
        if (!PlayInLauncher) return;
        if (OperatingSystem.IsWindows() && _gameHost == null)
            _gameHost = new GameWindowHost((nint)DisplayServer.WindowGetNativeHandle(DisplayServer.HandleType.WindowHandle));
        if (!_embedSavedModeKept)
        {
            _embedSavedMode = DisplayServer.WindowGetMode();
            _embedSavedModeKept = true;
        }
        // Borderless fullscreen, never exclusive: the game draws into a child of this window.
        if (DisplayServer.WindowGetMode() != DisplayServer.WindowMode.Fullscreen)
            DisplayServer.WindowSetMode(DisplayServer.WindowMode.Fullscreen);
        _embedGame = game;
        _embedSince = DateTime.Now;
        _embedWatching = true;
        GD.Print($"Embed: watching for the {game} window");
    }

    /// <summary>The boot showed the world (dscboot STAGE world), or the launch ended: the game comes on screen.</summary>
    void RevealEmbedded()
    {
        if (!OperatingSystem.IsWindows() || _gameHost is not { } host || _inGame) return;
        if (_pendingPid != 0)
        {
            nint window = GameWindowHost.FindMainWindow(_pendingPid);
            if (window == 0) return;
            if (host.Game != 0 && host.Game != window) host.Release();
            if (!host.Adopt(window)) return;
            GD.Print($"Embed: adopted the {_embedGame} window (pid {_pendingPid})");
            _pendingPid = 0;
        }
        if (host.Game == 0 || host.Shown) return;
        ShowEmbeddedGame();
    }

    /// <summary>The launch is over. Not started: nothing to wait for. Started: make sure the game is seen.</summary>
    void EmbedLaunchFinished(bool started)
    {
        if (!started)
        {
            _embedWatching = false;
            _pendingPid = 0;
            if (!Embedded) EndEmbedding();
            return;
        }
        RevealEmbedded();
    }

    void ShowEmbeddedGame()
    {
        if (!OperatingSystem.IsWindows() || _gameHost == null) return;
        _gameStage.Visible = true;
        _liveGame.Visible = false;
        _gameHost.Show();
        // The game's own sound only; the launcher is silent and stops drawing behind it.
        AudioServer.SetBusMute(0, true);
        GetTree().CreateTimer(0.1).Timeout += () =>
        {
            if (OperatingSystem.IsWindows() && _gameHost is { Shown: true }) RenderingServer.RenderLoopEnabled = false;
        };
        GD.Print("Embed: game shown inside the launcher");
    }

    /// <summary>The overlay asked for the launcher (F1, or "Open launcher" in the game's start menu): pages slide in over the live game.</summary>
    void ShowLauncherOverEmbedded()
    {
        if (!OperatingSystem.IsWindows() || _gameHost == null) return;
        RenderingServer.RenderLoopEnabled = true;
        AudioServer.SetBusMute(0, _ui.MasterVolume <= 0.001f);
        // dscboot cloaked the game when it asked for the launcher; the launcher takes the keyboard.
        _gameHost.MarkHidden();
        DisplayServer.WindowMoveToForeground();
        _gameStage.Visible = false;
        // Home's own 3D hub would hide the live game behind it.
        foreach (var view in _home.GetChildren().OfType<CharacterView>()) view.Visible = false;
        _liveGame.Visible = true;
        _inGame = true;
        _overGameAt = Time.GetTicksMsec();
        SetInGameLook(true);
        // Lighter than over a window behind: the live picture is the game, it should read through.
        _gameVeil.Color = new Color(0, 0, 0, 0.55f);
        float h = Size.Y;
        _chrome.Position = new Vector2(_chrome.Position.X, -h);
        CreateTween().TweenProperty(_chrome, "position:y", 0f, _ui.ReduceMotion ? 0.01f : 0.38f)
            .SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.Out);
    }

    /// <summary>Back to game inside the launcher: pages slide away, the game fills the screen again.</summary>
    void BackToEmbeddedGame(bool tellGame = true)
    {
        if (!_inGame) return;
        _inGame = false;
        SetInGameLook(false);
        var tween = CreateTween();
        tween.TweenProperty(_chrome, "position:y", -Size.Y, _ui.ReduceMotion ? 0.01f : 0.28f)
            .SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.In);
        tween.TweenCallback(Callable.From(() =>
        {
            _chrome.Position = new Vector2(_chrome.Position.X, 0);
            foreach (var view in _home.GetChildren().OfType<CharacterView>()) view.Visible = true;
            // Only now: dscboot shows the game again when it hears this.
            if (tellGame) _ = _overlay?.SendAsync(DSCollection.Core.Overlay.OverlayProtocol.OverlayClose());
            if (Embedded) ShowEmbeddedGame();
        }));
    }

    /// <summary>The adopted game is gone (it exited, or travel closed it): the launcher is itself again.</summary>
    void EndEmbedding()
    {
        RenderingServer.RenderLoopEnabled = true;
        AudioServer.SetBusMute(0, _ui.MasterVolume <= 0.001f);
        if (OperatingSystem.IsWindows())
        {
            _gameHost?.Release();
            _gameHost?.CloseFrame();
        }
        _gameStage.Visible = false;
        _liveGame.Visible = false;
        _chrome.Position = new Vector2(_chrome.Position.X, 0);
        foreach (var view in _home.GetChildren().OfType<CharacterView>()) view.Visible = true;
        if (_inGame)
        {
            _inGame = false;
            SetInGameLook(false);
        }
        // Travelling on: the next game's boot is already being watched, stay fullscreen under the curtain.
        if (!_embedWatching && _embedSavedModeKept)
        {
            _embedSavedModeKept = false;
            var mode = _ui.Fullscreen ? DisplayServer.WindowMode.Fullscreen : _embedSavedMode;
            if (DisplayServer.WindowGetMode() != mode) DisplayServer.WindowSetMode(mode);
        }
        DisplayServer.WindowMoveToForeground();
    }

    /// <summary>Finds and adopts the game's window during the boot, follows the live picture, notices the game leaving.</summary>
    sealed partial class EmbedWatcher : Node
    {
        public LauncherRoot Root = null!;
        double _poll;

        // An owned window goes down with its owner: let the game go before the launcher closes.
        public override void _Notification(int what)
        {
            if (what == NotificationWMCloseRequest && OperatingSystem.IsWindows()) Root._gameHost?.Release();
        }

        public override void _ExitTree()
        {
            if (OperatingSystem.IsWindows()) Root._gameHost?.Release();
        }

        public override void _Process(double delta)
        {
            if (!OperatingSystem.IsWindows()) return;
            var host = Root._gameHost;
            if (Root._inGame && host is { Game: not 0 } && Root._liveGame.Visible) UpdateLive(host);
            if ((_poll += delta) < 0.05) return;
            _poll = 0;
            if (host == null) return;

            if (Root._embedWatching && Root._embedGame is { } game)
            {
                // The next game's process (a travel: the previous one may still be closing).
                int previous = host.GameProcessId;
                foreach (var p in Process.GetProcessesByName(GameProcesses.ProcessName(game)))
                {
                    using (p)
                    {
                        if (p.Id == previous || !StartedSince(p, Root._embedSince)) continue;
                        Root._pendingPid = p.Id;
                        Root._embedWatching = false;
                        GD.Print($"Embed: found the {game} process (pid {p.Id}); its window is adopted at the world");
                        break;
                    }
                }
                if (Root._embedWatching && DateTime.Now - Root._embedSince > TimeSpan.FromSeconds(120)) Root._embedWatching = false;
            }
            else if (Root._attachLog is { } log && Root._pendingPid != 0 && !Root._inGame && BootReachedWorld(log, Root._attachLogFrom))
            {
                Root._attachLog = null;
                Root.RevealEmbedded();
            }
            else if (host.Game == 0 && (host.Shown || Root._gameStage.Visible || Root._liveGame.Visible))
            {
                GD.Print("Embed: the game window is gone");
                Root.EndEmbedding();
            }
        }

        void UpdateLive(GameWindowHost host)
        {
            if (!OperatingSystem.IsWindows() || !host.TryReadFrame(ref Root._livePixels, out int w, out int h, out bool rgba)) return;
            // The DLL writes RGBA at the game's resolution; an older one wrote BGRA.
            var px = Root._livePixels;
            if (!rgba)
                for (int i = 0; i + 3 < px.Length; i += 4) (px[i], px[i + 2]) = (px[i + 2], px[i]);
            var image = Image.CreateFromData(w, h, false, Image.Format.Rgba8, px);
            if (Root._liveTexture is { } t && t.GetWidth() == w && t.GetHeight() == h) t.Update(image);
            else Root._liveGame.Texture = Root._liveTexture = ImageTexture.CreateFromImage(image);
        }

        static bool BootReachedWorld(string log, long from)
        {
            try
            {
                using var f = new FileStream(log, FileMode.Open, System.IO.FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (f.Length <= from) return false;
                f.Seek(from, SeekOrigin.Begin);
                string text = new StreamReader(f).ReadToEnd();
                return text.Contains("STAGE world") || text.Contains("RESULT ") || text.Contains("embed: waiting for the launcher");
            }
            catch (IOException) { return false; }
        }

        static bool StartedSince(Process p, DateTime since)
        {
            try { return p.StartTime >= since.AddSeconds(-2); }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { return false; }
        }
    }

    /// <summary>While the game fills the screen, keys and pad buttons are the game's: none reach the launcher's pages.</summary>
    sealed partial class EmbedInputSink : Node
    {
        public LauncherRoot Root = null!;

        public override void _Input(InputEvent e)
        {
            if (OperatingSystem.IsWindows() && Root._gameHost is { Shown: true } && !Root._inGame)
                GetViewport().SetInputAsHandled();
        }
    }
}
