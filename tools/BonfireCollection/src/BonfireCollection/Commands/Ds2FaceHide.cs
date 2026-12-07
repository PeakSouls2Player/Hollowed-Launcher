using Lordran.Tools.Formats;

namespace BonfireCollection.Commands;

/// <summary>
/// ds2-face-hide [--probe ID ...]: which DS2 helms hide the wearer's face in DS2 itself, for the DS3 port's face masks
/// (GearPort fit-ds3-armor-masks reads the TSV). DS2 decides it per piece in EquipInterfereParam (ArmorParam.interfereId):
/// cullingGroupNN_0 (male) set = the piece culls body group NN. --probe prints the groups each listed DS2 ArmorParam id sets,
/// to find the face group(s); without it, writes Rules\ds2-face-hide.tsv (ds3Row, ds2 armour id, groups) for every head row
/// of Rules\ds2-armor-rows.tsv.
/// </summary>
public static class Ds2FaceHide
{
    public static int Run(string[] args)
    {
        var ds2 = ParamStore.LoadDs2(ExtractDs2.DefaultGame, Ds2Collision.DefaultData);
        var ap = ds2.Params["ArmorParam"];
        var ip = ds2.Params.Keys.FirstOrDefault(k => k.Contains("Interfere", StringComparison.OrdinalIgnoreCase)) is { } key ? ds2.Params[key] : null;
        if (ip == null) { Console.Error.WriteLine("no interfere param in the DS2 regulation: " + string.Join(",", ds2.Params.Keys.Take(80))); return 1; }
        IEnumerable<int> Groups(int armorId)
        {
            var a = ap.Rows.FirstOrDefault(r => r.ID == armorId);
            if (a == null) yield break;
            int iid = Convert.ToInt32(a["interfereId"]!.Value);
            var row = ip.Rows.FirstOrDefault(r => r.ID == iid);
            if (row == null) yield break;
            for (int g = 0; g < 64; g++) if (row[$"cullingGroup{g:00}_0"] is { } c && Convert.ToInt32(c.Value) != 0) yield return g;
        }
        int pi = Array.IndexOf(args, "--probe");
        if (pi > 0)
        {
            foreach (var s in args.Skip(pi + 1))
                if (int.TryParse(s, out int id))
                    Console.WriteLine($"{id}\t{ds2.RowName("ArmorParam", id)}\tinterfere {ap.Rows.FirstOrDefault(r => r.ID == id)?["interfereId"]?.Value}\tgroups {string.Join(",", Groups(id))}");
            return 0;
        }
        var lines = new List<string> { "# ds3Row\tds2Armor\tgroups (EquipInterfereParam cullingGroupNN_0 set)" };
        foreach (var l in File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Rules", "ds2-armor-rows.tsv")).Where(l => l.Length > 0 && !l.StartsWith('#')))
        {
            var c = l.Split('\t');
            if (c.Length < 3 || c[2] != "0") continue;
            lines.Add($"{c[1]}\t{c[0]}\t{string.Join(",", Groups(int.Parse(c[0])))}");
        }
        File.WriteAllLines(@"C:\Modding\BonfireCollection\src\BonfireCollection\Rules\ds2-face-hide.tsv", lines);
        Console.WriteLine($"ds2-face-hide: {lines.Count - 1} DS2 helms -> Rules\\ds2-face-hide.tsv");
        return 0;
    }
}
