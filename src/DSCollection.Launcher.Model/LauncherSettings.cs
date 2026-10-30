using System.Text.Json;
using System.Text.Json.Serialization;
using DSCollection.Core.Model;

namespace DSCollection.Launcher.Model;

/// <summary>Per-game overrides. Everything is optional; empty means "find it".</summary>
public sealed class GameSettings
{
    /// <summary>The game's install folder (the one holding Game\ or the exe). Default: Steam library.</summary>
    public string? InstallDir { get; set; }
    /// <summary>The save to show and launch with. Default: the newest save SaveLocator finds.</summary>
    public string? SavePath { get; set; }
    /// <summary>Character slot in that save (the reader's slot number). Default: the first character.</summary>
    public int? Slot { get; set; }
    /// <summary>
    /// A program to start instead of Steam, e.g. Mod Engine 2's launcher or a mod's .cmd. Its arguments go in
    /// <see cref="LaunchArguments"/>. Default: steam://rungameid/&lt;app id&gt;.
    /// </summary>
    public string? LaunchProgram { get; set; }
    public string? LaunchArguments { get; set; }
    /// <summary>
    /// More Collection-only files a Classic launch parks, relative to the install folder (e.g. a mod's own loader DLL).
    /// The built-in list is in Launch/Classic/ClassicFiles.cs.
    /// </summary>
    public List<string>? ClassicExtraFiles { get; set; }
}

/// <summary>The launcher's own settings, in %LocalAppData%\DSCollection\launcher.json. Never holds save data.</summary>
public sealed class LauncherSettings
{
    public Dictionary<Game, GameSettings> Games { get; set; } = new()
    {
        [Game.Dsr] = new(), [Game.Ds2] = new(), [Game.Ds3] = new(),
    };

    /// <summary>
    /// Collection (default): the one shared character, save sync and mods. Classic: each game played normally with its
    /// own characters (Launch/Classic/PlayMode.cs).
    /// </summary>
    public Launch.Classic.PlayMode PlayMode { get; set; } = Launch.Classic.PlayMode.Collection;

    /// <summary>Which game's character the inventory shows. DS3 is the home game.</summary>
    public Game ShownGame { get; set; } = Game.Ds3;

    /// <summary>
    /// Difficulty preset (docs/research/difficulty-tiers.md). Off by default: enemies stay vanilla and tiers are only
    /// shown. Scaled and Hard are single-player only and only make areas harder.
    /// </summary>
    public DSCollection.Core.Difficulty.DifficultyPreset Difficulty { get; set; } = DSCollection.Core.Difficulty.DifficultyPreset.Off;

    /// <summary>
    /// Unpacked DS3 data folders (each with parts\ and chr\, as UXM or BonfireCollection leaves them) for the 3D
    /// preview, searched in order. Default: Bonfire Collection's build (its DS2 armor), its unpacked DS3, then the
    /// DS3 install's Game folder.
    /// </summary>
    public List<string>? Ds3DataDirs { get; set; }

    /// <summary>DS3 regulation (Data0.bdt) for armor and weapon model ids. Default: BonfireCollection's build, then the game's.</summary>
    public string? Ds3Regulation { get; set; }

    /// <summary>
    /// DS2 "model" folders (each with parts\ and chr\) for drawing the character on DS2's body. Default: GearPort's
    /// DS2 pack (converted DS3 gear), then Bonfire Collection's unpacked DS2.
    /// </summary>
    public List<string>? Ds2ModelDirs { get; set; }

    /// <summary>GearPort's output folder, holding ds3-to-ds2-armor.tsv and ds3-to-ds2-weapons.tsv. Default: C:\Modding\GearPort\out.</summary>
    public string? GearPortOut { get; set; }

    public string SteamRoot { get; set; } = @"C:\Program Files (x86)\Steam";

    /// <summary>
    /// The installed mod files whose hash goes into the private co-op password (Multiplayer tab).
    /// Default: Bonfire Collection's package folder.
    /// </summary>
    public string? ModRoot { get; set; }

    public static readonly string DefaultModRoot = @"C:\Modding\BonfireCollection\data\ds3-build\package";

    /// <summary>dscboot.dll (skip logos and title screen). Default: next to the launcher, then %LocalAppData%\DSCollection.</summary>
    public string? BootDll { get; set; }

    public string ExePathOf(Game game) =>
        Path.Combine(InstallDirOf(game), GameInfo.Of(game).ExeRelative.Replace('\\', Path.DirectorySeparatorChar));

    /// <summary>The folder holding the game's exe (Seamless Co-op installs next to it).</summary>
    public string ExeDirOf(Game game) =>
        Path.GetDirectoryName(Path.Combine(InstallDirOf(game), GameInfo.Of(game).ExeRelative.Replace('\\', Path.DirectorySeparatorChar)))!;

    public GameSettings For(Game game)
    {
        if (!Games.TryGetValue(game, out var s)) Games[game] = s = new GameSettings();
        return s;
    }

    // ---------------------------------------------------------------- storage

    static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static string DefaultDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DSCollection");

    public static string DefaultPath => Path.Combine(DefaultDirectory, "launcher.json");

    public static LauncherSettings Load(string? path = null)
    {
        path ??= DefaultPath;
        try
        {
            if (File.Exists(path))
                return JsonSerializer.Deserialize<LauncherSettings>(File.ReadAllText(path), Json) ?? new LauncherSettings();
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            // A broken settings file must never stop the launcher; it is rewritten on the next save.
        }
        return new LauncherSettings();
    }

    public void Save(string? path = null)
    {
        path ??= DefaultPath;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, Json));
        File.Move(tmp, path, overwrite: true);
    }

    // ---------------------------------------------------------------- defaults for Michael's layout

    public static readonly string[] DefaultDs3DataDirs = [@"C:\Modding\BonfireCollection\data\ds3-build", @"C:\Modding\BonfireCollection\data\ds3"];
    public static readonly string[] DefaultDs3Regulations = [@"C:\Modding\BonfireCollection\data\ds3-build\Data0.bdt"];

    public string InstallDirOf(Game game) =>
        For(game).InstallDir is { Length: > 0 } d ? d : Path.Combine(SteamRoot, "steamapps", "common", GameInfo.Of(game).SteamFolder);

    public IReadOnlyList<string> ResolveDs3DataDirs()
    {
        IEnumerable<string> dirs = Ds3DataDirs is { Count: > 0 } configured ? configured : DefaultDs3DataDirs;
        return dirs.Append(Path.Combine(InstallDirOf(Game.Ds3), "Game"))
            .Where(d => Directory.Exists(Path.Combine(d, "parts")) || Directory.Exists(Path.Combine(d, "chr")))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static readonly string[] DefaultDs2ModelDirs =
        [@"C:\Modding\GearPort\out\ds2\pack\gamedata\model", @"C:\Modding\BonfireCollection\data\ds2\model"];
    public const string DefaultGearPortOut = @"C:\Modding\GearPort\out";

    public IReadOnlyList<string> ResolveDs2ModelDirs() =>
        (Ds2ModelDirs is { Count: > 0 } configured ? (IEnumerable<string>)configured : DefaultDs2ModelDirs)
        .Where(d => Directory.Exists(Path.Combine(d, "parts")) || Directory.Exists(Path.Combine(d, "chr")))
        .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>Extra DSR data folders (map\, obj\ as in the install's DATA), tried before the install. Optional.</summary>
    public List<string>? DsrDataDirs { get; set; }

    /// <summary>DSR's loose game files: <see cref="DsrDataDirs"/>, then the install itself (map\ at its root; DATA\ on older layouts).</summary>
    public IReadOnlyList<string> ResolveDsrDataDirs() =>
        (DsrDataDirs ?? []).Append(InstallDirOf(Game.Dsr)).Append(Path.Combine(InstallDirOf(Game.Dsr), "DATA"))
        .Where(d => Directory.Exists(Path.Combine(d, "map"))).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>Unpacked DS2 data folders (map\, model\, menu\): each DS2 model folder's parent.</summary>
    public IReadOnlyList<string> ResolveDs2DataDirs() =>
        (Ds2ModelDirs is { Count: > 0 } configured ? (IEnumerable<string>)configured : DefaultDs2ModelDirs)
        .Select(d => Path.GetDirectoryName(d.TrimEnd('\\', '/')) ?? d)
        .Where(d => Directory.Exists(Path.Combine(d, "map"))).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>Unpacked DS2 menu folders (bonfire pictures): each DS2 model folder's sibling "menu".</summary>
    public IReadOnlyList<string> ResolveDs2MenuDirs() =>
        (Ds2ModelDirs is { Count: > 0 } configured ? (IEnumerable<string>)configured : DefaultDs2ModelDirs)
        .Select(d => Path.Combine(Path.GetDirectoryName(d.TrimEnd('\\', '/')) ?? d, "menu"))
        .Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>
    /// Where the Map page reads a world's level files: DSR's own map folder; an unpacked DS3 map folder (mapstudio\
    /// + mapbnds: the DS3 data folders above, then the install); an unpacked DS2 (map\ + model\map: the install's
    /// Game folder when UXM unpacked it, then the parent of the DS2 model folders above). Null when none is found.
    /// </summary>
    public string? ResolveMapData(Game game) => game switch
    {
        Game.Dsr => Path.Combine(ExeDirOf(game), "map") is var d && Directory.Exists(Path.Combine(d, "MapStudio")) ? d : null,
        Game.Ds3 => (Ds3DataDirs is { Count: > 0 } c ? (IEnumerable<string>)c : DefaultDs3DataDirs).Append(ExeDirOf(game))
            .Select(d => Path.Combine(d, "map")).FirstOrDefault(d => Directory.Exists(Path.Combine(d, "mapstudio"))),
        Game.Ds2 => new[] { ExeDirOf(game) }.Concat((Ds2ModelDirs is { Count: > 0 } m ? (IEnumerable<string>)m : DefaultDs2ModelDirs)
                .Select(d => Path.GetDirectoryName(d.TrimEnd('\\', '/'))).OfType<string>())
            .FirstOrDefault(d => File.Exists(Path.Combine(d, "map", "m10_04_00_00", "m10_04_00_00.msb")) && Directory.Exists(Path.Combine(d, "model", "map"))),
        _ => null,
    };

    public string ResolveGearPortOut() => GearPortOut is { Length: > 0 } g ? g : DefaultGearPortOut;

    public string? ResolveDs3Regulation()
    {
        foreach (var f in Candidates(Ds3Regulation, DefaultDs3Regulations, Path.Combine(InstallDirOf(Game.Ds3), "Game", "Data0.bdt")))
            if (File.Exists(f)) return f;
        return null;
    }

    static IEnumerable<string> Candidates(string? configured, string[] defaults, string fromInstall)
    {
        if (!string.IsNullOrWhiteSpace(configured)) yield return configured;
        foreach (var d in defaults) yield return d;
        yield return fromInstall;
    }
}
