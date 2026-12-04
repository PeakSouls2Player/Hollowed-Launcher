using System.Globalization;
using System.Numerics;
using System.Text.Json;
using Lordran.Tools.Build.Chr;
using Lordran.Tools.Formats.Havok;
using SoulsFormats;
using GearPort.Movesets;
using static GearPort.Cells;

namespace GearPort.MovesetsDsr;

/// <summary>
/// port-dsr-movesets: the DS3 and DS2 weapons ported into DSR (out\dsr\weapons.tsv, ds2-weapons.tsv) get their source game's
/// own attack animations. Research and the observed / inferred / unknown ledger: /home/user/research/dsr-movesets.md.
/// <list type="bullet">
/// <item><b>Host</b> (D1): DSR plays player attack L from TAE a{spAtkcategory} when it has L, else from the class TAE
/// a{wepmotionCategory} (vanilla: a118 Crescent Axe imports the a30 moveset through its override). A ported moveset is a new
/// override TAE a{C} (c0000.anibnd.dcx id 5000000+C, header id 2000+C) on a free category C (76, 137-199; paramdef: 50-199),
/// and its clips are new files a{C}_{L:D4}.hkx (id CÂ·10â´+L) in c0000_dlc.anibnd.dcx. Only files are added: every vanilla
/// file stays byte-identical. The weapon rows' spAtkcategory is set to C.</item>
/// <item><b>Slots</b> (D2): <see cref="Slots"/> maps DSR's attack ids (BehaviorParam_PC judges: 3000-3002 R1, 3300/3301/3310
/// R2, 3500 roll, 3600 jump, 3900 backstep, 4xxx two-handed; 3030/4030 INFERRED running) to DS3 local ids (MV1 of the DS2
/// port; dual blades take 033xxx for the two-handed set) and to DS2 WeaponActionCategoryParam fields. Ids the source does not
/// fill (plunges 3800-3810, kicks, parries, guard, left hand) keep the template moveset: the TAE imports the template
/// override's entries (or lacks the id, so the class TAE answers).</item>
/// <item><b>Groups</b> (D3): weapons with the same source moveset and the same template override share one category. The
/// 64 free categories go to the largest groups first, DS3 before DS2; the allocation is kept in movesets\categories.tsv
/// (append-only, so a category never changes meaning between runs). A group without a category keeps its template moveset
/// (logged). --extra-categories 201-255 opts into ids above the paramdef's 199 (UNKNOWN in game).</item>
/// <item><b>Clips</b> (D4): <see cref="DsrRetarget"/> onto DSR's 61-bone skeleton at 30 fps with root motion, encoded by
/// HkSplineEncoder into a TAG0 file shaped like the vanilla clips (<see cref="DsrHkxWriter"/>). DS2 clips bake the
/// WeaponAttackMotionParam play speed (startPlaySpeed â†’ endPlaySpeed, linear over the clip: INFERRED) into the timing. A
/// source clip is stored once: later uses import its hkx (ImportsHkx, as the DLC TAEs do).</item>
/// <item><b>Events</b> (D5): each entry takes the template's resolved events (behavior judges, AtkParam, swing sounds, SFX,
/// cancel windows), warped piecewise-linearly so the template's hit window lands on the source's; the attack events (type 1)
/// are replaced by the source's hit windows (DS3 event 1, DS2 event 2200) with the template's parameters; for DS3 the
/// JumpTable 4/11/16/26 openings move to DS3's own.</item>
/// <item><b>Weapon arts</b>: DSR has no weapon-art input, so DS3 arts and DS2 two-handed L2 specials are not hosted (logged).</item>
/// </list>
/// --budget S / --resume 1: clip conversion stops after S seconds and exits 3 (call again); converted clips are cached in
/// out\dsr\movesets\cache. --weapons all | names or ids (comma separated); --only ds3|ds2.
/// </summary>
public static class DsrMovesetPorter
{
    public const int ConverterVersion = 8;
    /// <summary>Keyframe reduction of the clips (converter v3; v5: or a least-squares cubic B-spline when smaller, as vanilla clips): per bone-local channel, linear between kept frames within
    /// these. Vanilla-like clip sizes instead of a control point per frame (v2: ~35 KB a clip, so DSR's animation memory held
    /// a third of the ports).</summary>
    public const float ClipRotTolDeg = 0.25f, ClipPosTol = 0.002f;
    /// <summary>Fingers, toes and the sheath bones end a chain and are small on screen: 4Ã— the tolerance (1Â°).</summary>
    public const float LeafToleranceFactor = 4f;
    static float[]? trackScale;
    static long splineBytes, clipBytes, frameCount;
    static float[] TrackScale(DsrRetarget rt) => trackScale ??= rt.Dsr.Names
        .Select(n => n.Contains("Finger") || n.Contains("Toe") || n.Contains("Wepon_Case") ? LeafToleranceFactor : 1f).ToArray();
    public static readonly int[] FreeCategories = [76, .. Enumerable.Range(137, 63)];

    public sealed record SlotDef(int Local, string Name, int[] Ds3, int[] Ds3Dual, string Ds2Field, int ShareOf = 0, string Note = "");

    public static readonly SlotDef[] Slots =
    [
        new(3000, "1H R1 #1", [30000], [], "atkIdSingle1HandNormal1st"),
        new(3001, "1H R1 #2", [30010], [], "atkIdSingle1HandNormal2nd"),
        new(3002, "1H R1 #3", [30020], [], "atkIdSingle1HandNormal1st", Note: "DS2 has two R1s: the third repeats the first (INFERRED)"),
        new(3030, "1H running", [30500], [], "atkIdSingle1HandDash", Note: "3030 as running attack: INFERRED"),
        new(3300, "1H R2 #1", [30320], [], "atkIdSingle1HandStrong1st"),
        new(3301, "1H R2 #1 (alt)", [30320], [], "atkIdSingle1HandStrong1st", ShareOf: 3300),
        new(3310, "1H R2 #2", [30340], [], "atkIdSingle1HandStrong2nd"),
        new(3500, "1H rolling", [30900], [], "atkIdSingle1HandRolling"),
        new(3600, "1H jumping", [30600], [], "atkIdSingle1HandJump"),
        new(3900, "1H backstep", [30920, 30900], [], "atkIdSingle1HandStep"),
        new(4000, "2H R1 #1", [34000], [33000], "atkIdSingle2HandNormal1st"),
        new(4001, "2H R1 #2", [34010], [33010], "atkIdSingle2HandNormal2nd"),
        new(4002, "2H R1 #3", [34020], [33020], "atkIdSingle2HandNormal1st", Note: "DS2 has two R1s: the third repeats the first (INFERRED)"),
        new(4030, "2H running", [34500], [33500], "atkIdSingle2HandDash", Note: "4030 as running attack: INFERRED"),
        new(4300, "2H R2 #1", [34320], [33320], "atkIdSingle2HandStrong1st"),
        new(4301, "2H R2 #1 (alt)", [34320], [33320], "atkIdSingle2HandStrong1st", ShareOf: 4300),
        new(4310, "2H R2 #2", [34340], [33340], "atkIdSingle2HandStrong2nd"),
        new(4500, "2H rolling", [34900], [33900], "atkIdSingle2HandRolling"),
        new(4600, "2H jumping", [34600], [33600], "atkIdSingle2HandJump"),
        new(4900, "2H backstep", [34920, 34900], [33900], "atkIdSingle2HandStep"),
    ];

    /// <summary>2026-12-03 (queue dsr-dragonhead fix): DSR's left-hand LT entries (a shield's parry: class a48 5100 / 5102 / 5103),
    /// used ONLY as a unique spec's art host (DS3 shield arts are left-hand L2 skills, authored for the left arm; on the right-hand
    /// R2 the shield arm stood still). Never resolved from a source slot. The template's attack events there (the parry, type 1
    /// judge 450) are dropped: the art replaces the parry, as in DS3.</summary>
    public static readonly SlotDef[] LeftHostSlots =
    [
        new(5100, "LT (left hand)", [], [], ""),
        new(5102, "LT (left hand, alt)", [], [], "", ShareOf: 5100),
        new(5103, "LT (left hand, alt 2)", [], [], "", ShareOf: 5100),
    ];
    static IEnumerable<SlotDef> AllSlots => Slots.Concat(LeftHostSlots);

    /// <summary>DS3 JumpTable ids whose opening times follow DS3 (combo / cancel windows; DSR uses the same ids, observed on a25).</summary>
    static readonly int[] JtFollow = [4, 11, 16, 26];

    // ------------------------------------------------------------------ model

    public sealed class Src
    {
        public string Key = "", Desc = "";
        public string Game = "";
        public int Ds3Clip;                      // DS3: full clip id
        public int Ds2Clip = -1; public double S0 = 1, S1 = 1;   // DS2: clip index, play speeds
        public List<(double S, double E)> Hits = [];             // source seconds at speed 1
        public Dictionary<int, double> Jt = [];                   // DS3 JumpTable id â†’ first start (s)
        /// <summary>Bow shot path: the source's arrow release (s, output time; −1 = not a shot) and the DS3 event windows the
        /// template's single event of that type takes over (225 / 232: the draw window).</summary>
        public double Shot = -1;
        public Dictionary<int, (double S, double E)> Follow = [];
        /// <summary>A SLOT=LOCAL slot (2026-12-03): on a template without attack events (DSR fists) the fist attack event 307
        /// takes the source hit windows. Only these slots, so the earlier fist ports stay as built.</summary>
        public bool FistHits;
        public List<string> Notes = [];
    }

    public sealed class Member
    {
        public string Game = "", Name = "";
        public int SrcId, DsrId, TemplateId, TSp, TMotion;
        public bool Dual;
        public Dictionary<int, Src> Srcs = [];
        public List<string> Kept = [];
        public string Sig = "", GroupKey = "";
        public int Category;
        public string Status = "";
        public List<int> Rows = [];
        /// <summary>run 12 (--unique FILE): the item's own attacks / specials; allocated before the generic ports.</summary>
        public bool Unique;
    }

    /// <summary>run 12 --unique FILE (default Rules/dsr-unique-specs.tsv; game, srcId, name, keep, tpl, art, host): only the listed own slots get the source clip;
    /// "tpl" slots keep the DSR template's clip and events (an own entry so a special can add a bullet event to it); "art" is
    /// the DS3 art local (or a DS2 WeaponActionCategoryParam field) whose clip is hosted on slot "host" (DSR has no art input).</summary>
    public sealed record UniqueSpec(int[] Keep, int[] Tpl, string Art, int Host)
    {
        /// <summary>"keep" items SLOT=LOCAL (2026-12-03): the DSR slot plays that DS3 local instead of the slot table's (Crow
        /// Talons: DSR fists have no two-handed entries, so the DS3 two-handed own attacks go on the one-handed slots).</summary>
        public Dictionary<int, int> From { get; init; } = [];
    }
    static Dictionary<(string, int), UniqueSpec>? uniques;
    static Dictionary<(string, int), UniqueSpec> Uniques()
    {
        if (uniques != null) return uniques;
        uniques = [];
        // 2026-12-01: Rules/dsr-unique-specs.tsv by default (the list the installed run 12 ports were made with); --unique none = off
        var p = Program.Paths.GetValueOrDefault("unique", Path.Combine(AppContext.BaseDirectory, "Rules", "dsr-unique-specs.tsv"));
        if (p == "none" || !File.Exists(p)) return uniques;
        int[] Ints(string s) => s.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(int.Parse).ToArray();
        foreach (var c in File.ReadLines(p).Where(l => !l.StartsWith('#') && !l.StartsWith("game\t")).Select(l => l.Split('\t')).Where(c => c.Length >= 7))
        {
            var from = c[3].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(x => x.Contains('=')).Select(x => x.Split('=')).ToDictionary(x => int.Parse(x[0]), x => int.Parse(x[1]));
            uniques[(c[0], int.Parse(c[1]))] = new UniqueSpec(Ints(string.Join(",", c[3].Split(',').Select(x => x.Split('=')[0]))), Ints(c[4]), c[5].Trim(), c[6].Trim() == "" ? 0 : int.Parse(c[6])) { From = from };
        }
        return uniques;
    }

    /// <summary>run 12: cut a member's sources down to its unique spec (own slots, template slots, hosted art).</summary>
    static void ApplyUnique(Member m, Src? art)
    {
        if (!Uniques().TryGetValue((m.Game, m.SrcId), out var u)) return;
        m.Unique = true;
        var keep = new Dictionary<int, Src>();
        foreach (int l in u.Keep) if (m.Srcs.TryGetValue(l, out var s)) keep[l] = s;
        foreach (int l in u.Tpl) if (!keep.ContainsKey(l)) keep[l] = new Src { Game = "tpl", Key = $"tpl_{l}", Desc = "DSR template clip and events (special host)" };
        if (u.Host > 0)
        {
            if (art != null) { keep[u.Host] = art; m.Kept.Add($"{u.Host}: hosts the {(m.Game == "ds3" ? "weapon art" : "2H special")} ({art.Desc})"); }
            else m.Kept.Add($"art {u.Art}: not resolved â†’ {u.Host} not hosted");
        }
        int dropped = m.Srcs.Keys.Count(k => !keep.ContainsKey(k));
        m.Srcs = keep;
        m.Kept.Add($"unique: {u.Keep.Length} own slots, {u.Tpl.Length} template slots for specials; {dropped} generic slots left on the DSR template");
    }

    public sealed class Meta
    {
        public int Version { get; set; }
        public int Frames { get; set; }
        public float Duration { get; set; }
        public float SrcDuration { get; set; }
        public double JointCm { get; set; }
        public double MaxStepDeg { get; set; }
        public string MaxStepBone { get; set; } = "";
        public double EncodeMaxDeg { get; set; }
        public float[] RootEnd { get; set; } = [];
        public List<string> Unmapped { get; set; } = [];
        public int Bytes { get; set; }
    }

    static string F(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);
    static string V(float[] r) => r.Length < 3 ? "-" : $"({F(r[0])}, {F(r[1])}, {F(r[2])})";

    // ------------------------------------------------------------------ time maps

    /// <summary>DS2 play speed s(u) = s0 + (s1 âˆ’ s0)Â·u over the clip fraction u (INFERRED linear). Output seconds of source
    /// time Ï„: t = D/(s1âˆ’s0)Â·ln(s(Ï„/D)/s0) (D/s0Â·u when constant).</summary>
    public static double OutOfSrc(double tau, double d, double s0, double s1)
    {
        double u = Math.Clamp(tau / d, 0, 1);
        double t = Math.Abs(s1 - s0) < 1e-6 ? d * u / s0 : d / (s1 - s0) * Math.Log((s0 + (s1 - s0) * u) / s0);
        return t + Math.Max(0, tau - d) / s1;
    }

    public static double SrcOfOut(double t, double d, double s0, double s1)
    {
        if (Math.Abs(s1 - s0) < 1e-6) return Math.Min(d, t * s0);
        double s = s0 * Math.Exp(t * (s1 - s0) / d);
        return Math.Clamp((s - s0) / (s1 - s0) * d, 0, d);
    }

    // ------------------------------------------------------------------ entry point

    public static int Run(string[] args)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        string outDir = DsrWeapons.OutDsr("movesets"), cacheDir = Path.Combine(outDir, "cache");
        Directory.CreateDirectory(cacheDir);
        var report = new List<string> { $"port-dsr-movesets (converter v{ConverterVersion}) {DateTime.Now:yyyy-MM-dd HH:mm}" };
        string sel = Program.Paths.GetValueOrDefault("weapons", "all"), only = Program.Paths.GetValueOrDefault("only", "");

        // ---- inputs
        string paramPath = DsrWeapons.OutDsr("param", "GameParam", "GameParam.parambnd.dcx");
        if (!File.Exists(paramPath)) { Console.Error.WriteLine($"{paramPath} missing: run all-dsr (port-dsr-weapons, port-dsr-ds2-weapons) first"); return 1; }
        var dsr = GameParams.LoadDsr(paramPath, Program.Paths["smithbox"]);
        var wp = dsr["EquipParamWeapon"];
        var dsrIn = DsrInputs.Open();
        report.Add($"inputs: {dsrIn.Describe()}");
        var retarget = new DsrRetarget(dsrIn.Skeleton);

        var members = new List<Member>();
        Ds3AnimSource? ds3 = null; Ds2ClipSource? ds2 = null; SrcSkeleton? ds3Sk = null;
        if (only != "ds2" && File.Exists(DsrWeapons.OutDsr("weapons.tsv"))) { ds3 = Ds3AnimSource.Open(Ds2MovesetPorter.Ds3ChrDir()); ds3Sk = SrcSkeleton.FromDs1(ds3.Skeleton); members.AddRange(SelectDs3(ds3, wp, sel)); }
        if (only != "ds3" && File.Exists(DsrWeapons.OutDsr("ds2-weapons.tsv"))) { ds2 = Ds2ClipSource.Open(Ds2MovesetPorter.Ds2DataDir()); members.AddRange(SelectDs2(ds2, wp, sel)); }
        report.Add($"selected {members.Count} weapons ({members.Count(m => m.Game == "ds3")} DS3, {members.Count(m => m.Game == "ds2")} DS2) in {clock.Elapsed.TotalSeconds:0.0} s");

        // ---- groups and categories (D3): same source moveset and the same template-override entries left to import
        foreach (var m in members.Where(m => m.Status == "")) m.GroupKey = $"{m.Sig}|imp:{ImportKey(dsrIn, m)}";
        var groups = members.Where(m => m.Status == "").GroupBy(m => m.GroupKey).ToList();
        string catPath = Path.Combine(outDir, "categories.tsv");
        var alloc = File.Exists(catPath) ? File.ReadLines(catPath).Skip(1).Select(l => l.Split('\t')).Where(c => c.Length >= 2).GroupBy(c => Unversioned(c[1])).ToDictionary(g => g.Key, g => int.Parse(g.First()[0])) : [];
        var free = new List<int>(FreeCategories);
        if (Program.Paths.TryGetValue("extra-categories", out var extra) && extra.Split('-') is [var a, var b]) free.AddRange(Enumerable.Range(int.Parse(a), int.Parse(b) - int.Parse(a) + 1));
        var reserved = DsrSpecials.ReservedCategories();   // the specials / burst TAEs (a201+) made after this step
        free.RemoveAll(c => alloc.ContainsValue(c) || dsrIn.Taes.ContainsKey(c) || reserved.Contains(c));
        var newLines = new List<string>();
        var ordered = groups.OrderByDescending(g => g.Any(m => m.Unique)).ThenByDescending(g => Weight(g)).ThenByDescending(g => g.Count()).ThenBy(g => g.First().Game == "ds3" ? 0 : 1).ThenBy(g => g.Min(m => m.SrcId)).ToList();
        if (Uniques().Count > 0)
        {
            // run 12: unique groups come first; a category held by a generic group (an earlier run's port) is taken back when
            // no free one is left, and categories of groups that no longer exist are freed (the staged categories.tsv is rewritten)
            var liveKeys = groups.Select(g => Unversioned(g.Key)).ToHashSet();
            foreach (var k in alloc.Keys.Where(k => !liveKeys.Contains(k)).ToList()) { free.Add(alloc[k]); alloc.Remove(k); }
            int needU = ordered.Count(g => g.Any(m => m.Unique) && !alloc.ContainsKey(Unversioned(g.Key)));
            foreach (var g in ordered.AsEnumerable().Reverse().Where(g => !g.Any(m => m.Unique)))
            {
                if (free.Count >= needU) break;
                if (alloc.Remove(Unversioned(g.Key), out int taken)) free.Add(taken);
            }
            free = free.Distinct().OrderBy(x => x).ToList();
            var keptLines = File.Exists(catPath) ? File.ReadAllLines(catPath).Skip(1).Where(l => l.Split('\t') is { Length: >= 2 } c && alloc.TryGetValue(Unversioned(c[1]), out int v) && v.ToString() == c[0]).ToList() : [];
            File.WriteAllLines(catPath, new[] { "category\tgroupKey\tfirstWeapons" }.Concat(keptLines));
        }
        foreach (var g in ordered)
        {
            if (alloc.TryGetValue(Unversioned(g.Key), out int c)) { foreach (var m in g) m.Category = c; continue; }
            if (free.Count == 0) { foreach (var m in g) { m.Status = "skipped"; m.Kept.Add("no free spAtkcategory (64 free: 76, 137-199): keeps the template moveset"); } continue; }
            // 2026-12-03: the --extra-categories ids (above the paramdef's 199) go to listed items (unique specs) only
            if (free[0] > 200 && !g.Any(m => m.Unique)) { foreach (var m in g) { m.Status = "skipped"; m.Kept.Add("no free spAtkcategory in 76, 137-199; the extra ones above 200 go to listed items only: keeps the template moveset"); } continue; }
            c = free[0]; free.RemoveAt(0); alloc[Unversioned(g.Key)] = c;
            newLines.Add($"{c}\t{g.Key}\t{string.Join(", ", g.Select(m => m.Name))}");
            foreach (var m in g) m.Category = c;
        }
        if (!File.Exists(catPath)) File.WriteAllText(catPath, "category\tgroupKey\tfirstWeapons\n");
        if (newLines.Count > 0) File.AppendAllLines(catPath, newLines);
        var cats = members.Where(m => m.Status == "" && m.Category > 0).GroupBy(m => m.Category).OrderBy(g => g.Key).ToList();
        report.Add($"groups: {groups.Count} source movesets; {cats.Count} with a category, {groups.Count - cats.Count} without (no free category)");

        // ---- clip conversion (cached, budgeted)
        var needed = cats.SelectMany(g => Representative(g).Srcs.Values).Where(s => s.Game != "tpl").GroupBy(s => s.Key).Select(g => g.First()).OrderBy(s => s.Key).ToList();
        var metas = new Dictionary<string, Meta>();
        var failed = new Dictionary<string, string>();
        var todo = new List<Src>();
        foreach (var s in needed)
        {
            if (LoadMeta(cacheDir, s.Key) is { } m) metas[s.Key] = m;
            else if (File.Exists(Path.Combine(cacheDir, s.Key + ".fail"))) failed[s.Key] = File.ReadAllText(Path.Combine(cacheDir, s.Key + ".fail"));
            else todo.Add(s);
        }
        report.Add($"clips: {needed.Count} distinct source clips, {metas.Count} cached, {failed.Count} failed before, {todo.Count} to convert");
        var templateHkx = dsrIn.Clip(253000) ?? throw new InvalidDataException("DSR a25_3000.hkx (writer template) missing");
        int pending = 0, done = 0;
        var maps = new System.Collections.Concurrent.ConcurrentDictionary<SrcSkeleton, DsrRetarget.Map>();
        int batch = Math.Max(4, Environment.ProcessorCount);
        for (int i = 0; i < todo.Count; i += batch)
        {
            if (Program.OutOfTime && i > 0) { pending = todo.Count - i; break; }   // at least one batch per call
            var chunk = todo.Skip(i).Take(batch).ToList();
            var loaded = new SrcClip?[chunk.Count]; var errs = new string?[chunk.Count];
            for (int k = 0; k < chunk.Count; k++)   // decoding uses the sources' caches: sequential
            {
                try { loaded[k] = chunk[k].Game == "ds3" ? SrcClip.FromDs1(ds3!.Samples(chunk[k].Ds3Clip, out _), ds3Sk!) : ds2!.Clip(chunk[k].Ds2Clip); }
                catch (Exception e) { errs[k] = "decode: " + e.Message; }
            }
            Parallel.For(0, chunk.Count, k =>
            {
                if (loaded[k] == null) return;
                try { Convert(chunk[k], loaded[k]!, retarget, maps, templateHkx, cacheDir); }
                catch (Exception e) { errs[k] = e.GetType().Name + ": " + e.Message; }
            });
            for (int k = 0; k < chunk.Count; k++)
            {
                if (errs[k] != null) { failed[chunk[k].Key] = errs[k]!; File.WriteAllText(Path.Combine(cacheDir, chunk[k].Key + ".fail"), errs[k]); }
                else if (LoadMeta(cacheDir, chunk[k].Key) is { } m) { metas[chunk[k].Key] = m; done++; }
            }
        }
        report.Add($"clip bytes this run: {clipBytes:N0} in all, spline data {splineBytes:N0}, frames {frameCount:N0}");
        report.Add($"spline channels: cubic {HkSplineEncoder.Stats[0]}, linear (cubic no smaller) {HkSplineEncoder.Stats[1]}, linear (no fit) {HkSplineEncoder.Stats[2]}, linear (cubic over tolerance) {HkSplineEncoder.Stats[3]}");
        report.Add($"converted {done} clips this run in {clock.Elapsed.TotalSeconds:0.0} s; {failed.Count} failed; {pending} pending");
        if (pending > 0)
        {
            File.WriteAllLines(Path.Combine(outDir, "report.txt"), report);
            Console.WriteLine($"port-dsr-movesets: {done} clips converted, {pending} left (budget reached): run again (exit 3)");
            return 3;
        }

        // ---- TAEs, binders, params
        var build = FitMemory(cats, dsrIn, metas, failed, report);
        var paramBnd = BND3.Read(paramPath);
        AtomicFile.WriteAllBytes(Path.Combine(outDir, "EquipParamWeapon.before.param"), wp.Write());
        foreach (var m in members)
        {
            var tRow = wp[m.TemplateId];
            foreach (int id in m.Rows)
            {
                var r = wp[id]; if (r == null) continue;
                var tr = wp[m.TemplateId + (id - m.DsrId)] ?? tRow;
                int cur = I(r, "spAtkcategory");
                if (m.Status == "ok") Set(r, "spAtkcategory", m.Category);
                else if ((FreeCategories.Contains(cur) || cur > 200) && tr != null) Set(r, "spAtkcategory", I(tr, "spAtkcategory"));   // a former port's category
            }
        }
        foreach (var f in paramBnd.Files)
            if (Path.GetFileNameWithoutExtension(f.Name.Replace('\\', '/')) == "EquipParamWeapon") f.Bytes = wp.Write();
        AtomicFile.Save(paramPath, t => paramBnd.Write(t));
        Directory.CreateDirectory(DsrWeapons.OutDsr("chr"));
        AtomicFile.WriteAllBytes(DsrWeapons.OutDsr("chr", "c0000.anibnd.dcx"), build.Main);
        AtomicFile.WriteAllBytes(DsrWeapons.OutDsr("chr", "c0000_dlc.anibnd.dcx"), build.Dlc);
        report.Add($"wrote out\\dsr\\chr\\c0000.anibnd.dcx ({dsrIn.MainSize:N0} â†’ {build.Main.Length:N0} bytes, +{build.NewTaes} TAEs) and c0000_dlc.anibnd.dcx ({dsrIn.DlcSize:N0} â†’ {build.Dlc.Length:N0} bytes, +{build.NewClips} clips); EquipParamWeapon spAtkcategory on {members.Where(m => m.Status == "ok").Sum(m => m.Rows.Count)} rows");

        // ---- tables
        var tsv = new List<string> { "game\tsrcId\tname\tdsrId\ttemplate\ttemplateSpAtk\ttemplateMotion\tcategory\tstatus\tslotsPorted\tkept" };
        foreach (var m in members.OrderBy(m => m.Game == "ds3" ? 0 : 1).ThenBy(m => m.SrcId))
            tsv.Add(string.Join('\t', m.Game, m.SrcId, m.Name, m.DsrId, m.TemplateId, m.TSp, m.TMotion, m.Category, m.Status,
                m.Status == "ok" ? string.Join(",", build.PortedSlots.GetValueOrDefault(m.Category, [])) : "", string.Join("; ", m.Kept)));
        File.WriteAllLines(Path.Combine(outDir, "movesets.tsv"), tsv);

        var v = DsrMovesetVerify.Run(dsrIn, build, members, wp, report);
        int ok = members.Count(m => m.Status == "ok");
        var counts = members.GroupBy(m => (m.Game, m.Status)).OrderBy(g => g.Key.Game).Select(g => $"{g.Key.Game} {g.Key.Status} {g.Count()}");
        report.Insert(1, $"summary: {ok} weapons ported ({string.Join(", ", counts)}); {cats.Count} categories; {build.NewClips} clips; verify {(v ? "OK" : "FAILED")}");
        File.WriteAllLines(Path.Combine(outDir, "report.txt"), report);
        Console.WriteLine(report[1]);
        Console.WriteLine($"report: {Path.Combine(outDir, "report.txt")}");
        return v ? 0 : 2;
    }

    /// <summary>
    /// DSR decompresses c0000.anibnd and c0000_dlc.anibnd into fixed heaps: past them it panics at boot ("Out of memory.
    /// HeapID=...", DL_PANIC at DarkSoulsRemastered.exe+0xd53b66). Boot tests 2026-10-30 (decompressed bytes): c0000 5,035,458
    /// boots, 5,381,138 does not; c0000_dlc 9,120,946 boots, 11,743,362 does not (vanilla: 2,980,082 and 1,093,826). They share
    /// that memory: c0000_dlc is loaded first and c0000 then fails (dumps: the request is c0000's size). With the whole
    /// Collection mod set mounted, 3,722,642 + 8,773,330 boots and 3,992,194 + 8,840,882 does not.
    /// </summary>
    public const long MainBudget = 4_950_000, DlcBudget = 9_000_000, TotalBudget = 11_500_000;

    /// <summary><see cref="Assemble"/> within <see cref="MainBudget"/> / <see cref="DlcBudget"/>: the categories with the
    /// fewest weapons (the last ones D3 would hand out) are left out until both binders fit; their weapons keep the template
    /// moveset (logged). The categories stay allocated in categories.tsv, so they come back unchanged when room is made.</summary>
    static Build FitMemory(List<IGrouping<int, Member>> cats, DsrInputs dsrIn, Dictionary<string, Meta> metas, Dictionary<string, string> failed, List<string> report)
    {
        var kept = cats.ToList();
        var priority = cats.OrderByDescending(g => g.Any(m => m.Unique)).ThenByDescending(g => Weight(g)).ThenByDescending(g => g.Count()).ThenBy(g => g.First().Game == "ds3" ? 0 : 1).ThenBy(g => g.Min(m => m.SrcId)).Select(g => g.Key).ToList();
        while (true)
        {
            var scratch = new List<string>();
            var build = Assemble(kept, dsrIn, metas, failed, scratch);
            long main = Decompressed(build.Main), dlc = Decompressed(build.Dlc);
            if (main <= MainBudget && dlc <= DlcBudget && main + dlc <= TotalBudget || kept.Count == 0)
            {
                report.AddRange(scratch);
                report.Add($"memory: c0000.anibnd {main:N0} / {MainBudget:N0}, c0000_dlc.anibnd {dlc:N0} / {DlcBudget:N0}, together {main + dlc:N0} / {TotalBudget:N0} bytes decompressed; {cats.Count - kept.Count} categories left out");
                return build;
            }
            // drop the lowest-priority categories that cover the overshoot (own TAE + own clips), then check again
            long overMain = main - MainBudget, overDlc = dlc - DlcBudget, overTotal = main + dlc - TotalBudget;
            foreach (int c in priority.AsEnumerable().Reverse().Where(c => kept.Any(g => g.Key == c)).ToList())
            {
                if (overMain <= 0 && overDlc <= 0 && overTotal <= 0) break;
                var g = kept.First(x => x.Key == c);
                long taeBytes = build.Taes.TryGetValue(c, out var t) ? t.Write().Length : 0;
                long clipBytes = build.Clips.Where(k => k.Key / 10000 == c).Sum(k => (long)k.Value.Length);
                overMain -= taeBytes; overDlc -= clipBytes; overTotal -= taeBytes + clipBytes;
                kept.Remove(g);
                foreach (var m in g) { m.Status = "skipped"; m.Kept.Add($"a{c} left out: DSR's animation memory is full (c0000 {main:N0}, c0000_dlc {dlc:N0} bytes before; keeps the template moveset)"); }
            }
        }
    }

    static long Decompressed(byte[] dcx) =>
        dcx.AsSpan(0, 4).SequenceEqual("DCX\0"u8) ? System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(dcx.AsSpan(0x1C)) : dcx.Length;

    /// <summary>A group key without the clips' converter version (ds3_a036_030000_v2 â†’ ds3_a036_030000): a new converter
    /// re-encodes the same source clips, so the category keeps its meaning.</summary>
    static string Unversioned(string key) => System.Text.RegularExpressions.Regex.Replace(key, @"_v\d+(?=[;|]|$)", "");

    /// <summary>run 12: among unique groups, specials (a hosted art or template slots that carry a bullet) first, then the
    /// most own attacks; generic groups weigh 0.</summary>
    static int Weight(IEnumerable<Member> g)
    {
        var m = Representative(g);
        if (!m.Unique) return 0;
        bool special = m.Srcs.Values.Any(s => s.Game == "tpl") || m.Kept.Any(k => k.Contains(": hosts the "));
        return (special ? 1000 : 0) + m.Srcs.Count;
    }

    static Member Representative(IEnumerable<Member> g) => g.OrderBy(m => m.Game == "ds3" ? 0 : 1).ThenBy(m => m.SrcId).First();

    // ------------------------------------------------------------------ selection

    static bool Selected(string sel, string name, int id) =>
        sel == "all" || sel.Split(',').Any(s => s.Trim() == id.ToString() || s.Trim().Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Out of scope: shields (kind), bows / crossbows (arrow or bolt slots) and casting tools (magic flags) of the DSR
    /// template: their attacks are not melee swings this port models (their R1 is a cast / shot / bash). Logged.</summary>
    /// 2026-12-03 (install-prep15): an item listed in the unique specs (Rules/dsr-unique-specs.tsv) is in scope as a shield
    /// (its listed own two-handed attacks; guard, parry and the left hand keep the class) or as a bow (the shot path, see
    /// <see cref="IsBow"/>). Unlisted shields and bows stay out of scope.
    static string? OutOfScope(string kind, PARAM.Row? t, bool listed = false)
    {
        if (t == null) return "template row missing";
        bool casting = I(t, "enableMagic") != 0 || I(t, "enableSorcery") != 0 || I(t, "enableMiracle") != 0 || I(t, "enableVowMagic") != 0;
        bool ranged = I(t, "arrowSlotEquipable") != 0 || I(t, "boltSlotEquipable") != 0;
        if (kind == "shield" && listed && !casting && !ranged) return null;
        if (kind != "weapon") return $"{kind}: out of scope (melee weapons only)";
        if (IsBow(t) && listed) return null;
        if (ranged) return "bow / crossbow: out of scope (stretch goal, not done)";
        if (casting) return "casting tool: out of scope";
        return null;
    }

    /// <summary>Bow shot path (2026-12-03): a listed bow's source shot clip (DS3 2H R1 34000; DS2 the class shot clip
    /// aCC_24_0020, which the WeaponAttackMotionParam attackAnim CC23xxxx does not name) replaces the template's shot entries
    /// 4000 and 4030; the template's arrow event (type 2) moves to the source's release, the draw window (225 / 232) and the
    /// JumpTables follow DS3's; aiming (5500-5520) stays the template's.</summary>
    static bool IsBow(PARAM.Row? t) => t != null && I(t, "arrowSlotEquipable") != 0 && I(t, "enableMagic") == 0 && I(t, "enableMiracle") == 0;

    static readonly int[] BowShotSlots = [4000, 4030];

    static List<int> Family(PARAM wp, int dsrId) => wp.Rows.Where(r => r.ID >= dsrId && r.ID < dsrId + 1000).Select(r => r.ID).ToList();

    static IEnumerable<Member> SelectDs3(Ds3AnimSource src, PARAM wp, string sel)
    {
        var ds3 = GameParams.LoadDs3(Program.Paths["ds3-reg"], Program.Paths["smithbox"]);
        foreach (var c in File.ReadLines(DsrWeapons.OutDsr("weapons.tsv")).Skip(1).Select(l => l.Split('\t')))
        {
            if (c.Length < 12 || c[10] != "ok") continue;
            var m = new Member { Game = "ds3", SrcId = int.Parse(c[0]), Name = c[1], TemplateId = int.Parse(c[4]), DsrId = int.Parse(c[6]) };
            if (!Selected(sel, m.Name, m.SrcId)) continue;
            var t = wp[m.TemplateId];
            m.Rows = Family(wp, m.DsrId);
            if (t != null) { m.TSp = I(t, "spAtkcategory"); m.TMotion = I(t, "wepmotionCategory"); }
            bool listed = Uniques().ContainsKey(("ds3", m.SrcId)), bow = c[2] == "weapon" && IsBow(t);
            if (OutOfScope(c[2], t, listed) is { } why) { m.Status = "out of scope"; m.Kept.Add(why); yield return m; continue; }
            var r = ds3["EquipParamWeapon"][m.SrcId];
            if (r == null) { m.Status = "skipped"; m.Kept.Add("DS3 EquipParamWeapon row missing"); yield return m; continue; }
            int sp = I(r, "spAtkCategory"), mo = I(r, "wepmotionCategory");
            m.Dual = I(r, "isDualBlade") != 0 || c[2] == "shield";   // DS3 shields: the own two-handed attacks are the 033xxx set (034xxx imports the class bash)
            foreach (var s in Slots.Where(s => s.ShareOf == 0))
            {
                Ds3AnimSource.Resolved? res = null; int used = 0; var tried = new List<string>();
                int[] locals = Uniques().TryGetValue(("ds3", m.SrcId), out var spec) && spec.From.TryGetValue(s.Local, out int fromLocal) ? [fromLocal]
                    : [.. (m.Dual && s.Ds3Dual.Length > 0 ? s.Ds3Dual : []).Concat(s.Ds3)];
                foreach (int l in locals)
                {
                    try { res = src.Resolve(sp, mo, l); }
                    catch (Exception e) { tried.Add($"{l:D6}: {e.Message}"); continue; }
                    if (res != null) { used = l; break; }
                    tried.Add($"{l:D6}: none");
                }
                if (res == null) { m.Kept.Add($"{s.Local} {s.Name}: DS3 a{sp}/a{mo} {string.Join(", ", tried)} â†’ template kept"); continue; }
                var evs = res.Entry.Events;
                var x = new Src { Game = "ds3", Ds3Clip = res.ClipId, Key = $"ds3_a{res.ClipId / 1_000_000:D3}_{res.ClipId % 1_000_000:D6}_v{ConverterVersion}", Desc = $"DS3 {used:D6} ({res.How})" };
                x.Hits = evs.Where(e => e.Type == 1).Select(e => ((double)e.StartTime, (double)e.EndTime)).OrderBy(h => h.Item1).ToList();
                foreach (var e in evs.Where(e => e.Type == 0).OrderBy(e => e.StartTime))
                {
                    int jt = BitConverter.ToInt32(e.GetParameterBytes(false), 0);
                    x.Jt.TryAdd(jt, e.StartTime);
                }
                if (locals.Length == 1 && spec != null && spec.From.ContainsKey(s.Local)) x.FistHits = true;
                if (bow && s.Local == 4000)
                {
                    x.Shot = evs.Where(e => e.Type == 2).Select(e => (double)e.StartTime).DefaultIfEmpty(-1).Min();
                    foreach (int ty in new[] { 225, 232 })
                        if (evs.Where(e => e.Type == ty).ToList() is [var one]) x.Follow[ty] = (one.StartTime, one.EndTime);
                    x.Desc += $" shot at {F(x.Shot)} s";
                }
                else if (evs.Any(e => e.Type == 2)) x.Notes.Add($"DS3 bullet events not ported ({evs.Count(e => e.Type == 2)})");
                m.Srcs[s.Local] = x;
            }
            if (bow) BowShots(m);
            Src? art3 = null;
            if (Uniques().TryGetValue(("ds3", m.SrcId), out var u3) && int.TryParse(u3.Art, out int artLocal))
            {
                try
                {
                    if (src.Resolve(sp, mo, artLocal) is { } ar)
                    {
                        art3 = new Src { Game = "ds3", Ds3Clip = ar.ClipId, Key = $"ds3_a{ar.ClipId / 1_000_000:D3}_{ar.ClipId % 1_000_000:D6}_v{ConverterVersion}", Desc = $"DS3 art {artLocal:D6} ({ar.How})" };
                        art3.Hits = ar.Entry.Events.Where(e => e.Type == 1).Select(e => ((double)e.StartTime, (double)e.EndTime)).OrderBy(h => h.Item1).ToList();
                    }
                }
                catch (Exception e) { m.Kept.Add($"art {artLocal}: {e.Message}"); }
            }
            ApplyUnique(m, art3);
            if (!m.Unique || art3 == null) m.Kept.Add("weapon art: DSR has no weapon-art input (not hosted)");
            Finish(m, "ds3");
            yield return m;
        }
    }

    static IEnumerable<Member> SelectDs2(Ds2ClipSource src, PARAM wp, string sel)
    {
        var ds2 = GameParams.LoadDs2(Program.Paths["ds2-reg"], Program.Paths["smithbox"]);
        var wac = ds2["WeaponActionCategoryParam"]; var wam = ds2["WeaponAttackMotionParam"]; var w2 = ds2["WeaponParam"];
        foreach (var c in File.ReadLines(DsrWeapons.OutDsr("ds2-weapons.tsv")).Skip(1).Select(l => l.Split('\t')))
        {
            if (c.Length < 11 || c[10] != "ok") continue;
            var m = new Member { Game = "ds2", SrcId = int.Parse(c[0]), Name = c[1], TemplateId = int.Parse(c[4]), DsrId = int.Parse(c[6]) };
            if (!Selected(sel, m.Name, m.SrcId)) continue;
            var t = wp[m.TemplateId];
            m.Rows = Family(wp, m.DsrId);
            if (t != null) { m.TSp = I(t, "spAtkcategory"); m.TMotion = I(t, "wepmotionCategory"); }
            bool listed = Uniques().ContainsKey(("ds2", m.SrcId)), bow = c[2] == "weapon" && IsBow(t);
            if (OutOfScope(c[2], t, listed) is { } why) { m.Status = "out of scope"; m.Kept.Add(why); yield return m; continue; }
            var r = w2[m.SrcId];
            var a = r == null ? null : wac[I(r, "weaponActionCategoryId")];
            if (a == null) { m.Status = "skipped"; m.Kept.Add("DS2 WeaponParam / WeaponActionCategoryParam row missing"); yield return m; continue; }
            if (bow)
            {
                // DS2 bows: the WAM attackAnim (CC23xxxx) names no clip of its own; the class's shot clip is aCC_24_0020 (event 2300 = the arrow)
                int wamId = I(a, "atkIdSingle2HandNormal1st"); var row = wamId > 0 ? wam[wamId] : null;
                int cc = row == null ? 0 : I(row, "attackAnim") / 1_000_000, anim = cc * 1_000_000 + 240_020;
                var (clip, how) = cc > 0 ? src.ClipOf(anim) : (-1, $"WAM {wamId} missing");
                if (clip < 0) m.Kept.Add($"bow shot {anim}: {how} â†’ template kept");
                else
                {
                    var x = new Src { Game = "ds2", Ds2Clip = clip, Key = $"ds2_{clip}_1_1_v{ConverterVersion}", Desc = $"DS2 bow shot {anim} ({how}, speed 1)" };
                    x.Shot = src.Events(anim).Where(e => e.Type == 2300).Select(e => e.S).DefaultIfEmpty(-1).Min();
                    x.Desc += $" shot at {F(x.Shot)} s";
                    m.Srcs[4000] = x;
                }
                BowShots(m);
                ApplyUnique(m, null);
                m.Kept.Add("bow: aiming (5500-5520) and the 2H L2 special keep the template");
                Finish(m, "ds2");
                yield return m;
                continue;
            }
            foreach (var s in Slots.Where(s => s.ShareOf == 0))
            {
                int wamId = I(a, s.Ds2Field);
                var row = wamId > 0 ? wam[wamId] : null;
                if (row == null) { m.Kept.Add($"{s.Local} {s.Name}: DS2 {s.Ds2Field} = WAM {wamId} missing â†’ template kept"); continue; }
                int anim = I(row, "attackAnim");
                var (clip, how) = src.ClipOf(anim);
                if (clip < 0) { m.Kept.Add($"{s.Local} {s.Name}: DS2 attackAnim {anim}: {how} â†’ template kept"); continue; }
                double s0 = Get(row, "startPlaySpeed"), s1 = Get(row, "endPlaySpeed");
                if (s0 <= 0.05) s0 = 1; if (s1 <= 0.05) s1 = 1;
                var x = new Src { Game = "ds2", Ds2Clip = clip, S0 = s0, S1 = s1, Key = $"ds2_{clip}_{F(s0)}_{F(s1)}_v{ConverterVersion}", Desc = $"DS2 {s.Ds2Field} WAM {wamId} attackAnim {anim} ({how}, speed {F(s0)}â†’{F(s1)})" };
                x.Hits = src.Hits(anim);
                if (x.Hits.Count == 0) x.Notes.Add(src.HasTae(anim) ? "no 2200 hit event" : "no c000100_pl TAE");
                m.Srcs[s.Local] = x;
            }
            Src? art2 = null;
            if (Uniques().TryGetValue(("ds2", m.SrcId), out var u2) && u2.Art.StartsWith("atkId"))
            {
                int wamId = I(a, u2.Art); var row = wamId > 0 ? wam[wamId] : null;
                if (row != null && I(row, "attackAnim") is int anim && anim > 0 && src.ClipOf(anim) is { Clip: >= 0 } co)
                {
                    double s0 = Get(row, "startPlaySpeed"), s1 = Get(row, "endPlaySpeed");
                    if (s0 <= 0.05) s0 = 1; if (s1 <= 0.05) s1 = 1;
                    art2 = new Src { Game = "ds2", Ds2Clip = co.Clip, S0 = s0, S1 = s1, Key = $"ds2_{co.Clip}_{F(s0)}_{F(s1)}_v{ConverterVersion}", Desc = $"DS2 {u2.Art} WAM {wamId} attackAnim {anim} ({co.How})", Hits = src.Hits(anim) };
                }
            }
            ApplyUnique(m, art2);
            if (!m.Unique || art2 == null) m.Kept.Add("weapon art (2H L2 special): DSR has no input for it (not hosted)");
            Finish(m, "ds2");
            yield return m;
        }
    }

    /// <summary>The template override's entries a port of <paramref name="m"/> does not replace (they are imported): weapons
    /// whose overrides differ only in entries the port replaces anyway share a category.</summary>
    static string ImportKey(DsrInputs d, Member m)
    {
        if (m.TSp == 0 || !d.Taes.TryGetValue(m.TSp, out var sp)) return "";
        var covered = new HashSet<int>(m.Srcs.Keys);
        foreach (var s in AllSlots.Where(s => s.ShareOf != 0 && covered.Contains(s.ShareOf))) covered.Add(s.Local);
        foreach (int l in covered.ToList()) covered.Add(l + 40);
        return string.Join(",", sp.Anims.Where(a => !covered.Contains((int)a.Id)).Select(a => $"{a.Id}>{(a.FileType == 1 ? a.ImportFromId : m.TSp * 10000 + (int)a.Id)}"));
    }

    /// <summary>Bow shot path: only the shot slots stay, each playing the 4000 source (the template's own events per slot).</summary>
    static void BowShots(Member m)
    {
        int other = m.Srcs.Keys.Count(k => k != 4000);
        if (m.Srcs.TryGetValue(4000, out var shot)) m.Srcs = BowShotSlots.ToDictionary(l => l, _ => shot);
        else m.Srcs = [];
        if (other > 0) m.Kept.Add($"bow: {other} melee slots resolved in the source left on the template (shots only)");
    }

    static void Finish(Member m, string game)
    {
        if (m.Srcs.Count == 0) { m.Status = "skipped"; m.Kept.Add("no slot resolved"); return; }
        m.Sig = game + "|" + string.Join(";", m.Srcs.OrderBy(kv => kv.Key).Select(kv => $"{kv.Key}:{kv.Value.Key}"));
    }

    // ------------------------------------------------------------------ clip conversion

    static Meta? LoadMeta(string dir, string key)
    {
        try
        {
            string j = Path.Combine(dir, key + ".json"), h = Path.Combine(dir, key + ".hkx");
            if (!File.Exists(j) || !File.Exists(h)) return null;
            var m = JsonSerializer.Deserialize<Meta>(File.ReadAllText(j));
            return m != null && m.Version == ConverterVersion && m.Bytes == new FileInfo(h).Length ? m : null;
        }
        catch { return null; }
    }

    public static byte[] CachedHkx(string key) => File.ReadAllBytes(Path.Combine(DsrWeapons.OutDsr("movesets", "cache"), key + ".hkx"));

    static void Convert(Src s, SrcClip clip, DsrRetarget rt, System.Collections.Concurrent.ConcurrentDictionary<SrcSkeleton, DsrRetarget.Map> maps, byte[] template, string dir)
    {
        var map = maps.GetOrAdd(clip.Sk, rt.MapFor);
        double d = clip.Duration;
        Func<double, double> srcTime = s.Game == "ds2" ? t => SrcOfOut(t, d, s.S0, s.S1) : t => Math.Min(t, d);
        double outDur = s.Game == "ds2" ? OutOfSrc(d, d, s.S0, s.S1) : d;
        var o = rt.Run(clip, map, srcTime, outDur);
        var enc = HkSplineEncoder.Encode(o.Tracks, [], 1f / DsrRetarget.Fps, ClipRotTolDeg, ClipPosTol, TrackScale(rt));
        var bytes = new DsrHkxWriter(template).Write(enc, o.Root);
        Interlocked.Add(ref splineBytes, enc.Data.Length); Interlocked.Add(ref clipBytes, bytes.Length); Interlocked.Add(ref frameCount, o.Frames);
        // decode back
        var back = new HkSplineAnim(new HkTagfile(bytes));
        if (back.NumFrames != o.Frames || back.TrackCount != o.Tracks.Count) throw new InvalidDataException($"decode back: {back.NumFrames} frames / {back.TrackCount} tracks, wrote {o.Frames} / {o.Tracks.Count}");
        double maxDeg = 0;
        for (int t = 0; t < back.TrackCount; t++)
            for (int f = 0; f < back.NumFrames; f++)
            {
                var (_, R, _) = back.Sample(t, f);
                double dq = Math.Abs(Quaternion.Dot(R, o.Tracks[t][f].R));
                maxDeg = Math.Max(maxDeg, 2 * Math.Acos(Math.Min(1, dq)) * 180 / Math.PI);
            }
        if (maxDeg > 2) throw new InvalidDataException($"decode back: rotation error {maxDeg:0.00}Â°");
        var meta = new Meta
        {
            Version = ConverterVersion, Frames = o.Frames, Duration = o.Duration, SrcDuration = (float)d, JointCm = Math.Round(o.JointCm, 2),
            MaxStepDeg = Math.Round(o.MaxStepDeg, 2), MaxStepBone = o.MaxStepBone, EncodeMaxDeg = Math.Round(maxDeg, 4), RootEnd = o.Root[^1][..4],
            Unmapped = map.Unmapped, Bytes = bytes.Length,
        };
        AtomicFile.WriteAllBytes(Path.Combine(dir, s.Key + ".hkx"), bytes);
        File.WriteAllText(Path.Combine(dir, s.Key + ".json"), JsonSerializer.Serialize(meta));   // last: marks a complete entry
    }

    // ------------------------------------------------------------------ assembly

    public sealed class Build
    {
        public byte[] Main = [], Dlc = [];
        public int NewTaes, NewClips;
        public Dictionary<int, DsrTae> Taes = [];               // category â†’ TAE
        public Dictionary<int, byte[]> Clips = [];              // new clip id â†’ hkx
        public Dictionary<int, List<int>> PortedSlots = [];
    }

    /// <summary>Resolved DSR template animation for local <paramref name="l"/>: the entry whose events apply and the clip id.</summary>
    public static (DsrTae.Anim Ev, int Clip, string How)? ResolveDsr(DsrInputs d, int sp, int motion, int l)
    {
        foreach (int t in sp != 0 && sp != motion ? new[] { sp, motion } : [motion])
            if (d.Taes.TryGetValue(t, out var tae) && tae.Find(l) is { } a) return Follow(d, t, a, motion, 0);
        return null;
    }

    public static (DsrTae.Anim Ev, int Clip, string How)? Follow(DsrInputs d, int t, DsrTae.Anim a, int motion, int depth)
    {
        if (depth > 4) return null;
        if (a.FileType == 1)
        {
            int tt = a.ImportFromId / 10000, ll = a.ImportFromId % 10000;
            if (!d.Taes.TryGetValue(tt, out var tae) || tae.Find(ll) is not { } b) return null;
            var r = Follow(d, tt, b, motion, depth + 1);
            return r == null ? null : r.Value with { How = $"a{t} import {a.ImportFromId} â†’ {r.Value.How}" };
        }
        if (a.ImportsHkx && a.ImportHkxSourceId > 0) return (a, a.ImportHkxSourceId, $"a{t} {a.Id} (hkx {a.ImportHkxSourceId})");
        int own = t * 10000 + (int)a.Id;
        if (d.HasClip(own)) return (a, own, $"a{t} {a.Id}");
        int cls = motion * 10000 + (int)a.Id;
        return d.HasClip(cls) ? (a, cls, $"a{t} {a.Id} (class clip {cls})") : null;
    }

    static Build Assemble(List<IGrouping<int, Member>> cats, DsrInputs d, Dictionary<string, Meta> metas, Dictionary<string, string> failed, List<string> report)
    {
        var b = new Build();
        var owner = new Dictionary<string, int>();   // source clip key â†’ new clip id holding it
        foreach (var g in cats)
        {
            int c = g.Key;
            var rep = Representative(g);
            // the representative template: the members' most common one (same source moveset and override by construction)
            var tpl = g.GroupBy(m => (m.TSp, m.TMotion)).OrderByDescending(x => x.Count()).ThenBy(x => x.Key.TMotion).First().Key;
            var cls = d.Taes[tpl.TMotion];
            var tae = new DsrTae { Flags = [.. cls.Flags], Id = 2000 + c, SkeletonName = cls.SkeletonName, SibName = cls.SibName };
            var lines = new List<string>();
            var ported = new List<int>();
            var entries = new List<(SlotDef Slot, int Local, int TemplateLocal)>();
            foreach (var s in AllSlots)
            {
                entries.Add((s, s.Local, s.Local));
                if (d.Taes[tpl.TMotion].Find(s.Local + 40) != null) entries.Add((s, s.Local + 40, s.Local + 40));   // the +40 alternate set (selector UNKNOWN)
            }
            var clipOfLocal = new Dictionary<int, int>();
            foreach (var (s, l, tl) in entries)
            {
                int srcSlot = s.ShareOf != 0 ? s.ShareOf : s.Local;
                if (!rep.Srcs.TryGetValue(srcSlot, out var src)) continue;
                if (src.Game == "tpl")
                {
                    // run 12: the template's own clip and events in an own entry (a special adds its bullet event to it)
                    var tr = ResolveDsr(d, tpl.TSp, tpl.TMotion, tl);
                    if (tr == null) { lines.Add($"  {l}: template a{tpl.TSp}/a{tpl.TMotion} has no {tl} â†’ not added"); continue; }
                    var ta = new DsrTae.Anim { Id = l, FileType = 0, ImportsHkx = true, ImportHkxSourceId = tr.Value.Clip, Name = $"a{tr.Value.Clip / 10000}_{tr.Value.Clip % 10000:D4}.HKXwin" };
                    ta.Events = tr.Value.Ev.Events.Select(e => e.Clone()).ToList();
                    tae.Anims.Add(ta); ported.Add(l);
                    lines.Add($"  {l} {s.Name}: template {tr.Value.How} (hkx {tr.Value.Clip}, events kept) for a special");
                    continue;
                }
                if (failed.TryGetValue(src.Key, out var why)) { lines.Add($"  {l}: source clip failed ({why}) â†’ template"); continue; }
                if (!metas.TryGetValue(src.Key, out var meta)) { lines.Add($"  {l}: source clip not converted â†’ template"); continue; }
                var res = ResolveDsr(d, tpl.TSp, tpl.TMotion, tl);
                if (res == null) { lines.Add($"  {l}: template a{tpl.TSp}/a{tpl.TMotion} has no {tl} â†’ not added"); continue; }
                var (tev, tclip, thow) = res.Value;
                float tDur = d.ClipDuration(tclip);
                var a = new DsrTae.Anim { Id = l, FileType = 0 };
                if (owner.TryGetValue(src.Key, out int have)) { a.ImportsHkx = true; a.ImportHkxSourceId = have; a.Name = $"a{have / 10000}_{have % 10000:D4}.HKXwin"; }
                else
                {
                    int id = c * 10000 + l;
                    owner[src.Key] = id; b.Clips[id] = CachedHkx(src.Key);
                    a.Name = $"a{c}_{l:D4}.HKXwin";
                }
                clipOfLocal[l] = a.ImportsHkx ? a.ImportHkxSourceId : c * 10000 + l;
                var (evs, note) = Events(tev, tDur, src, meta);
                if (LeftHostSlots.Contains(s) && evs.RemoveAll(e => e.Type == 1) is int nAtk and > 0) note += $"; {nAtk} template attack event(s) (the parry) dropped: the hosted art replaces it";
                a.Events = evs;
                tae.Anims.Add(a);
                ported.Add(l);
                lines.Add($"  {l} {s.Name}: {src.Desc} â†’ {(a.ImportsHkx ? $"hkx of {a.ImportHkxSourceId}" : $"clip {c * 10000 + l}")} ({F(meta.Duration)} s, joints {F(meta.JointCm)} cm, step {F(meta.MaxStepDeg)}Â° {meta.MaxStepBone}, encode {F(meta.EncodeMaxDeg)}Â°, root end {V(meta.RootEnd)}); template {thow} ({F(tDur)} s, root end {V(d.RootEnd(tclip))}); {note}{(src.Notes.Count > 0 ? "; " + string.Join("; ", src.Notes) : "")}{(s.Note != "" ? "; " + s.Note : "")}");
            }
            // ids the port does not fill: the template override's entries, imported (the class TAE answers the rest)
            if (tpl.TSp != 0 && d.Taes.TryGetValue(tpl.TSp, out var spTae))
                foreach (var a in spTae.Anims.Where(a => !ported.Contains((int)a.Id)))
                    tae.Anims.Add(new DsrTae.Anim { Id = a.Id, FileType = 1, ImportFromId = a.FileType == 1 ? a.ImportFromId : tpl.TSp * 10000 + (int)a.Id });
            tae.Anims = tae.Anims.OrderBy(a => a.Id).ToList();
            b.Taes[c] = tae;
            b.PortedSlots[c] = ported;
            report.Add($"== a{c}: {g.Count()} weapons ({string.Join(", ", g.Select(m => m.Name))}); source {rep.Game} {rep.Name}; template override a{tpl.TSp}, class a{tpl.TMotion}; {ported.Count} entries ported, {tae.Anims.Count - ported.Count} imported from a{tpl.TSp}");
            report.AddRange(lines);
            foreach (var m in g) m.Status = ported.Count > 0 ? "ok" : "skipped";
            foreach (var m in g.Where(m => ported.Count == 0)) m.Kept.Add("no entry ported (template lacks every slot the source has)");
            foreach (var m in g.Where(m => (m.TSp, m.TMotion) != tpl)) m.Kept.Add($"template a{m.TSp}/a{m.TMotion} differs from the group's a{tpl.TSp}/a{tpl.TMotion}: events follow the group's");
        }
        // binders
        var main = d.ReadMain(); var dlc = d.ReadDlc();
        var tflags = main.Files.First(f => f.ID == 5000000).Flags;
        foreach (var (c, t) in b.Taes)
            main.Files.Add(new BinderFile(tflags, 5000000 + c, $"N:\\FRPG\\data\\Model\\chr\\c0000\\taeNew\\x64\\a{c}.tae", t.Write()));
        var cflags = dlc.Files.First(f => f.Name.EndsWith(".hkx", StringComparison.OrdinalIgnoreCase)).Flags;
        foreach (var (id, bytes) in b.Clips)
            dlc.Files.Add(new BinderFile(cflags, id, $"N:\\FRPG\\data\\Model\\chr\\c0000\\hkxx64\\a{id / 10000}\\a{id / 10000}_{id % 10000:D4}.hkx", bytes));
        main.Files = main.Files.OrderBy(f => f.ID).ToList();
        dlc.Files = dlc.Files.OrderBy(f => f.ID).ToList();
        b.Main = main.Write(); b.Dlc = dlc.Write();
        b.NewTaes = b.Taes.Count; b.NewClips = b.Clips.Count;
        return b;
    }

    /// <summary>D5: the template's events warped onto the source timing, attack windows from the source.</summary>
    static (List<DsrTae.Event> Events, string Note) Events(DsrTae.Anim tev, float tDur, Src src, Meta meta)
    {
        double oDur = meta.Duration, d = meta.SrcDuration;
        double Out(double tau) => src.Game == "ds2" ? OutOfSrc(tau, d, src.S0, src.S1) : tau;
        var hitsOut = src.Hits.Select(h => (S: Out(h.S), E: Out(h.E))).Where(h => h.E > h.S).ToList();
        // a remapped slot on a DSR fist template: the fist attack event (type 307) stands for the attack event (type 1)
        int hitType = src.FistHits && !tev.Events.Any(e => e.Type == 1) ? 307 : 1;
        var tHits = tev.Events.Where(e => e.Type == hitType).ToList();
        var from = new List<double> { 0 }; var to = new List<double> { 0 };
        string note;
        if (tHits.Count > 0 && hitsOut.Count > 0)
        {
            from.Add(tHits.Min(e => e.Start) / tDur); to.Add(hitsOut.Min(h => h.S) / oDur);
            from.Add(tHits.Max(e => e.End) / tDur); to.Add(hitsOut.Max(h => h.E) / oDur);
            const double eps = 1e-4;
            for (int i = 1; i < from.Count; i++) { from[i] = Math.Max(from[i], from[i - 1] + eps); to[i] = Math.Max(to[i], to[i - 1] + eps); }
            note = $"hit {F(tHits.Min(e => e.Start))}-{F(tHits.Max(e => e.End))} â†’ {string.Join(" ", hitsOut.Select(h => $"{F(h.S)}-{F(h.E)}"))} s";
        }
        else note = hitsOut.Count == 0 ? "source has no hit window: template windows scaled" : "template has no attack event: none added";
        from.Add(1); to.Add(1);
        bool mono = true;
        for (int i = 1; i < from.Count; i++) mono &= from[i] > from[i - 1] && to[i] > to[i - 1];
        if (!mono) { from = [0, 1]; to = [0, 1]; note += " (anchors not increasing: linear warp)"; }
        float W(float t) => (float)Math.Max(0, Movesets.Ds2MovesetPorter.Warp(t / tDur, [.. from], [.. to]) * oDur);
        var outEv = new List<DsrTae.Event>();
        var hitTemplate = tHits.FirstOrDefault();
        foreach (var e in tev.Events)
        {
            if (e.Type == hitType && hitsOut.Count > 0) continue;
            var x = e.Clone(); x.Start = W(e.Start); x.End = Math.Max(x.Start, W(e.End));
            outEv.Add(x);
        }
        if (hitTemplate != null && hitsOut.Count > 0)
            foreach (var h in hitsOut) { var x = hitTemplate.Clone(); x.Start = (float)h.S; x.End = (float)h.E; outEv.Add(x); }
        // bow shot path: the template's arrow event(s) at the source's release; the draw window as DS3's
        if (src.Shot >= 0)
        {
            float shotOut = (float)Out(src.Shot);
            var arrows = outEv.Where(e => e.Type == 2).ToList();
            foreach (var e in arrows) { float len = e.End - e.Start; e.Start = shotOut; e.End = shotOut + len; }
            note += $"; arrow ({arrows.Count}) at {F(shotOut)} s";
            foreach (var (ty, w) in src.Follow)
                if (outEv.Where(e => e.Type == ty).ToList() is [var one]) { one.Start = (float)w.S; one.End = (float)Math.Max(w.S, w.E); note += $"; {ty} {F(w.S)}-{F(w.E)}"; }
        }
        // DS3: combo / cancel JumpTables open when DS3's do (their blend events, type 300 with the same id, move along)
        if (src.Game == "ds3")
        {
            var moved = new List<string>();
            // bow shots: every JumpTable both sides open after the start (the recovery's cancel points) follows DS3
            foreach (int jt in src.Shot >= 0 ? src.Jt.Keys.OrderBy(k => k).ToArray() : JtFollow)
            {
                if (!src.Jt.TryGetValue(jt, out double sj)) continue;
                var ev = outEv.Where(e => e.Type == 0 && e.Params is { Length: >= 4 } && e.I32(0) == jt).OrderBy(e => e.Start).FirstOrDefault();
                if (ev == null) continue;
                if (src.Shot >= 0 && (ev.Start < 0.01f || sj < 0.01)) continue;
                float delta = (float)sj - ev.Start;
                ev.Start = (float)sj; if (ev.End < ev.Start) ev.End = ev.Start;
                foreach (var bl in outEv.Where(e => e.Type == 300 && e.Params is { Length: >= 4 } && (e.I32(0) & 0xFFFF) == jt))
                { bl.Start = Math.Max(0, bl.Start + delta); bl.End = Math.Max(bl.Start, bl.End + delta); }
                moved.Add($"JT{jt}@{F(sj)}");
            }
            if (moved.Count > 0) note += "; " + string.Join(" ", moved);
        }
        return (outEv, note);
    }
}

/// <summary>DSR vanilla inputs: c0000.anibnd.dcx (TAEs, skeleton) and the split clip anibnds. Prefers out\dsr-backup\chr
/// (install-dsr.cmd's saved originals) over the game folder, so a re-run never layers onto an installed port.</summary>
public sealed class DsrInputs
{
    public string ChrDir = "";
    public Dictionary<int, DsrTae> Taes = [];
    public Dictionary<int, byte[]> TaeBytes = [];
    public SrcSkeleton Skeleton = null!;
    readonly Dictionary<int, (string Archive, byte[] Bytes)> clips = [];
    readonly Dictionary<int, float> durations = [];
    public long MainSize, DlcSize;
    public string MainPath = "", DlcPath = "";

    public static string Chr(string file)
    {
        string bk = Path.Combine(Program.Paths["out"], "dsr-backup", "chr", file);
        return File.Exists(bk) ? bk : DsrWeapons.DsrData("chr", file);
    }

    public static DsrInputs Open()
    {
        var d = new DsrInputs { MainPath = Chr("c0000.anibnd.dcx"), DlcPath = Chr("c0000_dlc.anibnd.dcx") };
        d.ChrDir = Path.GetDirectoryName(d.MainPath)!;
        var main = BND3.Read(d.MainPath);
        d.MainSize = new FileInfo(d.MainPath).Length; d.DlcSize = new FileInfo(d.DlcPath).Length;
        foreach (var f in main.Files.Where(f => f.ID >= 5000000 && f.ID < 6000000))
        {
            d.TaeBytes[f.ID - 5000000] = f.Bytes;
            d.Taes[f.ID - 5000000] = DsrTae.Read(f.Bytes);
        }
        if (d.Taes.Keys.Any(c => DsrMovesetPorter.FreeCategories.Contains(c) || c > 200))
            throw new InvalidDataException($"{d.MainPath} already holds TAEs on categories GearPort allocates ({string.Join(", ", d.Taes.Keys.Where(c => DsrMovesetPorter.FreeCategories.Contains(c) || c > 200))}): give the vanilla file (out\\dsr-backup\\chr or --dsr)");
        d.Skeleton = SrcSkeleton.FromDs1(Ds1AnimBridge.ReadSkeleton(new HkTagfile(main.Files.First(f => f.ID == 4000000).Bytes)));
        string[] names = ["c0000_a00_lo", "c0000_a00_md", "c0000_a00_hi", .. Enumerable.Range(0, 10).Select(i => $"c0000_a{i}x"), "c0000_dlc"];
        foreach (var n in names)
        {
            string p = n == "c0000_dlc" ? d.DlcPath : Chr(n + ".anibnd.dcx");
            if (!File.Exists(p)) continue;
            foreach (var f in BND3.Read(p).Files.Where(f => f.Name.EndsWith(".hkx", StringComparison.OrdinalIgnoreCase))) d.clips.TryAdd(f.ID, (n, f.Bytes));
        }
        return d;
    }

    public string Describe() => $"{MainPath} ({Taes.Count} TAEs), {clips.Count} clips in {clips.Values.Select(c => c.Archive).Distinct().Count()} anibnds, skeleton {Skeleton.Names.Count} bones";
    public bool HasClip(int id) => clips.ContainsKey(id);
    public byte[]? Clip(int id) => clips.TryGetValue(id, out var c) ? c.Bytes : null;
    public string ArchiveOf(int id) => clips.TryGetValue(id, out var c) ? c.Archive : "";
    public IEnumerable<int> ClipIds => clips.Keys;
    public BND3 ReadMain() => BND3.Read(MainPath);
    public BND3 ReadDlc() => BND3.Read(DlcPath);

    public float[] RootEnd(int id)
    {
        var b = Clip(id);
        return b != null && Ds1AnimBridge.ReadReferenceFrame(new HkTagfile(b)) is { } rf && rf.Samples.Count > 0 ? rf.Samples[^1] : [];
    }

    public float ClipDuration(int id)
    {
        lock (durations)
        {
            if (durations.TryGetValue(id, out var v)) return v;
            var b = Clip(id) ?? throw new FileNotFoundException($"DSR clip {id} missing");
            return durations[id] = new HkSplineAnim(new HkTagfile(b)).Duration;
        }
    }
}

