using DSCollection.Core.Difficulty;
using DSCollection.Core.Model;

namespace DSCollection.Cli;

/// <summary>
/// dsc difficulty ds2-extract &lt;outDir&gt; [list]: copies files out of DS2's GameDataEbl archive (read only) into
/// &lt;outDir&gt;, keeping their archive paths. The default list is data/difficulty/ds2-extract.txt (the area-name popup
/// pictures and the menu texts the difficulty writer starts from). Nothing in the game folder is changed.
/// </summary>
public static class Ds2ExtractCommand
{
    public static int Run(string[] args, TextWriter output, TextWriter error)
    {
        if (args.Length < 3) { error.WriteLine("dsc difficulty ds2-extract <outDir> [list.txt]"); return 1; }
        string outDir = args[2];
        string? list = args.Length > 3 ? args[3] : Find(Path.Combine("data", "difficulty", "ds2-extract.txt"));
        if (list == null || !File.Exists(list)) { error.WriteLine("ds2-extract.txt not found"); return 1; }
        var settings = DSCollection.Launcher.Model.LauncherSettings.Load();
        string? game = settings.ExeDirOf(Game.Ds2);
        var archive = game == null ? null : Ds2GameArchive.OpenGameData(game);
        if (archive == null) { error.WriteLine($"GameDataEbl not found in {game ?? "(DS2 not set up)"}"); return 1; }
        int ok = 0, missing = 0;
        foreach (var line in File.ReadLines(list))
        {
            string path = line.Trim();
            if (path.Length == 0 || path.StartsWith('#')) continue;
            var bytes = archive.Read(path);
            if (bytes == null) { error.WriteLine($"not in the archive: {path}"); missing++; continue; }
            string dest = Path.Combine(outDir, path.TrimStart('/').Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.WriteAllBytes(dest, bytes);
            ok++;
        }
        output.WriteLine($"{ok} files extracted to {outDir}, {missing} missing");
        return missing == 0 ? 0 : 2;
    }

    static string? Find(string relative)
    {
        foreach (var start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
            for (var dir = new DirectoryInfo(start); dir != null; dir = dir.Parent)
                if (File.Exists(Path.Combine(dir.FullName, relative))) return Path.Combine(dir.FullName, relative);
        return null;
    }
}
