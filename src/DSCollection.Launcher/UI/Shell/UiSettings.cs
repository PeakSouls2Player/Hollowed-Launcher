using System.Text.Json;
using DSCollection.Launcher.Model;
using Godot;

namespace DSCollection.Launcher.UI.Shell;

/// <summary>Home's background (Settings, Display): the animated bonfire scene, or the world's key art as a still.</summary>
public enum HomeBackground { Bonfire, Simple }

/// <summary>
/// The shell's own preferences (look, sound, intro), in %LocalAppData%\DSCollection\ui.json beside launcher.json.
/// Kept apart from <see cref="LauncherSettings"/> so the look can change without touching game settings.
/// </summary>
public sealed class UiSettings
{
    public bool Fullscreen { get; set; }
    public bool SkipIntro { get; set; }
    /// <summary>Plain crossfades instead of dissolves, slides and drifting fog. Starts as Windows' own animation setting.</summary>
    public bool ReduceMotion { get; set; } = Accessibility.SystemPrefersReducedMotion();
    /// <summary>Text size (Settings, Accessibility): 1 = as designed. One of Accessibility.TextSizes.</summary>
    public float TextSize { get; set; } = 1f;
    /// <summary>The colours that mark good and bad (Settings, Accessibility).</summary>
    public ColorVision ColorVision { get; set; } = ColorVision.Standard;
    /// <summary>Brighter secondary text (notes, captions, idle tabs) for reading over the backdrops.</summary>
    public bool StrongContrast { get; set; }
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
    /// <summary>The in-game minimap's look in all three games (Settings, Minimap; dscboot [minimap]).</summary>
    public DSCollection.Core.Overlay.MinimapSettings Minimap { get => _minimap; set => _minimap = (value ?? new()).Normalized(); }
    DSCollection.Core.Overlay.MinimapSettings _minimap = new();
    /// <summary>Settings, Performance: a small frame rate readout over the game, top right above the minimap (dscboot [perf]).
    /// Off by default (Michael 2026-11-04).</summary>
    public bool PerformanceHud { get; set; }
    /// <summary>How much the performance readout shows.</summary>
    public DSCollection.Core.Launch.PerfHudDetail PerformanceDetail { get; set; } = DSCollection.Core.Launch.PerfHudDetail.Standard;
    /// <summary>
    /// Home's background: the animated 3D bonfire at the world's hub (Firelink, Majula ...), or Simple: the world's
    /// key art as a still behind every page, with no 3D scene, no embers and no drift (much lighter on CPU and GPU).
    /// </summary>
    public HomeBackground HomeBackground { get; set; } = HomeBackground.Bonfire;
    /// <summary>
    /// The picture each world uses as its art (Simple's backdrop, the Continue card): a file name in
    /// themes\&lt;game&gt;\wallpapers\, keyed by game (Ds3, Ds2, Dsr). A world not listed uses its official art.
    /// </summary>
    public Dictionary<string, string> GameArt { get; set; } = new();
    /// <summary>The crackle of the bonfire under the music.</summary>
    public bool BonfireAmbience { get; set; } = true;
    /// <summary>The Cross / Classic guide has been shown once; it opens by itself the first time the play mode is switched.</summary>
    public bool PlayModeGuideSeen { get; set; }
    /// <summary>
    /// Home shows how many Collection launchers are open and which game each is in; this launcher counts itself
    /// (anonymously: a random install id and the running game, nothing else).
    /// </summary>
    public bool LivePlayerCount { get; set; } = true;
    /// <summary>Size of the whole launcher UI (Settings, Controls): 1 = as designed for 1600x900. One of PadBindings.Scales.</summary>
    public float UiScale { get; set; } = 1f;
    /// <summary>Button prompt art: Auto follows the pad in use (Xbox, PlayStation, Nintendo); keys show for keyboard players.</summary>
    public Pad.PromptStyle ButtonPrompts { get; set; } = Pad.PromptStyle.Auto;
    /// <summary>Launcher pad remapping: logical button (what the prompts call it) -&gt; physical button pressed. Only changes are kept.</summary>
    public Dictionary<Pad.PadButton, Pad.PadButton> PadMap { get; set; } = new();
    /// <summary>Launcher key remapping for X, Y, the bumpers, triggers and Menu (Q E Z C X Y F10 by default). Only changes are kept.</summary>
    public Dictionary<Pad.PadButton, Key> KeyMap { get; set; } = new();
    public float MasterVolume { get; set; } = 0.8f;
    public float MusicVolume { get; set; } = 0.7f;
    /// <summary>Home's music switch; off silences the music and keeps its volume for when it comes back on.</summary>
    public bool MusicOn { get; set; } = true;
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
    /// <summary>Character &gt; Inventory: the bag and the Bottomless Box side by side, to drag items between them.</summary>
    public bool InventorySideBySide { get; set; }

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
