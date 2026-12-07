using SoulsFormats;

namespace BonfireCollection.Commands;

/// <summary>
/// tae-survey [cNNNN ...]: DS1 TAE event types used by the given DS1 characters (default: every DSR chr), with their
/// template names and parameters, next to the DS3 event of the same type number and any DS3 event of the same name.
/// Input for the DS1 -> DS3 event rule table (Rules\tae-events.tsv).
/// </summary>
public static class TaeSurvey
{
    public const string DsrChr = @"C:\Program Files (x86)\Steam\steamapps\common\DARK SOULS REMASTERED\chr";

    public static int Run(string[] args)
    {
        var s1 = new TaeSchema("DS1");
        var s3 = new TaeSchema("DS3");
        var chrs = args.Length > 1 ? args[1..].ToList() : Directory.GetFiles(DsrChr, "c*.anibnd.dcx").Select(p => Path.GetFileName(p)[..5]).ToList();

        var used = new SortedDictionary<int, (int Events, HashSet<string> Chrs)>();
        foreach (string chr in chrs)
            foreach (var tae in Ds1Taes(chr))
                foreach (var a in tae.Animations)
                    foreach (var e in a.Events)
                    {
                        if (!used.TryGetValue(e.Type, out var u)) used[e.Type] = u = (0, new HashSet<string>());
                        used[e.Type] = (u.Events + 1, u.Chrs);
                        u.Chrs.Add(chr);
                    }

        string P(TaeSchema.EventType? t) => t == null ? "-" : $"{t.Name}({string.Join(", ", t.Params.Select(p => $"{p.Type} {p.Name}"))})";
        foreach (var (type, (count, set)) in used)
        {
            s1.Events.TryGetValue(type, out var e1);
            s3.Events.TryGetValue(type, out var e3);
            var byName = e1 == null ? null : s3.Events.Values.FirstOrDefault(x => x.Name == e1.Name && x.Id != type);
            Console.WriteLine($"{type,5} x{count,6} in {set.Count,3} chrs\n      DS1 {P(e1)}\n      DS3 {P(e3)}{(byName != null ? $"\n      DS3 same name: {byName.Id}" : "")}");
        }
        return 0;
    }

    public static IEnumerable<TAE> Ds1Taes(string chr)
    {
        string path = Path.Combine(DsrChr, chr + ".anibnd.dcx");
        if (!File.Exists(path)) yield break;
        foreach (var f in BND3.Read(path).Files.Where(f => f.Name.EndsWith(".tae", StringComparison.OrdinalIgnoreCase)))
            yield return TAE.Read(f.Bytes);
    }
}
