using System.Globalization;
using System.Text;

namespace DSCollection.Core.Overlay;

public enum MinimapShape { Square, Circle }

public enum MinimapSize { Small, Medium, Large, XLarge }

public enum MinimapCorner { TopRight, TopLeft, BottomRight, BottomLeft }

/// <summary>
/// The [minimap] section of dscboot.ini: the in-game minimap's look in all three games (Settings, Minimap). The DLL
/// reads it in native/AutoBoot/src/minimap_data.h (ParseStyle) and clamps every value the same way
/// <see cref="Normalized"/> does. The defaults are the look the minimap had before these settings existed.
/// </summary>
public sealed record MinimapSettings
{
    /// <summary>The launcher's gold, the frame's default.</summary>
    public const string Gold = "c9a55c";
    /// <summary>The ember-gold "you are here" arrow.</summary>
    public const string ArrowGold = "e8be6e";
    public const string Background = "0c0a08";
    public const int MinOpacity = 20, MaxOpacity = 100;
    public const double MinZoom = 0.5, MaxZoom = 3.0;
    public const int DefaultMargin = 24;

    /// <summary>On by default; F3 in the game hides and shows it.</summary>
    public bool Enabled { get; init; } = true;
    public MinimapShape Shape { get; init; } = MinimapShape.Square;
    public MinimapSize Size { get; init; } = MinimapSize.Medium;
    /// <summary>Map and background, 20 to 100; the frame and arrow never go below 60.</summary>
    public int Opacity { get; init; } = 100;
    /// <summary>RRGGBB, no #.</summary>
    public string FrameColor { get; init; } = Gold;
    public string ArrowColor { get; init; } = ArrowGold;
    public string BackgroundColor { get; init; } = Background;
    public MinimapCorner Corner { get; init; } = MinimapCorner.TopRight;
    /// <summary>From the screen's edges, in pixels at 1080p (scaled with the game's window).</summary>
    public int Margin { get; init; } = DefaultMargin;
    /// <summary>Screen pixels per map pixel, 0.5 (more of the area) to 3 (closer).</summary>
    public double Zoom { get; init; } = 1.0;
    /// <summary>Turn the map so the way the player moves is always up; off = north up.</summary>
    public bool RotateWithPlayer { get; init; }
    /// <summary>The block's id under the map.</summary>
    public bool ShowLabel { get; init; } = true;
    public bool ShowFrame { get; init; } = true;
    /// <summary>A small N on the rim, where north is.</summary>
    public bool ShowCompass { get; init; }
    /// <summary>Move the corner clear of the game's own HUD (bars, quick slots, souls); top right needs none.</summary>
    public bool ClearGameHud { get; init; } = true;

    /// <summary>Side of the map in pixels at 1080p, as the DLL draws each size.</summary>
    public static int Pixels(MinimapSize size) => size switch
    {
        MinimapSize.Small => 180,
        MinimapSize.Large => 320,
        MinimapSize.XLarge => 420,
        _ => 240,
    };

    /// <summary>"#C9A55C", "c9a55c" or " c9a55c " -> "c9a55c"; null for anything else.</summary>
    public static string? NormalizeColor(string? text)
    {
        string t = (text ?? "").Trim().TrimStart('#').ToLowerInvariant();
        return t.Length == 6 && t.All(Uri.IsHexDigit) ? t : null;
    }

    /// <summary>Every value in range: bad colours back to their defaults, numbers clamped.</summary>
    public MinimapSettings Normalized() => this with
    {
        Opacity = Math.Clamp(Opacity, MinOpacity, MaxOpacity),
        FrameColor = NormalizeColor(FrameColor) ?? Gold,
        ArrowColor = NormalizeColor(ArrowColor) ?? ArrowGold,
        BackgroundColor = NormalizeColor(BackgroundColor) ?? Background,
        Margin = Math.Clamp(Margin, 0, 200),
        Zoom = double.IsFinite(Zoom) && Zoom > 0 ? Math.Round(Math.Clamp(Zoom, MinZoom, MaxZoom), 2) : 1.0,
        Shape = Enum.IsDefined(Shape) ? Shape : MinimapShape.Square,
        Size = Enum.IsDefined(Size) ? Size : MinimapSize.Medium,
        Corner = Enum.IsDefined(Corner) ? Corner : MinimapCorner.TopRight,
    };

    public string ToIniSection()
    {
        var s = Normalized();
        var sb = new StringBuilder("[minimap]\r\n");
        Line(sb, "enabled", s.Enabled ? "1" : "0");
        Line(sb, "shape", s.Shape == MinimapShape.Circle ? "circle" : "square");
        Line(sb, "size", s.Size.ToString().ToLowerInvariant());
        Line(sb, "opacity", s.Opacity.ToString(CultureInfo.InvariantCulture));
        Line(sb, "frame_color", s.FrameColor);
        Line(sb, "arrow_color", s.ArrowColor);
        Line(sb, "background_color", s.BackgroundColor);
        Line(sb, "corner", CornerKey(s.Corner));
        Line(sb, "margin_px", s.Margin.ToString(CultureInfo.InvariantCulture));
        Line(sb, "zoom", s.Zoom.ToString("0.##", CultureInfo.InvariantCulture));
        Line(sb, "rotate", s.RotateWithPlayer ? "player" : "north_up");
        Line(sb, "show_label", s.ShowLabel ? "1" : "0");
        Line(sb, "show_frame", s.ShowFrame ? "1" : "0");
        Line(sb, "show_compass_n", s.ShowCompass ? "1" : "0");
        Line(sb, "clear_game_hud", s.ClearGameHud ? "1" : "0");
        return sb.ToString();
    }

    /// <summary>
    /// The settings in an ini's [minimap] section, read as the DLL reads them: missing or bad keys keep their defaults.
    /// </summary>
    public static MinimapSettings FromIni(string ini)
    {
        var keys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        bool inside = false;
        foreach (string raw in ini.Replace("\r\n", "\n").Split('\n'))
        {
            string line = raw.Trim();
            if (line.StartsWith('[')) { if (inside) break; inside = line.Equals("[minimap]", StringComparison.OrdinalIgnoreCase); continue; }
            int eq = line.IndexOf('=');
            if (!inside || eq <= 0 || line.StartsWith(';')) continue;
            keys.TryAdd(line[..eq].Trim(), line[(eq + 1)..].Trim().ToLowerInvariant());
        }
        var d = new MinimapSettings();
        string? Get(string key) => keys.TryGetValue(key, out var v) && v.Length > 0 ? v : null;
        bool Flag(string key, bool fallback) => Get(key) switch
        {
            "1" or "true" or "yes" or "on" => true,
            "0" or "false" or "no" or "off" => false,
            _ => fallback,
        };
        double? Number(string key) => double.TryParse(Get(key), NumberStyles.Float, CultureInfo.InvariantCulture, out double n) && double.IsFinite(n) ? n : null;
        return new MinimapSettings
        {
            Enabled = Flag("enabled", d.Enabled),
            Shape = Get("shape") == "circle" ? MinimapShape.Circle : MinimapShape.Square,
            Size = Get("size") switch
            {
                "small" => MinimapSize.Small,
                "large" => MinimapSize.Large,
                "xlarge" => MinimapSize.XLarge,
                _ => MinimapSize.Medium,
            },
            Opacity = Number("opacity") is { } o ? (int)Math.Clamp(o, MinOpacity, MaxOpacity) : d.Opacity,
            FrameColor = NormalizeColor(Get("frame_color")) ?? d.FrameColor,
            ArrowColor = NormalizeColor(Get("arrow_color")) ?? d.ArrowColor,
            BackgroundColor = NormalizeColor(Get("background_color")) ?? d.BackgroundColor,
            Corner = Get("corner") switch
            {
                "top_left" => MinimapCorner.TopLeft,
                "bottom_right" => MinimapCorner.BottomRight,
                "bottom_left" => MinimapCorner.BottomLeft,
                _ => MinimapCorner.TopRight,
            },
            Margin = Number("margin_px") is { } m ? (int)Math.Clamp(m, 0, 200) : d.Margin,
            Zoom = Number("zoom") is { } z && z > 0 ? Math.Clamp(z, MinZoom, MaxZoom) : d.Zoom,
            RotateWithPlayer = Get("rotate") == "player",
            ShowLabel = Flag("show_label", d.ShowLabel),
            ShowFrame = Flag("show_frame", d.ShowFrame),
            ShowCompass = Flag("show_compass_n", d.ShowCompass),
            ClearGameHud = Flag("clear_game_hud", d.ClearGameHud),
        };
    }

    static string CornerKey(MinimapCorner corner) => corner switch
    {
        MinimapCorner.TopLeft => "top_left",
        MinimapCorner.BottomRight => "bottom_right",
        MinimapCorner.BottomLeft => "bottom_left",
        _ => "top_right",
    };

    private static void Line(StringBuilder sb, string key, string value) => sb.Append(key).Append(" = ").Append(value).Append("\r\n");
}
