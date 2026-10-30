
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace DSCollection.Core.Launch;

/// <summary>
/// "Play inside the launcher": the launcher adopts a game's main window as a child of its own window (SetParent),
/// so the game never shows as a window of its own (no taskbar button, no alt-tab entry, no fullscreen-over-fullscreen
/// fights) and the launcher decides when it is seen. While parked the child sits outside the launcher's client area;
/// shown, it is fitted into it. dscboot.dll ([embed] enabled = 1) keeps the game believing it is the foreground app
/// while it has the keyboard (embed.cpp). The game must be windowed or borderless: exclusive fullscreen cannot be a
/// child window. Research and trade-offs: docs/research/play-inside-launcher.md.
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
    /// Adopts <paramref name="game"/>: frame and layering off, a child of the launcher's window, parked out of sight.
    /// The launcher's window clips its children so its own rendering never paints over the game.
    /// </summary>
    public bool Adopt(nint game)
    {
        if (game == 0 || !IsWindow(game)) return false;
        if (game == _game) return true;
        _savedStyle = GetWindowLongPtrW(game, GWL_STYLE);
        _savedExStyle = GetWindowLongPtrW(game, GWL_EXSTYLE);
        // A child needs WS_CHILD before SetParent, and no popup or frame bits.
        long style = (_savedStyle & ~(WS_POPUP | WS_CAPTION | WS_THICKFRAME | WS_SYSMENU | WS_MINIMIZEBOX | WS_MAXIMIZEBOX)) | WS_CHILD | WS_VISIBLE;
        // Layering (DS2's hidden boot is a fully transparent layered window) does not carry over to a child.
        long exStyle = _savedExStyle & ~(WS_EX_LAYERED | WS_EX_APPWINDOW | WS_EX_TOPMOST | WS_EX_WINDOWEDGE | WS_EX_CLIENTEDGE | WS_EX_DLGMODALFRAME);
        SetWindowLongPtrW(game, GWL_STYLE, (nint)style);
        SetWindowLongPtrW(game, GWL_EXSTYLE, (nint)exStyle);
        if (SetParent(game, _host) == 0)
        {
            SetWindowLongPtrW(game, GWL_STYLE, (nint)_savedStyle);
            SetWindowLongPtrW(game, GWL_EXSTYLE, (nint)_savedExStyle);
            return false;
        }
        SetWindowLongPtrW(_host, GWL_STYLE, (nint)(GetWindowLongPtrW(_host, GWL_STYLE) | WS_CLIPCHILDREN));
        _game = game;
        _shown = false;
        Park();
        return true;
    }

    /// <summary>Out of sight: beyond the launcher's client area, the size unchanged (the game keeps rendering).</summary>
    public void Park()
    {
        if (Game == 0) return;
        GetClientRect(_game, out var c);
        SetWindowPos(_game, 0, -c.Right - 64, -c.Bottom - 64, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
        _shown = false;
    }

    /// <summary>
    /// Fills the launcher's client area with the game, keeping the game's aspect ratio (the launcher paints the bars).
    /// The game's swap chain scales to the new client size. Then gives it the keyboard.
    /// </summary>
    public void Show()
    {
        if (Game == 0) return;
        var (x, y, w, h) = FitRect();
        SetWindowPos(_game, HWND_TOP, x, y, w, h, SWP_SHOWWINDOW | SWP_FRAMECHANGED);
        _shown = true;
        Focus();
    }

    /// <summary>Where the game goes in the launcher's client area: fitted and centred.</summary>
    public (int X, int Y, int Width, int Height) FitRect()
    {
        GetClientRect(_host, out var host);
        GetClientRect(_game, out var game);
        int hw = host.Right, hh = host.Bottom;
        if (game.Right <= 0 || game.Bottom <= 0) return (0, 0, hw, hh);
        double scale = Math.Min((double)hw / game.Right, (double)hh / game.Bottom);
        int w = (int)Math.Round(game.Right * scale), h = (int)Math.Round(game.Bottom * scale);
        // Within two pixels of the host: fill it (rounding, Godot's one-pixel-larger fullscreen window).
        if (Math.Abs(w - hw) <= 2) w = hw;
        if (Math.Abs(h - hh) <= 2) h = hh;
        return ((hw - w) / 2, (hh - h) / 2, w, h);
    }

    /// <summary>
    /// Keyboard focus to the game window. A cross-process child shares the launcher's input state, so SetFocus works
    /// from here once the threads' input is attached; the game is also told it is active, as it would be on alt-tab.
    /// </summary>
    public void Focus()
    {
        if (Game == 0) return;
        uint me = GetCurrentThreadId();
        uint game = GetWindowThreadProcessId(_game, out _);
        bool attached = game != 0 && game != me && AttachThreadInput(me, game, true);
        SetFocus(_game);
        if (attached) AttachThreadInput(me, game, false);
        PostMessageW(_game, WM_ACTIVATEAPP, 1, 0);
        PostMessageW(_game, WM_ACTIVATE, WA_ACTIVE, 0);
    }

    /// <summary>Keyboard focus back to the launcher's own window (its pages are up over the game).</summary>
    public void FocusLauncher()
    {
        uint me = GetCurrentThreadId();
        uint game = Game != 0 ? GetWindowThreadProcessId(_game, out _) : 0;
        bool attached = game != 0 && game != me && AttachThreadInput(me, game, true);
        SetFocus(_host);
        if (attached) AttachThreadInput(me, game, false);
    }

    /// <summary>Lets the game go: back to a top-level window with its own styles (when it still exists).</summary>
    public void Release()
    {
        if (Game != 0)
        {
            SetParent(_game, 0);
            SetWindowLongPtrW(_game, GWL_STYLE, (nint)_savedStyle);
            SetWindowLongPtrW(_game, GWL_EXSTYLE, (nint)(_savedExStyle & ~WS_EX_LAYERED));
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
    /// The newest live picture from the game, as BGRA rows, when there is one newer than the last read. The DLL writes
    /// it about 15 times a second while the launcher's pages are up over the game.
    /// </summary>
    public bool TryReadFrame(ref byte[] pixels, out int width, out int height)
    {
        width = height = 0;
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
        _frameView?.Dispose();
        _frameMap?.Dispose();
        _frameView = null;
        _frameMap = null;
        _lastSeq = 0;
    }

    // ---- Win32 ----

    const int GWL_STYLE = -16, GWL_EXSTYLE = -20;
    const uint GW_OWNER = 4;
    const long WS_POPUP = 0x80000000L, WS_CHILD = 0x40000000L, WS_VISIBLE = 0x10000000L, WS_CLIPCHILDREN = 0x02000000L,
        WS_CAPTION = 0x00C00000L, WS_THICKFRAME = 0x00040000L, WS_SYSMENU = 0x00080000L, WS_MINIMIZEBOX = 0x00020000L,
        WS_MAXIMIZEBOX = 0x00010000L;
    const long WS_EX_LAYERED = 0x00080000L, WS_EX_APPWINDOW = 0x00040000L, WS_EX_TOPMOST = 0x00000008L,
        WS_EX_WINDOWEDGE = 0x00000100L, WS_EX_CLIENTEDGE = 0x00000200L, WS_EX_DLGMODALFRAME = 0x00000001L;
    const uint SWP_NOSIZE = 0x0001, SWP_NOMOVE = 0x0002, SWP_NOZORDER = 0x0004, SWP_NOACTIVATE = 0x0010,
        SWP_FRAMECHANGED = 0x0020, SWP_SHOWWINDOW = 0x0040;
    const uint WM_ACTIVATE = 0x0006, WM_ACTIVATEAPP = 0x001C;
    const nint WA_ACTIVE = 1;
    static readonly nint HWND_TOP = 0;

    [StructLayout(LayoutKind.Sequential)]
    struct Rect { public int Left, Top, Right, Bottom; }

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
    [DllImport("user32.dll", SetLastError = true)] static extern nint SetParent(nint child, nint parent);
    [DllImport("user32.dll")] static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] static extern nint SetFocus(nint hwnd);
    [DllImport("user32.dll")] static extern bool AttachThreadInput(uint attach, uint to, bool on);
    [DllImport("user32.dll")] static extern bool PostMessageW(nint hwnd, uint msg, nint wParam, nint lParam);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
}
