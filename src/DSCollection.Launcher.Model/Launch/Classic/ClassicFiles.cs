using DSCollection.Core.Model;
using DSCollection.Core.Saves;

namespace DSCollection.Launcher.Model.Launch.Classic;

/// <summary>
/// Which files differ between the Collection and Classic, per game (<see cref="ProfileSwitch"/>):
/// <list type="bullet">
/// <item>The game's own save (DRAKS0005.sl2, DS2SOFS0000.sl2, DS30000.sl2) when it is the file the Collection plays.
/// Classic starts from the save as it was before the launcher's first write (<see cref="PreLauncherSave"/>), else a copy of
/// it. When the Collection plays a mod save (Bonfire Collection's
/// BonfireCollection.sl2 through me3's save redirect), the game's own save is already Classic's alone and is left
/// where it is.</item>
/// <item>Extra files: <see cref="LauncherSettings.ClassicExtraFiles"/> (paths relative to the game's install folder).</item>
/// </list>
/// Mod files are no longer switched here. The game folder's resting state is vanilla: a Collection launch mounts the mod
/// for the session and unmounts it after (<see cref="ModMountWiring"/>), and a Classic launch first makes sure nothing is
/// mounted and the folder is clean (<see cref="PlayModeStep"/>). Switching <see cref="LoaderFiles"/> or
/// <see cref="DsrInPlace"/> here as well would store a mounted file as "the Collection's side" and put it back after a
/// Classic session, which would leave the folder modded for good (docs/research/mod-mount-ds2.md 13).
/// </summary>
public static class ClassicFiles
{
    /// <summary>Mod loader files Classic used to park. Kept for reference (the mount engine checks them: ModSources.StrayLoaderFiles); <see cref="For"/> no longer lists them.</summary>
    public static readonly string[] LoaderFiles = ["dinput8.dll", "modengine.ini"];

    /// <summary>DSR files the patch tools edited in place, and their stock backups (oldest first). Kept for reference: the
    /// mount engine's one-time baseline (ModMount.EnsureBaseline) now brings them to stock; <see cref="For"/> no longer lists them.</summary>
    public static readonly (string Path, string[] StockBackups)[] DsrInPlace =
    [
        (@"param\GameParam\GameParam.parambnd.dcx", [".before-spells", ".before-items"]),
        (@"msg\ENGLISH\item.msgbnd.dcx", [".before-spells", ".before-items"]),
    ];

    public static string SaveId(Game game) => "save/" + SaveLocations.GameFileName(game);

    /// <summary>
    /// Why Classic can't start <paramref name="game"/> because of a mod installed by hand in its exe folder
    /// (<paramref name="exeDir"/>), in words for the player; null when there is none. Today: Echoes of Lordran's manual
    /// DS2 install (dinput8.dll and lordran\ in Game\), which would load the mod in every DS2 start, Classic included.
    /// </summary>
    public static string? ManualInstallProblem(Game game, string exeDir)
    {
        if (game != Game.Ds2) return null;
        bool dll = File.Exists(Path.Combine(exeDir, "dinput8.dll")), dir = Directory.Exists(Path.Combine(exeDir, "lordran"));
        if (!dll && !dir) return null;
        string what = dll && dir ? "dinput8.dll and the lordran folder" : dll ? "dinput8.dll" : "the lordran folder";
        return $"Classic plays Dark Souls II as it ships, but Echoes of Lordran is installed by hand in {exeDir} ({what}), so DS2 would still load the mod. " +
            $"Move {(dll && dir ? "both" : "it")} out of that folder (for example into C:\\Modding\\EchoesOfLordran\\game-folder-files\\DS2-Game), " +
            "or play DS2 in Cross Mode, which loads the mod for its sessions only. Nothing was moved.";
    }

    /// <summary>
    /// The entries for a Classic launch of <paramref name="game"/>. <paramref name="collectionSave"/> is the save the
    /// Collection plays in that game (<see cref="CollectionSaveOf"/>); null when there is none yet.
    /// </summary>
    public static IReadOnlyList<ClassicEntry> For(Game game, LauncherSettings settings, string? collectionSave, string? launcherDirectory = null)
    {
        var list = new List<ClassicEntry>();
        string install = settings.InstallDirOf(game);
        foreach (var rel in settings.For(game).ClassicExtraFiles ?? [])
            list.Add(new ClassicEntry("game/" + rel.Replace('\\', '/'), Path.Combine(install, Native(rel)), ClassicSeed.Absent));

        // DS3: DS30000.sl2 is Classic's on both sides. Cross Mode plays only BonfireCollection.sl2 (me3's savefile), so the
        // game's own save is never switched: switching it would put the pre-session copy back after a Classic session and
        // move Classic's progress into the launcher's store (audit 2026-10-30).
        if (game != Game.Ds3 && collectionSave is { Length: > 0 }
            && string.Equals(Path.GetFileName(collectionSave), SaveLocations.GameFileName(game), StringComparison.OrdinalIgnoreCase))
        {
            // Classic's first save is the one from before the launcher's first write (the oldest backup, kept for good), so it
            // never holds the launcher's character. No backup: the launcher never wrote this save, and a copy of it is clean.
            string? before = PreLauncherSave(game, collectionSave, launcherDirectory ?? LauncherSettings.DefaultDirectory);
            list.Add(before != null
                ? new ClassicEntry(SaveId(game), collectionSave, ClassicSeed.FromFile, [before])
                : new ClassicEntry(SaveId(game), collectionSave, ClassicSeed.CopyOfLive));
        }
        return list;
    }

    /// <summary>The save of <paramref name="game"/> as it was before the launcher first wrote it: the oldest backup of that file
    /// (<see cref="SaveBackups"/> never deletes it); null when there is none.</summary>
    public static string? PreLauncherSave(Game game, string savePath, string launcherDirectory) =>
        SaveBackups.List(SaveBackups.DirectoryFor(launcherDirectory, game))
            .FirstOrDefault(b => Path.GetFileName(b).EndsWith("_" + Path.GetFileName(savePath), StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The save the Collection plays in <paramref name="game"/>: the one the save sync last wrote (sync-&lt;game&gt;.json),
    /// else the configured save, else the newest one found (Known Folder API, so a OneDrive Documents works).
    /// </summary>
    public static string? CollectionSaveOf(Game game, LauncherSettings settings, string? launcherDirectory = null)
    {
        var record = SaveSyncRecord.Load(launcherDirectory ?? LauncherSettings.DefaultDirectory, game);
        string? save = record?.SavePath ?? Saves.SaveLocator.Pick(game, settings.For(game).SavePath, Saves.SaveLocator.Find(game))?.Path;
        return game == Game.Ds3 ? Ds3CollectionSave(save, settings) : save;
    }

    /// <summary>
    /// DS3's Collection save is me3's savefile (launcher.json Ds3Savefile, default BonfireCollection.sl2), never DS30000.sl2:
    /// a record, a SavePath or the newest file naming another file of the account folder is taken as that folder's me3 save.
    /// </summary>
    static string? Ds3CollectionSave(string? save, LauncherSettings settings)
    {
        if (save is not { Length: > 0 }) return save;
        string name = settings.Me3Options().Savefile;
        if (string.Equals(Path.GetFileName(save), name, StringComparison.OrdinalIgnoreCase)) return save;
        string? dir = Path.GetDirectoryName(save);
        return dir is { Length: > 0 } ? Path.Combine(dir, name) : null;
    }

    static string Native(string rel) => rel.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);
}
