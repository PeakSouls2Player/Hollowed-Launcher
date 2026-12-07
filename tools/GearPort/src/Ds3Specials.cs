using SoulsFormats;
using static GearPort.Cells;

namespace GearPort;

/// <summary>
/// port-ds3-specials --build DIR [--apply 1] (2026-11-10, Michael: special abilities must carry over): items whose home-game
/// special fires a bullet (DS2 Sacred Chime Hammer's homing orbs ...) get it on their DS3 port, from Rules/specials-ds3.tsv.
/// <para>DS3 fires a weapon's bullet from TAE event 2 (dummy poly, judge) through BehaviorParam_PC 100,000,000 +
/// behaviorVariationIdÂ·1000 + judge â†’ Bullet â†’ AtkParam_Pc. Per line: the item's own spAtk TAE (tae\aCCC.tae in
/// BUILD\chr\c0000.anibnd.dcx; refused when another weapon shares the category) gets a type-2 event at the first hit (type 1)
/// of each listed entry; the weapon family gets a new behaviour variation holding a copy of every row of its old one plus
/// the judge row â†’ a clone of the bullet template (and its hitBulletId child) â†’ a clone of the attack template, with the
/// line's overrides.</para>
/// Writes BUILD\Data0.bdt and BUILD\chr\c0000.anibnd.dcx in place (run it on a copy); without --apply 1 only the report.
/// </summary>
public static class Ds3Specials
{
    public const int BulletBase = 170_000_000, AtkBase = 9_900_000;

    public static int Run()
    {
        if (!Program.Paths.TryGetValue("build", out var build) || !File.Exists(Path.Combine(build, "Data0.bdt")) || !File.Exists(Path.Combine(build, "chr", "c0000.anibnd.dcx")))
        { Console.Error.WriteLine("port-ds3-specials needs --build DIR (Data0.bdt + chr\\c0000.anibnd.dcx)"); return 1; }
        bool apply = Program.Paths.GetValueOrDefault("apply") == "1";
        var lines = File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Rules", "specials-ds3.tsv"))
            .Where(l => l.Length > 0 && !l.StartsWith('#')).Select(l => l.Split('\t')).Where(c => c[0] != "weapon").ToList();
        var reg = new Ds1ToDs3.Ds3Regulation(Path.Combine(build, "Data0.bdt"));
        var w = reg["EquipParamWeapon"]; var bp = reg["BehaviorParam_PC"]; var bl = reg["Bullet"]; var atk = reg["AtkParam_Pc"];
        string aniPath = Path.Combine(build, "chr", "c0000.anibnd.dcx");
        var aniRaw = DCX.Decompress(File.ReadAllBytes(aniPath), out var aniComp);
        var ani = BND4.Read(aniRaw.ToArray());
        int failed = 0;
        var newCats = new List<(int Cat, int From, int Motion)>();   // run 12: cloned categories to register in the behaviour
        static void Apply(PARAM.Row r, string sets, List<string> notes)
        {
            foreach (var kv in sets.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(x => x.Split('=')))
            {
                if (!Has(r, kv[0])) { notes.Add($"{kv[0]}: no such field"); continue; }
                Set(r, kv[0], double.Parse(kv[1], System.Globalization.CultureInfo.InvariantCulture));
            }
        }
        // run 16: families that share another line's category on purpose ("-" lines whose weaponSet sets spAtkCategory=N)
        var sharers = lines.Where(c => c[2] == "-" && c.Length > 12).SelectMany(c => c[12].Split(';', StringSplitOptions.TrimEntries)
            .Where(x => x.StartsWith("spAtkCategory=")).Select(x => (Cat: int.Parse(x.Split('=')[1]), Base: int.Parse(c[0])))).ToList();
        bool Sharer(int rowId, int cat) => sharers.Any(s => s.Cat == cat && rowId >= s.Base && rowId < s.Base + 10000);
        for (int k = 0; k < lines.Count; k++)
        {
            var c = lines[k]; var notes = new List<string>();
            // category: N = the item's own category, "-" = no TAE edit (an existing event with this judge fires it), "N<-F" = a new
            // category N cloned from aF (the weapon's spAtkCategory becomes N); taeMode: add (event at each entry's first hit),
            // keepN (keep the first N type-2 events of this judge in each listed entry, drop the rest), - (none)
            string catSpec = c[2], mode = c.Length > 13 ? c[13] : "add";
            bool noTae = catSpec == "-"; int cloneFrom = catSpec.Contains("<-") ? int.Parse(catSpec.Split("<-")[1]) : -1;
            int cat = noTae ? -1 : int.Parse(catSpec.Split("<-")[0]);
            if (!MovesetsDs3.Ds3MovesetCore.Allowed(cat)) throw new InvalidDataException($"category {cat} is above {MovesetsDs3.Ds3MovesetCore.MaxCategory} and not in --ds3-extra-categories (run 16 guard)");
            int wid = int.Parse(c[0]), dummy = int.Parse(c[4]), judge = int.Parse(c[5]), newVar = int.Parse(c[6]);
            int bTpl = int.Parse(c[7]), aTpl = int.Parse(c[10]);
            try
            {
                var fam = w.Rows.Where(r => r.ID >= wid && r.ID < wid + 10000).ToList();
                if (fam.Count == 0) throw new InvalidDataException($"no weapon row {wid}");
                var others = w.Rows.Where(r => (r.ID < wid || r.ID >= wid + 10000) && I(r, "spAtkCategory") == cat && !Sharer(r.ID, cat)).Select(r => r.ID).ToList();
                if (!noTae && cloneFrom < 0 && I(fam[0], "spAtkCategory") != cat) throw new InvalidDataException($"{wid} has spAtkCategory {I(fam[0], "spAtkCategory")}, not {cat}");
                if (!noTae && others.Count > 0) throw new InvalidDataException($"category {cat} is shared with {string.Join(",", others.Take(5))}");
                if (c.Length > 12 && c[12].Length > 0) foreach (var r in fam) Apply(r, c[12], notes);
                if (cloneFrom >= 0) foreach (var r in fam) Set(r, "spAtkCategory", cat);
                int oldVar = I(fam[0], "behaviorVariationId");
                if (bp.Rows.Any(r => r.ID / 1000 == 100_000 + newVar) && oldVar != newVar) throw new InvalidDataException($"variation {newVar} already has rows");
                // regulation: the variation copy + the judge row â†’ bullet (+ child) â†’ attack
                int bId = BulletBase + k * 10, aId = AtkBase + k * 10;
                var tb = bl[bTpl] ?? throw new InvalidDataException($"bullet template {bTpl} missing");
                var ta = atk[aTpl] ?? throw new InvalidDataException($"attack template {aTpl} missing");
                bl.Rows.RemoveAll(r => r.ID >= bId && r.ID < bId + 10); atk.Rows.RemoveAll(r => r.ID >= aId && r.ID < aId + 10);
                var a = Clone(atk, ta, aId, $"[GearPort special] {c[1]}"); Apply(a, c[11], notes); atk.Rows.Add(a);
                var b = Clone(bl, tb, bId, $"[GearPort special] {c[1]}"); Apply(b, c[8], notes); Set(b, "atkBullet_Id", aId);
                int child = I(tb, "hitBulletId");
                if (child > 0 && bl[child] is { } cb)
                {
                    var ch = Clone(bl, cb, bId + 1, $"[GearPort special] {c[1]} hit"); Apply(ch, c[9], notes); Set(ch, "atkBullet_Id", aId); Set(ch, "hitBulletId", -1);
                    bl.Rows.Add(ch); Set(b, "hitBulletId", bId + 1);
                }
                bl.Rows.Add(b);
                if (oldVar != newVar)
                    foreach (var r in bp.Rows.Where(r => r.ID / 1000 == 100_000 + oldVar).ToList())
                        bp.Rows.Add(Clone(bp, r, 100_000_000 + newVar * 1000 + r.ID % 1000, r.Name ?? ""));
                int jId = 100_000_000 + newVar * 1000 + judge;
                bp.Rows.RemoveAll(r => r.ID == jId);
                var jr = Clone(bp, bp.Rows.First(r => r.ID / 1000 == 100_000 + newVar), jId, $"[GearPort special] {c[1]}");
                Set(jr, "refType", 1); Set(jr, "refId", bId); if (Has(jr, "stamina")) Set(jr, "stamina", 0); if (Has(jr, "mp")) Set(jr, "mp", 0);
                bp.Rows.Add(jr);
                foreach (var r in fam) Set(r, "behaviorVariationId", newVar);
                if (noTae) { Console.WriteLine($"{c[1]} ({wid}, {fam.Count} rows): variation {oldVar} -> {newVar} (+judge {judge} -> Bullet {bId} -> Atk {aId}); no TAE edit{(notes.Count > 0 ? "; " + string.Join("; ", notes) : "")}"); continue; }
                if (cloneFrom >= 0)
                {
                    string newName = $"a{cat:D3}.tae";
                    var src = ani.Files.FirstOrDefault(f => Path.GetFileName(f.Name.Replace('\\', '/')).Equals($"a{cloneFrom:D2}.tae", StringComparison.OrdinalIgnoreCase) || Path.GetFileName(f.Name.Replace('\\', '/')).Equals($"a{cloneFrom:D3}.tae", StringComparison.OrdinalIgnoreCase))
                        ?? throw new InvalidDataException($"no a{cloneFrom}.tae to clone");
                    ani.Files.RemoveAll(f => f.ID == 5_000_000 + cat || Path.GetFileName(f.Name.Replace('\\', '/')).Equals(newName, StringComparison.OrdinalIgnoreCase));
                    if (w.Rows.Any(r => (r.ID < wid || r.ID >= wid + 10000) && I(r, "spAtkCategory") == cat && !Sharer(r.ID, cat))) throw new InvalidDataException($"category {cat} is used by another weapon");
                    string dir = src.Name[..(src.Name.Length - Path.GetFileName(src.Name.Replace('\\', '/')).Length)];
                    // the clone's entries keep the source category's clips: an own-clip Standard entry imports its HKX from a<from>
                    var ct = TAE.Read(src.Bytes);
                    // run 14: the clone's own TAE id (2000 + category). Cloned with the source's id (a600/a601 kept 2262, a602 2048), DS3
                    // indexed them as a262 / a48 and never played their entries (anim log: Sanctum Crossbow art 262039000).
                    ct.ID = 2000 + cat;
                    foreach (var an in ct.Animations)
                        if (an.MiniHeader is TAE.Animation.AnimMiniHeader.Standard st && !st.ImportsHKX) { st.ImportsHKX = true; st.ImportHKXSourceAnimID = cloneFrom * 1_000_000 + (int)an.ID; }
                    ani.Files.Add(new BinderFile(src.Flags, 5_000_000 + cat, dir + newName, ct.Write()));
                    newCats.Add((cat, cloneFrom, I(fam[0], "wepmotionCategory")));
                    ani.Files.Sort((x, y) => x.ID.CompareTo(y.ID));
                }
                // TAE: a type-2 event at each listed entry's first hit
                var tf = ani.Files.FirstOrDefault(f => Path.GetFileName(f.Name.Replace('\\', '/')).Equals($"a{cat:D3}.tae", StringComparison.OrdinalIgnoreCase))
                    ?? throw new InvalidDataException($"chr\\c0000.anibnd.dcx has no a{cat:D3}.tae");
                var tae = TAE.Read(tf.Bytes);
                byte[]? ptpl = null;
                foreach (var t in ani.Files.Where(f => f.Name.EndsWith(".tae", StringComparison.OrdinalIgnoreCase) && f.Bytes.Length > 64))
                {
                    try { ptpl = TAE.Read(t.Bytes).Animations.SelectMany(x => x.Events).FirstOrDefault(e => e.Type == 2)?.GetParameterBytes(false); } catch { }
                    if (ptpl != null) break;
                }
                if (ptpl == null) throw new InvalidDataException("no type-2 event to copy the parameter layout from");
                int added = 0;
                foreach (long id in c[3].Split(',').Select(long.Parse))
                {
                    var an = tae.Animations.FirstOrDefault(x => x.ID == id);
                    if (an == null) { notes.Add($"entry {id} missing"); continue; }
                    if (mode.StartsWith("keep"))
                    {
                        int keep = int.Parse(mode[4..]);
                        var mine = an.Events.Where(e => e.Type == 2 && BitConverter.ToInt32(e.GetParameterBytes(false), 8) == judge).OrderBy(e => e.StartTime).ToList();
                        foreach (var e in mine.Skip(keep)) an.Events.Remove(e);
                        added += Math.Min(keep, mine.Count);
                        continue;
                    }
                    an.Events.RemoveAll(e => e.Type == 2 && BitConverter.ToInt32(e.GetParameterBytes(false), 8) == judge);
                    var hit = an.Events.Where(e => e.Type == 1).OrderBy(e => e.StartTime).FirstOrDefault();
                    if (hit == null) { notes.Add($"entry {id}: no hit event"); continue; }
                    var p = (byte[])ptpl.Clone();
                    BitConverter.GetBytes(dummy).CopyTo(p, 0); BitConverter.GetBytes(judge).CopyTo(p, 8);
                    var g = an.EventGroups.FirstOrDefault(x => x.GroupType == 2);
                    if (g == null) { g = new TAE.EventGroup(2); an.EventGroups.Add(g); }
                    an.Events.Add(new TAE.Event(hit.StartTime, hit.StartTime + 0.0667f, 2, 0, p, false) { Group = g });
                    added++;
                }
                tf.Bytes = tae.Write();
                Console.WriteLine($"{c[1]} ({wid}, {fam.Count} rows): variation {oldVar} -> {newVar} (+judge {judge} -> Bullet {bId} -> Atk {aId}); a{cat:D3}{(cloneFrom >= 0 ? $" (new, from a{cloneFrom})" : "")}: {(mode.StartsWith("keep") ? $"kept {added} judge-{judge} events" : $"+{added} type-2 events")}{(notes.Count > 0 ? "; " + string.Join("; ", notes) : "")}");
            }
            catch (Exception e) { Console.WriteLine($"{c[1]}: FAILED {e.Message}"); failed++; }
        }
        bp.Rows = bp.Rows.OrderBy(r => r.ID).ToList(); bl.Rows = bl.Rows.OrderBy(r => r.ID).ToList(); atk.Rows = atk.Rows.OrderBy(r => r.ID).ToList();
        if (!apply) { Console.WriteLine("report only (--apply 1 writes)"); return failed > 0 ? 2 : 0; }
        if (failed > 0) { Console.WriteLine($"{failed} failed: nothing written"); return 2; }
        // run 12: a cloned category must be in c0000.behbnd (CMSG children + animation names) like every ported one; without
        // it DS3 crashed the moment such an entry played (Crystal Ring Shield R2 a602, exe+0xf16e18, 2026-11-10)
        // run 17: registered and checked in memory first (at most 127 clips per attack selector); nothing is written on failure
        string behPath = Path.Combine(build, "chr", "c0000.behbnd.dcx");
        var (beh, behComp) = MovesetsDs3.Ds3MovesetCore.ReadBnd(behPath);
        bool behChanged = false; string behMsg = "behaviour: the cloned categories are registered already";
        if (newCats.Count > 0)
        {
            var b = new MovesetsDs3.Ds3Behavior(beh);
            var used = b.UsedCategories();
            var regs = new List<MovesetsDs3.Ds3Behavior.Registration>();
            foreach (var (nc, from, motion) in newCats.Where(n => !used.Contains(n.Cat)))
            {
                var t = TAE.Read(ani.Files.First(f => f.ID == 5_000_000 + nc).Bytes);
                foreach (var an in t.Animations) regs.Add(new((int)nc, (int)an.ID, new List<int> { from, motion }));
            }
            if (regs.Count > 0)
            {
                var counts = b.Register(regs, out var names); b.Save(names); behChanged = true;
                behMsg = $"behaviour: {regs.Count} entries of a{string.Join(", a", newCats.Select(n => n.Cat).Distinct())} registered in {counts.Values.Sum()} CMSG slots ({counts.Count(kv => kv.Value == 0)} without one); {behPath}";
            }
        }
        int maxKids;
        try { maxKids = MovesetsDs3.Ds3Behavior.CheckCapacity(beh, "specials"); }
        catch (InvalidDataException e) { Console.WriteLine($"FAILED {e.Message}: nothing written"); return 2; }
        reg.Save("EquipParamWeapon", "BehaviorParam_PC", "Bullet", "AtkParam_Pc");
        ani.Write(aniPath, aniComp);
        Console.WriteLine($"written: {Path.Combine(build, "Data0.bdt")}, {aniPath}");
        if (behChanged) { if (behComp != null) beh.Write(behPath, behComp); else beh.Write(behPath); }
        Console.WriteLine(behMsg);
        Console.WriteLine($"behaviour: largest attack selector {maxKids} clips (limit {MovesetsDs3.Ds3Behavior.MaxCmsgChildren})");
        return 0;
    }
}

