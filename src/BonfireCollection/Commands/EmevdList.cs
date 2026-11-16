using SoulsFormats;

namespace BonfireCollection.Commands;

/// <summary>emevd-list FILE [FILTER]: every instruction of an EMEVD by DS3 EMEDF name with its 32-bit argument values;
/// FILTER keeps instructions whose name contains it (e.g. Cutscene, Fade, Warp).</summary>
public static class EmevdList
{
    public static int Run(string[] args)
    {
        var e = EMEVD.Read(args[1]); var d3 = new Emedf("ds3");
        string? filter = args.Length > 2 ? args[2] : null;
        var counts = new SortedDictionary<string, int>();
        foreach (var ev in e.Events)
            for (int i = 0; i < ev.Instructions.Count; i++)
            {
                var ins = ev.Instructions[i];
                string name = d3.ByKey.TryGetValue((ins.Bank, ins.ID), out var def) ? def.Name : $"?{ins.Bank}[{ins.ID}]";
                counts[name] = counts.GetValueOrDefault(name) + 1;
                if (filter != null && !name.Contains(filter, StringComparison.OrdinalIgnoreCase)) continue;
                if (filter == null && ev.ID != 0) continue;
                string vals = def == null ? "" : string.Join(", ", def.Args.Zip(Emedf.Offsets(def)).Where(x => x.Second + Emedf.Size(x.First.Type) <= ins.ArgData.Length)
                    .Select(x => x.First.Name + "=" + Value(ins.ArgData, x.Second, x.First.Type)));
                if (ins.Bank == 2000 && ins.ArgData.Length > 8)   // Initialize (Common) Event: every int argument
                    vals += " args " + string.Join(",", Enumerable.Range(0, ins.ArgData.Length / 4).Select(j => BitConverter.ToInt32(ins.ArgData, j * 4)));
                Console.WriteLine($"event {ev.ID} #{i} {ins.Bank}[{ins.ID}] {name}({vals})");
            }
        if (filter == null) Console.WriteLine("instruction counts: " + string.Join(", ", counts.Select(c => $"{c.Key} x{c.Value}")));
        return 0;
    }

    static string Value(byte[] a, int o, int type) => type switch
    {
        0 => a[o].ToString(), 3 => ((sbyte)a[o]).ToString(), 1 => BitConverter.ToUInt16(a, o).ToString(), 4 => BitConverter.ToInt16(a, o).ToString(),
        2 => BitConverter.ToUInt32(a, o).ToString(), 6 => BitConverter.ToSingle(a, o).ToString(), _ => BitConverter.ToInt32(a, o).ToString(),
    };
}
