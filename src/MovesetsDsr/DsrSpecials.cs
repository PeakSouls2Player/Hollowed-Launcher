using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using SoulsFormats;
using static GearPort.Cells;

namespace GearPort.MovesetsDsr;

/// <summary>
/// The DSR weapon specials that sit on top of port-dsr-movesets (everyitem runs 12 and 19, formerly scratch tools
/// dsrspecials / probe dsrburst / probe dsrtag). Run after port-dsr-movesets (which chains them when it completes), in
/// this order: <c>port-dsr-specials</c>, <c>port-dsr-burst</c>, <c>port-dsr-tags</c>. Each reads its list from Rules and
/// edits out\dsr in place (atomic writes); each is idempotent on its own output.
/// <list type="bullet">
/// <item><b>port-dsr-specials</b> (Rules/dsr-specials.tsv): per weapon (already on its own spAtkcategory from
/// port-dsr-movesets with Rules/dsr-unique-specs.tsv) a new behaviour variation 9100+ (every row of the old one + judges
/// 850.. → new bullets 1,990,000 + 100·k cloned from a DSR vanilla bullet chain, with AtkParam_Pc 9,990,000 + 10·k = the
/// weapon's AR × corr%), and TAE event 2 (dummy, judge) in the listed entries of the weapon's category TAE. A line with
/// "clone=F;cat=N;dsr=ID" (items outside the moveset porter: shields, catalysts, template weapons) makes a new override TAE
/// aN from the class aF (";all=1": every aF entry, for an override TAE such as a52; ";imports=1": a listed import entry
/// becomes its own). Overrides "sp.field=v" clone the bullet's SpEffect into 91900+line (a buff such as the War Banner's),
/// "atk.field=v" set the attack clone. The categories used here are kept out of port-dsr-movesets' free list.</item>
/// <item><b>port-dsr-burst</b> (Rules/dsr-bursts.tsv): a new override TAE aCAT with the listed entries of class aFROM, the
/// first type-2 (bolt) event repeated at the listed times (Repeating Crossbow's 5-bolt burst); the family's spAtkcategory
/// becomes CAT.</item>
/// <item><b>port-dsr-tags</b> (Rules/dsr-tags.tsv): a line put after the first line (the origin tag) of the weapon
/// long descriptions of the listed families (id..id+999) in msg\ENGLISH\item.msgbnd.dcx.</item>
/// </list>
/// <para>Original variations: a weapon whose variation is already one of ours (9100-9199) takes its original from
/// out\dsr\movesets\specials-variations.tsv (written on every run), else from --orig-param FILE (a GameParam.parambnd.dcx or
/// an EquipParamWeapon .param from before the first specials run, e.g. movesets\EquipParamWeapon.before.param of that
/// time). --rules FILE replaces the step's Rules list.</para>
/// <para>--resume 1: a step is skipped when out\dsr\movesets\specials.done says it ran with the same rules and converter
/// stamp (<see cref="ConverterVersions"/>) and the files it writes still hold what this chain last wrote.</para>
/// </summary>
public static class DsrSpecials
{
    public const int FirstVariation = 9100, FirstJudge = 850, BulletBase = 1_990_000, AtkBase = 9_990_000, SpBase = 91_900;
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    static string ParamPath => DsrWeapons.OutDsr("param", "GameParam", "GameParam.parambnd.dcx");
    static string AnibndPath => DsrWeapons.OutDsr("chr", "c0000.anibnd.dcx");
    static string MsgPath => DsrWeapons.OutDsr("msg", "ENGLISH", "item.msgbnd.dcx");
    static string Rules(string name) => Program.Paths.TryGetValue("rules", out var r) ? r : Path.Combine(AppContext.BaseDirectory, "Rules", name);
    static List<string[]> Lines(string path) => File.ReadLines(path).Where(l => !l.StartsWith('#') && l.Trim() != "").Select(l => l.Split('\t')).ToList();

    /// <summary>The three steps in order (port-dsr-movesets runs this after a complete run).</summary>
    public static int AfterMovesets()
    {
        foreach (var (name, step) in new (string, Func<int>)[] { ("port-dsr-specials", Specials), ("port-dsr-burst", Burst), ("port-dsr-tags", Tags) })
        {
            Console.WriteLine($"== {name}");
            if (step() is int rc and not 0) return rc;
        }
        return 0;
    }

    // ------------------------------------------------------------------ resume stamps

    /// <summary>out\dsr\movesets\specials.done: "step  stamp  rulesHash" lines and "file  path  sha256" lines (what this chain
    /// last wrote).</summary>
    sealed class Done
    {
        static string PathOf => DsrWeapons.OutDsr("movesets", "specials.done");
        readonly Dictionary<string, string> steps = [], files = [];
        public static Done Load()
        {
            var d = new Done();
            if (File.Exists(PathOf))
                foreach (var c in File.ReadLines(PathOf).Select(l => l.Split('\t')).Where(c => c.Length == 3))
                    if (c[0] == "file") d.files[c[1]] = c[2]; else d.steps[c[0]] = c[1] + "\t" + c[2];
            return d;
        }
        public static string Hash(string path) => File.Exists(path) ? Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))) : "-";
        static string Key(DateTime stamp, string rules) => stamp.ToString("yyyy-MM-ddTHH:mm", Inv) + "\t" + Hash(rules);
        public bool Current(string step, DateTime stamp, string rules, params string[] outputs) =>
            Program.Resume && steps.TryGetValue(step, out var k) && k == Key(stamp, rules)
            && outputs.All(o => files.TryGetValue(Path.GetFileName(o), out var h) && h == Hash(o));
        public void Mark(string step, DateTime stamp, string rules, params string[] outputs)
        {
            steps[step] = Key(stamp, rules);
            foreach (var o in outputs) files[Path.GetFileName(o)] = Hash(o);
            Directory.CreateDirectory(Path.GetDirectoryName(PathOf)!);
            File.WriteAllLines(PathOf, steps.OrderBy(kv => kv.Key).Select(kv => kv.Key + "\t" + kv.Value)
                .Concat(files.OrderBy(kv => kv.Key).Select(kv => "file\t" + kv.Key + "\t" + kv.Value)));
        }
    }

    static PARAM.Row Clone(PARAM p, PARAM.Row src, int id)
    {
        if (p[id] is { } old) p.Rows.Remove(old);
        var r = new PARAM.Row(id, src.Name ?? "", p.AppliedParamdef);
        for (int i = 0; i < src.Cells.Count; i++) r.Cells[i].Value = src.Cells[i].Value;
        p.Rows.Add(r); return r;
    }

    static void SaveParams(GameParams gp, params string[] names)
    {
        var bnd = BND3.Read(ParamPath);
        foreach (var f in bnd.Files)
            if (Path.GetFileNameWithoutExtension(f.Name.Replace('\\', '/')) is var n && names.Contains(n)) f.Bytes = gp[n].Write();
        AtomicFile.Save(ParamPath, t => bnd.Write(t));
    }

    /// <summary>The spAtkcategories the specials and burst lists claim for their own TAEs (port-dsr-movesets leaves them free
    /// even with --extra-categories).</summary>
    public static HashSet<int> ReservedCategories()
    {
        var s = new HashSet<int>();
        try
        {
            foreach (var c in Lines(Rules("dsr-specials.tsv")).Where(c => c.Length > 10 && c[10].StartsWith("clone=")))
                s.Add(int.Parse(c[10].Split(';').Select(x => x.Split('=')).First(x => x[0].Trim() == "cat")[1]));
            foreach (var c in Lines(Rules("dsr-bursts.tsv")).Where(c => c.Length > 5)) s.Add(int.Parse(c[5]));
        }
        catch (IOException) { }
        return s;
    }

    /// <summary>A new override TAE a<paramref name="cat"/> holding <paramref name="locals"/> of class a<paramref name="from"/>,
    /// each playing aF's clip with aF's events (as the porter's "tpl" entries). An existing a<paramref name="cat"/> is replaced.
    /// <paramref name="all"/>: every entry of aF instead (an override TAE such as a52 that the item uses as a whole; import
    /// entries stay imports). <paramref name="imports"/>: a listed local that is an import entry in aF (a36 4310 = import of
    /// 364300) becomes its own entry with the imported clip and events, so it can carry an event of its own.</summary>
    static DsrTae CloneClassTae(BND3 main, int from, int cat, IEnumerable<int> locals, List<string> notes, bool all = false, bool imports = false)
    {
        var cf = main.Files.FirstOrDefault(f => f.ID == 5000000 + from) ?? throw new InvalidDataException($"c0000.anibnd.dcx has no a{from}");
        var ct = DsrTae.Read(cf.Bytes);
        var nt = DsrTae.Read(cf.Bytes); nt.Id = 2000 + cat; nt.Anims.Clear();
        var want = all ? ct.Anims.Select(a => (int)a.Id).ToList() : locals.ToList();
        foreach (int l in want)
        {
            var src = ct.Find(l); int clipLocal = l;
            if (src != null && src.FileType == 1 && all && !(imports && locals.Contains(l)))
            {   // an import entry copied as it is (its target id is absolute: aF's own entry)
                nt.Anims.Add(new DsrTae.Anim { Id = l, FileType = 1, ImportFromId = src.ImportFromId, ImportUnknown = src.ImportUnknown, Name = src.Name, Events = src.Events.Select(e => e.Clone()).ToList() });
                continue;
            }
            if (src != null && src.FileType == 1 && imports && src.ImportFromId / 10000 == from && ct.Find(src.ImportFromId % 10000) is { FileType: 0 } imp)
            {
                notes.Add($"{l}: own entry from import {src.ImportFromId}");
                var own = src.Events.Where(e => !imp.Events.Any(x => x.Type == e.Type && Math.Abs(x.Start - e.Start) < 0.001f && (x.Params ?? []).AsSpan().SequenceEqual(e.Params ?? []))).Select(e => e.Clone());
                clipLocal = src.ImportFromId % 10000;
                src = new DsrTae.Anim { Id = l, FileType = 0, ImportsHkx = imp.ImportsHkx, ImportHkxSourceId = imp.ImportHkxSourceId, Events = imp.Events.Select(e => e.Clone()).Concat(own).ToList() };
            }
            if (src == null || src.FileType != 0) { notes.Add($"{l}: not in a{from}"); continue; }
            int clip = src.ImportsHkx && src.ImportHkxSourceId > 0 ? src.ImportHkxSourceId : from * 10000 + clipLocal;
            nt.Anims.Add(new DsrTae.Anim { Id = l, FileType = 0, ImportsHkx = true, ImportHkxSourceId = clip, Name = $"a{clip / 10000}_{clip % 10000:D4}.HKXwin", Events = src.Events.Select(e => e.Clone()).ToList(),
                Loop = all && src.Loop, DelayLoad = all && src.DelayLoad });
        }
        nt.Anims.Sort((a, b) => a.Id.CompareTo(b.Id));
        main.Files.RemoveAll(f => f.ID == 5000000 + cat);
        main.Files.Add(new BinderFile(cf.Flags, 5000000 + cat, cf.Name.Replace($"a{from}.tae", $"a{cat}.tae", StringComparison.OrdinalIgnoreCase), nt.Write()));
        main.Files.Sort((a, b) => a.ID.CompareTo(b.ID));
        return nt;
    }

    static byte[] BulletEvent(int dummy, int judge)
    {
        var pb = new byte[16]; BinaryPrimitives.WriteInt32LittleEndian(pb, dummy); BinaryPrimitives.WriteInt32LittleEndian(pb.AsSpan(8), judge); return pb;
    }

    static bool Ours(int variation) => variation >= FirstVariation && variation < FirstVariation + 100;

    // ------------------------------------------------------------------ port-dsr-specials

    public static int Specials()
    {
        string rules = Rules("dsr-specials.tsv"), outDir = DsrWeapons.OutDsr("movesets");
        string movTsv = Path.Combine(outDir, "movesets.tsv"), varPath = Path.Combine(outDir, "specials-variations.tsv");
        foreach (var p in new[] { ParamPath, AnibndPath, movTsv, rules })
            if (!File.Exists(p)) { Console.Error.WriteLine($"port-dsr-specials: {p} missing (run port-dsr-movesets first)"); return 1; }
        var done = Done.Load();
        if (done.Current("port-dsr-specials", ConverterVersions.DsrSpecials, rules, ParamPath, AnibndPath)) { Console.WriteLine("port-dsr-specials: up to date (--resume)"); return 0; }

        var gp = GameParams.LoadDsr(ParamPath, Program.Paths["smithbox"]);
        var wp = gp["EquipParamWeapon"]; var bp = gp["BehaviorParam_PC"]; var bl = gp["Bullet"]; var at = gp["AtkParam_Pc"];
        var mov = File.ReadLines(movTsv).Skip(1).Select(l => l.Split('\t')).Where(c => c.Length > 8).ToDictionary(c => (c[0], int.Parse(c[1])), c => c);
        var main = BND3.Read(AnibndPath);
        // original variations: our record, then --orig-param
        var origVar = File.Exists(varPath) ? File.ReadLines(varPath).Skip(1).Select(l => l.Split('\t')).Where(c => c.Length >= 2).ToDictionary(c => int.Parse(c[0]), c => int.Parse(c[1])) : [];
        PARAM? origParam = null;
        if (Program.Paths.TryGetValue("orig-param", out var op))
        {
            if (op.EndsWith(".param", StringComparison.OrdinalIgnoreCase)) { origParam = PARAM.Read(File.ReadAllBytes(op)); origParam.ApplyParamdef(wp.AppliedParamdef); }
            else origParam = GameParams.LoadDsr(op, Program.Paths["smithbox"])["EquipParamWeapon"];
        }
        int Original(int dsrId, string name)
        {
            int cur = I(wp[dsrId]!, "behaviorVariationId");
            if (!Ours(cur)) return origVar[dsrId] = cur;
            if (origVar.TryGetValue(dsrId, out int v)) return v;
            if (origParam?[dsrId] is { } o && !Ours(I(o, "behaviorVariationId"))) return origVar[dsrId] = I(o, "behaviorVariationId");
            throw new InvalidDataException($"{name} ({dsrId}): variation {cur} is one of ours and its original is not in {varPath}: give --orig-param (a GameParam or EquipParamWeapon .param from before port-dsr-specials)");
        }

        var report = new List<string> { $"port-dsr-specials {DateTime.Now:yyyy-MM-dd HH:mm} ({rules})" };
        int idx = 0;
        var weaponVar = new Dictionary<(string, int), (int NewVar, int Judge)>();
        var touchedTae = new Dictionary<int, DsrTae>();
        var cloned = new HashSet<int>();
        bool spTouched = false;
        foreach (var c in Lines(rules))
        {
            string game = c[0], name = c[2]; int sid = int.Parse(c[1]);
            int[] locals = c[3].Split(',').Select(int.Parse).ToArray();
            int dummy = int.Parse(c[5]), tplBullet = int.Parse(c[6]), corr = int.Parse(c[7]);
            string overrides = c.Length > 8 ? c[8] : "", note = c.Length > 9 ? c[9] : "";
            int dsrId, cat;
            if (c.Length > 10 && c[10].StartsWith("clone="))
            {
                // an item outside the moveset porter (shields): a new override TAE aN holding only the listed locals of class aF;
                // the family's spAtkcategory becomes N. Several items may share one clone (each keeps its own variation/bullet).
                var kv = c[10].Split(';').Select(x => x.Split('=')).ToDictionary(x => x[0].Trim(), x => int.Parse(x[1]));
                int from = kv["clone"]; cat = kv["cat"]; dsrId = kv["dsr"];
                if (cloned.Add(cat))
                {
                    var notes = new List<string>();
                    var nt = CloneClassTae(main, from, cat, locals, notes, kv.GetValueOrDefault("all") == 1, kv.GetValueOrDefault("imports") == 1);
                    touchedTae.Remove(cat);
                    report.Add($"clone: a{cat} from a{from} ({nt.Anims.Count} entries: {string.Join(",", nt.Anims.Select(a => a.Id))}) as {main.Files.First(f => f.ID == 5000000 + cat).Name}{(notes.Count > 0 ? "; " + string.Join("; ", notes) : "")}");
                }
                foreach (var r in wp.Rows.Where(r => r.ID >= dsrId && r.ID < dsrId + 1000)) Set(r, "spAtkcategory", cat);
            }
            else
            {
                if (!mov.TryGetValue((game, sid), out var mrow) || mrow[8] != "ok") { report.Add($"SKIP {game} {sid} {name}: not ported ({(mov.TryGetValue((game, sid), out var x) ? x[8] : "missing")})"); continue; }
                dsrId = int.Parse(mrow[3]); cat = int.Parse(mrow[7]);
            }
            if (wp[dsrId] == null) throw new InvalidDataException($"{name}: no EquipParamWeapon {dsrId}");
            // variation: one per weapon, judges 850+ per line
            if (!weaponVar.TryGetValue((game, sid), out var wv))
            {
                int oldVar = Original(dsrId, name);
                int newVar = FirstVariation + weaponVar.Count;
                foreach (var r in bp.Rows.Where(b => b.ID / 1000 == 100000 + newVar).ToList()) bp.Rows.Remove(r);
                foreach (var r in bp.Rows.Where(b => b.ID / 1000 == 100000 + oldVar).ToList())
                { var n = Clone(bp, r, (100000 + newVar) * 1000 + r.ID % 1000); Set(n, "variationId", newVar); }
                foreach (var r in wp.Rows.Where(r => r.ID >= dsrId && r.ID < dsrId + 1000)) Set(r, "behaviorVariationId", newVar);
                wv = (newVar, FirstJudge);
            }
            int judge = wv.Judge; weaponVar[(game, sid)] = (wv.NewVar, judge + 1);
            // bullet chain (children too) and its attack
            int baseId = BulletBase + idx * 100; idx++;
            int atkId = AtkBase + idx * 10;
            if (corr > 0)
            {
                var a = Clone(at, at[2504800]!, atkId);
                foreach (var f in new[] { "atkPhysCorrection", "atkMagCorrection", "atkFireCorrection", "atkThunCorrection" }) Set(a, f, corr);
            }
            var chain = new List<int>(); int cur = tplBullet;
            while (cur > 0 && bl[cur] != null && chain.Count < 20 && !chain.Contains(cur)) { chain.Add(cur); cur = I(bl[cur]!, "HitBulletID"); }
            if (chain.Count == 0) throw new InvalidDataException($"{name}: bullet template {tplBullet} missing");
            // overrides: "field=v" on the first bullet; "atk.field=v" on the attack clone (corr > 0); "sp.field=v" on a new
            // SpEffect (SpBase + line) cloned from the first bullet's spEffectId0 (or sp.from=ID), which becomes its
            // spEffectId0; a bullet field given the value "sp" (spEffectIDForShooter=sp) gets the new SpEffect too
            var ov = overrides.Split(';', StringSplitOptions.RemoveEmptyEntries).Select(o => o.Split('=')).Select(x => (Key: x[0].Trim(), Val: x[1].Trim())).ToList();
            int spId = 0;
            if (ov.Any(o => o.Key.StartsWith("sp.")))
            {
                var sp = gp["SpEffectParam"]; spTouched = true;
                int tplSp = ov.FirstOrDefault(o => o.Key == "sp.from") is { Key: not null } f ? int.Parse(f.Val) : I(bl[chain[0]]!, "spEffectId0");
                if (sp[tplSp] == null) throw new InvalidDataException($"{name}: SpEffect template {tplSp} missing");
                spId = SpBase + idx - 1;
                var ns = Clone(sp, sp[tplSp]!, spId);
                foreach (var o in ov.Where(o => o.Key.StartsWith("sp.") && o.Key != "sp.from")) Set(ns, o.Key[3..], double.Parse(o.Val, Inv));
            }
            if (corr > 0) foreach (var o in ov.Where(o => o.Key.StartsWith("atk."))) Set(at[atkId]!, o.Key[4..], double.Parse(o.Val, Inv));
            else if (ov.Any(o => o.Key.StartsWith("atk."))) throw new InvalidDataException($"{name}: atk.* overrides need corr > 0");
            for (int k = 0; k < chain.Count; k++)
            {
                var nb = Clone(bl, bl[chain[k]]!, baseId + k);
                Set(nb, "HitBulletID", k + 1 < chain.Count ? baseId + k + 1 : -1);
                if (corr > 0 && I(nb, "atkId_Bullet") != 0) Set(nb, "atkId_Bullet", atkId);
                if (corr > 0 && k == 0 && I(nb, "atkId_Bullet") == 0 && chain.Count == 1) Set(nb, "atkId_Bullet", atkId);
                if (k == 0)
                {
                    if (spId != 0) Set(nb, "spEffectId0", spId);
                    foreach (var o in ov.Where(o => !o.Key.StartsWith("sp.") && !o.Key.StartsWith("atk."))) Set(nb, o.Key, o.Val == "sp" ? spId : double.Parse(o.Val, Inv));
                }
            }
            // run 19: the judge row is a clone of a WEAPON bullet judge (vanilla Crystal Ring Shield 104802800: ezStateBehaviorType_old 1,
            // category 0); a spell-style row (ezStateBehaviorType_old 0, category 4) is never fired by weapon TAE events
            var beh = Clone(bp, bp[104802800] ?? bp.Rows.First(b => I(b, "refType") == 1 && I(b, "ezStateBehaviorType_old") == 1), (100000 + wv.NewVar) * 1000 + judge);
            Set(beh, "variationId", wv.NewVar); Set(beh, "behaviorJudgeId", judge); Set(beh, "refType", 1); Set(beh, "refId", baseId);
            Set(beh, "sfxVariationId", 0); Set(beh, "stamina", 0); Set(beh, "mp", 0);
            // TAE events (judges 850-899 from an earlier run are stripped first)
            var file = main.Files.FirstOrDefault(f => f.ID == 5000000 + cat) ?? throw new InvalidDataException($"{name}: c0000.anibnd.dcx has no a{cat}");
            if (!touchedTae.TryGetValue(cat, out var tae))
            {
                tae = DsrTae.Read(file.Bytes);
                foreach (var an in tae.Anims) an.Events.RemoveAll(e => e.Type == 2 && e.Params is { Length: >= 12 } && e.I32(8) >= FirstJudge && e.I32(8) < 900);
                touchedTae[cat] = tae;
            }
            var placed = new List<string>();
            foreach (int l in locals)
            {
                var an = tae.Find(l);
                if (an == null || an.FileType != 0) { placed.Add($"{l}: no own entry"); continue; }
                var times = c[4] == "hit" ? [an.Events.Where(e => e.Type == 1).Select(e => e.Start).DefaultIfEmpty(-1).Min()] : c[4].Split(',').Select(s => float.Parse(s, Inv)).ToArray();
                if (times.Any(t => t < 0)) times = [0.5f];
                foreach (var t in times)
                {
                    if (an.Events.Any(e => e.Type == 2 && e.Params is { Length: >= 12 } && e.I32(8) == judge && e.I32(0) == dummy && Math.Abs(e.Start - t) < 0.001f)) continue;   // a category shared with another listed weapon
                    an.Events.Add(new DsrTae.Event { Type = 2, Start = t, End = t + 0.033f, Params = BulletEvent(dummy, judge) });
                }
                placed.Add($"{l}@{string.Join("/", times.Select(t => t.ToString("0.###", Inv)))}");
                // the +40 alternate entry, when the port made one
                if (tae.Find(l + 40) is { FileType: 0 } alt)
                    foreach (var t in times.Where(t => !alt.Events.Any(e => e.Type == 2 && e.Params is { Length: >= 12 } && e.I32(8) == judge && Math.Abs(e.Start - t) < 0.001f)))
                        alt.Events.Add(new DsrTae.Event { Type = 2, Start = t, End = t + 0.033f, Params = BulletEvent(dummy, judge) });
            }
            report.Add($"{game} {sid} {name} -> DSR {dsrId} a{cat}: variation {wv.NewVar}, judge {judge} -> bullet {baseId} (clone of {string.Join(">", chain)}{(overrides != "" ? "; " + overrides : "")}), atk {(corr > 0 ? $"{atkId} = {corr}% of AR" : "template's")}, events {string.Join(", ", placed)}; {note}");
        }
        foreach (var (cat, tae) in touchedTae) main.Files.First(f => f.ID == 5000000 + cat).Bytes = tae.Write();
        foreach (var p in new[] { bp, bl, at, gp["SpEffectParam"] }) p.Rows.Sort((a, b) => a.ID.CompareTo(b.ID));
        SaveParams(gp, spTouched ? ["EquipParamWeapon", "BehaviorParam_PC", "Bullet", "AtkParam_Pc", "SpEffectParam"] : ["EquipParamWeapon", "BehaviorParam_PC", "Bullet", "AtkParam_Pc"]);
        AtomicFile.Save(AnibndPath, t => main.Write(t));
        File.WriteAllLines(varPath, new[] { "dsrId\toriginalVariation" }.Concat(origVar.OrderBy(kv => kv.Key).Select(kv => $"{kv.Key}\t{kv.Value}")));
        report.Add(MainSizeLine());
        File.WriteAllLines(Path.Combine(outDir, "specials-report.txt"), report);
        done.Mark("port-dsr-specials", ConverterVersions.DsrSpecials, rules, ParamPath, AnibndPath);
        Console.WriteLine($"port-dsr-specials: {weaponVar.Count} weapons, {idx} bullets, {report.Count(l => l.StartsWith("SKIP"))} skipped; report {Path.Combine(outDir, "specials-report.txt")}");
        return 0;
    }

    /// <summary>DSR's animation memory: c0000.anibnd.dcx decompressed must stay under ~4.95 MB (run 12 measure).</summary>
    static string MainSizeLine()
    {
        long dec = BinaryPrimitives.ReadUInt32BigEndian(File.ReadAllBytes(AnibndPath).AsSpan(0x1C));
        return $"wrote {ParamPath} and {AnibndPath} (c0000 decompressed {dec:N0} / 4,950,000){(dec > 4_950_000 ? " WARNING: over the budget" : "")}";
    }

    // ------------------------------------------------------------------ port-dsr-burst

    public static int Burst()
    {
        string rules = Rules("dsr-bursts.tsv");
        foreach (var p in new[] { ParamPath, AnibndPath, rules })
            if (!File.Exists(p)) { Console.Error.WriteLine($"port-dsr-burst: {p} missing"); return 1; }
        var done = Done.Load();
        if (done.Current("port-dsr-burst", ConverterVersions.DsrBurst, rules, ParamPath, AnibndPath)) { Console.WriteLine("port-dsr-burst: up to date (--resume)"); return 0; }
        var main = BND3.Read(AnibndPath);
        var gp = GameParams.LoadDsr(ParamPath, Program.Paths["smithbox"]);
        foreach (var c in Lines(rules))
        {
            // game srcId name dsrId from cat locals times note
            string name = c[2]; int dsrId = int.Parse(c[3]), from = int.Parse(c[4]), cat = int.Parse(c[5]);
            var times = c[7].Split(',').Select(s => float.Parse(s, Inv)).ToList();
            var notes = new List<string>();
            var nt = CloneClassTae(main, from, cat, c[6].Split(',').Select(int.Parse), notes);
            foreach (var na in nt.Anims)
            {
                var bolt = na.Events.FirstOrDefault(e => e.Type == 2);
                if (bolt == null) { notes.Add($"{na.Id}: no bolt event"); continue; }
                foreach (float t in times.Where(t => Math.Abs(t - bolt.Start) > 0.01f))
                { var e = bolt.Clone(); float len = bolt.End - bolt.Start; e.Start = t; e.End = t + len; na.Events.Add(e); }
                notes.Add($"{na.Id}: bolts at {string.Join(",", na.Events.Where(e => e.Type == 2).Select(e => e.Start.ToString("0.00", Inv)))}");
            }
            main.Files.First(f => f.ID == 5000000 + cat).Bytes = nt.Write();
            int n = 0;
            foreach (var r in gp["EquipParamWeapon"].Rows.Where(r => r.ID >= dsrId && r.ID < dsrId + 1000)) { Set(r, "spAtkcategory", cat); n++; }
            Console.WriteLine($"{name}: a{cat} from a{from}, {nt.Anims.Count} entries; {n} weapon rows -> spAtk {cat}; {string.Join("; ", notes)}");
        }
        AtomicFile.Save(AnibndPath, t => main.Write(t));
        SaveParams(gp, "EquipParamWeapon");
        Console.WriteLine(MainSizeLine());
        done.Mark("port-dsr-burst", ConverterVersions.DsrBurst, rules, ParamPath, AnibndPath);
        return 0;
    }

    // ------------------------------------------------------------------ port-dsr-tags

    public static int Tags()
    {
        string rules = Rules("dsr-tags.tsv");
        foreach (var p in new[] { MsgPath, rules })
            if (!File.Exists(p)) { Console.Error.WriteLine($"port-dsr-tags: {p} missing"); return 1; }
        var done = Done.Load();
        if (done.Current("port-dsr-tags", ConverterVersions.DsrTags, rules, MsgPath)) { Console.WriteLine("port-dsr-tags: up to date (--resume)"); return 0; }
        // dsrId name line: entries dsrId..dsrId+999 of every Weapon long-description FMG get the line after their first line
        var want = Lines(rules).Select(c => (Id: int.Parse(c[0]), Line: c[2])).ToList();
        var raw = DCX.Decompress(File.ReadAllBytes(MsgPath), out var comp); var bnd = BND3.Read(raw.ToArray());
        int n = 0; var files = new List<string>();
        foreach (var f in bnd.Files.Where(f => Path.GetFileName(f.Name).StartsWith("Weapon_long_desc", StringComparison.OrdinalIgnoreCase)))
        {
            var fmg = FMG.Read(f.Bytes); int k = 0;
            foreach (var e in fmg.Entries.Where(e => e.Text != null))
                foreach (var (_, line) in want.Where(w => e.ID >= w.Id && e.ID < w.Id + 1000))
                {
                    if (e.Text.Contains(line)) continue;
                    int nl = e.Text.IndexOf('\n'); e.Text = nl < 0 ? e.Text + "\n" + line : e.Text[..(nl + 1)] + line + "\n" + e.Text[(nl + 1)..]; k++;
                }
            if (k > 0) { f.Bytes = fmg.Write(); files.Add($"{Path.GetFileName(f.Name)} {k}"); n += k; }
        }
        if (n > 0) AtomicFile.WriteAllBytes(MsgPath, DCX.Compress(bnd.Write(), comp));
        Console.WriteLine($"port-dsr-tags: tagged {n} entries{(files.Count > 0 ? ": " + string.Join(", ", files) : " (all tagged already)")}");
        done.Mark("port-dsr-tags", ConverterVersions.DsrTags, rules, MsgPath);
        return 0;
    }
}
