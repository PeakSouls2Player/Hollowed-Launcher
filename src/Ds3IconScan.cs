namespace GearPort;

/// <summary>ds3-iconid-scan LO HI [--ds3-rows-reg BDT]: every DS3 param row whose icon field (name contains "icon", case
/// ignored) holds a value in [LO, HI] (2026-11-16, spell-look: who uses sheets 08000 / 09000). Read-only.</summary>
public static class Ds3IconScan
{
    public static int Run(string[] args)
    {
        var pos = Program.WithoutOptions(args);
        int lo = int.Parse(pos[1]), hi = int.Parse(pos[2]);
        var g = GameParams.LoadDs3(Program.Paths.GetValueOrDefault("ds3-rows-reg") ?? Program.Paths["ds3-reg"], Program.Paths["smithbox"]);
        var hits = new List<string>();
        foreach (var (name, p) in g.Params.OrderBy(kv => kv.Key))
            foreach (var r in p.Rows)
                foreach (var c in r.Cells.Where(c => c.Def.InternalName.Contains("icon", StringComparison.OrdinalIgnoreCase)))
                {
                    if (c.Value is byte[] || c.Value is string) continue;
                    long v = Convert.ToInt64(c.Value);
                    if (v >= lo && v <= hi) hits.Add($"{name}\t{r.ID}\t{g.RowName(name, r.ID)}\t{c.Def.InternalName}={v}");
                }
        foreach (var h in hits.Take(200)) Console.WriteLine(h);
        Console.WriteLine($"{hits.Count} cells with an icon value in [{lo}, {hi}]");
        return 0;
    }
}
