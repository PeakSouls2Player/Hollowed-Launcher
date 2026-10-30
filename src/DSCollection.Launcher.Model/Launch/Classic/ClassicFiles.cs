using DSCollection.Core.Model;
using DSCollection.Core.Saves;

namespace DSCollection.Launcher.Model.Launch.Classic;

/// <summary>
/// Which files differ between the Collection and Classic, per game (<see cref="ProfileSwitch"/>):
/// <list type="bullet">
/// <item>The game's own save (DRAKS0005.sl2, DS2SOFS0000.sl2, DS30000.sl2) when it is the file the Collection plays.
/// Classic starts with a copy of it. When the Collection plays a mod save (Bonfire Collection's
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
    /// The entries for a Classic launch of <paramref name="game"/>. <paramref name="collectionSave"/> is the save the
    /// Collection plays in that game (<see cref="CollectionSaveOf"/>); null when there is none yet.
    /// </summary>
    public static IReadOnlyList<ClassicEntry> For(Game game, LauncherSettings settings, string? collectionSave)
    {
        var list = new List<ClassicEntry>();
        string install = settings.InstallDirOf(game);
        foreach (var rel in settings.For(game).ClassicExtraFiles ?? [])
            list.Add(new ClassicEntry("game/" + rel.Replace('\\', '/'), Path.Combine(install, Native(rel)), ClassicSeed.Absent));

        if (collectionSave is { Length: > 0 }
            && string.Equals(Path.GetFileName(collectionSave), SaveLocations.GameFileName(game), StringComparison.OrdinalIgnoreCase))
            list.Add(new ClassicEntry(SaveId(game), collectionSave, ClassicSeed.CopyOfLive));
        return list;
    }

    /// <summary>
    /// The save the Collection plays in <paramref name="game"/>: the one the save sync last wrote (sync-&lt;game&gt;.json),
    /// else the configured save, else the newest one found (Known Folder API, so a OneDrive Documents works).
    /// </summary>
    public static string? CollectionSaveOf(Game game, LauncherSettings settings, string? launcherDirectory = null)
    {
        var record = SaveSyncRecord.Load(launcherDirectory ?? LauncherSettings.DefaultDirectory, game);
        if (record != null) return record.SavePath;
        return Saves.SaveLocator.Pick(game, settings.For(game).SavePath, Saves.SaveLocator.Find(game))?.Path;
    }

    static string Native(string rel) => rel.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);
}
