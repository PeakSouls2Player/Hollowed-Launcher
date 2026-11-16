using Lordran.Tools.Formats;

namespace BonfireCollection.Commands;

/// <summary>
/// extract-ds2 [--game DIR] [--out DIR] [--dict FILE] [--list] [--only /prefix ...]: DS2 SotFS's archived files
/// (GameDataEbl + the Lq* archives, RSA headers with the game's own *KeyCode.pem) into a working folder, never into the
/// game folder. --only keeps paths starting with any prefix (e.g. /map/m10_04_00_00 /model/map/m10_04_00_00).
/// </summary>
public static class ExtractDs2
{
    public const string DefaultGame = @"C:\Program Files (x86)\Steam\steamapps\common\Dark Souls II Scholar of the First Sin\Game";
    public const string DefaultOut = @"C:\Modding\BonfireCollection\data\ds2";
    public const string DefaultDictionary = @"C:\Modding\BonfireCollection\tools\uxm\UXM Selective Unpack 2.4.2.0\res\ScholarDictionary.txt";

    public static int Run(string[] args)
    {
        string game = DefaultGame, outDir = DefaultOut, dict = DefaultDictionary;
        bool listOnly = false;
        var only = new List<string>();
        for (int i = 1; i < args.Length; i++)
            switch (args[i])
            {
                case "--game": game = args[++i]; break;
                case "--out": outDir = args[++i]; break;
                case "--dict": dict = args[++i]; break;
                case "--list": listOnly = true; break;
                case "--only": while (i + 1 < args.Length && !args[i + 1].StartsWith("--")) only.Add(args[++i].ToLowerInvariant()); break;
                default: Console.Error.WriteLine($"unknown option {args[i]}"); return 1;
            }
        if (Path.GetFullPath(outDir).StartsWith(Path.GetFullPath(game), StringComparison.OrdinalIgnoreCase)) { Console.Error.WriteLine("refusing to extract into the game folder"); return 1; }

        var names = new Ds2FileNames(dict);
        Directory.CreateDirectory(outDir);
        using var index = new StreamWriter(Path.Combine(outDir, listOnly ? "index.tsv" : "extracted.tsv"), append: !listOnly);
        foreach (var (archiveName, key) in Ds2Archive.All)
        {
            var archive = Ds2Archive.Open(game, archiveName, key);
            var files = archive.Files.OrderBy(f => f.FileOffset).ToList();
            using var bdt = listOnly ? null : File.OpenRead(archive.BdtPath);
            int count = 0; long written = 0;
            foreach (var file in files)
            {
                string path = names.Lookup(file.FileNameHash) ?? $"/_unknown/{archiveName}/{file.FileNameHash:x8}";
                if (only.Count > 0 && !only.Any(p => path.ToLowerInvariant().StartsWith(p))) continue;
                index.WriteLine($"{archiveName}\t{path}\t{file.PaddedFileSize}");
                if (bdt == null) continue;
                string target = Path.Combine(outDir, archiveName, path.TrimStart('/').Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(target)) continue;
                byte[] bytes = file.ReadFile(bdt);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.WriteAllBytes(target, bytes);
                written += bytes.Length; count++;
            }
            Console.WriteLine($"{archiveName}: {files.Count} files; {(listOnly ? "listed" : $"extracted {count}, {written / (1024 * 1024)} MB")}");
        }
        return 0;
    }
}
