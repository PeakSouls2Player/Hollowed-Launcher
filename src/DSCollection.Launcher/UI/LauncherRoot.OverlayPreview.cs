using System.IO.MemoryMappedFiles;
using DSCollection.Core.Overlay;
using Godot;

namespace DSCollection.Launcher.UI;

/// <summary>
/// Developer runs of the launcher coming up over a game, without a game (DevHooks only): DSC_OVERLAY_PREVIEW=1|embed with
/// DSC_OVERLAY_PREVIEW_CYCLES=n opens and closes the overlay n times; DSC_OVERLAY_PREVIEW_FRAME=&lt;png&gt; stands in for
/// the live game picture, written into the same shared memory as dscboot (Local\DSCollection.GameFrame) about 15 times
/// a second while the launcher is up. With DSC_PERF_LOG and DSC_PERF_OVERLAY=1 each open is timed (PerfProbe).
/// </summary>
public partial class LauncherRoot
{
    // As with Play inside the launcher: no window changes, the launcher stops drawing while the "game" is shown.
    bool _previewEmbed;
    volatile bool _previewFramesWanted;

    void PreviewCycles(int cycles)
    {
        static double Env(string name, double fallback) =>
            double.TryParse(System.Environment.GetEnvironmentVariable(name), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : fallback;
        double settle = Env("DSC_OVERLAY_PREVIEW_SETTLE", 12), up = Env("DSC_OVERLAY_PREVIEW_UP", 4), away = Env("DSC_OVERLAY_PREVIEW_AWAY", 4);
        if (System.Environment.GetEnvironmentVariable("DSC_OVERLAY_PREVIEW_FRAME") is { Length: > 0 } frame) StartPreviewFrames(frame);
        // The game is on screen before the first open: the launcher has stopped drawing.
        if (_previewEmbed) GetTree().CreateTimer(Math.Max(1, settle - 3)).Timeout += PreviewGameShown;
        double t = settle;
        for (int i = 0; i < cycles; i++)
        {
            GetTree().CreateTimer(t).Timeout += PreviewOpen;
            GetTree().CreateTimer(t + up).Timeout += PreviewClose;
            t += up + away;
        }
        GetTree().CreateTimer(t).Timeout += () =>
        {
            PerfProbe.WriteReport();
            GetTree().Quit();
        };
    }

    int _previewOpens;

    void PreviewOpen()
    {
        int n = ++_previewOpens;
        // DSC_OVERLAY_PREVIEW_PAGES=Character,Codex,...: each open on the next page (pages out of view while the look changed).
        if (System.Environment.GetEnvironmentVariable("DSC_OVERLAY_PREVIEW_PAGES") is { Length: > 0 } pages)
        {
            var list = pages.Split(',');
            _inGamePage = list[(n - 1) % list.Length];
        }
        // DSC_OVERLAY_PREVIEW_SHOTS=<dir>: the launcher 0.8 s after each open (the drop and fade long done).
        if (System.Environment.GetEnvironmentVariable("DSC_OVERLAY_PREVIEW_SHOTS") is { Length: > 0 } shots)
        {
            string page = _inGamePage;
            GetTree().CreateTimer(0.8).Timeout += () =>
            {
                Directory.CreateDirectory(shots);
                GetViewport().GetTexture().GetImage().SavePng(Path.Combine(shots, $"open-{n:00}-{page}.png"));
            };
        }
        PerfProbe.OverlayOpening(_previewEmbed ? "preview embedded" : "preview window");
        _previewFramesWanted = true;
        if (_previewEmbed)
        {
            // What the real open brings with it: the window's focus back (pacing, the focus-in handler) and, since the game
            // wrote its save meanwhile, a roster that reads again (DSC_OVERLAY_PREVIEW_ROSTER=1).
            GetTree().Root.PropagateNotification((int)NotificationApplicationFocusIn);
            ShowLauncherOverEmbedded();
            if (System.Environment.GetEnvironmentVariable("DSC_OVERLAY_PREVIEW_ROSTER") == "1")
                _ = _roster.RefreshAsync(a => Callable.From(a).CallDeferred());
        }
        else
        {
            var pos = DisplayServer.WindowGetPosition();
            var size = DisplayServer.WindowGetSize();
            ShowOverGame(new OverlayEvent.LauncherOverlayRequested(pos.X, pos.Y, size.X, size.Y, 0));
        }
    }

    void PreviewClose()
    {
        _previewFramesWanted = false;
        if (_previewEmbed) BackToEmbeddedGame(tellGame: false);
        else BackToGame();
    }

    /// <summary>As ShowEmbeddedGame without a game: black stage, the focus gone to the game, no drawing.</summary>
    void PreviewGameShown()
    {
        _gameStage.Visible = true;
        _liveGame.Visible = false;
        GetTree().Root.PropagateNotification((int)NotificationApplicationFocusOut);
        GetTree().CreateTimer(0.1).Timeout += () =>
        {
            // DSC_OVERLAY_PREVIEW_KEEPRENDER=1: keep drawing (to tell the cost of turning the render loop back on).
            if (!_inGame && System.Environment.GetEnvironmentVariable("DSC_OVERLAY_PREVIEW_KEEPRENDER") != "1") RenderingServer.RenderLoopEnabled = false;
        };
    }

    /// <summary>A stand-in for dscboot's live picture: the png, written into the shared memory ~15 times a second while wanted.</summary>
    void StartPreviewFrames(string png)
    {
        if (!OperatingSystem.IsWindows() || Image.LoadFromFile(png) is not { } image) return;
        if (System.Environment.GetEnvironmentVariable("DSC_OVERLAY_PREVIEW_FRAME_SIZE") is { Length: > 0 } size
            && size.Split('x') is [var sw, var sh] && int.TryParse(sw, out int fw) && int.TryParse(sh, out int fh))
            image.Resize(fw, fh, Image.Interpolation.Bilinear);
        image.Convert(Image.Format.Rgba8);
        byte[] pixels = image.GetData();
        int w = image.GetWidth(), h = image.GetHeight();
        var map = MemoryMappedFile.CreateOrOpen("Local\\DSCollection.GameFrame", 32 + pixels.LongLength);
        var view = map.CreateViewAccessor();
        var thread = new System.Threading.Thread(() =>
        {
            uint seq = 0;
            GC.KeepAlive(map);
            while (true)
            {
                System.Threading.Thread.Sleep(66);
                if (!_previewFramesWanted) continue;
                view.Write(4, ++seq);
                view.WriteArray(32, pixels, 0, pixels.Length);
                view.Write(0, 0x46435344u);
                view.Write(8, (uint)w);
                view.Write(12, (uint)h);
                view.Write(16, (uint)(w * 4));
                view.Write(24, 1u);
                view.Write(4, ++seq);
            }
        }) { IsBackground = true, Name = "overlay preview frames" };
        thread.Start();
        GD.Print($"Overlay preview: live picture {w}x{h} from {png}");
    }
}
