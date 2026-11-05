using System.Text;

namespace DSCollection.Core.Photos;

/// <summary>
/// The [photo] section of dscboot.ini: photo mode in the game (native/AutoBoot/src/photo.h). F9 in the world, or
/// "Photo mode" in the launcher over the game; shots go to <see cref="Directory"/>\&lt;game&gt;\ as PNG.
/// </summary>
public sealed record PhotoSettings
{
    public bool Enabled { get; init; } = true;

    /// <summary>F1 to F24, or a key name keyboard mode understands.</summary>
    public string Hotkey { get; init; } = "F9";

    /// <summary>The gallery folder (<see cref="PhotoGallery.DefaultRoot"/>); null = the DLL's own default, %LOCALAPPDATA%\DSCollection\photos.</summary>
    public string? Directory { get; init; }

    public string ToIniSection()
    {
        var sb = new StringBuilder("[photo]\r\n");
        Line(sb, "enabled", Enabled ? "1" : "0");
        Line(sb, "hotkey", Hotkey);
        if (!string.IsNullOrWhiteSpace(Directory)) Line(sb, "dir", Directory);
        return sb.ToString();
    }

    private static void Line(StringBuilder sb, string key, string value)
    {
        if (value.IndexOfAny(['\r', '\n']) >= 0)
            throw new ArgumentException($"Value for {key} cannot contain line breaks.");
        sb.Append(key).Append(" = ").Append(value).Append("\r\n");
    }
}
