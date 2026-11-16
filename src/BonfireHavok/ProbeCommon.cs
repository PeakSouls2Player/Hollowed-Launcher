namespace BonfireHavok;
public static class ProbeCommon
{
    public static void Run(string chrDir)
    {
        var groups = new Dictionary<string, List<string>>();
        foreach (var path in Directory.GetFiles(chrDir, "c*.behbnd.dcx"))
        {
            string chr = Path.GetFileName(path)[..5];
            foreach (var f in SoulsFormats.BND4.Read(path).Files.Where(f => f.Name.EndsWith(".hkx")))
            {
                string n = Path.GetFileName(f.Name);
                if (n.StartsWith(chr)) n = "<own>" + n[5..];
                string key = n + " " + Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(f.Bytes.ToArray()))[..8];
                (groups.TryGetValue(key, out var l) ? l : groups[key] = new()).Add(chr);
            }
        }
        foreach (var g in groups.Where(g => !g.Key.StartsWith("<own>") || g.Value.Count > 1).OrderBy(g => g.Key))
            Console.WriteLine($"{g.Key}: {g.Value.Count} chrs ({string.Join(" ", g.Value.Take(12))}{(g.Value.Count > 12 ? " ..." : "")})");
        Console.WriteLine($"own-file variants: {groups.Count(g => g.Key.StartsWith("<own>"))}");
    }
}
