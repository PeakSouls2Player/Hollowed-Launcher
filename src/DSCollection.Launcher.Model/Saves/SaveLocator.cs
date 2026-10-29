using DSCollection.Core.Model;

namespace DSCollection.Launcher.Model.Saves;

public sealed record SaveFileRef(Game Game, string Path, DateTime LastWriteUtc)
{
    public string FileName => System.IO.Path.GetFileName(Path);
}

/// <summary>
/// Finds each game's saves where the games put them. Documents comes from the Known Folder API
/// (Environment.SpecialFolder.MyDocuments), so a OneDrive-redirected Documents folder works.
/// Only lists files; never opens them for writing.
/// </summary>
public static class SaveLocator
{
    public static IReadOnlyList<SaveFileRef> Find(Game game, string? documents = null, string? appData = null)
    {
        documents ??= Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        appData ??= Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var (root, pattern) = game switch
        {
            // <numeric id>\DRAKS0005.sl2
            Game.Dsr => (Path.Combine(documents, "NBGI", "DARK SOULS REMASTERED"), "DRAKS*.sl2"),
            // <16 hex Steam id>\DS2SOFS0000.sl2
            Game.Ds2 => (Path.Combine(appData, "DarkSoulsII"), "DS2SOFS*.sl2"),
            // <16 hex Steam id>\DS30000.sl2, plus mod saves such as BonfireCollection.sl2
            _ => (Path.Combine(appData, "DarkSoulsIII"), "*.sl2"),
        };
        if (!Directory.Exists(root)) return [];
        var found = new List<SaveFileRef>();
        foreach (var dir in Directory.EnumerateDirectories(root))
            foreach (var f in Directory.EnumerateFiles(dir, pattern))
                found.Add(new SaveFileRef(game, f, File.GetLastWriteTimeUtc(f)));
        return found.OrderByDescending(f => f.LastWriteUtc).ToList();
    }

    /// <summary>The save the launcher should show: the configured one if it exists, else the newest.</summary>
    public static SaveFileRef? Pick(Game game, string? configured, IReadOnlyList<SaveFileRef> found)
    {
        if (!string.IsNullOrWhiteSpace(configured) && File.Exists(configured))
            return new SaveFileRef(game, configured, File.GetLastWriteTimeUtc(configured));
        return found.FirstOrDefault();
    }
}
