using SoulsFormats;
namespace BonfireCollection.Commands;
/// <summary>tpf-formats: DXGI format counts of DS3 character textures by suffix (_a, _n, _r, _s, ...).</summary>
public static class TpfFormats
{
    public static int Run(string[] args)
    {
        var counts = new SortedDictionary<string, int>();
        foreach (var path in Directory.GetFiles(Path.Combine(Program.DataDir, "chr"), "*.texbnd.dcx"))
            foreach (var f in BND4.Read(path).Files.Where(x => x.Name.EndsWith(".tpf")))
                foreach (var t in TPF.Read(f.Bytes).Textures)
                {
                    var dds = new DDS(t.Bytes);
                    string fmt = dds.header10 != null ? dds.header10.dxgiFormat.ToString() : dds.ddspf.dwFourCC;
                    string suffix = t.Name.Contains('_') ? t.Name[t.Name.LastIndexOf('_')..] : "-";
                    if (suffix.Length > 3) suffix = "other";
                    counts[$"{suffix} {fmt}"] = counts.GetValueOrDefault($"{suffix} {fmt}") + 1;
                }
        foreach (var (k, v) in counts.Where(c => c.Value > 2)) Console.WriteLine($"{k}: {v}");
        return 0;
    }
}
