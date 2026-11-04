using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using DSCollection.Core.Launch;
using DSCollection.Core.Model;

namespace DSCollection.Core.Graphics;

/// <summary>
/// Borderless for a game that has no such mode (none of the three do): once its window opens, the frame comes off and
/// the window covers the screen it is on, the way borderless-window tools do it. The game was set windowed at the
/// screen's size first (<see cref="GameGraphicsConfig"/>; DSR by hand in its own options), so nothing is stretched.
/// Not used while the game plays inside the launcher: <see cref="GameWindowHost"/> already takes the frame off there.
/// The games re-apply their own window style on some changes, so it is checked again a few times after the first.
/// </summary>
[SupportedOSPlatform("windows")]
public static class BorderlessWindow
{
    /// <summary>Waits up to <paramref name="timeout"/> for the game's main window, then makes it borderless. Returns a log line.</summary>
    public static async Task<string> ApplyWhenReadyAsync(Game game, DateTime startedAfter, TimeSpan timeout, CancellationToken ct = default)
    {
        // Process start times are local; the launcher hands over UtcNow.
        if (startedAfter.Kind == DateTimeKind.Utc) startedAfter = startedAfter.ToLocalTime();
        using var process = await GameProcesses.WaitForNewAsync(game, startedAfter, timeout, ct: ct).ConfigureAwait(false);
        if (process == null) return "borderless: the game did not start";
        var deadline = DateTime.UtcNow + timeout;
        nint window = 0;
        while (window == 0 && DateTime.UtcNow < deadline && !process.HasExited)
        {
            window = GameWindowHost.FindMainWindow(process.Id);
            if (window == 0) await Task.Delay(250, ct).ConfigureAwait(false);
        }
        if (window == 0) return "borderless: no game window";
        // The games set their style again while they bring the swap chain up: apply, then make sure for a while.
        for (int i = 0; i < 12 && !process.HasExited && IsWindow(window); i++)
        {
            Apply(window);
            await Task.Delay(i < 4 ? 500 : 2000, ct).ConfigureAwait(false);
        }
        return "borderless: window fitted to its screen";
    }

    /// <summary>Takes the frame off <paramref name="window"/> and fits it to its monitor. Does nothing when it already is.</summary>
    public static void Apply(nint window)
    {
        long style = GetWindowLongPtrW(window, GWL_STYLE);
        long ex = GetWindowLongPtrW(window, GWL_EXSTYLE);
        long newStyle = (style & ~(WS_CAPTION | WS_THICKFRAME | WS_SYSMENU | WS_MINIMIZEBOX | WS_MAXIMIZEBOX)) | WS_POPUP;
        long newEx = ex & ~(WS_EX_WINDOWEDGE | WS_EX_CLIENTEDGE | WS_EX_DLGMODALFRAME);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfoW(MonitorFromWindow(window, MONITOR_DEFAULTTONEAREST), ref info)) return;
        var m = info.Monitor;
        GetWindowRect(window, out var r);
        if (newStyle == style && newEx == ex && r.Left == m.Left && r.Top == m.Top && r.Right == m.Right && r.Bottom == m.Bottom) return;
        SetWindowLongPtrW(window, GWL_STYLE, (nint)newStyle);
        SetWindowLongPtrW(window, GWL_EXSTYLE, (nint)newEx);
        SetWindowPos(window, 0, m.Left, m.Top, m.Right - m.Left, m.Bottom - m.Top, SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
    }

    const int GWL_STYLE = -16, GWL_EXSTYLE = -20;
    const long WS_POPUP = 0x80000000L, WS_CAPTION = 0x00C00000L, WS_THICKFRAME = 0x00040000L, WS_SYSMENU = 0x00080000L,
        WS_MINIMIZEBOX = 0x00020000L, WS_MAXIMIZEBOX = 0x00010000L;
    const long WS_EX_WINDOWEDGE = 0x00000100L, WS_EX_CLIENTEDGE = 0x00000200L, WS_EX_DLGMODALFRAME = 0x00000001L;
    const uint SWP_NOZORDER = 0x0004, SWP_NOACTIVATE = 0x0010, SWP_FRAMECHANGED = 0x0020;
    const uint MONITOR_DEFAULTTONEAREST = 2;

    [StructLayout(LayoutKind.Sequential)]
    struct Rect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    struct MonitorInfo { public int Size; public Rect Monitor, Work; public uint Flags; }

    [DllImport("user32.dll")] static extern bool IsWindow(nint hwnd);
    [DllImport("user32.dll")] static extern bool GetWindowRect(nint hwnd, out Rect rect);
    [DllImport("user32.dll")] static extern long GetWindowLongPtrW(nint hwnd, int index);
    [DllImport("user32.dll")] static extern long SetWindowLongPtrW(nint hwnd, int index, nint value);
    [DllImport("user32.dll")] static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] static extern nint MonitorFromWindow(nint hwnd, uint flags);
    [DllImport("user32.dll")] static extern bool GetMonitorInfoW(nint monitor, ref MonitorInfo info);
}
