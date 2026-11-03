using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using DSCollection.Core.Model;

namespace DSCollection.Core.Launch;

/// <summary>
/// The frame rate cap for a Collection boot, written to dscboot.ini as its [fps] section. 60 is the games as shipped
/// (dscboot changes nothing). Above it, dscboot.dll unlocks the game:
/// DSR and DS2 SotFS through zofrea1's MIT unlocks (native/AutoBoot/vendor/fps), which also keep movement, ladders,
/// jumps, durability, cloth and timers in step with 60 FPS; DS3 through its own debug frame rate field, with the
/// sprint slowdown fix. Research and sources: docs/research/fps-unlock.md.
/// </summary>
public sealed record FpsSettings
{
    /// <summary>The caps the launcher offers. 240 is the top: the DSR/DS2 fixes are tested to about there.</summary>
    public static readonly IReadOnlyList<int> Choices = [60, 120, 144, 165, 240];

    public const int Native = 60;

    /// <summary>Frames per second; <see cref="Native"/> leaves the game as shipped.</summary>
    public int Cap { get; init; } = Native;

    /// <summary>The unlock DLL for DSR / DS2 as staged next to dscboot.dll (set by <see cref="GameBooter"/>).</summary>
    public string? Dll { get; init; }

    public bool Unlocked => Cap > Native;

    /// <summary>A cap the launcher offers: unknown values fall back to the nearest choice at or below.</summary>
    public static int Normalize(int cap) => Choices.LastOrDefault(c => c <= cap, Native);

    /// <summary>The vendored unlock shipped next to dscboot.dll for a game, or null where dscboot does it itself (DS3).</summary>
    public static string? VendoredDll(Game game) => game switch
    {
        Game.Dsr => "dsc-fps-dsr.dll",
        // DS2 stays at 60 for now: with the unlock loaded, DS2 crashed with a stack overflow in the NVIDIA driver
        // as the world loaded (2026-11-03, 0xc00000fd in nvwgf2umx.dll), right after the overlay made its probe
        // swap chain. The DLL now ships with DxgiHooks = false (no swap chain or factory hooks); set DSC_FPS_DS2=1
        // to load it for a `dsc boot ds2 --fps 120` retest. Put "dsc-fps-ds2.dll" back once that passes.
        Game.Ds2 => Environment.GetEnvironmentVariable("DSC_FPS_DS2") == "1" ? "dsc-fps-ds2.dll" : null,
        _ => null,
    };

    /// <summary>The INI the vendored unlock reads next to its DLL; the shipped copy is its template.</summary>
    public static string? VendoredIni(Game game) => game switch
    {
        Game.Dsr => "DSR-FPS-Unlock.ini",
        Game.Ds2 => "DS2-FPS-Unlock.ini",
        _ => null,
    };

    /// <summary>
    /// The vendored unlock's INI for this cap: the shipped template (every fix on, as its author ships it) with only
    /// the cap lines set. DS2 also keeps its fullscreen picture as the game draws it (FixAspect off).
    /// </summary>
    public static string VendoredIniText(Game game, string template, int cap)
    {
        string c = cap.ToString(CultureInfo.InvariantCulture);
        string Set(string text, string key, string value) =>
            Regex.Replace(text, $@"^{key}\s*=[^\r\n]*(?=\r?$)", $"{key} = {value}", RegexOptions.Multiline);
        var text = Set(template, "FPSUnlock", "true");
        return game switch
        {
            Game.Dsr => Set(text, "MaxFPS", c),
            Game.Ds2 => Set(Set(Set(Set(Set(text, "FPSLimit", c), "PhysicsFPS", c), "FPSLimitPoint", "early"), "VSync", "false"), "FixAspect", "false"),
            _ => text,
        };
    }

    public string ToIniSection()
    {
        var sb = new StringBuilder("[fps]\r\n");
        sb.Append("enabled = ").Append(Unlocked ? "1" : "0").Append("\r\n");
        sb.Append("cap = ").Append(Cap.ToString(CultureInfo.InvariantCulture)).Append("\r\n");
        if (Dll is { } dll)
        {
            if (dll.IndexOfAny(['\r', '\n', '\\', '/']) >= 0) throw new ArgumentException("Dll must be a bare file name.");
            sb.Append("dll = ").Append(dll).Append("\r\n");
        }
        return sb.ToString();
    }
}
