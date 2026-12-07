using SoulsFormats;
namespace BonfireCollection.Commands;
/// <summary>objbnd-survey: DS3 objbnd file-ID/extension patterns (which kinds of files an object binder holds).</summary>
public static class ObjbndSurvey
{
    public static int Run(string[] args)
    {
        var patterns = new SortedDictionary<string, List<string>>();
        foreach (var path in Directory.GetFiles(Path.Combine(Program.DataDir, "obj"), "*.objbnd.dcx"))
        {
            var bnd = BND4.Read(path);
            string key = string.Join(" ", bnd.Files.Select(f => $"{f.ID}{Path.GetExtension(f.Name.Replace(".dcx", "")).ToLowerInvariant()}").Order());
            (patterns.TryGetValue(key, out var l) ? l : patterns[key] = new()).Add(Path.GetFileName(path)[..7]);
        }
        foreach (var (k, v) in patterns.OrderByDescending(p => p.Value.Count).Take(15)) Console.WriteLine($"{v.Count,4}  {k}   e.g. {string.Join(" ", v.Take(4))}");
        return 0;
    }
}
