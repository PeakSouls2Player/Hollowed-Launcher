using System.Globalization;
using System.Text;

namespace DSCollection.Core.Launch;

/// <summary>How much the in-game performance HUD shows.</summary>
public enum PerfHudDetail
{
    /// <summary>The frame rate alone, in a small pill.</summary>
    Fps,
    /// <summary>Frame rate, 1% low, frame time and a frame time graph.</summary>
    Standard,
    /// <summary>Standard plus the game's CPU use, memory and video memory.</summary>
    Full,
}

/// <summary>
/// The in-game performance HUD, written to dscboot.ini as its [perf] section (native/AutoBoot/src/perfhud.h): drawn by
/// dscboot.dll in the minimap's corner, against the screen edge with the minimap below it; F4 hides and shows it while
/// playing. Off unless turned on in Settings, Performance (Michael 2026-11-04).
/// </summary>
public sealed record PerfHudSettings
{
    public bool Enabled { get; init; }

    public PerfHudDetail Detail { get; init; } = PerfHudDetail.Standard;

    /// <summary>The frame rate the game runs at (its cap): numbers at it read plain, drops shade amber and ember.</summary>
    public int Target { get; init; } = FpsSettings.Native;

    public string ToIniSection()
    {
        var sb = new StringBuilder("[perf]\r\n");
        sb.Append("enabled = ").Append(Enabled ? "1" : "0").Append("\r\n");
        sb.Append("detail = ").Append(DetailName(Detail)).Append("\r\n");
        sb.Append("target = ").Append(Math.Clamp(Target, 20, 1000).ToString(CultureInfo.InvariantCulture)).Append("\r\n");
        return sb.ToString();
    }

    public static string DetailName(PerfHudDetail detail) => detail switch
    {
        PerfHudDetail.Fps => "fps",
        PerfHudDetail.Full => "full",
        _ => "standard",
    };

    /// <summary>The name as <c>dsc boot --perf</c> takes it (fps, standard, full).</summary>
    public static PerfHudDetail ParseDetail(string name) => name.ToLowerInvariant() switch
    {
        "fps" => PerfHudDetail.Fps,
        "standard" => PerfHudDetail.Standard,
        "full" => PerfHudDetail.Full,
        _ => throw new ArgumentException($"--perf is fps, standard or full, not '{name}'"),
    };
}
