using System.Globalization;
using System.Text;
using GearPort.Movesets;
using SoulsFormats;

namespace GearPort.MovesetsDs3;

/// <summary>
/// Shared machinery for source movesets in DS3 (research /home/user/research/ds3-target-movesets.md):
/// <list type="bullet">
/// <item><b>Categories (C1)</b>: a ported moveset is a NEW DS3 animation category C used as the weapon's
/// spAtkCategory (the override TAE aC, looked up before the class TAE a{wepmotionCategory}, which keeps idle / guard /
/// movement and everything the source does not replace). C comes from out/ds3/movesets/categories.tsv (append-only,
/// keyed by the source moveset; new keys numbered in sorted order) and from the free numbers: no TAE, no clip, no
/// behaviour clip generator and no param value uses them in vanilla (<see cref="FreeCategories"/>: 268-299 first, then
/// 400-999).</item>
/// <item><b>Entries (C2)</b>: aC holds, per ported slot, a Standard entry playing the converted clip aCCC_LLLLLL.hkx (or, when
/// another slot already converted the same source clip, a Standard entry with ImportsHKX = that clip, as vanilla's a158
/// does with a025 clips), and ImportOtherAnim entries for every entry of the template weapon's own override TAE that the
/// port does not replace (its weapon art, special heavies), so the template's art keeps working.</item>
/// <item><b>Events (C3, <see cref="BuildEvents"/>)</b>: hit windows and cancel windows (JumpTables) come from the
/// source; everything else (sounds, effects, trails, input buffering, the hit parameters with the template's behaviour
/// judge ids) is the DS3 template entry's, time-warped piecewise linearly so its hit window lands on the source's.</item>
/// <item><b>Registration (C4)</b>: every aC entry is registered in the behaviour (<see cref="Ds3Behavior"/>); an entry whose
/// animation id has no weapon CMSG cannot be played and is dropped (logged).</item>
/// <item><b>Files (C5)</b>: chr/c0000.anibnd.dcx gets tae\aCCC.tae (id 5000000 + C); chr/c0000_a9x.anibnd.dcx gets the clips
/// (id 1000000000 + C·10⁶ + L; the split archives are joined at load, file 6000xxx's note "joined into the 4000000 range",
/// a9x already mixes categories 090-219 and 300-316); chr/c0000.behbnd.dcx the registration. Everything else in those
/// binders is copied unchanged.</item>
/// </list>
/// </summary>
public static class Ds3MovesetCore
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    public static string F(double v, string fmt = "0.###") => v.ToString(fmt, Inv);
    public static string Ds3ChrIn() => Program.Paths.TryGetValue("ds3-chr", out var p) ? p : Path.Combine(Program.Paths["data"], "ds3", "chr");
    public static string Dir { get { string d = Path.Combine(Program.Paths["out"], "ds3", "movesets"); Directory.CreateDirectory(d); return d; } }
    public static string ChrOut { get { string d = Path.Combine(Program.Paths["out"], "ds3", "chr"); Directory.CreateDirectory(d); return d; } }
    public const string ClipArchive = "c0000_a9x";
    public const int TaeFileBase = 5_000_000, ClipFileBase = 1_000_000_000;

    // ------------------------------------------------------------------ categories (C1)

    /// <summary>Category numbers vanilla does not use anywhere (TAE files, clip files, behaviour clip generators, param
    /// values of wepmotionCategory / spAtkCategory / hold ids), in allocation order.</summary>
    /// <summary>run 16: the highest weapon animation category DS3 plays. In-game sweep 2026-11-10: 268-295 play, every category
    /// tested from 296 up crashed on the first R1 (296, 299, 401, 409, 410, 421-534: DarkSoulsIII.exe+0xf1745b) or played another
    /// category (496, 600, 602). Nothing above it is ever written (hard error in <see cref="Assemble"/> / <see cref="SaveFront"/>).</summary>
    public const int MaxCategory = 295;

    /// <summary>2026-12-03 (test option <c>--ds3-extra-categories N[,N]</c>, default none): category numbers above
    /// <see cref="MaxCategory"/> a build may use. Static disassembly (run 16, scratch\everyitem\run16\exe-bound\NOTES.md) puts
    /// DS3's real bound in the behaviour, not in the number: every attack selector (CMSG) indexes its clips with a signed
    /// byte, so no selector may hold more than <see cref="Ds3Behavior.MaxCmsgChildren"/> (checked in <see cref="Assemble"/>
    /// for every selector). 296+ crashed in runs 12-15 only in builds with 41 selectors over 128; whether a number above 295
    /// plays in a build with every selector at 127 or fewer is what this option tests (no in-game proof yet).</summary>
    public static HashSet<int> ExtraCategories => (Program.Paths.GetValueOrDefault("ds3-extra-categories", "") ?? "")
        .Split(',', '+', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse)
        .Select(c => c > MaxCategory && c <= 999 ? c : throw new InvalidDataException($"--ds3-extra-categories {c}: must be {MaxCategory + 1}-999")).ToHashSet();

    /// <summary>2026-12-03 (--variants 1): the level / infusion rows of a weapon (id + 1 .. id + 9999, DS3's id + 100·k +
    /// level), which must play the same category as the base row; a build on top of an installed regulation (whose infusion
    /// rows were cloned before) sets them too. Default off: only the base row.</summary>
    public static IEnumerable<SoulsFormats.PARAM.Row> Variants(SoulsFormats.PARAM wp, int id) =>
        Program.Paths.GetValueOrDefault("variants") == "1" ? wp.Rows.Where(r => r.ID > id && r.ID < id + 10_000) : [];

    /// <summary>A weapon animation category a build may write: 0-<see cref="MaxCategory"/>, or one of
    /// <see cref="ExtraCategories"/>.</summary>
    public static bool Allowed(int c) => c <= MaxCategory || ExtraCategories.Contains(c);

    /// <summary>run 16: weapons left on their template moveset because no category <= <see cref="MaxCategory"/> was free, per
    /// front-end, written to out/ds3/movesets/fallbacks-&lt;front&gt;.tsv.</summary>
    public static void WriteFallbacks(string front, IEnumerable<(int Ds3Id, string Name, string Key)> rows, string? reason = null)
    {
        var sb = new StringBuilder("ds3Id\tname\treason\tkey\n");
        foreach (var r in rows) sb.Append($"{r.Ds3Id}\t{r.Name}\t{reason ?? $"no DS3 animation category <= {MaxCategory} free: keeps the template moveset"}\t{r.Key}\n");
        File.WriteAllText(Path.Combine(Dir, $"fallbacks-{front}.tsv"), sb.ToString());
    }

    /// <summary>run 16: the slot plan, Rules/moveset-slots-ds3.tsv (or --slot-plan FILE; --slot-plan none = the old
    /// first-come allocation). Only the 28 categories 268-<see cref="MaxCategory"/> play, so the plan names which ported
    /// movesets get one (the item-unique ones); every other ported weapon keeps its plain DS3 class moveset.</summary>
    public sealed record SlotPlan(string Path, List<(int Category, string Front, int Ds3Id, string Name)> Rows);
    public const string SlotPlanFallback = "no DS3 animation category in the slot plan (Rules/moveset-slots-ds3.tsv): keeps the class moveset";

    public static SlotPlan? LoadSlotPlan()
    {
        string p = Program.Paths.GetValueOrDefault("slot-plan", System.IO.Path.Combine(AppContext.BaseDirectory, "Rules", "moveset-slots-ds3.tsv"));
        if (p == "none" || !File.Exists(p)) return null;
        var rows = new List<(int, string, int, string)>();
        foreach (var l in File.ReadLines(p).Where(l => l.Length > 0 && !l.StartsWith('#')))
        {
            var c = l.Split('\t');
            if (c.Length < 4 || c[0] == "category") continue;
            int cat = int.Parse(c[0]);
            if (cat < 268 || !Allowed(cat)) throw new InvalidDataException($"slot plan {p}: category {cat} is outside 268-{MaxCategory} (and not in --ds3-extra-categories)");
            rows.Add((cat, c[1], int.Parse(c[2]), c[3]));
        }
        foreach (var g in rows.GroupBy(r => r.Item1).Where(g => g.Select(r => r.Item2).Distinct().Count() > 1))
            throw new InvalidDataException($"slot plan {p}: category {g.Key} is given to two fronts");
        foreach (var g in rows.GroupBy(r => (r.Item2, r.Item3)).Where(g => g.Count() > 1))
            throw new InvalidDataException($"slot plan {p}: weapon {g.Key.Item2} is listed twice");
        return new SlotPlan(p, rows);
    }

    /// <summary>run 16: allocation by the slot plan. Clears this front's entries and every planned category from the table,
    /// then gives each planned live weapon its category (weapons sharing one moveset key may share one). Planned categories
    /// must be free (not used by vanilla) or ours already. Returns log lines.</summary>
    public static List<string> ApplySlotPlan(SlotPlan plan, string front, CategoryTable cats, IEnumerable<(int Ds3Id, string Key, string Label)> live, List<int> free)
    {
        var log = new List<string>();
        var planCats = plan.Rows.Where(r => r.Front == front || r.Front == "special").Select(r => r.Category).ToHashSet();   // the other front's planned numbers stay theirs
        var allowed = free.Concat(cats.ByCat.Keys).ToHashSet();
        foreach (int c in planCats) if (!allowed.Contains(c)) throw new InvalidDataException($"slot plan: category {c} is used by vanilla DS3 (not free)");
        var mineCats = plan.Rows.Where(r => r.Front == front).Select(r => r.Category).ToHashSet();   // specials' numbers are cleared by the front that holds them
        foreach (var kv in cats.ByCat.Where(kv => kv.Value.Source == front || mineCats.Contains(kv.Key)).ToList())
        {
            cats.ByCat.Remove(kv.Key);
            if (cats.ByKey.TryGetValue(kv.Value.Key, out int c0) && c0 == kv.Key) cats.ByKey.Remove(kv.Value.Key);
        }
        var mine = plan.Rows.Where(r => r.Front == front).ToDictionary(r => r.Ds3Id, r => r.Category);
        var liveList = live.ToList();
        foreach (var w in liveList)
        {
            if (!mine.TryGetValue(w.Ds3Id, out int cat)) continue;
            if (cats.ByCat.TryGetValue(cat, out var held) && held.Key != w.Key) throw new InvalidDataException($"slot plan: category {cat} is planned for two different movesets ({held.Label} / {w.Label})");
            if (cats.ByKey.TryGetValue(w.Key, out int had) && had != cat) throw new InvalidDataException($"slot plan: {w.Label} has one moveset with another weapon but a different category ({had} / {cat})");
            cats.ByKey[w.Key] = cat; cats.ByCat[cat] = (w.Key, front, w.Label);
        }
        foreach (var r in plan.Rows.Where(r => r.Front == front && !liveList.Any(w => w.Ds3Id == r.Ds3Id)))
            log.Add($"slot plan: {r.Name} ({r.Ds3Id}, a{r.Category}) is not a live {front} port in this run");
        log.Add($"slot plan {plan.Path}: {mine.Count} {front} weapons on {mine.Values.Distinct().Count()} categories; reserved for specials: {string.Join(",", plan.Rows.Where(r => r.Front == "special").Select(r => r.Category))}");
        return log;
    }

    public static List<int> FreeCategories(BND4 anibnd, Ds3Behavior beh, IEnumerable<int> paramValues)
    {
        var used = new HashSet<int>(beh.UsedCategories());
        foreach (var f in anibnd.Files)
        {
            string n = Path.GetFileName(f.Name.Replace('\\', '/'));
            if (n.EndsWith(".tae", StringComparison.OrdinalIgnoreCase) && int.TryParse(n[1..^4], out int k)) used.Add(k);
        }
        foreach (int c in paramValues) used.Add(c);
        for (int c = 300; c <= 316; c++) used.Add(c);   // a9x's 300-316
        used.Add(999);
        // run 15 (2026-11-10, in-game crash sweep): DS3 plays a weapon moveset category only up to 295; every category tested
        // from 296 up crashed on the first R1 or played another category's animation. TODO (not done: needs both fronts to
        // skip weapons left without a category, and the stored categories.tsv to drop numbers above 295): allocate 268-295 only.
        // run 16 test option --ds3-gap-categories N,N: vanilla-unused numbers below 268 offered first (in-game check of gaps)
        var gaps = Program.Paths.GetValueOrDefault("ds3-gap-categories", "").Split(',', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).Where(c => c >= 0 && c < 268).ToList();
        var order = gaps.Concat(Enumerable.Range(268, MaxCategory - 268 + 1)).Concat(ExtraCategories.Order()).Where(c => !used.Contains(c)).Distinct().ToList();   // run 16: none above MaxCategory (2026-12-03: unless --ds3-extra-categories)
        return order;
    }

    public sealed class CategoryTable
    {
        public readonly Dictionary<string, int> ByKey = [];
        public readonly Dictionary<int, (string Key, string Source, string Label)> ByCat = [];
        /// <summary>run 16: allocations read from categories.tsv above MaxCategory, dropped (not reused; Save writes them out).</summary>
        public readonly List<(int Category, string Key)> Dropped = [];
        readonly string path = Path.Combine(Dir, "categories.tsv");
        public CategoryTable()
        {
            if (!File.Exists(path)) return;
            foreach (var l in File.ReadAllLines(path).Skip(1))
            {
                var c = l.Split('\t');
                if (c.Length < 4) continue;
                int cat = int.Parse(c[0]);
                if (!Allowed(cat)) { Dropped.Add((cat, c[1])); continue; }   // run 16: never reused (2026-12-03: unless --ds3-extra-categories)
                ByKey[c[1]] = cat; ByCat[cat] = (c[1], c[2], c[3]);
            }
        }
        /// <summary>Numbers new keys (sorted, so the same inputs give the same numbers anywhere) from the free list.</summary>
        public void Allocate(IEnumerable<(string Key, string Source, string Label)> wanted, List<int> free)
        {
            var avail = free.Where(c => !ByCat.ContainsKey(c)).ToList();
            int i = 0;
            foreach (var w in wanted.Where(w => !ByKey.ContainsKey(w.Key)).DistinctBy(w => w.Key).OrderBy(w => w.Key, StringComparer.Ordinal))
            {
                if (i >= avail.Count) break;   // run 16: the rest get no category (the front-ends keep their template moveset)
                int c = avail[i++];
                ByKey[w.Key] = c; ByCat[c] = (w.Key, w.Source, w.Label);
            }
        }
        public void Save()
        {
            var sb = new StringBuilder("category\tkey\tsource\tlabel\n");
            foreach (var (c, v) in ByCat.OrderBy(kv => kv.Key)) sb.Append($"{c}\t{v.Key}\t{v.Source}\t{v.Label}\n");
            File.WriteAllText(path, sb.ToString());
        }
    }

    // ------------------------------------------------------------------ events (C3)

    public sealed record SrcEvent(float Start, float End, int JumpTable, float ArgA, int ArgB);

    public sealed class SourceTiming
    {
        public float Duration;
        public List<(float Start, float End, int Judge, int AttackType)> Hits = [];
        /// <summary>Source JumpTable events (DS1 event 0: id, f32 arg, s32 arg); null = the source has none (DS2): the
        /// template's are warped instead.</summary>
        public List<SrcEvent>? JumpTables;
    }

    public static readonly HashSet<int> HitTypes = [1, 307];

    public static List<(double From, double To)> Anchors(float d3, List<(float S, float E)> h3, float d1, List<(float S, float E)> h1)
    {
        var a = new List<(double, double)> { (0, 0) };
        if (h3.Count > 0 && h1.Count > 0)
        {
            a.Add((h3[0].S, h1[0].S));
            a.Add((Math.Max(h3[^1].E, h3[0].S + 1e-3), Math.Max(h1[^1].E, h1[0].S + 1e-3)));
        }
        a.Add((Math.Max(d3, 1e-3), Math.Max(d1, 1e-3)));
        // strictly increasing on both sides (hits from frame 0, hits ending past the clip)
        var o = new List<(double, double)> { a[0] };
        foreach (var p in a.Skip(1))
            o.Add((Math.Max(p.Item1, o[^1].Item1 + 1e-4), Math.Max(p.Item2, o[^1].Item2 + 1e-4)));
        return o;
    }

    public static float Warp(List<(double From, double To)> a, float t)
    {
        if (t <= a[0].From) return (float)(a[0].To + (t - a[0].From));
        for (int i = 1; i < a.Count; i++)
            if (t <= a[i].From)
            {
                double u = (t - a[i - 1].From) / (a[i].From - a[i - 1].From);
                return (float)(a[i - 1].To + u * (a[i].To - a[i - 1].To));
            }
        return (float)(a[^1].To + (t - a[^1].From));   // past the template clip: shift
    }

    /// <summary>The events of a ported entry (C3). <paramref name="tpl"/> is the DS3 template entry, <paramref name="tplDur"/>
    /// its clip's duration.</summary>
    /// <param name="keepBullets">2026-12-03: a ranged port (a bow shot) keeps the template's bullet events (event 2, the arrow),
    /// warped like the other events; melee ports drop them (default).</param>
    public static List<TAE.Event> BuildEvents(TAE.Animation tpl, float tplDur, SourceTiming src, List<string> notes, out List<TAE.EventGroup> groups, bool keepBullets = false)
    {
        var outEv = new List<TAE.Event>();
        var grp = new Dictionary<int, TAE.EventGroup>();
        var groupList = new List<TAE.EventGroup>();
        TAE.EventGroup? Group(TAE.Event? like, int fallbackType)
        {
            var g0 = like?.Group;
            int type = g0?.GroupType ?? fallbackType;
            if (grp.TryGetValue(type, out var g)) return g;
            g = g0 != null ? g0.GetClone() : new TAE.EventGroup(type);
            grp[type] = g; groupList.Add(g);
            return g;
        }
        TAE.Event Add(float s, float e, TAE.Event like, byte[] param, int groupFallback)
        {
            var ev = new TAE.Event(s, Math.Max(e, s), like.Type, like.Unk04, param, false);
            ev.Group = Group(like, groupFallback);
            outEv.Add(ev);
            return ev;
        }
        var tHits = tpl.Events.Where(e => HitTypes.Contains(e.Type)).OrderBy(e => e.StartTime).ToList();
        var anchors = Anchors(tplDur, tHits.Select(e => (e.StartTime, e.EndTime)).ToList(), src.Duration, src.Hits.Select(h => (h.Start, h.End)).ToList());
        // hits: source windows, template parameters (behaviour judge of the template's behaviorVariationId)
        for (int i = 0; i < src.Hits.Count; i++)
        {
            var h = src.Hits[i];
            if (tHits.Count > 0)
            {
                var like = tHits[Math.Min(i, tHits.Count - 1)];
                Add(h.Start, h.End, like, (byte[])like.GetParameterBytes(false).Clone(), like.Type);
            }
            else
            {
                var p = new byte[16];
                BitConverter.TryWriteBytes(p.AsSpan(0), h.AttackType); BitConverter.TryWriteBytes(p.AsSpan(8), h.Judge); BitConverter.TryWriteBytes(p.AsSpan(12), 255);
                var ev = new TAE.Event(h.Start, h.End, 1, 0, p, false) { Group = Group(null, 1) };
                outEv.Add(ev);
                notes.Add($"hit {i}: template has no hit, source judge {h.Judge}");
            }
        }
        if (src.Hits.Count == 0 && tHits.Count > 0) notes.Add("source has no hit: none written");
        var tJt = tpl.Events.Where(e => e.Type == 0).ToList();
        if (src.JumpTables != null)
        {
            var srcIds = src.JumpTables.Select(j => j.JumpTable).ToHashSet();
            foreach (var j in src.JumpTables)
            {
                var like = tJt.FirstOrDefault(e => JtId(e) == j.JumpTable) ?? tJt.FirstOrDefault();
                byte[] p = like != null ? (byte[])like.GetParameterBytes(false).Clone() : new byte[16];
                BitConverter.TryWriteBytes(p.AsSpan(0), j.JumpTable); BitConverter.TryWriteBytes(p.AsSpan(4), j.ArgA); BitConverter.TryWriteBytes(p.AsSpan(8), j.ArgB);
                if (like == null) BitConverter.TryWriteBytes(p.AsSpan(12), 6);
                if (like != null) Add(j.Start, j.End, like, p, 0);
                else { var ev = new TAE.Event(j.Start, j.End, 0, 0, p, false) { Group = Group(null, 0) }; outEv.Add(ev); }
            }
            // DS3-only JumpTables (input buffering etc.): the template's, warped
            int extra = 0;
            foreach (var e in tJt.Where(e => !srcIds.Contains(JtId(e))))
            { Add(Warp(anchors, e.StartTime), Warp(anchors, e.EndTime), e, (byte[])e.GetParameterBytes(false).Clone(), 0); extra++; }
            if (extra > 0) notes.Add($"{extra} DS3-only JumpTable events warped from the template");
        }
        else
            foreach (var e in tJt) Add(Warp(anchors, e.StartTime), Warp(anchors, e.EndTime), e, (byte[])e.GetParameterBytes(false).Clone(), 0);
        // everything else from the template, warped; bullets (event 2) dropped: the source attack fires none
        int bullets = 0;
        foreach (var e in tpl.Events)
        {
            if (e.Type == 0 || HitTypes.Contains(e.Type)) continue;
            if (e.Type == 2 && !keepBullets) { bullets++; continue; }
            Add(Warp(anchors, e.StartTime), Warp(anchors, e.EndTime), e, (byte[])e.GetParameterBytes(false).Clone(), e.Type);
        }
        if (bullets > 0) notes.Add($"{bullets} template bullet event(s) not used");
        outEv.Sort((a, b) => a.StartTime != b.StartTime ? a.StartTime.CompareTo(b.StartTime) : a.Type.CompareTo(b.Type));
        groups = groupList;
        return outEv;
    }

    public static int JtId(TAE.Event e) { var p = e.GetParameterBytes(false); return p.Length >= 4 ? BitConverter.ToInt32(p, 0) : -1; }

    // ------------------------------------------------------------------ specs (what a front-end produces per category)

    public sealed class EntrySpec
    {
        public int Local;
        public string Kind = "";          // "clip" (own clip file), "hkx" (ImportsHKX of Source), "import" (ImportOtherAnim of Source)
        public int Source;                // full DS3 id for hkx / import
        public TAE.Animation? Entry;      // the finished TAE animation
        public List<int> TemplateCats = [];   // behaviour children to clone, in preference order
        public string Note = "";
    }

    public sealed class CategorySpec
    {
        public int Category;
        public string Key = "", Label = "";
        public int TemplateTae;           // the class TAE whose header the file copies
        public List<EntrySpec> Entries = [];
        public Dictionary<int, byte[]> Clips = [];   // local → clip bytes
    }

    /// <summary>Writes a front-end's categories to out/ds3/movesets/&lt;front&gt;/ (aCCC.tae, clips, regs.tsv), replacing
    /// that front-end's previous output.</summary>
    public static void SaveFront(string front, IEnumerable<CategorySpec> cats, BND4 vanillaAnibnd)
    {
        string d = Path.Combine(Dir, front);
        if (Directory.Exists(d)) foreach (var f in Directory.GetFiles(d, "*", SearchOption.AllDirectories)) File.Delete(f);
        Directory.CreateDirectory(Path.Combine(d, "clips"));
        var regs = new StringBuilder("category\tlocal\tkind\tsource\ttemplateCats\n");
        foreach (var c in cats)
        {
            if (!Allowed(c.Category)) throw new InvalidDataException($"{front}: animation category {c.Category} is above {MaxCategory} and not in --ds3-extra-categories (run 16 guard)");
            var tpl = TAE.Read(vanillaAnibnd.Files.First(f => f.ID == TaeFileBase + c.TemplateTae).Bytes);
            tpl.ID = 2000 + c.Category;
            tpl.Animations = c.Entries.OrderBy(e => e.Local).Select(e => e.Entry!).ToList();
            File.WriteAllBytes(Path.Combine(d, $"a{c.Category:D3}.tae"), tpl.Write());
            foreach (var (l, b) in c.Clips) File.WriteAllBytes(Path.Combine(d, "clips", $"a{c.Category:D3}_{l:D6}.hkx"), b);
            foreach (var e in c.Entries.OrderBy(e => e.Local)) regs.Append($"{c.Category}\t{e.Local}\t{e.Kind}\t{e.Source}\t{string.Join(",", e.TemplateCats)}\n");
        }
        File.WriteAllText(Path.Combine(d, "regs.tsv"), regs.ToString());
    }

    public static readonly string[] Fronts = ["ds1", "ds2"];

    /// <summary>C5: the vanilla binders + every front-end's categories → out/ds3/chr. Returns report lines.</summary>
    public static List<string> Assemble()
    {
        var log = new List<string>();
        string chrIn = Ds3ChrIn();
        var (ani, aniComp) = ReadBnd(Path.Combine(chrIn, "c0000.anibnd.dcx"));
        var (a9, a9Comp) = ReadBnd(Path.Combine(chrIn, ClipArchive + ".anibnd.dcx"));
        var (beh, behComp) = ReadBnd(Path.Combine(chrIn, "c0000.behbnd.dcx"));
        var regs = new List<Ds3Behavior.Registration>();
        int taes = 0, clips = 0;
        var newTae = new List<BinderFile>(); var newClips = new List<BinderFile>();
        foreach (string front in Fronts)
        {
            string d = Path.Combine(Dir, front);
            if (!File.Exists(Path.Combine(d, "regs.tsv"))) continue;
            foreach (var t in Directory.GetFiles(d, "a*.tae").Order())
            {
                int c = int.Parse(Path.GetFileNameWithoutExtension(t)[1..]);
                newTae.Add(new BinderFile(Binder.FileFlags.Flag1, TaeFileBase + c, $"N:\\FDP\\data\\INTERROOT_win64\\chr\\c0000\\tae\\a{c}.tae", File.ReadAllBytes(t)));
                taes++;
            }
            foreach (var h in Directory.GetFiles(Path.Combine(d, "clips"), "*.hkx").Order())
            {
                string n = Path.GetFileNameWithoutExtension(h);
                int c = int.Parse(n[1..4]), l = int.Parse(n[5..]);
                newClips.Add(new BinderFile(Binder.FileFlags.Flag1, ClipFileBase + c * 1_000_000 + l, $"N:\\FDP\\data\\INTERROOT_win64\\chr\\c0000\\hkx\\a{c:D3}\\{n}.hkx", File.ReadAllBytes(h)));
                clips++;
            }
            foreach (var l in File.ReadAllLines(Path.Combine(d, "regs.tsv")).Skip(1))
            {
                var c = l.Split('\t');
                regs.Add(new(int.Parse(c[0]), int.Parse(c[1]), c[4].Split(',', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToList()));
            }
        }
        var dupTae = newTae.GroupBy(f => f.ID).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
        if (dupTae.Count > 0) throw new InvalidDataException($"two front-ends wrote the same category: {string.Join(", ", dupTae.Select(i => i - TaeFileBase))}");
        // run 16: hard guard: no weapon animation category above MaxCategory reaches the binders
        if (newTae.Select(f => f.ID - TaeFileBase).Where(c => !Allowed(c)).ToList() is { Count: > 0 } over)
            throw new InvalidDataException($"DS3 animation categories above {MaxCategory} not in --ds3-extra-categories (DS3 crashes or ignores them): {string.Join(", ", over)}");
        foreach (var f in newTae) Insert(ani, f);
        foreach (var f in newClips) Insert(a9, f);
        var b = new Ds3Behavior(beh);
        var counts = b.Register(regs, out var names);
        b.Save(names);
        int maxKids = Ds3Behavior.CheckCapacity(beh, "assemble");   // run 17: hard error above 127 clips per selector
        log.Add($"assemble: largest attack selector {maxKids} clips (limit {Ds3Behavior.MaxCmsgChildren})");
        // 2026-12-03: categories above MaxCategory: every selector they were added to, with its clip count and the position
        // of the new clip (the signed-byte bound; CheckCapacity above already failed the build if any selector is over)
        var extra = regs.Select(r => r.Category).Where(c => c > MaxCategory).ToHashSet();
        if (extra.Count > 0)
        {
            var after = new Ds3Behavior(beh);
            foreach (int c in extra.Order())
                foreach (var m in after.Cmsgs.Where(m => m.Children.Any(k => after.ClipAnim.GetValueOrDefault(k, "").StartsWith($"a{c:D3}_"))).OrderBy(m => m.AnimId).ThenBy(m => m.Name))
                {
                    int pos = m.Children.FindIndex(k => after.ClipAnim.GetValueOrDefault(k, "").StartsWith($"a{c:D3}_"));
                    log.Add($"  a{c} selector {m.Name} (animId {m.AnimId:D6}): {m.Children.Count} clips, a{c} at position {pos} (limit {Ds3Behavior.MaxCmsgChildren})");
                }
        }
        int dropped = counts.Count(kv => kv.Value == 0);
        log.Add($"assemble: {taes} TAEs, {clips} clips, {regs.Count} entries registered in {counts.Values.Sum()} CMSG slots ({names.Count} animation names; {dropped} without a weapon CMSG)");
        Write(Path.Combine(ChrOut, "c0000.anibnd.dcx"), ani, aniComp);
        Write(Path.Combine(ChrOut, ClipArchive + ".anibnd.dcx"), a9, a9Comp);
        Write(Path.Combine(ChrOut, "c0000.behbnd.dcx"), beh, behComp);
        foreach (var n in new[] { "c0000.anibnd.dcx", ClipArchive + ".anibnd.dcx", "c0000.behbnd.dcx" })
            log.Add($"  chr/{n}: {Size(Path.Combine(chrIn, n)):N0} → {Size(Path.Combine(ChrOut, n)):N0} B");
        return log;
    }

    /// <summary>Inserts a new file before the first file with a larger id of the same kind (vanilla files keep their order).</summary>
    static void Insert(BND4 b, BinderFile f)
    {
        if (b.Files.Any(x => x.ID == f.ID)) throw new InvalidDataException($"binder file {f.ID} exists in vanilla");
        string ext = Path.GetExtension(f.Name);
        int last = b.Files.FindLastIndex(x => Path.GetExtension(x.Name).Equals(ext, StringComparison.OrdinalIgnoreCase) && x.ID < f.ID);
        int first = b.Files.FindIndex(x => Path.GetExtension(x.Name).Equals(ext, StringComparison.OrdinalIgnoreCase));
        b.Files.Insert(last >= 0 ? last + 1 : first >= 0 ? first : b.Files.Count, f);
    }

    public static (BND4 Bnd, DCX.CompressionInfo? Comp) ReadBnd(string path)
    {
        var raw = File.ReadAllBytes(path);
        DCX.CompressionInfo? comp = null;
        if (DCX.Is(raw)) raw = DCX.Decompress(raw, out comp);
        return (BND4.Read(raw), comp);
    }

    public static long Size(string p) { var f = new FileInfo(p); return f.LinkTarget != null ? new FileInfo(Path.GetFullPath(f.LinkTarget, Path.GetDirectoryName(p)!)).Length : f.Length; }

    static void Write(string path, BND4 b, DCX.CompressionInfo? comp)
    {
        var bytes = b.Write();
        File.WriteAllBytes(path, comp != null ? DCX.Compress(bytes, comp) : bytes);
    }
}
