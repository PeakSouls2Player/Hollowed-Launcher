using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using DSCollection.Core.Common;
using DSCollection.Core.Model;

namespace DSCollection.Core.Graphics;

/// <summary>How a game's window shows. Borderless is a window the size of the screen with no frame.</summary>
public enum WindowMode { Windowed, Borderless, Fullscreen }

/// <summary>A screen size in pixels.</summary>
public readonly record struct Resolution(int Width, int Height)
{
    public override string ToString() => $"{Width}x{Height}";

    public static bool TryParse(string? text, out Resolution value)
    {
        value = default;
        if (text == null) return false;
        var parts = text.Split('x', 'X', '×');
        if (parts.Length != 2
            || !int.TryParse(parts[0].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int w)
            || !int.TryParse(parts[1].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int h)
            || w < 640 || h < 360 || w > 15360 || h > 8640) return false;
        value = new Resolution(w, h);
        return true;
    }

    /// <summary>The sizes the launcher offers, smallest first (the screen's own size is added by the UI).</summary>
    public static readonly IReadOnlyList<Resolution> Common =
    [
        new(1280, 720), new(1600, 900), new(1920, 1080), new(2560, 1080), new(2560, 1440), new(3440, 1440), new(3840, 2160),
    ];
}

/// <summary>
/// One game's graphics preset. Every field null = "the game's own setting": the launcher writes nothing for it.
/// </summary>
public sealed record GamePreset
{
    public WindowMode? Window { get; init; }
    /// <summary>Render size for windowed and fullscreen. Borderless always uses the screen's size.</summary>
    public Resolution? Size { get; init; }
    /// <summary>This game's frame rate cap (FpsSettings.Choices); null follows the launcher-wide cap.</summary>
    public int? FrameRateCap { get; init; }

    [JsonIgnore]
    public bool KeepsGameSettings => Window == null && Size == null;
}

/// <summary>
/// Per-game graphics presets, in graphics.json beside launcher.json. Written into each game's own config file right
/// before a Collection launch (<see cref="GameGraphicsConfig"/>), with a backup of the file as it was.
/// </summary>
public sealed class GraphicsPresets
{
    public Dictionary<Game, GamePreset> Games { get; set; } = new();

    public static string DefaultPath => AppDataPaths.Combine("graphics.json");

    static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(), new ResolutionConverter() },
    };

    public GamePreset For(Game game) => Games.TryGetValue(game, out var p) ? p : new GamePreset();

    public void Set(Game game, GamePreset preset)
    {
        if (preset == new GamePreset()) Games.Remove(game);
        else Games[game] = preset;
    }

    /// <summary>The cap a boot of <paramref name="game"/> uses: its own, or the launcher-wide one.</summary>
    public int CapFor(Game game, int launcherCap) => For(game).FrameRateCap ?? launcherCap;

    public static GraphicsPresets Load(string? path = null)
    {
        path ??= DefaultPath;
        try
        {
            if (File.Exists(path))
                return JsonSerializer.Deserialize<GraphicsPresets>(File.ReadAllText(path), Json) ?? new GraphicsPresets();
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException) { }
        return new GraphicsPresets();
    }

    public void Save(string? path = null)
    {
        path ??= DefaultPath;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, Json));
        File.Move(tmp, path, overwrite: true);
    }

    sealed class ResolutionConverter : JsonConverter<Resolution>
    {
        public override Resolution Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            Resolution.TryParse(reader.GetString(), out var r) ? r : throw new JsonException("resolution like 1920x1080");

        public override void Write(Utf8JsonWriter writer, Resolution value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value.ToString());
    }
}
