using SoulsFormats;
namespace BonfireCollection.Commands;
/// <summary>mtd-list FILTER: DS3 MTD names in allmaterialbnd containing FILTER, with their texture params and shader.</summary>
public static class MtdList
{
    public static int Run(string[] args)
    {
        var bnd = BND4.Read(Directory.GetFiles(Path.Combine(Program.DataDir, "mtd"), "allmaterialbnd*")[0]);
        foreach (var f in bnd.Files.Where(f => f.Name.Contains(args[1], StringComparison.OrdinalIgnoreCase)).Take(int.Parse(args.Length > 2 ? args[2] : "40")))
        {
            var m = MTD.Read(f.Bytes);
            Console.WriteLine($"{Path.GetFileName(f.Name)}: shader {m.ShaderPath}; tex " + string.Join(",", m.Textures.Select(t => t.Type)));
        }
        return 0;
    }
}
