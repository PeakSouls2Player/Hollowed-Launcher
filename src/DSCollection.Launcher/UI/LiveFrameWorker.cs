using System.Diagnostics;
using System.Runtime.Versioning;
using DSCollection.Core.Launch;
using Godot;

namespace DSCollection.Launcher.UI;

/// <summary>
/// The live game picture behind the launcher's pages (dscboot embed.cpp, about 15 a second at the game's resolution),
/// read from the shared memory and made into an image on a thread of its own. At 2560x1440 a picture is 15 MB: reading
/// and converting it took 5-50 ms each time on the main thread, so the pages' drop and fade stuttered over a running
/// game. The main thread now only uploads the newest image (<see cref="Take"/>). Nothing runs while nothing is wanted.
/// </summary>
sealed class LiveFrameWorker
{
    volatile GameWindowHost? _source;
    readonly object _lock = new();
    readonly AutoResetEvent _wake = new(false);
    Image? _ready;
    byte[] _pixels = [];
    Thread? _thread;

    /// <summary>Reads pictures from <paramref name="source"/> from now on; null stops (the game is shown, or gone).</summary>
    public void Want(GameWindowHost? source)
    {
        if (ReferenceEquals(source, _source)) return;
        _source = source;
        if (source == null)
        {
            // A picture from before is old by the next time the launcher comes up.
            lock (_lock) { _ready?.Dispose(); _ready = null; }
            return;
        }
        if (_thread == null)
        {
            _thread = new Thread(Run) { IsBackground = true, Name = "live game picture" };
            _thread.Start();
        }
        _wake.Set();
    }

    /// <summary>The newest picture not taken yet, or null. The caller owns (and disposes) it.</summary>
    public Image? Take()
    {
        lock (_lock)
        {
            var image = _ready;
            _ready = null;
            return image;
        }
    }

    void Run()
    {
        while (true)
        {
            if (_source is not { } source)
            {
                _wake.WaitOne();
                continue;
            }
            if (OperatingSystem.IsWindows() && Read(source) is { } image)
            {
                Image? drop;
                lock (_lock)
                {
                    // Stopped meanwhile: drop it; else it replaces a picture nobody took.
                    if (_source == null) drop = image;
                    else
                    {
                        drop = _ready;
                        _ready = image;
                    }
                }
                drop?.Dispose();
            }
            else Thread.Sleep(4);
        }
    }

    [SupportedOSPlatform("windows")]
    Image? Read(GameWindowHost source)
    {
        var sw = PerfProbe.Enabled ? Stopwatch.StartNew() : null;
        if (!source.TryReadFrame(ref _pixels, out int w, out int h, out bool rgba)) return null;
        double read = sw?.Elapsed.TotalMilliseconds ?? 0;
        // The DLL writes RGBA at the game's resolution; an older one wrote BGRA.
        var px = _pixels;
        if (!rgba)
            for (int i = 0; i + 3 < px.Length; i += 4) (px[i], px[i + 2]) = (px[i + 2], px[i]);
        var image = Image.CreateFromData(w, h, false, Image.Format.Rgba8, px);
        if (sw != null) PerfProbe.Note($"live frame {w}x{h}: read {read:F1} image {sw.Elapsed.TotalMilliseconds - read:F1} (worker)", sw.Elapsed.TotalMilliseconds);
        return image;
    }
}
