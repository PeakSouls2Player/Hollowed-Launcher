
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace DSCollection.Core.Launch;

/// <summary>
/// "Play inside the launcher": the launcher adopts a game's main window as an OWNED window of its own (the owner link,
/// GWLP_HWNDPARENT), frameless and fitted over the launcher's fullscreen window. An owned window always sits above its
/// owner, has no taskbar button of its own and goes with it, so the game never shows as a separate app and there is
/// no topmost window and no fullscreen-over-fullscreen. A true child window (SetParent) was tried first: DS3 showed
/// solid white, its DX11 presents never reached the screen under the launcher's own swap chain (real run 1,
/// 2026-10-30). While the launcher's pages are up, dscboot cloaks the game itself (embed::Park); it keeps running.
/// The game must be windowed or borderless, not exclusive fullscreen. Research: docs/research/play-inside-launcher.md.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class GameWindowHost
{
    readonly nint _host;
    nint _game;
    long _savedStyle, _savedExStyle;
    bool _shown;

    public GameWindowHost(nint hostWindow)
    {
        _host = hostWindow;
    }

    /// <summary>The adopted game window, or 0.</summary>
    public nint Game => _game != 0 && IsWindow(_game) ? _game : 0;

    public bool Shown => _shown && Game != 0;

    /// <summary>The adopted window's process (0 when none).</summary>
    public int GameProcessId
    {
        get
        {
            if (Game == 0) return 0;
            GetWindowThreadProcessId(_game, out uint pid);
            return (int)pid;
        }
    }

    /// <summary>
    /// The game's main window: its largest visible, unowned top-level window that is not a dialog box, at least
    /// 320x240 (Steam and the games show no smaller helper windows we want). 0 while it has none yet.
    /// </summary>
    public static nint FindMainWindow(int processId)
    {
        nint best = 0;
        long bestArea = 0;
        EnumWindows((hwnd, _) =>
        {
            GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid != processId || !IsWindowVisible(hwnd) || GetWindow(hwnd, GW_OWNER) != 0) return true;
            var cls = new char[16];
            int n = GetClassNameW(hwnd, cls, cls.Length);
            if (new string(cls, 0, n) == "#32770") return true;
            GetWindowRect(hwnd, out var r);
            long w = r.Right - r.Left, h = r.Bottom - r.Top;
            if (w < 320 || h < 240) return true;
            if (w * h > bestArea) (best, bestArea) = (hwnd, w * h);
            return true;
        }, 0);
        return best;
    }

    /// <summary>
    /// Adopts <paramref name="game"/>: frame off, owned by the launcher's window, fitted over it. During the hidden boot
    /// the window is cloaked (or transparent, DS2) by dscboot, so this is never seen; layering is left alone for that.
    /// </summary>
    public bool Adopt(nint game)
    {
        if (game == 0 || !IsWindow(game)) return false;
        if (game == _game) return true;
        _savedStyle = GetWindowLongPtrW(game, GWL_STYLE);
        _savedExStyle = GetWindowLongPtrW(game, GWL_EXSTYLE);
        _game = game;
        _shown = false;
        SetWindowLongPtrW(game, GWLP_HWNDPARENT, _host);
        Restyle();
        var (x, y, w, h) = FitRect();
        SetWindowPos(_game, HWND_TOP, x, y, w, h, SWP_NOACTIVATE | SWP_FRAMECHANGED);
        return true;
    }

    // Frameless popup without a taskbar button of its own (an owned window gets none unless WS_EX_APPWINDOW).
    void Restyle()
    {
        long style = (GetWindowLongPtrW(_game, GWL_STYLE) & ~(WS_CAPTION | WS_THICKFRAME | WS_SYSMENU | WS_MINIMIZEBOX | WS_MAXIMIZEBOX)) | WS_POPUP;
        long exStyle = GetWindowLongPtrW(_game, GWL_EXSTYLE) & ~(WS_EX_APPWINDOW | WS_EX_TOPMOST | WS_EX_WINDOWEDGE | WS_EX_CLIENTEDGE | WS_EX_DLGMODALFRAME);
        SetWindowLongPtrW(_game, GWL_STYLE, (nint)style);
        SetWindowLongPtrW(_game, GWL_EXSTYLE, (nint)exStyle);
    }

    /// <summary>
    /// The game over the whole launcher, keeping its aspect ratio (the launcher paints the bars), and in front with the
    /// keyboard. The launcher is the foreground window when this runs, so it may hand the foreground on.
    /// </summary>
    public void Show()
    {
        if (Game == 0) return;
        Restyle();
        var (x, y, w, h) = FitRect();
        SetWindowPos(_game, HWND_TOP, x, y, w, h, SWP_SHOWWINDOW | SWP_FRAMECHANGED);
        _shown = true;
        Focus();
    }

    /// <summary>The launcher's pages are up over the game (dscboot cloaks the game itself meanwhile).</summary>
    public void MarkHidden() => _shown = false;

    /// <summary>Where the game goes, in screen coordinates: the launcher's client area, fitted and centred.</summary>
    public (int X, int Y, int Width, int Height) FitRect()
    {
        GetClientRect(_host, out var host);
        var origin = new Point();
        ClientToScreen(_host, ref origin);
        GetClientRect(_game, out var game);
        int hw = host.Right, hh = host.Bottom;
        if (game.Right <= 0 || game.Bottom <= 0) return (origin.X, origin.Y, hw, hh);
        double scale = Math.Min((double)hw / game.Right, (double)hh / game.Bottom);
        int w = (int)Math.Round(game.Right * scale), h = (int)Math.Round(game.Bottom * scale);
        // Within two pixels of the host: fill it (rounding, Godot's one-pixel-larger fullscreen window).
        if (Math.Abs(w - hw) <= 2) w = hw;
        if (Math.Abs(h - hh) <= 2) h = hh;
        return (origin.X + (hw - w) / 2, origin.Y + (hh - h) / 2, w, h);
    }

    /// <summary>The foreground (and so the keyboard) to the game, as alt-tab would.</summary>
    public void Focus()
    {
        if (Game == 0) return;
        AllowSetForegroundWindow(GameProcessId);
        SetForegroundWindow(_game);
    }

    /// <summary>Lets the game go: no owner, its own styles back (when it still exists). Before the launcher closes, since
    /// an owned window is destroyed with its owner.</summary>
    public void Release()
    {
        if (Game != 0)
        {
            SetWindowLongPtrW(_game, GWLP_HWNDPARENT, 0);
            SetWindowLongPtrW(_game, GWL_STYLE, (nint)_savedStyle);
            SetWindowLongPtrW(_game, GWL_EXSTYLE, (nint)_savedExStyle);
            SetWindowPos(_game, 0, 0, 0, 0, 0, SWP_NOSIZE | SWP_NOMOVE | SWP_NOZORDER | SWP_FRAMECHANGED | SWP_SHOWWINDOW);
        }
        _game = 0;
        _shown = false;
    }

    // ---- The live picture of the game (dscboot embed.cpp, Local\DSCollection.GameFrame) ----

    MemoryMappedFile? _frameMap;
    MemoryMappedViewAccessor? _frameView;
    uint _lastSeq;

    /// <summary>
    /// The newest live picture from the game, at the game's own resolution, when there is one newer than the last read.
    /// The DLL writes it about 15 times a second while the launcher's pages are up over the game. <paramref name="rgba"/>:
    /// the rows are RGBA (the DLL's format 1); false: BGRA, from an older DLL.
    /// </summary>
    public bool TryReadFrame(ref byte[] pixels, out int width, out int height, out bool rgba)
    {
        // The launcher reads on a worker thread (LiveFrameWorker) while the main thread may close the mapping.
        lock (_frameLock) return TryReadFrameLocked(ref pixels, out width, out height, out rgba);
    }

    readonly object _frameLock = new();

    bool TryReadFrameLocked(ref byte[] pixels, out int width, out int height, out bool rgba)
    {
        width = height = 0;
        rgba = false;
        try
        {
            if (_frameView == null)
            {
                _frameMap = MemoryMappedFile.OpenExisting("Local\\DSCollection.GameFrame", MemoryMappedFileRights.Read);
                _frameView = _frameMap.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);
            }
        }
        catch (Exception e) when (e is FileNotFoundException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
        uint seq = _frameView.ReadUInt32(4);
        if (seq == _lastSeq || (seq & 1) != 0 || _frameView.ReadUInt32(0) != 0x46435344) return false;
        width = (int)_frameView.ReadUInt32(8);
        height = (int)_frameView.ReadUInt32(12);
        rgba = _frameView.ReadUInt32(24) == 1;
        long size = (long)width * height * 4;
        if (width <= 0 || height <= 0 || 32 + size > _frameView.Capacity) return false;
        if (pixels.Length != size) pixels = new byte[size];
        _frameView.ReadArray(32, pixels, 0, pixels.Length);
        // Written again meanwhile: try the next one.
        if (_frameView.ReadUInt32(4) != seq) return false;
        _lastSeq = seq;
        return true;
    }

    public void CloseFrame()
    {
        lock (_frameLock)
        {
            _frameView?.Dispose();
            _frameMap?.Dispose();
            _frameView = null;
            _frameMap = null;
            _lastSeq = 0;
        }
    }

    // ---- Win32 ----

    const int GWL_STYLE = -16, GWL_EXSTYLE = -20, GWLP_HWNDPARENT = -8;
    const uint GW_OWNER = 4;
    const long WS_POPUP = 0x80000000L,
        WS_CAPTION = 0x00C00000L, WS_THICKFRAME = 0x00040000L, WS_SYSMENU = 0x00080000L, WS_MINIMIZEBOX = 0x00020000L,
        WS_MAXIMIZEBOX = 0x00010000L;
    const long WS_EX_APPWINDOW = 0x00040000L, WS_EX_TOPMOST = 0x00000008L,
        WS_EX_WINDOWEDGE = 0x00000100L, WS_EX_CLIENTEDGE = 0x00000200L, WS_EX_DLGMODALFRAME = 0x00000001L;
    const uint SWP_NOSIZE = 0x0001, SWP_NOMOVE = 0x0002, SWP_NOZORDER = 0x0004, SWP_NOACTIVATE = 0x0010,
        SWP_FRAMECHANGED = 0x0020, SWP_SHOWWINDOW = 0x0040;
    static readonly nint HWND_TOP = 0;

    [StructLayout(LayoutKind.Sequential)]
    struct Rect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    struct Point { public int X, Y; }

    delegate bool EnumWindowsProc(nint hwnd, nint param);

    [DllImport("user32.dll")] static extern bool EnumWindows(EnumWindowsProc proc, nint param);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint hwnd, out uint processId);
    [DllImport("user32.dll")] static extern bool IsWindow(nint hwnd);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] static extern nint GetWindow(nint hwnd, uint cmd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassNameW(nint hwnd, char[] name, int max);
    [DllImport("user32.dll")] static extern bool GetWindowRect(nint hwnd, out Rect rect);
    [DllImport("user32.dll")] static extern bool GetClientRect(nint hwnd, out Rect rect);
    [DllImport("user32.dll")] static extern long GetWindowLongPtrW(nint hwnd, int index);
    [DllImport("user32.dll")] static extern long SetWindowLongPtrW(nint hwnd, int index, nint value);
    [DllImport("user32.dll")] static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] static extern bool ClientToScreen(nint hwnd, ref Point point);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(nint hwnd);
    [DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(int processId);
}
