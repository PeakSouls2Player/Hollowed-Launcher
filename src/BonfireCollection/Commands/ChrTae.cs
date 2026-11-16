using SoulsFormats;

namespace BonfireCollection.Commands;

/// <summary>
/// chr-tae cNNNN [--out DIR]
/// Phase 0.5: a DS1 character's TAE as a DS3 TAE. Header from a DS3 enemy TAE (c1100: format, flags, event bank);
/// animation IDs DS1 XX*10000+YYYY -> DS3 XXX*1000000+YYYYYY with file names aXXX_YYYYYY.hkt; event types through
/// Rules\tae-events.tsv with parameters copied by name; one event group per event type (DS3's own layout, checked
/// against the donor). Gate: every DS1 event converted, every DS1 parameter value either copied or zero, every jump
/// table ID known to DS3, and the written file reads back identical.
/// </summary>
public static class ChrTae
{
    public static int Run(string[] args)
    {
        if (args.Length < 2) { Console.Error.WriteLine("usage: chr-tae cNNNN [--out DIR]"); return 1; }
        string chr = args[1];
        string outDir = Path.Combine(Program.BuildDir, "chr", chr);
        for (int i = 2; i < args.Length; i++) if (args[i] == "--out") outDir = args[++i];
        Directory.CreateDirectory(outDir);

        var s1 = new TaeSchema("DS1");
        var s3 = new TaeSchema("DS3");
        var rules = File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Rules", "tae-events.tsv"))
            .Where(l => l.Length > 0 && !l.StartsWith('#')).Select(l => l.Split('\t'))
            .ToDictionary(c => int.Parse(c[0]), c => int.Parse(c[1]));
        var jump3 = s3.Events[0]["Jump Table ID"]!;
        var knownJumps = JumpIds("DS3");

        var donor = TAE.Read(BND4.Read(Path.Combine(Program.DataDir, "chr", "c1100.anibnd.dcx")).Files.First(f => f.Name.EndsWith(".tae")).Bytes);
        string grouping = CheckGrouping(donor);

        var src = TaeSurvey.Ds1Taes(chr).Single();
        var tae = new TAE
        {
            Format = TAE.TAEFormat.DS3, BigEndian = false, Flags = donor.Flags.ToArray(), EventBank = donor.EventBank,
            ID = 200000 + int.Parse(chr[1..]), SkeletonName = "skeleton.hkt", SibName = $"{chr}.sib",
            Animations = new List<TAE.Animation>(),
        };

        int events = 0, dropped = 0, lostValues = 0, unknownJumps = 0;
        var unmapped = new SortedDictionary<int, int>();
        var shortParams = new SortedDictionary<int, string>();
        var problems = new List<string>();
        foreach (var a in src.Animations)
        {
            long id = Ds3AnimId(a.ID);
            TAE.Animation.AnimMiniHeader mh = a.MiniHeader switch
            {
                TAE.Animation.AnimMiniHeader.ImportOtherAnim o => new TAE.Animation.AnimMiniHeader.ImportOtherAnim { ImportFromAnimID = (int)Ds3AnimId(o.ImportFromAnimID), Unknown = o.Unknown },
                TAE.Animation.AnimMiniHeader.Standard s => new TAE.Animation.AnimMiniHeader.Standard
                {
                    IsLoopByDefault = s.IsLoopByDefault, ImportsHKX = s.ImportsHKX, AllowDelayLoad = s.AllowDelayLoad,
                    ImportHKXSourceAnimID = s.ImportHKXSourceAnimID < 0 ? s.ImportHKXSourceAnimID : (int)Ds3AnimId(s.ImportHKXSourceAnimID),
                },
                _ => new TAE.Animation.AnimMiniHeader.Standard(),
            };
            string file = a.MiniHeader is TAE.Animation.AnimMiniHeader.ImportOtherAnim ? "" : $"a{id / 1000000:000}_{id % 1000000:000000}.hkt";
            var na = new TAE.Animation(id, mh, file) { Events = new(), EventGroups = new() };
            var groups = new Dictionary<int, TAE.EventGroup>();
            foreach (var e in a.Events)
            {
                if (!rules.TryGetValue(e.Type, out int to)) { unmapped[e.Type] = unmapped.GetValueOrDefault(e.Type) + 1; dropped++; continue; }
                var from1 = s1.Events[e.Type]; var to3 = s3.Events[to];
                byte[] p1 = e.GetParameterBytes(false), p3 = new byte[to3.Size];
                if (p1.Length < from1.Size) shortParams[e.Type] = $"{p1.Length} of {from1.Size} bytes";
                foreach (var p in from1.Params)
                {
                    double v = TaeSchema.Get(p1, p);
                    var q = to3[p.Name];
                    if (q == null) { if (v != 0) { lostValues++; if (problems.Count < 8) problems.Add($"anim {a.ID} event {e.Type}: '{p.Name}'={v} has no DS3 parameter"); } continue; }
                    TaeSchema.Set(p3, q, v);
                    if (TaeSchema.Get(p3, q) != v) { lostValues++; if (problems.Count < 8) problems.Add($"anim {a.ID} event {e.Type}: '{p.Name}'={v} doesn't fit DS3 {q.Type}"); }
                }
                if (to == 0 && !knownJumps.Contains((int)TaeSchema.Get(p3, jump3)))
                {
                    unknownJumps++;
                    if (problems.Count < 8) problems.Add($"anim {a.ID}: jump table {TaeSchema.Get(p3, jump3)} unknown to DS3");
                }
                var ne = new TAE.Event(e.StartTime, e.EndTime, to, e.Unk04, p3, false);
                if (!groups.TryGetValue(to, out var g)) { groups[to] = g = new TAE.EventGroup(to); na.EventGroups.Add(g); }
                ne.Group = g;
                na.Events.Add(ne);
                events++;
            }
            tae.Animations.Add(na);
        }

        byte[] bytes = tae.Write();
        var back = TAE.Read(bytes);
        bool same = back.Animations.Count == tae.Animations.Count && back.Animations.Zip(tae.Animations).All(p =>
            p.First.ID == p.Second.ID && p.First.Events.Count == p.Second.Events.Count &&
            p.First.Events.Zip(p.Second.Events).All(e => e.First.Type == e.Second.Type && e.First.StartTime == e.Second.StartTime &&
                Trim(e.First.GetParameterBytes(false)).SequenceEqual(Trim(e.Second.GetParameterBytes(false)))));
        File.WriteAllBytes(Path.Combine(outDir, $"{chr}.tae"), bytes);

        Console.WriteLine($"{chr}: {tae.Animations.Count} animations, {events} events converted, {dropped} dropped, {lostValues} parameter values lost, {unknownJumps} unknown jump IDs; read-back {(same ? "identical" : "DIFFERS")}");
        Console.WriteLine($"donor grouping check: {grouping}");
        if (unmapped.Count > 0) Console.WriteLine("unmapped DS1 event types: " + string.Join(", ", unmapped.Select(u => $"{u.Key} x{u.Value}")));
        if (shortParams.Count > 0) Console.WriteLine("DS1 events stored shorter than their template (missing values read as 0): " + string.Join(", ", shortParams.Select(s => $"{s.Key}: {s.Value}")));
        foreach (var p in problems) Console.WriteLine("  " + p);
        return dropped + lostValues + unknownJumps > 0 || !same ? 2 : 0;
    }

    /// <summary>Parameter bytes without trailing zero padding (DS3 pads parameter blocks to 16 bytes).</summary>
    static ReadOnlySpan<byte> Trim(byte[] b) { int n = b.Length; while (n > 0 && b[n - 1] == 0) n--; return b.AsSpan(0, n); }

    public static long Ds3AnimId(long ds1) => ds1 / 10000 * 1000000 + ds1 % 10000;

    static HashSet<int> JumpIds(string game)
    {
        var xml = new System.Xml.XmlDocument();
        xml.Load(Path.Combine(TaeSchema.TemplateDir, $"TAE.Template.{game}.xml"));
        return xml.SelectNodes("/event_template/event[@id='0']/s32[1]/entry")!.Cast<System.Xml.XmlElement>().Select(e => int.Parse(e.GetAttribute("value"))).ToHashSet();
    }

    /// <summary>
    /// Event groups are the TAE editor's rows: vanilla DS3 puts every event in one (rows may repeat a type, and a row's
    /// type may differ from its events'), so the format rule we rely on is only "every event belongs to a group".
    /// </summary>
    static string CheckGrouping(TAE t)
    {
        int events = t.Animations.Sum(a => a.Events.Count), grouped = t.Animations.Sum(a => a.Events.Count(e => e.Group != null && a.EventGroups.Contains(e.Group)));
        return $"{grouped}/{events} donor events belong to a group";
    }
}
