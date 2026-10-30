using DSCollection.Core.Model;
using DSCollection.Core.Saves;

namespace DSCollection.Launcher.Model.Launch.Classic;

/// <summary>
/// Which files differ between the Collection and Classic, per game (<see cref="ProfileSwitch"/>):
/// <list type="bullet">
/// <item>Mod loaders in the game folder: dinput8.dll (Mod Engine 0.1 for Bonfire Collection in DS3, Echoes of Lordran's
/// loader in DS2) and modengine.ini. Classic has none.</item>
/// <item>DSR files the Collection's patches edit in place (DSR has no loader): GameParam.parambnd.dcx and the English
/// item.msgbnd.dcx. Classic starts from the oldest backup the patch tools left (*.before-spells, then *.before-items),
/// which is the stock file. A new in-place DSR patch must add its file here.</item>
/// <item>The game's own save (DRAKS0005.sl2, DS2SOFS0000.sl2, DS30000.sl2) when it is the file the Collection plays.
/// Classic starts with a copy of it. When the Collection plays a mod save (Bonfire Collection's
/// BonfireCollection.sl2 through Mod Engine's save redirect), the game's own save is already Classic's alone and is left
/// where it is.</item>
/// </list>
/// Extra files: <see cref="LauncherSettings.ClassicExtraFiles"/> (paths relative to the game's install folder).
/// </summary>
public static class ClassicFiles
{
    public static readonly string[] LoaderFiles = ["dinput8.dll", "modengine.ini"];

    /// <summary>DSR files the Collection edits in place, relative to the install folder, and the backups that hold the stock file (oldest first).</summary>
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
        string exeDir = settings.ExeDirOf(game);
        foreach (var f in LoaderFiles)
            list.Add(new ClassicEntry("game/" + f, Path.Combine(exeDir, f), ClassicSeed.Absent));
        if (game == Game.Dsr)
            foreach (var (rel, stock) in DsrInPlace)
            {
                string live = Path.Combine(install, Native(rel));
                list.Add(new ClassicEntry("game/" + rel.Replace('\\', '/'), live, ClassicSeed.FromFile, stock.Select(ext => live + ext).ToList()));
            }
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
