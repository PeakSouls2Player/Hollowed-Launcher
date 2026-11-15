using System.Diagnostics;
using DSCollection.Core.Launch;
using DSCollection.Core.Model;
using DSCollection.Launcher.UI.Shell;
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
    // The game process taken must have started after this (2 s grace): _embedSince for a launch of ours, the launcher's own
    // start for DSC_EMBED_ATTACH (codex-links run 10: a fresh data dir's 217 MB copy delayed the watch past DSR's start, so
    // DSR was never taken and the watch ran out without a word).
    DateTime _embedFrom;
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
    readonly LiveFrameWorker _liveFrames = new();
    // Reads the live picture when the launcher is a window over the game (not adopted): the same mapping, no game window.
    GameWindowHost? _frameReader;

    /// <summary>Where the live picture comes from while the launcher is up over a game, adopted or not.</summary>
    GameWindowHost? LiveFrames => !OperatingSystem.IsWindows() ? null
        : _gameHost ?? (_frameReader ??= new GameWindowHost((nint)DisplayServer.WindowGetNativeHandle(DisplayServer.HandleType.WindowHandle)));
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

    /// <summary>
    /// A light blur of the live game picture: 16 taps on a spiral, about 5 px wide on a 1080-line picture and the same
    /// share of any other size. One pass on one quad, no screen copy.
    /// </summary>
    const string LiveGameBlur = """
        shader_type canvas_item;
        uniform float radius = 5.0;
        void fragment() {
            vec2 px = TEXTURE_PIXEL_SIZE * radius / (TEXTURE_PIXEL_SIZE.y * 1080.0);
            vec3 c = texture(TEXTURE, UV).rgb;
            for (int i = 1; i <= 16; i++) {
                float a = float(i) * 2.39996;
                c += texture(TEXTURE, UV + vec2(cos(a), sin(a)) * sqrt(float(i) / 16.0) * px).rgb;
            }
            COLOR = vec4(c / 17.0, 1.0);
        }
        """;

    /// <summary>Called once from _Ready, after the overlay is set up.</summary>
    void SetUpEmbed()
    {
        // Behind everything: the live game picture when the pages are up over it, black bars when the game is shown.
        // Full resolution under a dark tint (_gameVeil), softened a little (LiveGameBlur) so the game's own HUD text and
        // busy scenery stop competing with the pages' text; the game is still plainly there, moving, behind them.
        _liveGame = new TextureRect
        {
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCovered,
            TextureFilter = TextureFilterEnum.Linear,
            Material = new ShaderMaterial { Shader = new Shader { Code = LiveGameBlur } },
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
            _attachLog = DevHooks.Enabled && System.Environment.GetEnvironmentVariable("DSC_EMBED_ATTACH_LOG") is { Length: > 0 } attachLog
                ? attachLog
                : Path.Combine(GameBooter.DefaultWorkDir, "dscboot.log");
            _attachLogFrom = File.Exists(_attachLog) ? new FileInfo(_attachLog).Length : 0;
            var launcherStart = Process.GetCurrentProcess().StartTime;
            GetTree().CreateTimer(1.0).Timeout += () => StartEmbedding(attachGame, launcherStart);
        }
    }

    /// <summary>A Collection boot starts: go fullscreen and watch for the game's window.</summary>
    void StartEmbedding(Game game, DateTime? startedFrom = null)
    {
        if (!PlayInLauncher) return;
        if (OperatingSystem.IsWindows() && _gameHost == null)
            _gameHost = new GameWindowHost((nint)DisplayServer.WindowGetNativeHandle(DisplayServer.HandleType.WindowHandle));
        if (!_embedSavedModeKept)
        {
            _embedSavedMode = DisplayServer.WindowGetMode();
            _embedSavedModeKept = true;
        }
        // Borderless fullscreen, never exclusive: the game draws into a child of this window. Only once the curtain is
        // up, so the switch from a windowed launcher happens behind black, not over Home.
        if (DisplayServer.WindowGetMode() != DisplayServer.WindowMode.Fullscreen)
            _curtainUp.ContinueWith(_ => Callable.From(() =>
            {
                if (_embedSavedModeKept && DisplayServer.WindowGetMode() != DisplayServer.WindowMode.Fullscreen)
                    DisplayServer.WindowSetMode(DisplayServer.WindowMode.Fullscreen);
            }).CallDeferred());
        _audio.SetGameActive(true);
        _embedGame = game;
        _embedSince = DateTime.Now;
        _embedFrom = startedFrom ?? _embedSince;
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
        // The game's own sound only; the launcher is silent and stops drawing behind it. Its music stays faded out
        // until the game closes, also while the launcher is up over the game.
        _audio.SetGameActive(true);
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
        if (!OperatingSystem.IsWindows() || (_gameHost == null && !_previewEmbed)) return;
        GD.Print($"Embed: launcher up over the game (was in game: {_inGame})");
        RenderingServer.RenderLoopEnabled = true;
        AudioServer.SetBusMute(0, _ui.MasterVolume <= 0.001f);
        // dscboot cloaked the game when it asked for the launcher; the launcher takes the keyboard.
        _gameHost?.MarkHidden();
        // (A preview leaves the foreground where it is: it runs beside whoever uses the PC.)
        if (!_previewEmbed) ToForegroundOffMainThread();
        _gameStage.Visible = false;
        // Home's own 3D hub would hide the live game behind it.
        foreach (var view in _home.GetChildren().OfType<CharacterView>()) view.Visible = false;
        _liveGame.Visible = true;
        _inGame = true;
        _overGameAt = Time.GetTicksMsec();
        PerfProbe.Timed("overlay: in-game look", () => SetInGameLook(true));
        // An overlay coming up: a short drop and a fade, no curtain.
        _chrome.Position = new Vector2(_chrome.Position.X, _ui.ReduceMotion ? 0 : -36);
        _chrome.Modulate = new Color(1, 1, 1, 0);
        _chromeTween?.Kill();
        var tween = _chromeTween = CreateTween().SetParallel();
        tween.TweenProperty(_chrome, "position:y", 0f, OverGameFade).SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.Out);
        tween.TweenProperty(_chrome, "modulate:a", 1f, OverGameFade);
        if (PerfProbe.OverlayMode) tween.Finished += PerfProbe.OverlaySettled;
    }

    /// <summary>
    /// The launcher takes the foreground (and the keyboard) from the game behind it, as WindowMoveToForeground does
    /// (SetForegroundWindow on the launcher's window), but from a worker thread: the call waits for the game's window
    /// thread to answer the activation messages, 70-100 ms over a running DS3 (real run, 2026-11-08), and on the main
    /// thread that held the launcher's first frame back. The focus notifications still reach the main thread as before.
    /// </summary>
    void ToForegroundOffMainThread()
    {
        if (!OperatingSystem.IsWindows())
        {
            DisplayServer.WindowMoveToForeground();
            return;
        }
        nint window = (nint)DisplayServer.WindowGetNativeHandle(DisplayServer.HandleType.WindowHandle);
        ulong asked = Time.GetTicksMsec();
        _ = Task.Run(() =>
        {
            bool ok = SetForegroundWindow(window);
            if (PerfProbe.Enabled) PerfProbe.Note($"overlay: to the foreground (worker, {(ok ? "ok" : "refused")})", Time.GetTicksMsec() - asked);
            // Refused (Windows' foreground rules): as before, from the main thread.
            if (!ok) Callable.From(() => DisplayServer.WindowMoveToForeground()).CallDeferred();
        });
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool SetForegroundWindow(nint window);

    // The pages sliding in or away over the game: one at a time, so opening and closing in quick turns never leaves a
    // slide-away finishing (and handing the screen to the game) after the launcher came up again.
    Tween? _chromeTween;

    /// <summary>Back to game inside the launcher: pages slide away, the game fills the screen again.</summary>
    void BackToEmbeddedGame(bool tellGame = true)
    {
        if (!_inGame) return;
        GD.Print($"Embed: back to the game ({(tellGame ? "closed in the launcher" : "the game closed it")})");
        PerfProbe.OverlayClosing();
        _inGame = false;
        SetInGameLook(false);
        _chromeTween?.Kill();
        var tween = _chromeTween = CreateTween();
        tween.Parallel().TweenProperty(_chrome, "position:y", _ui.ReduceMotion ? 0f : -36f, OverGameFade).SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.In);
        tween.Parallel().TweenProperty(_chrome, "modulate:a", 0f, OverGameFade);
        tween.TweenCallback(Callable.From(() =>
        {
            _chrome.Position = new Vector2(_chrome.Position.X, 0);
            _chrome.Modulate = Colors.White;
            foreach (var view in _home.GetChildren().OfType<CharacterView>()) view.Visible = true;
            // Only now: dscboot shows the game again when it hears this.
            if (tellGame) _ = _overlay?.SendAsync(DSCollection.Core.Overlay.OverlayProtocol.OverlayClose());
            if (Embedded) ShowEmbeddedGame();
            else if (_previewEmbed) PreviewGameShown();
        }));
    }

    /// <summary>The adopted game is gone (it exited, or travel closed it): the launcher is itself again.</summary>
    void EndEmbedding()
    {
        // The game quit, crashed or was closed (not a trip on, which is under its own curtain already): black in the
        // first frame the launcher draws again, then Home fades in with the music.
        if (!_launching) ReturnFromGame();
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
        // Travelling on: the old game closes before the next one's boot is watched; stay fullscreen under the curtain
        // for the whole trip.
        if (!_embedWatching && !_launching) RestoreEmbedWindowMode();
        DisplayServer.WindowMoveToForeground();
        GetWindow().GrabFocus();
    }

    /// <summary>
    /// The launcher goes back to the window mode it had before the game (a windowed launcher was fullscreen only for the
    /// game): when the game closes, or when a trip stops before any game came up (LaunchCurtain.Halted).
    /// </summary>
    void RestoreEmbedWindowMode()
    {
        if (!_embedSavedModeKept) return;
        _embedSavedModeKept = false;
        // A trip that started while the launcher was minimised (the overlay's Travel, another window's click) comes back
        // to a window the player can see, not to the taskbar.
        var mode = _ui.Fullscreen ? DisplayServer.WindowMode.Fullscreen
            : _embedSavedMode == DisplayServer.WindowMode.Minimized ? DisplayServer.WindowMode.Windowed : _embedSavedMode;
        if (DisplayServer.WindowGetMode() != mode) DisplayServer.WindowSetMode(mode);
        GD.Print($"Embed: window back to {mode}");
    }

    /// <summary>
    /// DSC_PREVIEW_IGNORE_REAL_GAMES=1 in the hand-off simulation (PreviewSwitches): real game processes are not watched.
    /// Like every developer hook, inert in a release build outside a screenshot run (DevHooks).
    /// </summary>
    static readonly bool IgnoreRealGames = DevHooks.Enabled && DSCollection.Launcher.Model.Launch.PreviewSwitches.IgnoreRealGames(System.Environment.GetEnvironmentVariable);

    /// <summary>
    /// The process the embed watcher looks for. Test hosts (DevHooks): DSC_EMBED_ATTACH_PROCESS names another exe, e.g. the
    /// fake D3D11 game (native/AutoBoot/test/fakeds3_overlay.cpp built as dsc-fakegame.exe) standing in for a game.
    /// </summary>
    static string AttachProcessName(Game game) =>
        DevHooks.Enabled && System.Environment.GetEnvironmentVariable("DSC_EMBED_ATTACH_PROCESS") is { Length: > 0 } name
            ? name
            : GameProcesses.ProcessName(game);

    /// <summary>A game is running, booting, or about to be adopted: the launcher's music stays out.</summary>
    bool GameSessionActive => _previewGame || Embedded || _embedWatching || _pendingPid != 0 || RunningGame() != null;

    bool _previewGame;

    /// <summary>
    /// Back from a game: the curtain covers at once (the launcher has not drawn since the game came on screen) and reads
    /// "Returning to the Hub"; once those words are up the music starts its 2 s fade back in, and the curtain lifts off
    /// Home so that both end together (words up 0.45 s, held 0.7 s, lift 1.3 s).
    /// </summary>
    void ReturnFromGame()
    {
        _curtain.Cover(_embedGame);
        GD.Print($"Curtain: returning to the hub from {_embedGame?.ToString() ?? "a game"}");
        GetTree().CreateTimer(LaunchCurtain.ReturnWordsSeconds).Timeout += () =>
        {
            // A new trip started meanwhile: its own curtain goes on, the music stays out.
            if (!_launching) _audio.SetGameActive(false, 2f);
        };
        GetTree().CreateTimer(LaunchCurtain.ReturnWordsSeconds + 0.7).Timeout += () =>
        {
            if (!_launching) _curtain.Uncover();
        };
    }

    /// <summary>DSC_PREVIEW_GAMEACTIVE=1 (LauncherRoot._Ready): a game session without a game, for checking the fades.</summary>
    void PreviewGameSession()
    {
        string? shots = System.Environment.GetEnvironmentVariable("DSC_PREVIEW_SHOTS");
        if (shots is { Length: > 0 }) Directory.CreateDirectory(shots);
        ulong start = Time.GetTicksMsec();
        void At(double seconds, string what, Action act) => GetTree().CreateTimer(seconds).Timeout += () =>
        {
            GD.Print($"Preview: {seconds:0.00} s {what}");
            act();
        };
        void Shot(double seconds, string name) => At(seconds, $"shot {name}", () =>
        {
            if (shots is { Length: > 0 }) GetViewport().GetTexture().GetImage().SavePng(Path.Combine(shots, name + ".png"));
        });
        var log = new Godot.Timer { WaitTime = 0.25, Autostart = true };
        log.Timeout += () =>
        {
            int music = AudioServer.GetBusIndex("Music");
            GD.Print($"MusicLevel t={(Time.GetTicksMsec() - start) / 1000.0:0.00} level={_audio.MusicLevel:0.000} " +
                $"busDb={AudioServer.GetBusVolumeDb(music):0.0} mute={AudioServer.IsBusMute(music)} curtain={_curtain.Visible} inGame={_inGame}");
        };
        AddChild(log);
        Shot(5.5, "0-home-before");
        At(6, "a trip starts (curtain, music out)", () =>
        {
            _previewGame = true;
            _launching = true;
            _audio.Travel();
            _audio.SetGameActive(true, 2f);
            BeginTravel(_world);
            _curtain.Stage("world");
        });
        Shot(8, "1-curtain-up");
        At(12, "the game is on (curtain lifts; music must stay out)", () => _curtain.Finish(new DSCollection.Launcher.Model.Launch.LaunchOutcome(true, [], null)));
        Shot(16.5, "2-home-while-game");
        // As the overlay preview: no game pipe, so the overlay's dropped-pipe check must not put the window back.
        At(17, "the launcher comes up over the game", () => { _overlayPreview = true; _inGame = true; _overGameAt = Time.GetTicksMsec(); SetInGameLook(true); });
        Shot(18.5, "3-overlay-up");
        At(21, "back to the game", () => { _inGame = false; SetInGameLook(false); });
        At(24, "the game closes", () =>
        {
            _previewGame = false;
            ReturnFromGame();
        });
        Shot(24.05, "4-return-cover");
        Shot(24.7, "5-return-lifting");
        Shot(28, "6-home-after");
        At(30, "done", () => GetTree().Quit());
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
            // The live picture: read and made into an image on the worker, uploaded here.
            bool live = Root._inGame && Root._liveGame.Visible;
            Root._liveFrames.Want(live ? Root.LiveFrames : null);
            if (live) UpdateLive();
            if ((_poll += delta) < 0.05) return;
            _poll = 0;
            if (host == null) return;
            // Found and not adopted yet: the launcher holds the foreground, so let the booting game take it (its boot
            // presses need it; Windows refuses a background process otherwise, real DS2 run 2026-11-02).
            if (Root._pendingPid != 0) AllowSetForegroundWindow(Root._pendingPid);

            if (Root._embedWatching && Root._embedGame is { } game)
            {
                // The next game's process (a travel: the previous one may still be closing).
                int previous = host.GameProcessId;
                foreach (var p in IgnoreRealGames ? [] : Process.GetProcessesByName(AttachProcessName(game)))
                {
                    using (p)
                    {
                        if (p.Id == previous || !StartedSince(p, Root._embedFrom)) continue;
                        Root._pendingPid = p.Id;
                        Root._embedWatching = false;
                        GD.Print($"Embed: found the {game} process (pid {p.Id}); its window is adopted at the world");
                        break;
                    }
                }
                if (Root._embedWatching && DateTime.Now - Root._embedSince > TimeSpan.FromSeconds(120))
                {
                    Root._embedWatching = false;
                    GD.Print($"Embed: no {game} process started in 120 s; stopped watching");
                }
            }
            else if (Root._attachLog is { } log && Root._pendingPid != 0 && !Root._inGame && BootReachedWorld(log, Root._attachLogFrom))
            {
                Root._attachLog = null;
                Root.RevealEmbedded();
            }
            // The game ended before its window was adopted (real DS2 run 2026-11-03: a crash while loading): nothing would
            // ever end the session, so the music stayed out and the launcher fullscreen. End it as if the window went.
            else if (Root._pendingPid != 0 && host.Game == 0 && !Alive(Root._pendingPid))
            {
                GD.Print($"Embed: the {Root._embedGame} process (pid {Root._pendingPid}) ended before its window was adopted");
                Root._pendingPid = 0;
                Root.EndEmbedding();
            }
            else if (host.Game == 0 && (host.Shown || Root._gameStage.Visible || Root._liveGame.Visible))
            {
                GD.Print("Embed: the game window is gone");
                Root.EndEmbedding();
            }
        }

        void UpdateLive()
        {
            if (Root._liveFrames.Take() is not { } image) return;
            var sw = PerfProbe.Enabled ? Stopwatch.StartNew() : null;
            int w = image.GetWidth(), h = image.GetHeight();
            if (Root._liveTexture is { } t && t.GetWidth() == w && t.GetHeight() == h) t.Update(image);
            else Root._liveGame.Texture = Root._liveTexture = ImageTexture.CreateFromImage(image);
            image.Dispose();
            if (sw != null) PerfProbe.Note($"live frame {w}x{h}: upload (main thread)", sw.Elapsed.TotalMilliseconds);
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

        static bool Alive(int pid)
        {
            try
            {
                using var p = Process.GetProcessById(pid);
                return !p.HasExited;
            }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException) { return false; }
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
