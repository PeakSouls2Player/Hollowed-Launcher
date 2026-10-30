using DSCollection.Core.Model;
using DSCollection.Core.Saves;

namespace DSCollection.Launcher.Model.Saves;

public sealed record SaveFileRef(Game Game, string Path, DateTime LastWriteUtc)
{
    public string FileName => System.IO.Path.GetFileName(Path);
}

/// <summary>
/// Finds each game's saves where the games put them, through Core's <see cref="SaveLocations"/> (Documents and
/// AppData from the Windows Known Folder API, so a OneDrive-redirected Documents folder works). Mod saves such as
/// BonfireCollection.sl2 are listed with DS3's own. Only lists files; never opens them for writing.
/// </summary>
public static class SaveLocator
{
    public static IReadOnlyList<SaveFileRef> Find(Game game, string? documents = null, string? appData = null)
    {
        var roots = documents == null && appData == null ? null
            : new SaveRoots(documents ?? KnownFolders.Documents(), appData ?? KnownFolders.RoamingAppData());
        var scan = SaveLocations.Scan(game, roots);
        // DS3 mods (Bonfire Collection) keep their own .sl2 beside DS30000.sl2; DSR and DS2 list only the game's file.
        return scan.SavesOf(game).Concat(game == Game.Ds3 ? scan.ModSavesOf(game) : [])
            .Select(s => new SaveFileRef(game, s.Path, s.LastWriteUtc))
            .OrderByDescending(f => f.LastWriteUtc).ToList();
    }

    /// <summary>The save the launcher should show: the configured one if it exists, else the newest.</summary>
    public static SaveFileRef? Pick(Game game, string? configured, IReadOnlyList<SaveFileRef> found)
    {
        if (!string.IsNullOrWhiteSpace(configured) && File.Exists(configured))
            return new SaveFileRef(game, configured, File.GetLastWriteTimeUtc(configured));
        return found.FirstOrDefault();
    }
}
