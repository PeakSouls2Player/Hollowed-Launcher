using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using DSCollection.Core.Model;

namespace DSCollection.Core.Launch;

/// <summary>One step of a fallback key script: wait, or tap a key.</summary>
public abstract record KeyStep
{
    public sealed record Wait(int Milliseconds) : KeyStep;
    public sealed record Tap(string Key, ushort VirtualKey) : KeyStep;
}

/// <summary>
/// The fallback when dscboot.dll cannot drive the boot (it failed to load, or does not know
/// the game's version): timed key presses sent from the launcher, keys.ps1 style. It is blind,
/// so the scripts are short, and a key is only sent while the game's window has focus.
///
/// Script format, one step per line, '#' starts a comment:
///   wait 9000
///   key RETURN
/// </summary>
public static class KeyScript
{
    /// <summary>
    /// Starting scripts, unverified (docs/research/autoboot.md): wait out the logos, confirm the
    /// title, confirm Continue. Tune them from a real boot.
    /// </summary>
    public static string DefaultFor(Game game) => game switch
    {
        Game.Dsr => "wait 12000\nkey E\nwait 2500\nkey E\n",
        Game.Ds2 => "wait 14000\nkey RETURN\nwait 2500\nkey RETURN\nwait 2000\nkey RETURN\n",
        Game.Ds3 => "wait 10000\nkey E\nwait 3000\nkey E\n",
        _ => throw new ArgumentOutOfRangeException(nameof(game), game, null),
    };

    public static IReadOnlyList<KeyStep> Parse(string script)
    {
        var steps = new List<KeyStep>();
        var lineNo = 0;
        foreach (var raw in script.Split('\n'))
        {
            lineNo++;
            var line = raw.Split('#')[0].Trim();
            if (line.Length == 0) continue;
            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 2) throw new FormatException($"Line {lineNo}: expected 'wait <ms>' or 'key <name>'.");
            switch (parts[0].ToLowerInvariant())
            {
                case "wait" when int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var ms):
                    steps.Add(new KeyStep.Wait(ms));
                    break;
                case "key":
                    var vk = VirtualKey(parts[1]) ?? throw new FormatException($"Line {lineNo}: unknown key '{parts[1]}'.");
                    steps.Add(new KeyStep.Tap(parts[1].ToUpperInvariant(), vk));
                    break;
                default:
                    throw new FormatException($"Line {lineNo}: expected 'wait <ms>' or 'key <name>'.");
            }
        }
        return steps;
    }

    /// <summary>Same key names as dscboot.ini: a letter or digit, RETURN/ENTER, SPACE, ESCAPE, TAB, arrows.</summary>
    public static ushort? VirtualKey(string name)
    {
        if (name.Length == 1 && char.IsAsciiLetterOrDigit(name[0])) return char.ToUpperInvariant(name[0]);
        return name.ToUpperInvariant() switch
        {
            "RETURN" or "ENTER" => 0x0D,
            "SPACE" => 0x20,
            "ESCAPE" => 0x1B,
            "TAB" => 0x09,
            "LEFT" => 0x25,
            "UP" => 0x26,
            "RIGHT" => 0x27,
            "DOWN" => 0x28,
            _ => null,
        };
    }

    /// <summary>
    /// Plays the script against the game. A key whose moment comes while another window has
    /// focus waits for the game to get focus back (up to 30 s), then the script gives up.
    /// Returns false when it gave up or the game exited.
    /// </summary>
    [SupportedOSPlatform("windows")]
    public static async Task<bool> RunAsync(Process game, IReadOnlyList<KeyStep> steps, CancellationToken ct = default)
    {
        foreach (var step in steps)
        {
            if (game.HasExited) return false;
            switch (step)
            {
                case KeyStep.Wait w:
                    await Task.Delay(w.Milliseconds, ct).ConfigureAwait(false);
                    break;
                case KeyStep.Tap t:
                    var waited = 0;
                    while (!GameHasFocus(game))
                    {
                        if (game.HasExited || waited >= 30_000) return false;
                        await Task.Delay(250, ct).ConfigureAwait(false);
                        waited += 250;
                    }
                    await TapAsync(t.VirtualKey, ct).ConfigureAwait(false);
                    break;
            }
        }
        return true;
    }

    [SupportedOSPlatform("windows")]
    private static bool GameHasFocus(Process game)
    {
        var hwnd = GetForegroundWindow();
        if (hwnd == 0) return false;
        GetWindowThreadProcessId(hwnd, out var pid);
        return pid == (uint)game.Id;
    }

    [SupportedOSPlatform("windows")]
    private static async Task TapAsync(ushort vk, CancellationToken ct)
    {
        // Virtual key plus scan code: Michael's keys.ps1 found that DS3 ignores scan-code-only input.
        var scan = (ushort)MapVirtualKeyW(vk, 0 /* MAPVK_VK_TO_VSC */);
        var extended = vk is >= 0x25 and <= 0x28 ? 0x0001u /* EXTENDEDKEY */ : 0;
        Send(vk, scan, extended);
        await Task.Delay(90, ct).ConfigureAwait(false);
        Send(vk, scan, extended | 0x0002 /* KEYUP */);
    }

    [SupportedOSPlatform("windows")]
    private static void Send(ushort vk, ushort scan, uint flags)
    {
        var input = new INPUT { type = 1 /* KEYBOARD */, ki = new KEYBDINPUT { wVk = vk, wScan = scan, dwFlags = flags } };
        SendInput(1, [input], Marshal.SizeOf<INPUT>());
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public nint dwExtraInfo;
    }

    // INPUT is a union sized for MOUSEINPUT (32 bytes on x64); pad KEYBDINPUT to match.
    [StructLayout(LayoutKind.Explicit, Size = 40)]
    private struct INPUT
    {
        [FieldOffset(0)] public uint type;
        [FieldOffset(8)] public KEYBDINPUT ki;
    }

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);

    [DllImport("user32.dll")]
    private static extern uint MapVirtualKeyW(uint code, uint mapType);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, [In] INPUT[] inputs, int size);
}
