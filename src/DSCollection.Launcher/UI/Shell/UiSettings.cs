using System.Text.Json;
using DSCollection.Launcher.Model;
using Godot;

namespace DSCollection.Launcher.UI.Shell;

/// <summary>
/// The shell's own preferences (look, sound, intro), in %LocalAppData%\DSCollection\ui.json beside launcher.json.
/// Kept apart from <see cref="LauncherSettings"/> so the look can change without touching game settings.
/// </summary>
public sealed class UiSettings
{
    public bool Fullscreen { get; set; }
    public bool SkipIntro { get; set; }
    /// <summary>Plain crossfades instead of dissolves, slides and drifting fog.</summary>
    public bool ReduceMotion { get; set; }
    /// <summary>Skip logos and the title screen when a game starts (the boot DLL). Off = start the game normally.</summary>
    public bool AutoBoot { get; set; } = true;
    /// <summary>
    /// The in-game overlay: F1 brings the launcher up over the game. Off until it is tested on the real games;
    /// DSC_OVERLAY=1 turns it on for one run.
    /// </summary>
    public bool InGameOverlay { get; set; }
    /// <summary>
    /// Play inside the launcher: the launcher goes fullscreen and the game runs inside its window (LauncherRoot.Embed.cs),
    /// so it never shows as a window of its own; turns the in-game overlay on with it. Needs skip-title boot.
    /// On by default since real runs on all three games (run 3 DS3, run 5d DS2 and DSR).
    /// </summary>
    public bool PlayInLauncher { get; set; } = true;
    /// <summary>Frame rate cap for all three games (dscboot [fps]); 60 = as shipped. One of FpsSettings.Choices.</summary>
    public int FrameRateCap { get; set; } = 120;
    /// <summary>The crackle of the bonfire under the music.</summary>
    public bool BonfireAmbience { get; set; } = true;
    /// <summary>The Cross / Classic guide has been shown once; it opens by itself the first time the play mode is switched.</summary>
    public bool PlayModeGuideSeen { get; set; }
    /// <summary>
    /// Home shows how many Collection launchers are open and which game each is in; this launcher counts itself
    /// (anonymously: a random install id and the running game, nothing else).
    /// </summary>
    public bool LivePlayerCount { get; set; } = true;
    public float MasterVolume { get; set; } = 0.8f;
    public float MusicVolume { get; set; } = 0.7f;
    public float EffectsVolume { get; set; } = 0.6f;
    /// <summary>One world's music everywhere (Settings, Sound); null: each world plays its own, crossfaded as you switch.</summary>
    public DSCollection.Core.Model.Game? MusicLock { get; set; }
    /// <summary>The world last chosen on Home; the backdrop and music open on it.</summary>
    public DSCollection.Core.Model.Game World { get; set; } = DSCollection.Core.Model.Game.Ds3;
    /// <summary>The player has picked Cross Mode or Classic once; until then the first Travel asks (PlayModeChooser).</summary>
    public bool PlayModeChosen { get; set; }
    /// <summary>Classic Mode: the character slot shown for each game's own save (Character &gt; Equipment's picker).</summary>
    public Dictionary<DSCollection.Core.Model.Game, int> ClassicSlots { get; set; } = new();
    /// <summary>Classic Mode: the game whose own character Character &gt; Equipment last showed.</summary>
    public DSCollection.Core.Model.Game ClassicGame { get; set; } = DSCollection.Core.Model.Game.Ds3;

    public static string DefaultPath => Path.Combine(LauncherSettings.DefaultDirectory, "ui.json");

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };

    public static UiSettings Load()
    {
        try
        {
            if (File.Exists(DefaultPath))
                return JsonSerializer.Deserialize<UiSettings>(File.ReadAllText(DefaultPath), Json) ?? new UiSettings();
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            GD.PushWarning($"ui.json unreadable, using defaults: {ex.Message}");
        }
        return new UiSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(LauncherSettings.DefaultDirectory);
            File.WriteAllText(DefaultPath, JsonSerializer.Serialize(this, Json));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            GD.PushWarning($"Could not save ui.json: {ex.Message}");
        }
    }
}
