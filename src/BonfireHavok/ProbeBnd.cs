namespace BonfireHavok;
public static class ProbeBnd
{
    public static void Run(string path)
    {
        IEnumerable<SoulsFormats.BinderFile> files;
        try { files = SoulsFormats.BND4.Read(path).Files; } catch { files = SoulsFormats.BND3.Read(path).Files; }
        var list = files.ToList();
        Console.WriteLine($"{Path.GetFileName(path)}: {list.Count} files");
        foreach (var g in list.GroupBy(f => Path.GetExtension(f.Name.Replace(".dcx", "")).ToLowerInvariant()))
        {
            var first = g.First();
            var fb = first.Bytes.ToArray();
            string head = System.Text.Encoding.ASCII.GetString(fb, 0, Math.Min(8, fb.Length)).Replace("\0", ".");
            Console.WriteLine($"  {g.Key,-8} x{g.Count(),5}  e.g. id {first.ID} {first.Name}  [{head}] {fb.Length} B");
            if (g.Count() <= 12) foreach (var x in g) Console.WriteLine($"      {x.ID} {x.Name} {x.Bytes.Length} B");
        }
    }
}
