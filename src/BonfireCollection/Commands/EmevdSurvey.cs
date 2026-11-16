using SoulsFormats;

namespace BonfireCollection.Commands;

/// <summary>
/// emevd-survey mAA_BB_00_00: every instruction the map's DS1 EMEVD uses, with its DS1 name and how it lines up in
/// DS3: same bank/id and same name (direct), same name elsewhere (moved), or no DS3 instruction of that name.
/// Input for Rules\emevd-instructions.tsv.
/// </summary>
public static class EmevdSurvey
{
    public const string DsrEvent = @"C:\Program Files (x86)\Steam\steamapps\common\DARK SOULS REMASTERED\event";

    public static int Run(string[] args)
    {
        var d1 = new Emedf("ds1"); var d3 = new Emedf("ds3");
        var byName3 = d3.ByKey.Values.GroupBy(i => i.Name).ToDictionary(g => g.Key, g => g.First());
        var used = new SortedDictionary<(int, int), int>();
        foreach (string map in args[1..])
            foreach (var e in EMEVD.Read(Path.Combine(DsrEvent, map + ".emevd.dcx")).Events)
                foreach (var i in e.Instructions) used[(i.Bank, i.ID)] = used.GetValueOrDefault((i.Bank, i.ID)) + 1;
        int direct = 0, moved = 0, none = 0;
        foreach (var ((bank, id), n) in used)
        {
            d1.ByKey.TryGetValue((bank, id), out var a);
            string name = a?.Name ?? "?";
            string how;
            if (d3.ByKey.TryGetValue((bank, id), out var b) && b.Name == name) { how = "direct" + (b.Args.Count != a!.Args.Count ? $" (args {a.Args.Count}->{b.Args.Count})" : ""); direct++; }
            else if (byName3.TryGetValue(name, out var c)) { how = $"moved to {c.Bank}[{c.Id}]"; moved++; }
            else { how = "NONE" + (b != null ? $" (DS3 {bank}[{id}] is '{b.Name}')" : ""); none++; }
            Console.WriteLine($"{bank,4}[{id,3}] x{n,3}  {name,-50} {how}");
        }
        Console.WriteLine($"\n{used.Count} instructions: {direct} direct, {moved} moved, {none} without a DS3 equivalent by name");
        return 0;
    }
}
