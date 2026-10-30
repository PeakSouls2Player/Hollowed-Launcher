namespace DSCollection.Core.Common;

/// <summary>Finds a repo-relative data file or folder (data/ref, data/bosses, data/items ...) by walking up from the app
/// folder and then from the current folder. One copy for the readers, writers and the catalog, which each had their own.</summary>
internal static class RepoPaths
{
    public enum Kind { FileOrDirectory, File, Directory }

    public static string? FindUp(string relative, Kind kind = Kind.FileOrDirectory)
    {
        foreach (var start in new[] { AppContext.BaseDirectory, System.IO.Directory.GetCurrentDirectory() })
            for (var dir = new DirectoryInfo(start); dir != null; dir = dir.Parent)
            {
                string candidate = Path.Combine(dir.FullName, relative);
                bool hit = kind switch
                {
                    Kind.File => System.IO.File.Exists(candidate),
                    Kind.Directory => System.IO.Directory.Exists(candidate),
                    _ => System.IO.File.Exists(candidate) || System.IO.Directory.Exists(candidate),
                };
                if (hit) return candidate;
            }
        return null;
    }
}
