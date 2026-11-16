using SoulsFormats;

namespace BonfireCollection.Commands;

/// <summary>tiling-survey MAPDIR: how often vanilla DS3 map pieces use a texture TilingScale other than 1 (per MTD and
/// parameter), i.e. whether DS3 honours FLVER texture tiling or bakes it into UVs.</summary>
public static class TilingSurvey
{
    public static int Run(string[] args)
    {
        if (args[1] == "--mtd")   // tiling-survey --mtd FILTER: DS3 MTD names containing FILTER (allmaterialbnd)
        {
            foreach (var f in BND4.Read(Path.Combine(Program.DataDir, "mtd", "allmaterialbnd.mtdbnd.dcx")).Files.Where(f => f.Name.Contains(args[2], StringComparison.OrdinalIgnoreCase)).Take(40))
                Console.WriteLine(f.Name);
            return 0;
        }
        if (args[1] == "--paths")   // tiling-survey --paths MAPDIR PARAM: the most used texture paths of one slot (defaults)
        {
            var paths = new SortedDictionary<string, int>();
            foreach (string f in Directory.GetFiles(args[2], "*.mapbnd.dcx").Take(400))
                foreach (var m in FLVER2.Read(BND4.Read(f).Files[0].Bytes).Materials)
                    foreach (var t in m.Textures.Where(t => t.ParamName == args[3])) { string k = Path.GetFileName(t.Path); paths[k] = paths.GetValueOrDefault(k) + 1; }
            foreach (var p in paths.OrderByDescending(x => x.Value).Take(12)) Console.WriteLine($"  {p.Value} {p.Key}");
            return 0;
        }
        if (args[1] == "--uses")   // tiling-survey --uses MTDNAME: vanilla map pieces using an MTD, with their texture slots
        {
            int shown = 0;
            foreach (string dir in Directory.GetDirectories(Path.Combine(Program.DataDir, "map"), "m*_*_*_*"))
                foreach (string f in Directory.GetFiles(dir, "*.mapbnd.dcx"))
                {
                    foreach (var m in FLVER2.Read(BND4.Read(f).Files[0].Bytes).Materials.Where(m => Path.GetFileName(m.MTD).Equals(args[2], StringComparison.OrdinalIgnoreCase)))
                    {
                        Console.WriteLine($"{Path.GetFileName(f)} {m.Name}: " + string.Join(" ", m.Textures.Select(t => $"{t.ParamName}={Path.GetFileName(t.Path)}")));
                        if (++shown >= 4) return 0;
                    }
                }
            return 0;
        }
        var counts = new SortedDictionary<string, int>(); int total = 0;
        foreach (string f in Directory.GetFiles(args[1], "*.mapbnd.dcx").Take(400))
            foreach (var m in FLVER2.Read(BND4.Read(f).Files[0].Bytes).Materials)
                foreach (var t in m.Textures)
                {
                    total++;
                    if (t.TilingScale.X != 1 || t.TilingScale.Y != 1) { string k = $"{Path.GetFileName(m.MTD)} {t.ParamName} {t.TilingScale}"; counts[k] = counts.GetValueOrDefault(k) + 1; }
                }
        Console.WriteLine($"{total} texture slots, {counts.Values.Sum()} with tiling != 1");
        foreach (var c in counts.OrderByDescending(x => x.Value).Take(15)) Console.WriteLine($"  {c.Value} {c.Key}");
        return 0;
    }
}
