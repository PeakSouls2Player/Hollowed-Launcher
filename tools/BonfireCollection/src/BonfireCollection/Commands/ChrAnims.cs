using System.Text.RegularExpressions;
using SoulsFormats;

namespace BonfireCollection.Commands;

/// <summary>
/// chr-anims cNNNN [--class humanoid]
/// Phase 0.5: the DS3 anibnd of a DS1 character. The shared DS3 enemy graphs (c9996/c9997, identical for all 103 DS3
/// enemies) select animations by slot; every slot is filled from Rules\anim-slots-{class}.tsv (regex on the slot name ->
/// DS1 animation IDs) and DS1 event animations move to DS3 event slots (Rules\anim-events-{class}.tsv). Inputs are the
/// outputs of chr-havok (DS3 Havok, DS1 numbering) and chr-tae (DS3 TAE, DS1 numbering). Each filled slot gets its own
/// hkx file (aCCC_SSSSSS, the name the graph's clip generators bind) and TAE entry (the DS1 animation's events) in every
/// weapon category the character has (falling back to category 0). Writes cNNNN.anibnd.dcx and anim-slots.tsv (every
/// slot: filled from what / empty) next to it.
/// </summary>
public static class ChrAnims
{
    public sealed record SlotRule(Regex Pattern, string Ds1, string Status, string Evidence);

    public static int Run(string[] args)
    {
        if (args.Length < 2) { Console.Error.WriteLine("usage: chr-anims cNNNN [--class humanoid]"); return 1; }
        string chr = args[1], cls = "humanoid";
        for (int i = 2; i < args.Length; i++) if (args[i] == "--class") cls = args[++i];
        string dir = Path.Combine(Program.BuildDir, "chr", chr);
        string rules = Path.Combine(AppContext.BaseDirectory, "Rules");

        var slotRules = Rows(Path.Combine(rules, $"anim-slots-{cls}.tsv")).Select(c => new SlotRule(new Regex(c[0]), c[1], c[2], c[3])).ToList();
        var events = Rows(Path.Combine(rules, $"anim-events-{cls}.tsv")).ToDictionary(c => int.Parse(c[0]), c => int.Parse(c[1]));
        var slots = new[] { "c9997", "c9996" }.SelectMany(g => File.ReadLines(Path.Combine(Program.DataDir, "survey", $"{g}-cmsg.tsv")))
            .Select(l => l.Split('\t')).Select(c => (Id: int.Parse(c[0]), Name: c[1])).Distinct().ToList();

        // DS1 material: converted animations (DS1 numbering, DS3 file names) and the converted TAE
        var hkx = Directory.GetFiles(Path.Combine(dir, "hkx"), "a*.hkx").ToDictionary(p => Path.GetFileNameWithoutExtension(p), File.ReadAllBytes);
        var tae = TAE.Read(Path.Combine(dir, $"{chr}.tae"));
        var taeById = tae.Animations.ToDictionary(a => a.ID);
        var categories = tae.Animations.Select(a => (int)(a.ID / 1000000)).Distinct().Order().ToList();
        // DS2 characters (--class ds2): their categories are DS2's action groups (65 attacks, 75 start-ups, 79 caught),
        // not weapon categories; DS3 enemies play category 0. Their attacks (category 65..69) fill the graph's attack
        // slots in order, and each takes the events (attack behaviours, cancel windows, sounds) of vanilla c1100's clip
        // in the same slot, timed to the DS2 clip's length (Rules\anim-slots-ds2.tsv for everything else).
        bool ds2 = cls == "ds2";
        Dictionary<long, float> ds2Length = new();
        if (ds2)
        {
            categories = new() { 0 };
            string lanmDir = Path.Combine(Ds1Collision.ModelDir, "ds2-chr", chr, "anims");
            if (Directory.Exists(lanmDir))
                foreach (string lf in Directory.GetFiles(lanmDir, "*.lanm"))
                {
                    var m = Regex.Match(Path.GetFileName(lf), @"^a(\d\d)_(\d\d)_(\d{4})");
                    if (!m.Success) continue;
                    using var br = new BinaryReader(File.OpenRead(lf));
                    br.ReadBytes(8); float fps = br.ReadSingle(); int frames = br.ReadInt32();
                    ds2Length[long.Parse(m.Groups[1].Value) * 1000000 + long.Parse(m.Groups[2].Value) * 10000 + long.Parse(m.Groups[3].Value)] = fps > 0 ? (frames - 1) / fps : 0;
                }
            var attacks = tae.Animations.Select(a => a.ID).Where(id => id / 1000000 is >= 65 and <= 69).Order().ToList();
            var attackSlots = slots.Where(s => Regex.IsMatch(s.Name, @"^Attack3\d{3}_CMSG$")).Select(s => s.Id).Distinct().Order().ToList();
            // more slots than DS2 attacks: they cycle (the c1100 AI asks for slots this enemy never had)
            for (int i = 0; i < attackSlots.Count && attacks.Count > 0; i++)
                slotRules.Insert(0, new SlotRule(new Regex($"^Attack{attackSlots[i]}_CMSG$"), attacks[i % attacks.Count].ToString(), "P", $"DS2 attack {attacks[i % attacks.Count]} (in order, cycled)"));
        }
        var c1100 = ds2 ? TAE.Read(BND4.Read(Path.Combine(Program.DataDir, "chr", "c1100.anibnd.dcx")).Files.First(f => f.Name.EndsWith(".tae")).Bytes).Animations.ToDictionary(a => a.ID) : new();

        // resolve an imported DS1 animation to the one holding the motion
        TAE.Animation? Source(long id)
        {
            for (int hop = 0; hop < 4 && taeById.TryGetValue(id, out var a); hop++)
            {
                if (a.MiniHeader is TAE.Animation.AnimMiniHeader.ImportOtherAnim o) { id = o.ImportFromAnimID; continue; }
                return hkx.ContainsKey(FileName(id)) ? a : null;
            }
            return null;
        }

        var outAnims = new SortedDictionary<long, (TAE.Animation Tae, byte[] Hkx, string From)>();
        void Put(long ds3Id, TAE.Animation src, string from)
        {
            if (outAnims.ContainsKey(ds3Id)) return;
            var a = new TAE.Animation(ds3Id, new TAE.Animation.AnimMiniHeader.Standard
            {
                IsLoopByDefault = src.MiniHeader is TAE.Animation.AnimMiniHeader.Standard { IsLoopByDefault: true },
            }, FileName(ds3Id) + ".hkt") { Events = new(), EventGroups = new() };
            var groups = new Dictionary<TAE.EventGroup, TAE.EventGroup>();
            foreach (var e in src.Events)
            {
                var ne = e.GetClone(false);
                if (e.Group != null)
                {
                    if (!groups.TryGetValue(e.Group, out var g)) { groups[e.Group] = g = new TAE.EventGroup(e.Group.GroupType); a.EventGroups.Add(g); }
                    ne.Group = g;
                }
                a.Events.Add(ne);
            }
            // DS2 attack: vanilla c1100's events for this slot, scaled from c1100's clip span to the DS2 clip's length
            if (ds2 && src.ID / 1000000 is >= 65 and <= 69 && c1100.TryGetValue(ds3Id % 1000000, out var t1100) && t1100.Events.Count > 0)
            {
                float span = t1100.Events.Max(e => e.EndTime), len = ds2Length.GetValueOrDefault(src.ID, span);
                float k = span > 0 && len > 0 ? len / span : 1;
                a.Events.Clear(); a.EventGroups.Clear();
                var groups1100 = new Dictionary<TAE.EventGroup, TAE.EventGroup>();
                foreach (var e in t1100.Events)
                {
                    var ne = e.GetClone(false);
                    ne.StartTime = e.StartTime * k; ne.EndTime = e.EndTime * k;
                    if (e.Group != null)
                    {
                        if (!groups1100.TryGetValue(e.Group, out var g)) { groups1100[e.Group] = g = new TAE.EventGroup(e.Group.GroupType); a.EventGroups.Add(g); }
                        ne.Group = g;
                    }
                    a.Events.Add(ne);
                }
                from += $" + c1100 events x{k:0.00}";
            }
            outAnims[ds3Id] = (a, hkx[FileName(src.ID)], from);
        }

        using var report = new StreamWriter(Path.Combine(dir, "anim-slots.tsv"));
        report.WriteLine("slot\tname\tcategory\tds1\tstatus\tevidence");
        int filled = 0, empty = 0;
        var used = new HashSet<long>();
        foreach (var (id, name) in slots.OrderBy(s => s.Id))
        {
            var rule = slotRules.FirstOrDefault(r => r.Pattern.IsMatch(name));
            bool any = false;
            if (rule != null)
                foreach (int cat in categories)
                {
                    string ids = rule.Pattern.Replace(name, rule.Ds1);   // "$1" rules carry the slot's own number
                    foreach (int ds1 in ids.Split(',').Select(int.Parse))
                    {
                        // a weapon category without its own clip plays the base category's (DS1 does the same)
                        var src = Source(cat * 1000000L + ds1) ?? Source(ds1);
                        if (src == null) continue;
                        Put(cat * 1000000L + id, src, $"a{src.ID / 1000000:00}_{src.ID % 1000000:0000}");
                        used.Add(src.ID);
                        report.WriteLine($"{id}\t{name}\t{cat}\t{src.ID}\t{rule.Status}\t{rule.Evidence}");
                        any = true;
                        break;
                    }
                }
            if (any) filled++;
            else if (events.ContainsValue(id) && categories.Any(cat => Source(cat * 1000000L + events.First(e => e.Value == id).Key) != null)) filled++; // an event slot, filled below
            else { empty++; report.WriteLine($"{id}\t{name}\t-\t-\t-\t{(rule == null ? "no rule" : "rule has no DS1 animation for this character")}"); }
        }

        // event animations: their DS3 event slot, every category
        foreach (var (ds1, ds3) in events)
            foreach (int cat in categories)
                if ((Source(cat * 1000000L + ds1) ?? Source(ds1)) is { } src) { Put(cat * 1000000L + ds3, src, $"a{cat:00}_{ds1:0000}"); used.Add(src.ID); report.WriteLine($"{ds3}\tevent\t{cat}\t{ds1}\tP\tRules/anim-events-{cls}.tsv"); }

        var unused = tae.Animations.Where(a => a.MiniHeader is not TAE.Animation.AnimMiniHeader.ImportOtherAnim && !used.Contains(a.ID)).Select(a => a.ID).ToList();

        // the binder, laid out like a vanilla DS3 enemy anibnd
        var donor = BND4.Read(Path.Combine(Program.DataDir, "chr", "c1100.anibnd.dcx"));
        var bnd = new BND4
        {
            Format = donor.Format, BigEndian = donor.BigEndian, Unicode = donor.Unicode, Extended = donor.Extended,
            Unk04 = donor.Unk04, Unk05 = donor.Unk05, Version = donor.Version, BitBigEndian = donor.BitBigEndian, Files = new(),
        };
        string root = $@"N:\FDP\data\INTERROOT_win64\chr\{chr}";
        bnd.Files.Add(new BinderFile(Binder.FileFlags.Flag1, 1000000, $@"{root}\hkx\skeleton.HKX", File.ReadAllBytes(Path.Combine(dir, "hkx", "skeleton.hkx"))));
        var outTae = new TAE
        {
            Format = tae.Format, BigEndian = false, Flags = tae.Flags, EventBank = tae.EventBank, ID = tae.ID,
            SkeletonName = tae.SkeletonName, SibName = tae.SibName, Animations = outAnims.Values.Select(v => v.Tae).ToList(),
        };
        bnd.Files.Add(new BinderFile(Binder.FileFlags.Flag1, 3000000, $@"{root}\tae\{chr}.tae", outTae.Write()));
        foreach (var (id, (_, bytes, _)) in outAnims)
            bnd.Files.Add(new BinderFile(Binder.FileFlags.Flag1, (int)(1000000000 + id), $@"{root}\hkx\{FileName(id)}.hkx", bytes));
        string outPath = Path.Combine(dir, $"{chr}.anibnd.dcx");
        bnd.Write(outPath, new DCX.DcxDfltCompressionInfo(DCX.DfltCompressionPreset.DCX_DFLT_10000_44_9));

        Console.WriteLine($"{chr} ({cls}): {slots.Count} graph slots: {filled} filled, {empty} empty; {outAnims.Count} DS3 animations ({categories.Count} categories) -> {outPath}");
        Console.WriteLine($"DS1 animations used {used.Count}, unused {unused.Count}: {string.Join(" ", unused.Take(40))}");
        return 0;
    }

    static string FileName(long id) => $"a{id / 1000000:000}_{id % 1000000:000000}";

    static IEnumerable<string[]> Rows(string path) =>
        File.ReadLines(path).Where(l => l.Length > 0 && !l.StartsWith('#')).Select(l => l.Split('\t'));
}
