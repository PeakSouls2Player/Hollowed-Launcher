using SoulsFormats;

namespace GearPort;

/// <summary>
/// ring-survey OUT.tsv [--dsr-param P] [--ds3-reg P]: every DSR and DS3 ring (EquipParamAccessory) with its row fields and
/// its SpEffect rows' fields that differ from the paramdef default (game, ring id, name, part, field, value). Read-only;
/// input for the cross-game ring port (2026-11-10).
/// </summary>
public static class RingSurvey
{
    public static int Run(string[] args)
    {
        var a = Program.WithoutOptions(args);
        string outPath = a.Length > 1 ? a[1] : Path.Combine(Program.Paths["out"], "ring-survey.tsv");
        var lines = new List<string> { "game\tring\tname\tpart\tfield\tvalue" };
        string dsrParam = Program.Paths.GetValueOrDefault("dsr-param") ?? Path.Combine(Ds1ToDs3.Ds3From1.Dsr, "param", "GameParam", "GameParam.parambnd.dcx");
        foreach (var (game, gp) in new[] { ("dsr", GameParams.LoadDsr(dsrParam, Program.Paths["smithbox"])), ("ds3", GameParams.LoadDs3(Program.Paths["ds3-reg"], Program.Paths["smithbox"])) })
        {
            var acc = gp["EquipParamAccessory"]; var sp = gp["SpEffectParam"];
            foreach (var r in acc.Rows)
            {
                string name = gp.RowName("EquipParamAccessory", r.ID);
                foreach (var (f, v) in NonDefault(r)) lines.Add($"{game}\t{r.ID}\t{name}\taccessory\t{f}\t{v}");
                foreach (var c in r.Cells.Where(c => c.Def.InternalName.StartsWith("refId", StringComparison.OrdinalIgnoreCase)))
                {
                    int id = Convert.ToInt32(c.Value);
                    if (id <= 0 || sp[id] is not { } s) continue;
                    foreach (var (f, v) in NonDefault(s)) lines.Add($"{game}\t{r.ID}\t{name}\tsp{id}\t{f}\t{v}");
                    // chained effects (cycleOccurrenceSpEffectId, accumuOverflowEffectId, replaceSpEffectId...)
                    foreach (var cc in s.Cells.Where(cc => cc.Def.InternalName.EndsWith("SpEffectId", StringComparison.OrdinalIgnoreCase) || cc.Def.InternalName.EndsWith("EffectId", StringComparison.OrdinalIgnoreCase)))
                        if (Convert.ToInt32(cc.Value) is int cid and > 0 && cid != id && sp[cid] is { } s2)
                            foreach (var (f, v) in NonDefault(s2)) lines.Add($"{game}\t{r.ID}\t{name}\tsp{id}>{cc.Def.InternalName}>{cid}\t{f}\t{v}");
                }
            }
        }
        File.WriteAllLines(outPath, lines);
        Console.WriteLine($"ring survey: {lines.Count - 1} lines -> {outPath}");
        return 0;
    }

    static IEnumerable<(string, string)> NonDefault(PARAM.Row r)
    {
        foreach (var c in r.Cells)
        {
            string n = c.Def.InternalName;
            if (n.StartsWith("pad", StringComparison.OrdinalIgnoreCase) || n.StartsWith("unk", StringComparison.OrdinalIgnoreCase) || c.Def.DisplayType == PARAMDEF.DefType.dummy8) continue;
            string v = Convert.ToString(c.Value, System.Globalization.CultureInfo.InvariantCulture) ?? "";
            string d = Convert.ToString(c.Def.Default, System.Globalization.CultureInfo.InvariantCulture) ?? "";
            if (double.TryParse(v, System.Globalization.CultureInfo.InvariantCulture, out var dv) && double.TryParse(d, System.Globalization.CultureInfo.InvariantCulture, out var dd) && Math.Abs(dv - dd) < 1e-6) continue;
            if (v == d) continue;
            yield return (n, v);
        }
    }
}
