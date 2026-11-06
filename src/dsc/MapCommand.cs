using DSCollection.Core.Maps;

namespace DSCollection.Cli;

/// <summary>dsc map: builds a world's top-down map atlas from the player's own game files (what the launcher's Map page draws).</summary>
public static class MapCommand
{
    public const string Usage = """
          dsc map <dsr|ds2|ds3> [--from <map folder>] [--out <folder>] [--enemies-only]

        dsc map draws a world's top-down maps from your installed game's level files into the launcher's map folder
        (default %LocalAppData%\DSCollection\maps\<game>). --from: DSR's map folder (default Steam's DARK SOULS
        REMASTERED\map), an unpacked DS2 (default C:\Modding\BonfireCollection\data\ds2) or an unpacked DS3 map folder
        (default C:\Modding\BonfireCollection\data\ds3\map). It also writes enemies.txt, the placed enemies the in-game
        death recap names its likely killer from; --enemies-only writes just that file.
        """;

    public static int Run(string[] args)
    {
        if (args.Length < 2 || args[1] is not ("dsr" or "ds2" or "ds3"))
        {
            Console.Error.WriteLine(Usage);
            return 1;
        }
        string game = args[1];
        string? from = null, outDir = null;
        bool enemiesOnly = false;
        for (int i = 2; i < args.Length; i++)
        {
            if (args[i] == "--enemies-only") { enemiesOnly = true; continue; }
            if (args[i] == "--from" && i + 1 < args.Length) from = args[++i];
            else if (args[i] == "--out" && i + 1 < args.Length) outDir = args[++i];
        }
        from ??= game switch
        {
            "dsr" => @"C:\Program Files (x86)\Steam\steamapps\common\DARK SOULS REMASTERED\map",
            "ds2" => @"C:\Modding\BonfireCollection\data\ds2",
            _ => @"C:\Modding\BonfireCollection\data\ds3\map",
        };
        outDir ??= Path.Combine(DSCollection.Core.Common.AppDataPaths.Maps, game);
        string? tsv = Program.FindUp(Path.Combine("data", "map", $"{game}-maps.tsv"));
        if (tsv == null)
        {
            Console.Error.WriteLine($"data/map/{game}-maps.tsv not found");
            return 1;
        }
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var gameId = game switch { "dsr" => DSCollection.Core.Model.Game.Dsr, "ds2" => DSCollection.Core.Model.Game.Ds2, _ => DSCollection.Core.Model.Game.Ds3 };
        string? names = Program.FindUp(Path.Combine("data", "codex", "enemy-names.tsv"));
        if (enemiesOnly)
        {
            if (names == null) { Console.Error.WriteLine("data/codex/enemy-names.tsv not found"); return 1; }
            var placed = EnemyPlacements.Write(gameId, from, tsv, names, outDir, Console.WriteLine);
            Console.WriteLine($"{placed.Count(p => p.IsBoss)} of them bosses -> {Path.Combine(outDir, EnemyPlacements.FileName)}");
            return 0;
        }
        var atlas = game switch
        {
            "dsr" => MapAtlas.BuildDsr(from, tsv, outDir, Console.WriteLine),
            "ds2" => MapAtlas.BuildDs2(from, tsv, outDir, Console.WriteLine),
            _ => MapAtlas.BuildDs3(from, tsv, outDir, Console.WriteLine),
        };
        if (names != null) EnemyPlacements.Write(gameId, from, tsv, names, outDir, Console.WriteLine);
        Console.WriteLine($"{atlas.Maps.Count} maps, {atlas.Bonfires.Count} bonfires, world {atlas.World.Width}x{atlas.World.Height} in {sw.Elapsed:mm\\:ss} -> {outDir}");
        return 0;
    }
}
