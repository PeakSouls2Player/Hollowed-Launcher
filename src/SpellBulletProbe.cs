using SoulsFormats;
using static GearPort.Cells;

namespace GearPort;

/// <summary>spell-bullet-probe: for every spell DS3 and DS2 share by name, the DS3 bullet chain next to the DS2 spell's
/// bullets (BulletParam rows of its 10,000-id block, in id order), field by field → out/ds2/spell-bullet-probe.tsv. Used to
/// build and check the DS3 ↔ DS2 bullet field map (units, which DS2 field holds what).</summary>
public static class SpellBulletProbe
{
    static readonly string[] F3 = ["life", "dist", "initVellocity", "accelTime", "accelInRange", "maxVellocity", "minVellocity", "gravityInRange",
        "homingAngle", "homingBeginDist", "homingStopRange", "hitRadius", "hitRadiusMax", "spreadTime", "expDelay", "numShoot", "shootAngle", "shootAngleInterval", "shootInterval", "isPenetrate"];

    public static int Run()
    {
        var ds3 = GameParams.LoadDs3(Program.Paths["ds3-reg"], Program.Paths["smithbox"]);
        var text = ItemText.FromBinders(Program.Paths["ds3-msg"]);
        var ds2 = GameParams.LoadDs2(Program.Paths["ds2-reg"], Program.Paths["smithbox"]);
        var ds2ByName = ds2["SpellParam"].Rows.Select(r => (r.ID, Name: ds2.RowName("ItemParam", r.ID))).Where(t => t.Name != "")
            .GroupBy(t => t.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().ID, StringComparer.OrdinalIgnoreCase);
        var f2 = ds2["BulletParam"].Rows.FirstOrDefault()?.Cells.Where(c => !c.Def.InternalName.StartsWith("pad") && c.Def.DisplayType != PARAMDEF.DefType.dummy8)
                     .Select(c => c.Def.InternalName).ToList() ?? [];
        var lines = new List<string> { "spell\tgame\tid\t" + string.Join("\t", F3) + "\t|\t" + string.Join("\t", f2) };
        foreach (var m in ds3["Magic"].Rows)
        {
            string name = text.Get(10, m.ID);
            if (name == "" || !ds2ByName.TryGetValue(name, out int d2)) continue;
            foreach (var b in DsrSpells.Ds3Chain(ds3, m))
                lines.Add($"{name}\tDS3\t{b.ID}\t" + string.Join("\t", F3.Select(f => Has(b, f) ? Get(b, f).ToString("0.###") : "")));
            foreach (var b in ds2["BulletParam"].Rows.Where(r => r.ID >= d2 && r.ID < d2 + 10000).OrderBy(r => r.ID))
                lines.Add($"{name}\tDS2\t{b.ID}\t" + string.Join("\t", F3.Select(_ => "")) + "\t|\t" + string.Join("\t", f2.Select(f => Get(b, f).ToString("0.###"))));
        }
        string path = Path.Combine(Program.Paths["out"], "ds2", "spell-bullet-probe.tsv");
        File.WriteAllLines(path, lines);
        Console.WriteLine($"spell-bullet-probe: {lines.Count - 1} rows → {path}");
        return 0;
    }
}
