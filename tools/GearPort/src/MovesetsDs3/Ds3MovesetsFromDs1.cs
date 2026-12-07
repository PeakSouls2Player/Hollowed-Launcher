using System.Diagnostics;
using System.Text;
using GearPort.Movesets;
using SoulsFormats;
using static GearPort.Cells;

namespace GearPort.MovesetsDs3;

/// <summary>
/// <c>port-ds3-movesets [--weapons all|DS3ID+DS3ID] [--dsr DIR] [--ds3-chr DIR]</c>: the DS1(R) weapons of the DS1 â†’ DS3
/// port (out/ds3/ds1-to-ds3-weapons.tsv, result "new") get their OWN DS1 attack animations in DS3 instead of their DS3
/// template's class moveset (research /home/user/research/ds3-target-movesets.md; shared rules in
/// <see cref="Ds3MovesetCore"/>). Per weapon: every slot of <see cref="Slots"/> is resolved in DS1 (the weapon's DS1
/// spAtkCategory TAE, then its wepmotionCategory TAE); the resolved set + the DS3 template's class / override TAE is the
/// moveset key; one new DS3 category per key (<see cref="Ds3MovesetCore.CategoryTable"/>). Clips are converted once per
/// DS1 clip (<see cref="Ds3Retarget"/>, <see cref="Ds3ClipWriter"/>), entries get DS1 hit and cancel windows with the
/// template's sounds/effects (<see cref="Ds3MovesetCore.BuildEvents"/>), and the weapon's spAtkCategory is set to the
/// category in out/ds3/Data0.bdt (wepmotionCategory, swordArtsParamId and behaviorVariationId stay the template's: DS1 has
/// no weapon arts, rule A1). Then the chr binders are assembled (with the DS2 front-end's categories, if any) and
/// verified (<see cref="Ds3MovesetVerify"/>).
/// <para>Scope: melee weapons (45 of 82). Bows/crossbows (the 0340xx/0355xx slots fire arrows through bullet events),
/// shields (L1 is guard, their attacks are left-hand bashes / parries), catalysts (casting is template-driven), the
/// lantern and ammo keep the template moveset (logged).</para>
/// </summary>
public static class Ds3MovesetsFromDs1
{
    /// <summary>DS3 local id â† DS1 local ids (first that resolves). DS3 kept DS1's numbering Ã—10 for the attacks it
    /// inherited (same behaviour judge ids, e.g. 3500/030500 judge 520, 3900/030900 judge 540: research S3); the charge
    /// parts of DS3's heavies (Heavy1End 030321, Heavy2End 030341) and DS3's backstep attacks (030920/034920, DS1 has none)
    /// play the same DS1 clip as their slot (S4, S5).</summary>
    public static readonly (int Ds3, int[] Ds1, string Name)[] Slots =
    [
        (30000, [3000], "1H R1 #1"), (30010, [3001], "1H R1 #2"), (30020, [3002], "1H R1 #3"),
        (30100, [3100], "1H kick"),
        (30320, [3300], "1H R2 #1"), (30321, [3300], "1H R2 #1 release"), (30330, [3301, 3300], "1H R2 #1 (sub)"),
        (30340, [3310], "1H R2 #2"), (30341, [3310], "1H R2 #2 release"),
        (30500, [3500], "1H running"), (30600, [3600], "1H jump (fwd R2)"),
        (30800, [3800], "plunge start"), (30801, [3801], "plunge loop"), (30810, [3810], "plunge landing"),
        (30900, [3900], "1H rolling"), (30920, [3900], "1H backstep"),
        (32000, [5000, 5050], "left L1 #1"), (32030, [5002, 5052], "left L1 #2"), (32060, [5003, 5053], "left L1 #3"),
        (34000, [4000], "2H R1 #1"), (34010, [4001], "2H R1 #2"), (34020, [4002], "2H R1 #3"),
        (34100, [4100], "2H kick"),
        (34320, [4300], "2H R2 #1"), (34321, [4300], "2H R2 #1 release"), (34330, [4301, 4300], "2H R2 #1 (sub)"),
        (34340, [4310], "2H R2 #2"), (34341, [4310], "2H R2 #2 release"),
        (34500, [4500], "2H running"), (34600, [4600], "2H jump (fwd R2)"),
        (34900, [4900], "2H rolling"), (34920, [4900], "2H backstep"),
    ];

    /// <summary>When the template has no entry for a DS3 id, the events come from this id's entry (same family).</summary>
    public static int TemplateFallback(int l) => l switch
    {
        30321 or 30330 => 30320, 30341 => 30340, 30920 => 30900, 30600 => 30500, 32030 or 32060 => 32000,
        34321 or 34330 => 34320, 34341 => 34340, 34920 => 34900, 34600 => 34500, 30010 or 30020 => 30000, 34010 or 34020 => 34000,
        30801 or 30810 => 30800, _ => -1,
    };

    /// <summary>S4: DS3's heavies charge (Heavy1Start 030320 holds into a charged hit, judge 105; Heavy1End 030321 is the
    /// release, judge 100); DS1/DS2 heavies do not, so every heavy entry takes its events (hit judge, sounds, cancel windows)
    /// from the release entry, and none of the Start entry's charge events are copied.</summary>
    public static int UncappedHeavy(int l) => l switch
    {
        30320 or 30330 => 30321, 30340 => 30341, 34320 or 34330 => 34321, 34340 => 34341, _ => -1,
    };

    public sealed class Weapon
    {
        public int Ds1Id, Ds3Id, TemplateId, Ds1Motion, Ds1SpAtk, Motion, TemplateSpAtk;
        /// <summary>--event-class (run 12): the DS3 class whose entries give the events (0 = the template's own).</summary>
        public int EventClass;
        public string Name = "", Kind = "";
        public List<(int Ds3, string Name, Ds1MoveSource.Resolved R)> Slots = [];
        public string Key = "";
        public int Category;
        public string Skip = "";
        /// <summary>--override-only (2026-12-03): only the slots the weapon's own DS1 spAtk TAE overrides are ported (the
        /// vanilla DS3 pattern of a small spAtk category, e.g. a223 = 4 cast ids); every other id falls back to the DS3 class.</summary>
        public bool OverrideOnly;
    }

    static string Report => Path.Combine(Ds3MovesetCore.Dir, "report-ds1.txt");

    public static int Run(string[] args)
    {
        var sw = Stopwatch.StartNew();
        var log = new List<string> { $"port-ds3-movesets (DS1 â†’ DS3) {DateTime.Now:yyyy-MM-dd HH:mm}" };
        string dsrChr = Path.Combine(Ds1ToDs3.Ds3From1.Dsr, "chr");
        var ds1 = Ds1MoveSource.Open(dsrChr);
        var ds3 = Ds3AnimSource.Open(Ds3MovesetCore.Ds3ChrIn());
        var (vAni, _) = Ds3MovesetCore.ReadBnd(Path.Combine(Ds3MovesetCore.Ds3ChrIn(), "c0000.anibnd.dcx"));
        var (vBeh, _) = Ds3MovesetCore.ReadBnd(Path.Combine(Ds3MovesetCore.Ds3ChrIn(), "c0000.behbnd.dcx"));
        var behIndex = new Ds3Behavior(vBeh);
        var reg = Ds1ToDs3.Ds3Regulation.Open();
        var wp = reg["EquipParamWeapon"];
        log.Add($"inputs: DS1 {dsrChr} ({ds1.ClipCount} clips), DS3 {Ds3MovesetCore.Ds3ChrIn()}, regulation {reg.Source} ({sw.Elapsed.TotalSeconds:0.0} s)");

        // ---- selection
        var table = new Ds1ToDs3.Ds3From1.Table(Path.Combine(Ds1ToDs3.Ds3From1.OutDir, "ds1-to-ds3-weapons.tsv"));
        string want = Program.Paths.GetValueOrDefault("weapons", "all");
        var ids = want == "all" ? null : want.Split('+', ',').Select(int.Parse).ToHashSet();
        var force = Program.Paths.GetValueOrDefault("force-ids", "").Split('+', ',', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToHashSet();
        // --event-class DS3ID=CLASS[+...] (run 12): events from another DS3 class (Manus Catalyst's melee R2s took the catalyst
        // class a41's R2 entries, which import its spell cast 41030000: DS3 crashed playing them, exe+0x12d5547)
        var evClass = Program.Paths.GetValueOrDefault("event-class", "").Split('+', StringSplitOptions.RemoveEmptyEntries).Select(x => x.Split('=')).ToDictionary(x => int.Parse(x[0]), x => int.Parse(x[1]));
        // --override-only DS3ID+DS3ID (2026-12-03): port only what the weapon's DS1 spAtk TAE overrides (default: every slot)
        var overrideOnly = Program.Paths.GetValueOrDefault("override-only", "").Split('+', ',', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToHashSet();
        // --leave-slots DS3ID:L.L[,DS3ID:L] (2026-12-03): slots left to the DS3 class for that weapon (a selector with no room)
        var leave = Program.Paths.GetValueOrDefault("leave-slots", "").Split(',', '+', StringSplitOptions.RemoveEmptyEntries).Select(x => x.Split(':'))
            .ToDictionary(x => int.Parse(x[0]), x => x[1].Split('.').Select(int.Parse).ToHashSet());
        var weapons = new List<Weapon>();
        foreach (var r in table.Rows.Where(r => r[table["result"]] == "new"))
        {
            var w = new Weapon
            {
                Ds1Id = int.Parse(r[table["ds1Id"]]), Ds3Id = int.Parse(r[table["ds3Id"]]), TemplateId = table.Head.Contains("behaviourId") && r.Length > table["behaviourId"] && int.TryParse(r[table["behaviourId"]], out int bId) ? bId : int.Parse(r[table["templateId"]]),   // the behaviour template, when the map has one (2026-12-01)
                Ds1Motion = int.Parse(r[table["ds1Motion"]]), Ds1SpAtk = int.Parse(r[table["ds1SpAtk"]]), Name = r[table["name"]], Kind = r[table["kind"]],
            };
            if (ids != null && !ids.Contains(w.Ds3Id) && !ids.Contains(w.Ds1Id)) continue;
            var row = wp[w.Ds3Id];
            var tpl = wp[w.TemplateId];
            if (row == null || tpl == null) { w.Skip = row == null ? "no DS3 row in the regulation" : "template row missing"; weapons.Add(w); continue; }
            w.Motion = I(tpl, "wepmotionCategory"); w.TemplateSpAtk = I(tpl, "spAtkCategory"); w.EventClass = evClass.GetValueOrDefault(w.Ds3Id, evClass.GetValueOrDefault(w.Ds1Id));
            // --force-ids ID+ID (2026-11-10): items outside the melee scope whose own DS1 attacks are unique (Manus Catalyst's R2s)
            if (w.Kind != "melee" && !force.Contains(w.Ds3Id) && !force.Contains(w.Ds1Id)) w.Skip = $"{w.Kind}: keeps the template moveset (scope)";
            w.OverrideOnly = overrideOnly.Contains(w.Ds3Id) || overrideOnly.Contains(w.Ds1Id);
            weapons.Add(w);
        }
        log.Add($"selection: {weapons.Count} weapons ({weapons.Count(w => w.Skip == "")} in scope)");

        // ---- resolve DS1 slots and keys
        foreach (var w in weapons.Where(w => w.Skip == ""))
        {
            foreach (var (l3, cands, name) in Slots)
            {
                Ds1MoveSource.Resolved? res = null;
                foreach (int c in cands) if ((res = ds1.Resolve(w.Ds1SpAtk, w.Ds1Motion, c)) != null) break;
                if (res != null && (leave.GetValueOrDefault(w.Ds3Id)?.Contains(l3) ?? false)) { log.Add($"  {w.Name}: {l3:D6} {name} left to the DS3 class (--leave-slots)"); continue; }
                if (res != null && w.OverrideOnly && (w.Ds1SpAtk <= 0 || res.Tae != w.Ds1SpAtk)) { log.Add($"  {w.Name}: {l3:D6} {name} left to the DS3 class (--override-only: DS1 {res.How} is not the item's own a{w.Ds1SpAtk})"); continue; }
                if (res != null) w.Slots.Add((l3, name, res));
            }
            if (w.Slots.Count == 0) { w.Skip = w.OverrideOnly ? $"--override-only: the DS1 spAtk TAE a{w.Ds1SpAtk} overrides no slot" : "no DS1 attack resolves"; continue; }
            w.Key = $"ds1|N{w.Motion}|T{w.TemplateSpAtk}|{(w.OverrideOnly ? "ov|" : "")}" + string.Join(";", w.Slots.Select(s => $"{s.Ds3}=a{s.R.Tae}#{s.R.Local}@{s.R.ClipId}"));
        }
        var cats = new Ds3MovesetCore.CategoryTable();
        var paramVals = wp.Rows.SelectMany(r => new[] { I(r, "wepmotionCategory"), I(r, "spAtkCategory"), I(r, "wepmotionOneHandId"), I(r, "wepmotionBothHandId") })
            .Where(v => !cats.ByCat.ContainsKey(v));   // our own categories (set on ported rows) are not "vanilla use"
        var free = Ds3MovesetCore.FreeCategories(vAni, behIndex, paramVals);
        var live = weapons.Where(w => w.Skip == "").ToList();
        // run 16: the slot plan (Rules/moveset-slots-ds3.tsv) decides who gets one of the 28 playable categories
        var plan = Ds3MovesetCore.LoadSlotPlan();
        if (plan != null) log.AddRange(Ds3MovesetCore.ApplySlotPlan(plan, "ds1", cats, live.Select(w => (w.Ds3Id, w.Key, $"{w.Name} (DS1 a{w.Ds1Motion}/a{w.Ds1SpAtk}, DS3 template a{w.Motion}/a{w.TemplateSpAtk})")), free));
        else cats.Allocate(live.Select(w => (w.Key, "ds1", $"{w.Name} (DS1 a{w.Ds1Motion}/a{w.Ds1SpAtk}, DS3 template a{w.Motion}/a{w.TemplateSpAtk})")), free);
        string fbWhy = plan != null ? Ds3MovesetCore.SlotPlanFallback : $"no DS3 animation category <= {Ds3MovesetCore.MaxCategory} free: keeps the template moveset";
        // run 16: a weapon with no category <= MaxCategory keeps its template moveset (logged in fallbacks-ds1.tsv)
        foreach (var w in live)
            if (cats.ByKey.TryGetValue(w.Key, out int cat0)) w.Category = cat0;
            else w.Skip = fbWhy;
        Ds3MovesetCore.WriteFallbacks("ds1", live.Where(w => w.Skip != "").Select(w => (w.Ds3Id, w.Name, w.Key)), fbWhy);
        if (cats.Dropped.Count > 0) log.Add($"categories above {Ds3MovesetCore.MaxCategory} dropped from categories.tsv: {cats.Dropped.Count}");
        live = live.Where(w => w.Skip == "").ToList();
        cats.Save();
        log.Add($"categories: {live.Select(w => w.Category).Distinct().Count()} for {live.Count} weapons; free numbers left {free.Count(c => !cats.ByCat.ContainsKey(c))}");

        // ---- build categories
        var specs = new List<Ds3MovesetCore.CategorySpec>();
        var clipOwner = new Dictionary<int, int>();          // DS1 clip id â†’ DS3 full id of the converted clip
        var clipBytes = new Dictionary<int, byte[]>();
        var rt = new Ds3Retarget(Ds3Retarget.Skel.From(ds3.Skeleton));
        byte[] tplClip = ds3.ClipBytes(25_030000) ?? throw new FileNotFoundException("DS3 template clip a025_030000.hkx");
        var quality = new List<string>();
        int failed = 0;
        foreach (var grp in live.GroupBy(w => w.Category).OrderBy(g => g.Key))
        {
            var w = grp.First();
            int C = grp.Key;
            var spec = new Ds3MovesetCore.CategorySpec { Category = C, Key = w.Key, Label = string.Join(", ", grp.Select(x => x.Name)), TemplateTae = w.Motion };
            int evSp = w.EventClass > 0 ? 0 : w.TemplateSpAtk, evMo = w.EventClass > 0 ? w.EventClass : w.Motion;   // --event-class (run 12)
            if (w.EventClass > 0) log.Add($"  a{C}: events from DS3 class a{w.EventClass} (--event-class), not the template class a{w.Motion}");
            log.Add($"a{C}: {spec.Label} â€” DS3 template class a{w.Motion}, override a{w.TemplateSpAtk}");
            var ported = new HashSet<int>();
            foreach (var (l3, slotName, r) in w.Slots)
            {
                var notes = new List<string>();
                // DS3 template entry (events, judge ids)
                Ds3AnimSource.Resolved? t3 = null; int tl = l3; string tHow = "";
                if (UncappedHeavy(l3) is int rel and > 0) { try { t3 = ds3.Resolve(evSp, evMo, rel); tl = rel; } catch { } }
                if (t3 == null) try { t3 = ds3.Resolve(evSp, evMo, l3); tl = l3; } catch (Exception ex) { tHow = ex.Message; }
                if (t3 == null && TemplateFallback(l3) is int fb and > 0)
                {
                    try { t3 = ds3.Resolve(evSp, evMo, fb); tl = fb; } catch (Exception ex) { tHow = ex.Message; }
                    if (t3 == null && TemplateFallback(fb) is int fb2 and > 0) { try { t3 = ds3.Resolve(evSp, evMo, fb2); tl = fb2; } catch { } }
                }
                // --override-only (2026-12-03): a left-hand L1 the template class has no entry for (catalyst a41: 032000 imports
                // -1) takes its events from the class's left-hand strike 032100 (a41: the left bash, judge 400)
                if (t3 == null && w.OverrideOnly && l3 is 32000 or 32030 or 32060) { try { t3 = ds3.Resolve(evSp, evMo, 32100); tl = 32100; } catch (Exception ex) { tHow = ex.Message; } }
                if (t3 == null) { log.Add($"  kept {l3:D6} {slotName}: the DS3 template has no {l3:D6} entry {tHow}"); continue; }
                if (w.EventClass > 0) { Ds3AnimSource.Resolved? own = null; foreach (int x in new[] { l3, TemplateFallback(l3) }.Where(x => x > 0)) { try { own = ds3.Resolve(w.TemplateSpAtk, w.Motion, x); } catch { } if (own != null) break; } if (own == null) { log.Add($"  kept {l3:D6} {slotName}: the template class a{w.Motion} has no {l3:D6} (--event-class only replaces events)"); continue; } }
                if (behIndex.Hosts(l3, [w.TemplateSpAtk, w.Motion]).Count == 0) { log.Add($"  kept {l3:D6} {slotName}: no weapon CMSG in the behaviour"); continue; }
                float tplDur;
                try { tplDur = Ds3AnimSource.ReadClip(ds3.ClipBytes(t3.ClipId)!).Duration; }
                catch (Exception ex) { log.Add($"  kept {l3:D6} {slotName}: template clip {t3.ClipId} unreadable ({ex.Message})"); continue; }
                // DS1 timing
                var timing = Ds1Timing(r.Entry, ds1.Duration(r.ClipId));
                var events = Ds3MovesetCore.BuildEvents(t3.Entry, tplDur, timing, notes, out var groups);
                // clip
                string kind; int source = 0;
                if (clipOwner.TryGetValue(r.ClipId, out int owner)) { kind = "hkx"; source = owner; }
                else
                {
                    try
                    {
                        var s = ds1.Load(r.ClipId);
                        var res = rt.Run(s);
                        var bytes = Ds3ClipWriter.Write(tplClip, new Ds3ClipWriter.Frames(res.Tracks, res.Root, s.FrameDuration));
                        var back = Ds3AnimSource.ReadClip(bytes);
                        if (back.NumFrames != s.Frames) throw new InvalidDataException($"decode-back frames {back.NumFrames} â‰  {s.Frames}");
                        spec.Clips[l3] = bytes;
                        clipOwner[r.ClipId] = C * 1_000_000 + l3;
                        clipBytes[C * 1_000_000 + l3] = bytes;
                        kind = "clip";
                        quality.Add($"a{C:D3}_{l3:D6}\t{Ds1MoveSource.ClipName(r.ClipId)}\t{s.Frames}\t{Ds3MovesetCore.F(s.FrameDuration * (s.Frames - 1))}\t{res.Mapped}\t{Ds3MovesetCore.F(res.Scale)}\t{Ds3MovesetCore.F(res.MaxHandErrCm, "0.0")}\t{Ds3MovesetCore.F(res.MaxWeaponDeg, "0.00")}\t{Ds3MovesetCore.F(res.MaxFootErrCm, "0.00")}\t{string.Join(",", res.Root[^1].Select(v => Ds3MovesetCore.F(v, "0.00")))}\t{bytes.Length}");
                    }
                    catch (Exception ex) { failed++; log.Add($"  kept {l3:D6} {slotName}: DS1 clip {Ds1MoveSource.ClipName(r.ClipId)} failed: {ex.Message}"); continue; }
                }
                string file = kind == "clip" ? $"a{C:D3}_{l3:D6}.hkt" : $"a{source / 1_000_000:D3}_{source % 1_000_000:D6}.hkt";
                var std = new TAE.Animation.AnimMiniHeader.Standard { ImportsHKX = kind == "hkx", ImportHKXSourceAnimID = kind == "hkx" ? source : 0 };
                if (t3.Entry.MiniHeader is TAE.Animation.AnimMiniHeader.Standard ts) std.AllowDelayLoad = ts.AllowDelayLoad;
                var entry = new TAE.Animation(l3, std, file) { Events = events, EventGroups = groups };
                spec.Entries.Add(new() { Local = l3, Kind = kind, Source = source, Entry = entry, TemplateCats = [w.TemplateSpAtk, w.Motion], Note = string.Join("; ", notes) });
                ported.Add(l3);
                log.Add($"  {l3:D6} {slotName,-18} â† DS1 {r.How} ({Ds1MoveSource.ClipName(r.ClipId)}, {timing.Hits.Count} hit(s), {timing.JumpTables?.Count ?? 0} JT) | events of DS3 {t3.How}{(tl != l3 ? $" [family {tl:D6}]" : "")} | {kind}{(notes.Count > 0 ? " | " + string.Join("; ", notes) : "")}");
            }
            // the template's own override entries the port does not replace (weapon art, special heavies)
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

        // ---- params
        int set = 0, restored = 0;
        foreach (var w in weapons)
        {
            var row = wp[w.Ds3Id];
            if (row == null) continue;
            bool on = w.Skip == "" && specs.Any(s => s.Category == w.Category);
            // run 16: a weapon the category guard left out falls back to its plain DS3 class moveset (0), as installed
            int sp = on ? w.Category : w.Skip.StartsWith("no DS3 animation category") ? 0 : w.TemplateSpAtk;
            if (!Ds3MovesetCore.Allowed(sp)) throw new InvalidDataException($"{w.Name}: spAtkCategory {sp} is above {Ds3MovesetCore.MaxCategory} and not in --ds3-extra-categories (run 16 guard)");
            foreach (var vr in Ds3MovesetCore.Variants(wp, w.Ds3Id).Where(vr => I(vr, "spAtkCategory") == I(row, "spAtkCategory") && I(vr, "spAtkCategory") != sp)) Set(vr, "spAtkCategory", sp);   // --variants 1 (2026-12-03)
            if (I(row, "spAtkCategory") != sp) { Set(row, "spAtkCategory", sp); if (on) set++; else restored++; }
            else if (on) set++;
        }
        reg.Save("EquipParamWeapon");
        log.Add($"params: spAtkCategory set on {set} weapons, {restored} restored to the template's");

        // ---- files
        Ds3MovesetCore.SaveFront("ds1", specs, vAni);
        log.AddRange(Ds3MovesetCore.Assemble());
        File.WriteAllText(Path.Combine(Ds3MovesetCore.Dir, "clips-ds1.tsv"),
            "clip\tsource\tframes\tseconds\tmappedBones\tscale\tmaxHandErrCm\tmaxWeaponDeg\tmaxFootTargetErrCm\trootEnd\tbytes\n" + string.Join("\n", quality) + "\n");
        var tsv = new StringBuilder("ds1Id\tds3Id\tname\tkind\tcategory\tslots\tskip\n");
        foreach (var w in weapons) tsv.Append($"{w.Ds1Id}\t{w.Ds3Id}\t{w.Name}\t{w.Kind}\t{(w.Skip == "" ? w.Category : 0)}\t{(w.Skip == "" ? w.Slots.Count : 0)}\t{w.Skip}\n");
        File.WriteAllText(Path.Combine(Ds3MovesetCore.Dir, "weapons-ds1.tsv"), tsv.ToString());
        foreach (var w in weapons.Where(w => w.Skip != "")) log.Add($"skipped {w.Ds3Id} {w.Name}: {w.Skip}");
        log.Add($"result: {weapons.Count(w => w.Skip == "")} weapons on {specs.Count} categories, {clipBytes.Count} clips ({clipBytes.Values.Sum(b => (long)b.Length):N0} B), {failed} clip failures; {sw.Elapsed.TotalSeconds:0.0} s");

        // ---- verify
        var v = Ds3MovesetVerify.Run(reg.Source.EndsWith("Data0.bdt") ? Ds1ToDs3.Ds3From1.RegOut : reg.Source);
        log.AddRange(v.Lines);
        log.Add(v.Problems.Count == 0 ? "verify: OK" : $"verify: {v.Problems.Count} PROBLEM(s)");
        log.AddRange(v.Problems.Select(p => "PROBLEM: " + p));
        File.WriteAllLines(Report, log);
        foreach (var l in log.Where(l => !l.StartsWith("  "))) Console.WriteLine(l);
        Console.WriteLine($"report: {Report}");
        return v.Problems.Count == 0 ? 0 : 2;
    }

    /// <summary>DS1 TAE timing: hits = event 1 (attackType, ?, judge) and event 307 (body/left-hand attacks: ?, ?, judge);
    /// JumpTables = event 0 (id, f32, s32) â€” DS3 inherited DS1's JumpTable ids (S6).</summary>
    public static Ds3MovesetCore.SourceTiming Ds1Timing(TAE.Animation e, float clipDur)
    {
        var t = new Ds3MovesetCore.SourceTiming { Duration = clipDur, JumpTables = [] };
        foreach (var ev in e.Events.OrderBy(x => x.StartTime))
        {
            var p = ev.GetParameterBytes(false);
            if (Ds3MovesetCore.HitTypes.Contains(ev.Type) && p.Length >= 12)
                t.Hits.Add((ev.StartTime, ev.EndTime, BitConverter.ToInt32(p, 8), ev.Type == 1 ? BitConverter.ToInt32(p, 0) : 0));
            else if (ev.Type == 0 && p.Length >= 12)
                t.JumpTables!.Add(new(ev.StartTime, ev.EndTime, BitConverter.ToInt32(p, 0), BitConverter.ToSingle(p, 4), BitConverter.ToInt32(p, 8)));
        }
        return t;
    }
}

