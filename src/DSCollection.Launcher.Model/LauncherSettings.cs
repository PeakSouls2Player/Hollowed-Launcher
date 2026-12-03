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

    public string SteamRoot { get; set; } = DefaultSteamRoot;

    /// <summary>
    /// The installed mod files whose hash goes into the private co-op password (Multiplayer tab).
    /// Default: Bonfire Collection's package folder.
    /// </summary>
    public string? ModRoot { get; set; }

    /// <summary>The shipped mods\ds3 when there is one (<see cref="Core.Launch.BundledMods"/>), else Bonfire Collection's package on the dev PC.</summary>
    public static string DefaultModRoot => Core.Launch.BundledMods.ModRoot ?? DevModRoot;
    const string DevModRoot = @"C:\Modding\BonfireCollection\data\ds3-build\package";

    /// <summary>dscboot.dll (skip logos and title screen). Default: next to the launcher, then %LocalAppData%\DSCollection.</summary>
    public string? BootDll { get; set; }

    // ---------------------------------------------------------------- Collection mods (mount for the session, docs/research/mod-mount.md)

    /// <summary>
    /// Where each game's Collection mod is read from, by game: DSR = GearPort's DSR output (laid out like the install
    /// folder), DS2 = the folder holding Echoes of Lordran's dinput8.dll. Unset = <see cref="Core.Launch.ModSourceRoots"/>'s
    /// defaults (the producers' folders on Michael's PC). DS3's mod is <see cref="Ds3Packages"/>.
    /// </summary>
    public Dictionary<Game, string>? ModSources { get; set; }

    /// <summary>The pack DS2's lordran.ini points at. Default: the Collection's DS2 pack (vanilla DS2 + GearPort, no Echoes content).</summary>
    public string? Ds2Pack { get; set; }

    /// <summary>The launcher-owned folder DS2's lordran\ junction points at. Default: &lt;launcher data&gt;\mods\ds2\lordran.</summary>
    public string? Ds2LordranDir { get; set; }

    /// <summary>The me3 packages DS3's Collection start serves, in load order (the later wins). Default: Bonfire's package, then ds3-build.</summary>
    public List<string>? Ds3Packages { get; set; }

    /// <summary>me3.exe (Mod Engine 3), which starts DS3 in the Collection. Default: <see cref="Core.Launch.Me3Options.DefaultMe3Exe"/>.</summary>
    public string? Me3Exe { get; set; }

    /// <summary>The save me3 redirects DS3 to in the Collection. Default: BonfireCollection.sl2 (DS30000.sl2 stays Classic's).</summary>
    public string? Ds3Savefile { get; set; }

    /// <summary>The mount engine's source roots from these settings (each unset value is the default).</summary>
    public Core.Launch.ModSourceRoots ModSourceRoots() => new()
    {
        DsrSource = ModSources?.GetValueOrDefault(Game.Dsr) is { Length: > 0 } dsr ? dsr : Core.Launch.BundledMods.DsrSource ?? Core.Launch.ModSourceRoots.DefaultDsrSource,
        Ds2LoaderDir = ModSources?.GetValueOrDefault(Game.Ds2) is { Length: > 0 } ds2 ? ds2 : Core.Launch.BundledMods.Ds2LoaderDir ?? Core.Launch.ModSourceRoots.DefaultDs2LoaderDir,
        Ds2Pack = Ds2Pack is { Length: > 0 } pack ? pack : Core.Launch.BundledMods.Ds2Pack ?? Core.Launch.ModSourceRoots.DefaultDs2Pack,
        Ds2LordranDir = Ds2LordranDir is { Length: > 0 } lr ? lr : null,
        Ds3Packages = Ds3Packages is { Count: > 0 } p ? p : Core.Launch.BundledMods.Ds3Packages ?? Core.Launch.ModSourceRoots.DefaultDs3Packages,
    };

    /// <summary>The me3 start's options from these settings: me3.exe, the save name, and the DS3 exe the launcher checks.</summary>
    public Core.Launch.Me3Options Me3Options() => new()
    {
        Me3Exe = Me3Exe is { Length: > 0 } m ? m : Core.Launch.BundledMods.Me3Exe ?? Core.Launch.Me3Options.DefaultMe3Exe,
        Savefile = Ds3Savefile is { Length: > 0 } s ? s : Core.Launch.Me3Options.DefaultSavefile,
        GameExe = ExePathOf(Game.Ds3),
    };

    /// <summary>Collection DSR / DS2 start from their exe (app id in the environment; Steam must run) instead of steam://.
    /// Default on; off = through Steam as before. docs/research/direct-start.md.</summary>
    public bool DirectStart { get; set; } = true;

    /// <summary>
    /// The character's DS2 and DS1 views draw DS3's own armour and weapons fitted to that game's body (the same look in
    /// all three games) instead of that game's own versions of them. Off by default: each game looks like itself.
    /// </summary>
    public bool MatchArmorAcrossGames { get; set; }

    /// <summary>The boot DLL goes into a directly started game as soon as its loader is done (at most 2 s). Off by default.
    /// The one place it is read: the launcher's call site, <c>new GameBooter(dll, GameBooter.DefaultWorkDir) { EarlyInjection =
    /// _settings.DirectStartEarlyInjection }</c> (the booter does the injection; GameLauncher does not own it).</summary>
    public bool DirectStartEarlyInjection { get; set; }

    /// <summary>Warp preload (docs/research/warp-preload.md): a DSR or DS2 trip to a bonfire writes the shared character's slot
    /// standing at that bonfire's spawn point, so the game's first load lands there and the boot skips its warp (one area
    /// load less: DSR ~3 s, DS2 ~7 s). On by default since the 2026-11-07 trials (DSR 3 boots, DS2 8 bonfires incl. DLC);
    /// "WarpPreload": false in launcher.json turns it off. A bonfire whose spawn cannot be found warps in the game as before.</summary>
    public bool WarpPreload { get; set; } = true;

    /// <summary>The Map page shows the real map in its 3D look (leaned back, heights standing up) instead of flat from above.</summary>
    public bool MapTilted { get; set; } = true;

    /// <summary>Warp preload for DS3 bonfire picks (<see cref="WarpPreload"/> must be on too). Off by default: DS3 keeps the
    /// in-game warp (and the game's own lit check) until its save fields have more in-game checks.</summary>
    public bool WarpPreloadDs3 { get; set; }

    /// <summary>Where updates come from: an https:// base URL or a folder (a local test feed). Empty: the built-in feed
    /// (<see cref="Update.UpdateService.DefaultFeed"/>, none until hosting is decided). DSC_UPDATE_FEED overrides both.</summary>
    public string? UpdateFeed { get; set; }

    /// <summary>The update channel (beta until release).</summary>
    public string UpdateChannel { get; set; } = "beta";

    /// <summary>Check for launcher and mods updates when the launcher starts (it only asks; nothing installs without a click).</summary>
    public bool CheckForUpdates { get; set; } = true;

    /// <summary>The direct start's options from these settings (<see cref="DirectStart"/>; early injection is the booter's).</summary>
    public Core.Launch.DirectStartOptions DirectStartSettings() => new() { Enabled = DirectStart };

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

    /// <summary>The launcher folder: <see cref="DSCollection.Core.Common.AppDataPaths.Root"/> (DSC_DATA_DIR when set, else the
    /// user's real %LocalAppData%\DSCollection, never a package's private copy; docs/research/packaged-appdata.md 5). The mount
    /// journals, the me3 profile and DS2's lordran\ junction target follow it.</summary>
    public static string DefaultDirectory => DSCollection.Core.Common.AppDataPaths.Root;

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

    public static string[] DefaultDs3DataDirs =>
    [
        .. Core.Launch.BundledMods.Ds3DataDir is { } shipped ? [shipped] : Array.Empty<string>(),
        .. (IEnumerable<string>?)Core.Launch.BundledMods.Ds3Packages?.Reverse() ?? [],
        .. DevDs3DataDirs,
    ];
    static readonly string[] DevDs3DataDirs = [@"C:\Modding\BonfireCollection\data\ds3-build", @"C:\Modding\BonfireCollection\data\ds3"];
    public static string[] DefaultDs3Regulations =>
    [
        .. (IEnumerable<string>?)Core.Launch.BundledMods.Ds3Packages?.Reverse().Select(p => Path.Combine(p, "Data0.bdt")) ?? [],
        @"C:\Modding\BonfireCollection\data\ds3-build\Data0.bdt",
    ];

    /// <summary>
    /// The game's folder: its InstallDir when set, else the first Steam library holding it (<see cref="SteamRoot"/>, Steam's
    /// registered folder when SteamRoot is the default, and every library in their libraryfolders.vdf), else the default
    /// place under SteamRoot.
    /// </summary>
    public string InstallDirOf(Game game) =>
        For(game).InstallDir is { Length: > 0 } d ? d
        : Launch.SteamLibraries.FindGame(SteamLibraryFolders(), GameInfo.Of(game).SteamFolder)
          ?? Path.Combine(SteamRoot, "steamapps", "common", GameInfo.Of(game).SteamFolder);

    const string DefaultSteamRoot = @"C:\Program Files (x86)\Steam";
    (string Root, IReadOnlyList<string> Libraries)? _steamLibraries;

    /// <summary>The Steam libraries to look for games in, read once per <see cref="SteamRoot"/>.</summary>
    IReadOnlyList<string> SteamLibraryFolders()
    {
        if (_steamLibraries is { } cached && cached.Root == SteamRoot) return cached.Libraries;
        var libraries = Launch.SteamLibraries.Find(SteamRoot, useRegistry: SteamRoot == DefaultSteamRoot || string.IsNullOrWhiteSpace(SteamRoot));
        _steamLibraries = (SteamRoot, libraries);
        return libraries;
    }

    public IReadOnlyList<string> ResolveDs3DataDirs()
    {
        IEnumerable<string> dirs = Ds3DataDirs is { Count: > 0 } configured ? configured : DefaultDs3DataDirs;
        return dirs.Append(Path.Combine(InstallDirOf(Game.Ds3), "Game"))
            .Where(d => Directory.Exists(Path.Combine(d, "parts")) || Directory.Exists(Path.Combine(d, "chr")))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    // 2026-11-18: the Collection's live DS2 pack first (what the game loads). Its DS1 gear ports (e.g. Eastern Leggings
    // 24028103, 326 rows) drew blank in the preview: only GearPort's DS2 output and vanilla data were searched.
    // A player's PC: the shipped pack (mods\ds2\pack) first.
    public static string[] DefaultDs2ModelDirs =>
    [
        .. Core.Launch.BundledMods.Ds2Pack is { } shipped ? [Path.Combine(shipped, "gamedata", "model")] : Array.Empty<string>(),
        @"C:\Modding\Ds2Collection\pack\gamedata\model", @"C:\Modding\GearPort\out\ds2\pack\gamedata\model", @"C:\Modding\BonfireCollection\data\ds2\model",
    ];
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
    /// DS1's item data for the Inventory, read-only: GameParam (the Collection's DSR mod output first, so its ported rows
    /// are known, then the install), the install's paramdefs, the item texts (same order) and the menu folders, same order
    /// (icons: GearPort's out\dsr\menu adds the ported items' icons to the DLC layout and menu_5, see <see cref="Items.Ds1IconFiles"/>).
    /// </summary>
    public Items.Ds1ItemSources ResolveDs1ItemSources()
    {
        string install = InstallDirOf(Game.Dsr), mod = ModSourceRoots().DsrSource;
        string[] roots = [mod, install];
        string paramdef = Path.Combine(install, "paramdef", "paramdef.paramdefbnd.dcx");
        return new(
            roots.Select(r => Path.Combine(r, "param", "GameParam", "GameParam.parambnd.dcx")).Where(File.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            File.Exists(paramdef) ? paramdef : null,
            roots.Select(r => Path.Combine(r, "msg", "ENGLISH", "item.msgbnd.dcx")).Where(File.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            roots.Select(r => Path.Combine(r, "menu")).Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToList());
    }

    /// <summary>
    /// DS2's item data for the Inventory, read-only. The params come from the mods' regulations: Echoes of Lordran's pack
    /// (encrypted like the game's; <see cref="Items.Ds2ItemCatalog"/> decrypts it), GearPort's output, the regulation the Echoes loader last loaded.
    /// Texts and icons: the pack's menu folder, then the unpacked DS2 menu folders (<see cref="ResolveDs2MenuDirs"/>).
    /// </summary>
    public Items.Ds2ItemSources ResolveDs2ItemSources()
    {
        var roots = ModSourceRoots();
        string packMenu = Path.Combine(roots.Ds2Pack, "gamedata", "menu");
        var menus = new[] { packMenu }.Concat(ResolveDs2MenuDirs()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return new(
            new[]
            {
                Path.Combine(roots.Ds2Pack, "title", "enc_regulation.bnd.dcx"),
                Path.Combine(ResolveGearPortOut(), "ds2", "regulation.bnd"),
                Path.Combine(roots.Ds2LoaderDir, "lordran", "regulation-loaded.bnd"),
            }.Where(File.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            menus.Select(m => Path.Combine(m, "text", "english")).Where(Directory.Exists).ToList(),
            menus.Select(m => Path.Combine(m, "tex", "icon")).Where(Directory.Exists).ToList());
    }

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
