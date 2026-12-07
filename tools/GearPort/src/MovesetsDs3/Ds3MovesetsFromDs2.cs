using System.Diagnostics;
using System.Text;
using GearPort.Movesets;
using SoulsFormats;
using static GearPort.Cells;

namespace GearPort.MovesetsDs3;

/// <summary>
/// <c>port-ds3-movesets-ds2 --build DIR --rows ds2-weapon-rows.tsv [--weapons all|DS3ROW+DS3ROW] [--ds2-data DIR]
/// [--ds2-reg FILE] [--ds3-chr DIR]</c>: Bonfire Collection's DS2 weapons in DS3 (EquipParamWeapon rows 40,000,000-56,730,000
/// of DIR\Data0.bdt, listed in Rules\ds2-weapon-rows.tsv: ds2Weapon, ds3Row, kind, name) get their OWN DS2 attack
/// animations instead of their DS3 template's class moveset (research /home/user/research/ds3-target-movesets.md D1-D8;
/// shared rules in <see cref="Ds3MovesetCore"/>). Per weapon: each DS3 slot of <see cref="Slots"/> is resolved through
/// DS2's WeaponActionCategoryParam → WeaponAttackMotionParam → attack state machine leaf (<see cref="Ds2MoveSource"/>);
/// the resolved set + the DS3 template's class / override TAE is the moveset key, one new DS3 category per key. Clips are
/// converted once per (DS2 clip, play speeds) and played at DS2's WeaponAttackMotionParam speeds; entries get DS2's hit
/// windows (c000100_pl 2200) and DS2's cancel windows (CancelControl_* → the DS3 JumpTables of the same input, rule D7)
/// with the template's judge ids, sounds and effects. The row's spAtkCategory is set to the category in DIR\Data0.bdt;
/// wepmotionCategory, swordArtsParamId and behaviorVariationId stay the template's (A1: weapon arts stay DS3's). Then the
/// chr binders are assembled with the DS1 front-end's categories into out\ds3\chr and verified.
/// <para>Scope: melee (left-hand attacks, power stance, plunges, guard counters and DS2's two-handed L2 keep the
/// template's; bows, crossbows, staves, chimes, pyromancy flames and shields keep the template moveset, logged).</para>
/// </summary>
public static class Ds3MovesetsFromDs2
{
    /// <summary>DS3 local id ← DS2 WeaponActionCategoryParam field (rule D2). DS2 combos alternate 1st/2nd, so DS3's third
    /// R1 plays DS2's 1st; DS3's heavy charge/release/sub entries all play DS2's heavy (S4); DS2's guard-break attack is
    /// DS3's kick; DS2's jump attack (forward + R2) is DS3's 030600.</summary>
    public static readonly (int Ds3, string Field, string Name)[] Slots =
    [
        (30000, "atkIdSingle1HandNormal1st", "1H R1 #1"), (30010, "atkIdSingle1HandNormal2nd", "1H R1 #2"), (30020, "atkIdSingle1HandNormal1st", "1H R1 #3"),
        (30100, "atkIdGuardBreak1Hand", "1H kick"),
        (30320, "atkIdSingle1HandStrong1st", "1H R2 #1"), (30321, "atkIdSingle1HandStrong1st", "1H R2 #1 release"), (30330, "atkIdSingle1HandStrong1st", "1H R2 #1 (sub)"),
        (30340, "atkIdSingle1HandStrong2nd", "1H R2 #2"), (30341, "atkIdSingle1HandStrong2nd", "1H R2 #2 release"),
        (30500, "atkIdSingle1HandDash", "1H running"), (30600, "atkIdSingle1HandJump", "1H jump (fwd R2)"),
        (30900, "atkIdSingle1HandRolling", "1H rolling"), (30920, "atkIdSingle1HandStep", "1H backstep"),
        (34000, "atkIdSingle2HandNormal1st", "2H R1 #1"), (34010, "atkIdSingle2HandNormal2nd", "2H R1 #2"), (34020, "atkIdSingle2HandNormal1st", "2H R1 #3"),
        (34100, "atkIdGuardBreak2Hand", "2H kick"),
        (34320, "atkIdSingle2HandStrong1st", "2H R2 #1"), (34321, "atkIdSingle2HandStrong1st", "2H R2 #1 release"), (34330, "atkIdSingle2HandStrong1st", "2H R2 #1 (sub)"),
        (34340, "atkIdSingle2HandStrong2nd", "2H R2 #2"), (34341, "atkIdSingle2HandStrong2nd", "2H R2 #2 release"),
        (34500, "atkIdSingle2HandDash", "2H running"), (34600, "atkIdSingle2HandJump", "2H jump (fwd R2)"),
        (34900, "atkIdSingle2HandRolling", "2H rolling"), (34920, "atkIdSingle2HandStep", "2H backstep"),
    ];

    /// <summary>2026-12-03, --override-only on a bow / crossbow row: the shot only. DS3's bow fire (AttackArrowRightFire, 034000)
    /// shares its id with the two-handed R1; DS2's two-handed R1 of a bow is its shot. The template's other entries (aim,
    /// reload, the art) are imported unchanged; the template's bullet event (the arrow) is kept and warped.</summary>
    public static readonly (int Ds3, string Field, string Name)[] RangedSlots =
    [
        (34000, "atkIdSingle2HandNormal1st", "2H R1 / bow shot"),
    ];

    /// <summary>D7: DS2 CancelControl track → DS3 JumpTable of the same input (Ds2MovesetPorter.CancelFromDs3, inverted).
    /// The track's window is when the input does NOT cancel; the DS3 JumpTable opens where it ends.</summary>
    public static readonly Dictionary<string, int> CancelJt = new()
    {
        ["CancelControl_Attack1L"] = 4, ["CancelControl_Attack1H"] = 4, ["CancelControl_Attack2L"] = 16, ["CancelControl_Attack2H"] = 16,
        ["CancelControl_Avoid"] = 26, ["CancelControl_Move"] = 11,
    };

    /// <summary>D1: DS2 WeaponTypeParam ranges that are not melee (Bonfire Rules\ds2-weapon-types.tsv classes).</summary>
    public static string KindOf(string rowKind, int type) => rowKind == "shield" ? "shield" : type switch
    {
        >= 10 and <= 11 => "catalyst",
        >= 330 and <= 359 or >= 650 and <= 659 => "catalyst",
        >= 360 and <= 389 or >= 540 and <= 579 => "ranged",
        _ => "melee",
    };

    public sealed class Weapon
    {
        public int Ds2Id, Ds3Row, Ds2Type, Motion, TemplateSpAtk;
        public string Name = "", Kind = "";
        public float[] Speed = [];
        public List<(int Ds3, string Name, Ds2MoveSource.Leaf L, float S0, float S1, int Wam)> Slots = [];
        public List<string> Kept = [];
        public string Key = "", Skip = "";
        public int Category;
        /// <summary>--override-only bow / crossbow (2026-12-03): <see cref="RangedSlots"/>, no hit needed, bullets kept.</summary>
        public bool Ranged;
    }

    static string Report => Path.Combine(Ds3MovesetCore.Dir, "report-ds2.txt");

    public static int Run(string[] args)
    {
        var sw = Stopwatch.StartNew();
        var log = new List<string> { $"port-ds3-movesets-ds2 (DS2 → DS3) {DateTime.Now:yyyy-MM-dd HH:mm}" };
        if (!Program.Paths.TryGetValue("build", out var buildDir) || !Program.Paths.TryGetValue("rows", out var rowsPath))
        { Console.Error.WriteLine("port-ds3-movesets-ds2 --build DIR --rows ds2-weapon-rows.tsv"); return 1; }
        string regPath = Path.Combine(buildDir, "Data0.bdt");
        if (!File.Exists(regPath)) { Console.Error.WriteLine($"no {regPath}"); return 1; }
        if (!File.Exists(rowsPath)) { Console.Error.WriteLine($"no {rowsPath}"); return 1; }
        File.Copy(rowsPath, Path.Combine(Ds3MovesetCore.Dir, "ds2-weapon-rows.tsv"), true);
        string ds2Data = Program.Paths.TryGetValue("ds2-data", out var dd) ? dd : Path.Combine(Program.Paths["data"], "ds2");
        var ds2 = Ds2MoveSource.Open(ds2Data, Program.Paths["ds2-reg"]);
        var ds3 = Ds3AnimSource.Open(Ds3MovesetCore.Ds3ChrIn());
        var (vAni, _) = Ds3MovesetCore.ReadBnd(Path.Combine(Ds3MovesetCore.Ds3ChrIn(), "c0000.anibnd.dcx"));
        var (vBeh, _) = Ds3MovesetCore.ReadBnd(Path.Combine(Ds3MovesetCore.Ds3ChrIn(), "c0000.behbnd.dcx"));
        var behIndex = new Ds3Behavior(vBeh);
        var reg = new Ds1ToDs3.Ds3Regulation(regPath);
        var wp = reg["EquipParamWeapon"];
        var cats = new Ds3MovesetCore.CategoryTable();
        log.Add($"inputs: DS2 {ds2.AnibndPath}, params {Program.Paths["ds2-reg"]}; DS3 {Ds3MovesetCore.Ds3ChrIn()}; regulation {regPath}; rows {rowsPath} ({sw.Elapsed.TotalSeconds:0.0} s)");

        // ---- selection
        string want = Program.Paths.GetValueOrDefault("weapons", "all");
        var ids = want == "all" ? null : want.Split('+', ',').Select(int.Parse).ToHashSet();
        // --override-only DS3ROW+... (2026-12-03): bows / crossbows of these rows get their own DS2 shot (RangedSlots)
        var overrideOnly = Program.Paths.GetValueOrDefault("override-only", "").Split('+', ',', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToHashSet();
        // --ds2-leaf ANIM=CLIPPREFIX@NODE[,...] (2026-12-03): attacks outside the attack state machine (bow shots), by leaf
        var leafOverride = Program.Paths.GetValueOrDefault("ds2-leaf", "").Split(',', StringSplitOptions.RemoveEmptyEntries).Select(x => x.Split('=', '@'))
            .ToDictionary(x => int.Parse(x[0]), x => (Clip: x[1], Node: int.Parse(x[2])));
        var wp2 = ds2.Params["WeaponParam"]; var wac = ds2.Params["WeaponActionCategoryParam"]; var wam = ds2.Params["WeaponAttackMotionParam"];
        var weapons = new List<Weapon>();
        foreach (var l in File.ReadLines(rowsPath).Where(l => l.Length > 0 && !l.StartsWith('#')))
        {
            var c = l.Split('\t');
            if (c.Length < 4) continue;
            var w = new Weapon { Ds2Id = int.Parse(c[0]), Ds3Row = int.Parse(c[1]), Name = c[3] };
            if (ids != null && !ids.Contains(w.Ds3Row) && !ids.Contains(w.Ds2Id)) continue;
            weapons.Add(w);
            var r2 = wp2[w.Ds2Id];
            if (r2 == null) { w.Skip = $"DS2 WeaponParam {w.Ds2Id} missing"; continue; }
            w.Ds2Type = I(r2, "weaponTypeId");
            w.Kind = KindOf(c[2], w.Ds2Type);
            var row = wp[w.Ds3Row];
            if (row == null) { w.Skip = $"row {w.Ds3Row} not in {regPath}"; continue; }
            w.Motion = I(row, "wepmotionCategory");
            int sp = I(row, "spAtkCategory");
            // a rerun: the row already points at one of our categories; the template's override is in that category's key
            // run 16: also a category dropped for being above MaxCategory (its key is in cats.Dropped)
            string? ourKey = cats.ByCat.TryGetValue(sp, out var ours) ? ours.Key : cats.Dropped.Where(d => d.Category == sp).Select(d => d.Key).FirstOrDefault();
            w.TemplateSpAtk = ourKey != null && TplSpAtk(ourKey) is int t0 ? t0 : sp;
            w.Ranged = w.Kind == "ranged" && (overrideOnly.Contains(w.Ds3Row) || overrideOnly.Contains(w.Ds2Id));
            if (w.Kind != "melee" && !w.Ranged) { w.Skip = $"{w.Kind}: keeps the template moveset (scope)"; continue; }
            // 2026-12-03 (visualpass batch I): a hybrid on a DS3 casting category (Bonfire's behaviour template: Blue Flame
            // 207, Mace of the Insolent 220, Pilgrim's Spontoon 178) keeps it: only those categories cast on R2 / L2
            if (BehaviourFields.Ds3CastCategories.Contains(w.TemplateSpAtk)) { w.Skip = $"hybrid: keeps the DS3 casting category {w.TemplateSpAtk} (R2 / L2 cast)"; continue; }
            var wr = wac[I(r2, "weaponActionCategoryId")];
            if (wr == null) { w.Skip = $"DS2 WeaponActionCategoryParam {I(r2, "weaponActionCategoryId")} missing"; continue; }
            var leafCache = new Dictionary<int, (Ds2MoveSource.Leaf? L, string Why)>();
            foreach (var (l3, field, name) in w.Ranged ? RangedSlots : Slots)
            {
                int wamId = I(wr, field);
                var m = wamId > 0 ? wam[wamId] : null;
                if (m == null) { w.Kept.Add($"{l3:D6} {name}: {field} = WAM {wamId} missing"); continue; }
                int anim = I(m, "attackAnim");
                if (!leafCache.TryGetValue(anim, out var lc))
                {
                    var lf = leafOverride.TryGetValue(anim, out var lo) ? ds2.ResolveLeaf(anim, lo.Clip, lo.Node, out var why) : ds2.Resolve(anim, out why);
                    leafCache[anim] = lc = (lf, why);
                }
                if (lc.L == null) { w.Kept.Add($"{l3:D6} {name}: {field} WAM {wamId} anim {anim}: {lc.Why}"); continue; }
                if (!w.Ranged && ds2.Hits(lc.L.TimeAct is > 0 ? lc.L.TimeAct : anim).Count == 0) { w.Kept.Add($"{l3:D6} {name}: {field} anim {anim}: c000100_pl has no 2200 hit for TimeAct {lc.L.TimeAct}"); continue; }
                w.Slots.Add((l3, name, lc.L, F(m, "startPlaySpeed"), F(m, "endPlaySpeed"), wamId));
            }
            if (w.Slots.Count == 0) { w.Skip = $"no DS2 attack resolves ({(w.Kept.Count > 0 ? w.Kept[0] : "no slot")})"; continue; }
            w.Key = $"ds2|N{w.Motion}|T{w.TemplateSpAtk}|{(w.Ranged ? "ranged|" : "")}" + string.Join(";", w.Slots.Select(s => $"{s.Ds3}={s.L.AttackAnim}@{s.L.Clip}x{s.S0:0.###}/{s.S1:0.###}"));
        }
        log.Add($"selection: {weapons.Count} rows ({weapons.Count(w => w.Skip == "")} in scope)");

        var paramVals = wp.Rows.SelectMany(r => new[] { I(r, "wepmotionCategory"), I(r, "spAtkCategory"), I(r, "wepmotionOneHandId"), I(r, "wepmotionBothHandId") })
            .Where(v => !cats.ByCat.ContainsKey(v));
        var free = Ds3MovesetCore.FreeCategories(vAni, behIndex, paramVals);
        var live = weapons.Where(w => w.Skip == "").ToList();
        // run 16: the slot plan (Rules/moveset-slots-ds3.tsv) decides who gets one of the 28 playable categories
        var plan = Ds3MovesetCore.LoadSlotPlan();
        if (plan != null) log.AddRange(Ds3MovesetCore.ApplySlotPlan(plan, "ds2", cats, live.Select(w => (w.Ds3Row, w.Key, $"{w.Name} (DS2 type {w.Ds2Type}, DS3 template a{w.Motion}/a{w.TemplateSpAtk})")), free));
        else cats.Allocate(live.Select(w => (w.Key, "ds2", $"{w.Name} (DS2 type {w.Ds2Type}, DS3 template a{w.Motion}/a{w.TemplateSpAtk})")), free);
        string fbWhy = plan != null ? Ds3MovesetCore.SlotPlanFallback : $"no DS3 animation category <= {Ds3MovesetCore.MaxCategory} free: keeps the template moveset";
        // run 16: a weapon with no category <= MaxCategory keeps its template moveset (logged in fallbacks-ds2.tsv)
        foreach (var w in live)
            if (cats.ByKey.TryGetValue(w.Key, out int cat0)) w.Category = cat0;
            else w.Skip = fbWhy;
        Ds3MovesetCore.WriteFallbacks("ds2", live.Where(w => w.Skip != "").Select(w => (w.Ds3Row, w.Name, w.Key)), fbWhy);
        if (cats.Dropped.Count > 0) log.Add($"categories above {Ds3MovesetCore.MaxCategory} dropped from categories.tsv: {cats.Dropped.Count}");
        live = live.Where(w => w.Skip == "").ToList();
        cats.Save();
        log.Add($"categories: {live.Select(w => w.Category).Distinct().Count()} for {live.Count} weapons; free numbers left {free.Count(c => !cats.ByCat.ContainsKey(c))}");

        // ---- build categories
        var specs = new List<Ds3MovesetCore.CategorySpec>();
        var clipOwner = new Dictionary<string, int>();     // DS2 clip + speeds → DS3 full id of the converted clip
        var clipBytes = new Dictionary<int, byte[]>();
        var rt = new Ds3Retarget(Ds3Retarget.Skel.From(ds3.Skeleton));
        byte[] tplClip = ds3.ClipBytes(25_030000) ?? throw new FileNotFoundException("DS3 template clip a025_030000.hkx");
        var quality = new List<string>();
        var problems = new List<string>();
        int failed = 0;
        foreach (var grp in live.GroupBy(w => w.Category).OrderBy(g => g.Key))
        {
            var w = grp.First();
            int C = grp.Key;
            var spec = new Ds3MovesetCore.CategorySpec { Category = C, Key = w.Key, Label = string.Join(", ", grp.Select(x => x.Name)), TemplateTae = ds3.Tae(w.Motion) != null ? w.Motion : w.TemplateSpAtk };   // greatbows: no a045 TAE, the header comes from the override a083
            log.Add($"a{C}: {spec.Label} — DS3 template class a{w.Motion}, override a{w.TemplateSpAtk}");
            foreach (var k in w.Kept) log.Add($"  kept {k}");
            var ported = new HashSet<int>();
            foreach (var (l3, slotName, leaf, s0, s1, wamId) in w.Slots)
            {
                var notes = new List<string>();
                Ds3AnimSource.Resolved? t3 = null; int tl = l3; string tHow = "";
                if (Ds3MovesetsFromDs1.UncappedHeavy(l3) is int rel and > 0) { try { t3 = ds3.Resolve(w.TemplateSpAtk, w.Motion, rel); tl = rel; } catch { } }
                if (t3 == null) try { t3 = ds3.Resolve(w.TemplateSpAtk, w.Motion, l3); tl = l3; } catch (Exception ex) { tHow = ex.Message; }
                if (t3 == null && Ds3MovesetsFromDs1.TemplateFallback(l3) is int fb and > 0)
                {
                    try { t3 = ds3.Resolve(w.TemplateSpAtk, w.Motion, fb); tl = fb; } catch (Exception ex) { tHow = ex.Message; }
                    if (t3 == null && Ds3MovesetsFromDs1.TemplateFallback(fb) is int fb2 and > 0) { try { t3 = ds3.Resolve(w.TemplateSpAtk, w.Motion, fb2); tl = fb2; } catch { } }
                }
                if (t3 == null) { log.Add($"  kept {l3:D6} {slotName}: the DS3 template has no {l3:D6} entry {tHow}"); continue; }
                if (behIndex.Hosts(l3, [w.TemplateSpAtk, w.Motion]).Count == 0) { log.Add($"  kept {l3:D6} {slotName}: no weapon CMSG in the behaviour"); continue; }
                Ds3AnimSource.Clip tc;
                try { tc = Ds3AnimSource.ReadClip(ds3.ClipBytes(t3.ClipId)!); }
                catch (Exception ex) { log.Add($"  kept {l3:D6} {slotName}: template clip {t3.ClipId} unreadable ({ex.Message})"); continue; }
                // DS2 timing (clip time → game time)
                var nsa = ds2.Decode(leaf.Clip);
                double clipDur = Ds2MoveSource.PlayedDuration(leaf, nsa);
                var tm = ds2.Time(leaf.Node, clipDur, s0, s1);
                if (tm.Note != "") notes.Add(tm.Note);
                if (Math.Abs(clipDur - leaf.NetDuration) > 0.02) notes.Add($"NSA {clipDur:0.###} s vs network {leaf.NetDuration:0.###} s");
                var timing = Ds2Timing(ds2, leaf, clipDur, tm, t3.Entry, tc.Duration, notes);
                var events = Ds3MovesetCore.BuildEvents(t3.Entry, tc.Duration, timing, notes, out var groups, keepBullets: w.Ranged);
                // clip
                string ck = $"{leaf.Clip}:{leaf.MapId:X8}:{s0:0.###}/{s1:0.###}";
                string kind; int source = 0;
                if (clipOwner.TryGetValue(ck, out int owner)) { kind = "hkx"; source = owner; }
                else
                {
                    try
                    {
                        var s = ds2.Load(leaf, tm, out _);
                        var res = rt.Run(s);
                        var bytes = Ds3ClipWriter.Write(tplClip, new Ds3ClipWriter.Frames(res.Tracks, res.Root, s.FrameDuration));
                        var back = Ds3AnimSource.ReadClip(bytes);
                        if (back.NumFrames != s.Frames) throw new InvalidDataException($"decode-back frames {back.NumFrames} ≠ {s.Frames}");
                        spec.Clips[l3] = bytes;
                        clipOwner[ck] = C * 1_000_000 + l3;
                        clipBytes[C * 1_000_000 + l3] = bytes;
                        kind = "clip";
                        // D6 forward check: a lunge goes the way the DS3 template's goes (both forward = -Z)
                        float tz = tc.RefFrame.Count > 0 ? tc.RefFrame[^1][2] : 0, oz = res.Root[^1][2];
                        if (Math.Abs(tz) > 0.3 && Math.Abs(oz) > 0.3 && Math.Sign(tz) != Math.Sign(oz)) problems.Add($"a{C:D3}_{l3:D6}: root motion z {oz:0.00} m against the DS3 template's {tz:0.00} m");
                        quality.Add($"a{C:D3}_{l3:D6}\t{leaf.ClipName}\t{s.Frames}\t{Ds3MovesetCore.F(s.FrameDuration * (s.Frames - 1))}\t{s0:0.##}/{s1:0.##}\t{res.Mapped}\t{Ds3MovesetCore.F(res.Scale)}\t{Ds3MovesetCore.F(res.MaxHandErrCm, "0.0")}\t{Ds3MovesetCore.F(res.MaxWeaponDeg, "0.00")}\t{Ds3MovesetCore.F(res.MaxFootErrCm, "0.00")}\t{string.Join(",", res.Root[^1].Select(v => Ds3MovesetCore.F(v, "0.00")))}\t{(tc.RefFrame.Count > 0 ? string.Join(",", tc.RefFrame[^1].Select(v => Ds3MovesetCore.F(v, "0.00"))) : "-")}\t{bytes.Length}");
                    }
                    catch (Exception ex) { failed++; log.Add($"  kept {l3:D6} {slotName}: DS2 clip {leaf.ClipName} failed: {ex.Message}"); continue; }
                }
                string file = kind == "clip" ? $"a{C:D3}_{l3:D6}.hkt" : $"a{source / 1_000_000:D3}_{source % 1_000_000:D6}.hkt";
                var std = new TAE.Animation.AnimMiniHeader.Standard { ImportsHKX = kind == "hkx", ImportHKXSourceAnimID = kind == "hkx" ? source : 0 };
                if (t3.Entry.MiniHeader is TAE.Animation.AnimMiniHeader.Standard ts) std.AllowDelayLoad = ts.AllowDelayLoad;
                var entry = new TAE.Animation(l3, std, file) { Events = events, EventGroups = groups };
                spec.Entries.Add(new() { Local = l3, Kind = kind, Source = source, Entry = entry, TemplateCats = [w.TemplateSpAtk, w.Motion], Note = string.Join("; ", notes) });
                ported.Add(l3);
                log.Add($"  {l3:D6} {slotName,-18} ← DS2 WAM {wamId} anim {leaf.AttackAnim}: {leaf.How}, {timing.Hits.Count} hit(s), {timing.JumpTables?.Count ?? 0} JT | events of DS3 {t3.How}{(tl != l3 ? $" [family {tl:D6}]" : "")} | {kind}{(notes.Count > 0 ? " | " + string.Join("; ", notes) : "")}");
            }
            if (w.TemplateSpAtk > 0 && w.TemplateSpAtk != w.Motion && ds3.Tae(w.TemplateSpAtk) is { } tT)
            {
                int imports = 0;
                foreach (var a in tT.Animations.Where(a => !ported.Contains((int)a.ID)))
                {
                    if (behIndex.Hosts((int)a.ID, [w.TemplateSpAtk]).Count == 0) continue;
                    var e = new TAE.Animation(a.ID, new TAE.Animation.AnimMiniHeader.ImportOtherAnim { ImportFromAnimID = w.TemplateSpAtk * 1_000_000 + (int)a.ID },
                        $"a{w.TemplateSpAtk:D3}_{a.ID:D6}.hkt");
                    spec.Entries.Add(new() { Local = (int)a.ID, Kind = "import", Source = w.TemplateSpAtk * 1_000_000 + (int)a.ID, Entry = e, TemplateCats = [w.TemplateSpAtk] });
                    imports++;
                }
                log.Add($"  + {imports} imports of the template's override TAE a{w.TemplateSpAtk} (weapon art etc.)");
            }
            if (ported.Count == 0) { foreach (var x in grp) x.Skip = "no slot could be ported"; continue; }
            specs.Add(spec);
        }

        // ---- params (DIR\Data0.bdt)
        int set = 0, restored = 0;
        foreach (var w in weapons)
        {
            var row = wp[w.Ds3Row];
            if (row == null) continue;
            bool on = w.Skip == "" && specs.Any(s => s.Category == w.Category);
            // run 16: a weapon the category guard left out falls back to its plain DS3 class moveset (0), as installed
            int sp = on ? w.Category : w.Skip.StartsWith("no DS3 animation category") ? 0 : w.TemplateSpAtk;
            if (!Ds3MovesetCore.Allowed(sp)) throw new InvalidDataException($"{w.Name}: spAtkCategory {sp} is above {Ds3MovesetCore.MaxCategory} and not in --ds3-extra-categories (run 16 guard)");
            foreach (var vr in Ds3MovesetCore.Variants(wp, w.Ds3Row).Where(vr => I(vr, "spAtkCategory") == I(row, "spAtkCategory") && I(vr, "spAtkCategory") != sp)) Set(vr, "spAtkCategory", sp);   // --variants 1 (2026-12-03)
            if (I(row, "spAtkCategory") != sp) { Set(row, "spAtkCategory", sp); if (on) set++; else restored++; }
            else if (on) set++;
        }
        reg.Save("EquipParamWeapon");
        log.Add($"params: spAtkCategory set on {set} rows, {restored} restored to the template's → {regPath}");

        // ---- files
        Ds3MovesetCore.SaveFront("ds2", specs, vAni);
        log.AddRange(Ds3MovesetCore.Assemble());
        File.WriteAllText(Path.Combine(Ds3MovesetCore.Dir, "clips-ds2.tsv"),
            "clip\tsource\tframes\tseconds\tspeed\tmappedBones\tscale\tmaxHandErrCm\tmaxWeaponDeg\tmaxFootTargetErrCm\trootEnd\ttemplateRootEnd\tbytes\n" + string.Join("\n", quality) + "\n");
        var tsv = new StringBuilder("ds2Id\tds3Row\tname\tds2Type\tkind\tcategory\tslots\tskip\n");
        foreach (var w in weapons) tsv.Append($"{w.Ds2Id}\t{w.Ds3Row}\t{w.Name}\t{w.Ds2Type}\t{w.Kind}\t{(w.Skip == "" ? w.Category : 0)}\t{(w.Skip == "" ? w.Slots.Count : 0)}\t{w.Skip}\n");
        File.WriteAllText(Path.Combine(Ds3MovesetCore.Dir, "weapons-ds2.tsv"), tsv.ToString());
        foreach (var w in weapons.Where(w => w.Skip != "")) log.Add($"skipped {w.Ds3Row} {w.Name}: {w.Skip}");
        foreach (var g in weapons.Where(w => w.Skip != "").GroupBy(w => w.Skip.Split(':')[0])) log.Add($"skipped {g.Count()} × {g.Key}");
        log.Add($"result: {weapons.Count(w => w.Skip == "")} weapons on {specs.Count} categories, {clipBytes.Count} clips ({clipBytes.Values.Sum(b => (long)b.Length):N0} B), {failed} clip failures; {sw.Elapsed.TotalSeconds:0.0} s");

        // ---- verify
        var v = Ds3MovesetVerify.Run(regPath);
        v.Problems.AddRange(problems);
        log.AddRange(v.Lines);
        log.Add(v.Problems.Count == 0 ? "verify: OK" : $"verify: {v.Problems.Count} PROBLEM(s)");
        log.AddRange(v.Problems.Select(p => "PROBLEM: " + p));
        File.WriteAllLines(Report, log);
        foreach (var l in log.Where(l => !l.StartsWith("  ") && !l.StartsWith("skipped ") || l.StartsWith("skipped ") && l.Contains(" × "))) Console.WriteLine(l);
        Console.WriteLine($"report: {Report}");
        return v.Problems.Count == 0 ? 0 : 2;
    }

    static float F(PARAM.Row r, string f) => Convert.ToSingle(r[f]!.Value);

    static int? TplSpAtk(string key)
    {
        int i = key.IndexOf("|T", StringComparison.Ordinal);
        if (i < 0) return null;
        int j = key.IndexOf('|', i + 2);
        return int.TryParse(key[(i + 2)..(j < 0 ? key.Length : j)], out int v) ? v : null;
    }

    /// <summary>D4/D7: DS2 hits (c000100_pl 2200 of the leaf's TimeAct) and cancel windows, in game time. Each JumpTable of
    /// the DS3 template whose input DS2 controls opens where DS2's CancelControl window ends; its end and arguments are the
    /// template's (warped).</summary>
    static Ds3MovesetCore.SourceTiming Ds2Timing(Ds2MoveSource ds2, Ds2MoveSource.Leaf leaf, double clipDur, Ds2MoveSource.TimeMap tm, TAE.Animation tpl, float tplDur, List<string> notes)
    {
        var t = new Ds3MovesetCore.SourceTiming { Duration = (float)tm.GameDuration };
        foreach (var (s, e) in ds2.Hits(leaf.TimeAct > 0 ? leaf.TimeAct : leaf.AttackAnim))
            t.Hits.Add(((float)tm.G(Math.Max(0, s)), (float)tm.G(Math.Max(0, e)), -1, 0));
        var open = new Dictionary<int, double>();
        foreach (var (name, evs) in ds2.Tracks(leaf.Node))
            if (CancelJt.TryGetValue(name, out int jt) && evs.Count > 0)
            {
                double end = tm.G(evs.Max(e => e.Start + e.Duration) * clipDur);
                open[jt] = open.TryGetValue(jt, out var o) ? Math.Min(o, end) : end;
            }
        var tHits = tpl.Events.Where(e => Ds3MovesetCore.HitTypes.Contains(e.Type)).OrderBy(e => e.StartTime).Select(e => (e.StartTime, e.EndTime)).ToList();
        var anchors = Ds3MovesetCore.Anchors(tplDur, tHits, t.Duration, t.Hits.Select(h => (h.Start, h.End)).ToList());
        t.JumpTables = [];
        foreach (var e in tpl.Events.Where(e => e.Type == 0))
        {
            var p = e.GetParameterBytes(false);
            if (p.Length < 12) continue;
            int id = BitConverter.ToInt32(p, 0);
            if (!open.TryGetValue(id, out double s)) continue;
            float st = (float)s, en = Math.Max(st, Ds3MovesetCore.Warp(anchors, e.EndTime));
            if (e.EndTime >= tplDur - 1e-3) en = Math.Max(st, t.Duration);
            t.JumpTables.Add(new(st, en, id, BitConverter.ToSingle(p, 4), BitConverter.ToInt32(p, 8)));
        }
        if (open.Count > 0) notes.Add($"JT from DS2 cancels: {string.Join(", ", open.OrderBy(k => k.Key).Select(k => $"{k.Key}@{k.Value:0.###}"))}");
        return t;
    }
}
