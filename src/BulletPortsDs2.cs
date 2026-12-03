using Lordran.Tools.Formats;
using SoulsFormats;
using static GearPort.Cells;

namespace GearPort;

/// <summary>
/// port-ds2-bullets --pack PACK --out DIR [--apply 1] (2026-11-10, Michael: "if a certain sword's hold attack shoots a
/// spell or something like that, make sure it does it"): the special attacks of GearPort's DS2 moveset ports that fire a
/// bullet in their source game (DS1 R2 shockwaves, DS3 weapon arts), from Rules/bullet-ports-ds2.tsv.
/// <para>DS2 fires a weapon's bullets from TAE event 2300 (param 0 = slot: 0 at the hit, 1 at the start), and the slot's
/// bullet is the attack's WeaponAttackMotionParam bulletId01 / bulletId02 with bulletDamageId01 / 02 (PlayerDamageParam,
/// same id). The ported animations keep the template's 2300 events at the warped hit time, so a port only needs its WAM
/// rows' bulletId01: a clone of a DS2 weapon-special bullet (BulletParam + PlayerDamageParam, children cloned to id + 1..3)
/// with the line's sfx, element, rate, radius, life and speed. Ids 29,900,000 + k*100 (k = line number).</para>
/// Writes DIR/title/enc_regulation.bnd.dcx (PACK's with the rows; nothing else) and DIR/bullet-ports-ds2.log.tsv;
/// without --apply 1 only the log.
/// </summary>
public static class BulletPortsDs2
{
    public const int Base = 29_900_000;
    /// <summary>Per-weapon lines (run 20): bullet ids WeaponBase + k*100, WeaponActionCategoryParam WacBase + k, WAM clones WamBase + k*100 + j.</summary>
    public const int WeaponBase = 29_950_000, WacBase = 29_970, WamBase = 29_960_000;

    static bool SameCell(object a, object b) => a is byte[] x && b is byte[] y ? x.SequenceEqual(y) : Equals(a, b);

    /// <summary>A rule line's element on a PlayerDamageParam row (DS2 DAMAGE_ATTRIBUTE, Smithbox enum: 0 physical, 1 magic,
    /// 2 lightning, 3 fire, 4 dark, 5 "special", 6 poison ...). "own" = the weapon's own elements: damageType01/02/03 all 0, as
    /// every vanilla weapon attack row (2,261 of 10M-20M) has; a number e = damageType01 e with 02/03 left as the template's
    /// (vanilla elemental specials: e / 5 / 5). -1 = keep. 5 is not "weapon's own" (2026-12-03 check; the rules used it so).</summary>
    static void Element(SoulsFormats.PARAM.Row r, string e)
    {
        if (e == "-1") return;
        if (e == "own") { Set(r, "damageType01", 0); Set(r, "damageType02", 0); Set(r, "damageType03", 0); return; }
        Set(r, "damageType01", int.Parse(e));
    }

    /// <summary>
    /// The category a weapon line's WAC clone was made from, when the clone's row name ("(clone of N)") is gone (DS2
    /// regulations are written nameless since GearPort 7d9d5a4): the lowest WAC outside our ids that equals the clone on every
    /// field the line does not touch and, for each touched attack, plays a WAM equal to the clone's WAM but for the bullet
    /// fields (with a wam column the touched attacks come from that row, so the original's are irrelevant). Null if none.
    /// </summary>
    static int? OriginalCategory(SoulsFormats.PARAM wac, SoulsFormats.PARAM wam, SoulsFormats.PARAM.Row clone,
        System.Text.RegularExpressions.Regex pattern, bool wamColumn, int bulletId, int wacId, int wamBase)
    {
        static bool BulletField(string n) => n.StartsWith("bulletId0") || n.StartsWith("bulletDamageId0");
        foreach (var cand in wac.Rows.Where(r => r.ID != wacId && (r.ID < WacBase || r.ID >= WacBase + 100)).OrderBy(r => r.ID))
        {
            bool ok = true;
            for (int i = 0; ok && i < clone.Cells.Count; i++)
            {
                var cc = clone.Cells[i]; var kc = cand.Cells[i];
                string n = cc.Def.InternalName;
                if (!(n.StartsWith("atkId") && pattern.IsMatch(n)) || Convert.ToInt32(cc.Value) <= 1) { ok = SameCell(cc.Value, kc.Value); continue; }
                if (wamColumn) continue;
                int mine = Convert.ToInt32(cc.Value), theirs = Convert.ToInt32(kc.Value);
                if (mine < wamBase || mine >= wamBase + 100 || wam[mine] is not { } mr || wam[theirs] is not { } tr) { ok = false; continue; }
                // install-prep16h: a clone's melee hit may point at our own copy of the template's damage row (melee column)
                ok = mr.Cells.Zip(tr.Cells).All(p => BulletField(p.First.Def.InternalName) || SameCell(p.First.Value, p.Second.Value)
                    || p.First.Def.InternalName.StartsWith("damageId0") && Convert.ToInt32(p.First.Value) is int dv && dv >= WeaponBase && dv < WeaponBase + 50_000);
            }
            if (ok) return cand.ID;
        }
        return null;
    }

    public static int Run()
    {
        if (!Program.Paths.TryGetValue("pack", out var pack) || !Program.Paths.TryGetValue("out", out var outDir))
        { Console.Error.WriteLine("port-ds2-bullets needs --pack PACK --out DIR"); return 1; }
        bool apply = Program.Paths.GetValueOrDefault("apply") == "1";
        var lines = File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Rules", "bullet-ports-ds2.tsv"))
            .Where(l => l.Length > 0 && !l.StartsWith('#')).Select(l => l.Split('\t')).Where(c => c[0] != "anim").ToList();
        string regPath = Path.Combine(pack, "title", "enc_regulation.bnd.dcx");
        byte[] encrypted = File.ReadAllBytes(regPath);
        var reg = BND4.Read(Ds2RegulationCipher.Decrypt(encrypted));
        var ds2 = GameParams.LoadDs2(reg, Program.Paths["smithbox"]);
        var bl = ds2["BulletParam"]; var dmg = ds2["PlayerDamageParam"]; var wam = ds2["WeaponAttackMotionParam"];
        // Rules/bullet-durability-ds2.tsv (2026-12-03, checks m2c / m2e / el): the line's per-use durability cost. A bullet's
        // damage rows that scale with the weapon (damageRate > 0) are its hits; DS2 spends durabilityDamage per hit, and the
        // slams / waves hit the map every use. So the first such row (the main hit) gets the value (the source move's own per-use
        // cost mapped to DS2 by the weapon's durability ratio, else 1) and every other one (children) 1 - the smallest value
        // that still fires (0 did not, m2e) - overriding the template's own costs (8 / 10 / 13 / 16), so one use costs about
        // the source's cost, not template + source (check el: weapons "at risk" after 2-4 uses).
        var durRule = File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Rules", "bullet-durability-ds2.tsv")).Where(l => l.Length > 0 && !l.StartsWith('#'))
            .Select(l => l.Split('\t')).Where(c => c[0] != "line").ToDictionary(c => c[0], c => int.Parse(c[1]));
        // install-prep16h (2026-12-03, check el3: Dragonslayer Greatshield "at risk" on the 2nd RT, broken on the 3rd): the
        // optional melee column = durabilityDamage for the melee hits of a weapon line's matched attacks. Those WAM clones
        // still named the template's vanilla bash rows (10072100 / 10072200 / 10073600 / 10073700: 13-18 per hit, the floor
        // counts), so one use cost template melee + bullet, not the source's cost. With a value, each such row (cost above it)
        // is cloned to id + 50 + n with that cost and the clone points there; the vanilla rows are not touched.
        var meleeRule = File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Rules", "bullet-durability-ds2.tsv")).Where(l => l.Length > 0 && !l.StartsWith('#'))
            .Select(l => l.Split('\t')).Where(c => c[0] != "line" && c.Length > 7 && c[7].Trim() is not ("" or "-")).ToDictionary(c => c[0], c => int.Parse(c[7]));
        void Durability(string key, int id)
        {
            if (!durRule.TryGetValue(key, out int v)) return;
            bool first = true;
            foreach (var r in dmg.Rows.Where(r => r.ID >= id && r.ID < id + 4 && Get(r, "damageRate") > 0).OrderBy(r => r.ID))
            { Set(r, "durabilityDamage", first ? v : 1); first = false; }
        }
        var log = new List<string> { "anim\twhat\tbullet\ttemplate\twamRows\tresult" };
        int failed = 0;
        static double D(string s) => double.Parse(s, System.Globalization.CultureInfo.InvariantCulture);
        for (int k = 0; k < lines.Count; k++)
        {
            var c = lines[k];
            int anim = int.Parse(c[0]), tpl = int.Parse(c[3]), id = Base + k * 100;
            string Log(string wams, string res) => $"{anim}\t{c[1]}\t{id}\t{tpl}\t{wams}\t{res}";
            try
            {
                var tb = bl[tpl] ?? throw new InvalidDataException($"template bullet {tpl} missing");
                var td = dmg[tpl] ?? throw new InvalidDataException($"template damage {tpl} missing");
                // the bullet and its damage row (rerunnable: our ids are replaced)
                bl.Rows.RemoveAll(r => r.ID >= id && r.ID < id + 4); dmg.Rows.RemoveAll(r => r.ID >= id && r.ID < id + 4);
                var b = Clone(bl, tb, id, $"[GearPort bullet] {c[1]}"); var d = Clone(dmg, td, id, $"[GearPort bullet] {c[1]}");
                // children (explosions): the template's childe bullets and damages, as id + 1..3
                foreach (var (slot, n) in new[] { ("", 1), ("02", 2), ("03", 3) })
                {
                    int cb = I(tb, $"childeBulletId{slot}"), cd = I(tb, $"childeDamageId{slot}");
                    if (cb > 0 && bl[cb] is { } cbr) { bl.Rows.Add(Clone(bl, cbr, id + n, $"[GearPort bullet] {c[1]} child {n}")); Set(b, $"childeBulletId{slot}", id + n); }
                    if (cd > 0 && dmg[cd] is { } cdr)
                    {
                        var cdc = Clone(dmg, cdr, id + n, $"[GearPort bullet] {c[1]} child {n}");
                        Element(cdc, c[6]);
                        if (c[7] != "-1") Set(cdc, "damageRate", D(c[7]));
                        dmg.Rows.Add(cdc); Set(b, $"childeDamageId{slot}", id + n);
                    }
                }
                if (c[4] != "-1") Set(b, "bulletSfxId", int.Parse(c[4]));
                if (c[5] != "-1") Set(b, "explosionSfxId", int.Parse(c[5]));
                if (c[10] != "-1") Set(b, "bulletLife", D(c[10]));
                if (c[11] != "-1") { Set(b, "initialVelocity", D(c[11])); Set(b, "maxSpeed", Math.Max(D(c[11]), Get(b, "maxSpeed"))); }
                Element(d, c[6]);
                if (c[7] != "-1") Set(d, "damageRate", D(c[7]));
                if (c[8] != "-1") Set(d, "damage01", D(c[8]));
                if (c[9] != "-1") Set(d, "radius", D(c[9]));
                bl.Rows.Add(b); dmg.Rows.Add(d); Durability($"anim {anim}", id);
                // every attack motion of the ported animation fires it from slot 0
                var rows = wam.Rows.Where(r => I(r, "attackAnim") == anim).ToList();
                if (rows.Count == 0) { log.Add(Log("-", "FAILED: no WeaponAttackMotionParam row plays this animation")); failed++; continue; }
                var notes = new List<string>();
                foreach (var r in rows)
                {
                    int cur = I(r, "bulletId01");
                    if (cur > 0 && (cur < Base || cur >= Base + 100 * lines.Count)) { notes.Add($"{r.ID} kept its bullet {cur}"); continue; }
                    Set(r, "bulletId01", id); Set(r, "bulletDamageId01", id);
                }
                log.Add(Log(string.Join(",", rows.Select(r => r.ID)), $"ok{(notes.Count > 0 ? "; " + string.Join("; ", notes) : "")}"));
            }
            catch (Exception e) { log.Add(Log("-", "FAILED: " + e.Message)); failed++; }
        }
        // run 20: per-weapon lines (Rules/bullet-ports-ds2-weapons.tsv): weapons with no ported animation of their own
        // (shields on the template's moveset) get their own WeaponActionCategoryParam clone, whose attacks matching the line's
        // pattern play clones of the template's WAM rows carrying the bullet in the given 2300 slot. The animations are the
        // template's (their 2300 events already fire slot 0 at the hit, parries slot 1 at the start, as DS2's spell parry).
        var wp = ds2["WeaponParam"]; var wac = ds2["WeaponActionCategoryParam"];
        string wPath = Path.Combine(AppContext.BaseDirectory, "Rules", "bullet-ports-ds2-weapons.tsv");
        var wLines = File.Exists(wPath) ? File.ReadLines(wPath).Where(l => l.Length > 0 && !l.StartsWith('#')).Select(l => l.Split('\t')).Where(c => c[0] != "weapon").ToList() : [];
        for (int k = 0; k < wLines.Count; k++)
        {
            var c = wLines[k];
            bool noBullet = c[3] == "-";   // queue 2026-12-03 (shield bash): a line with template "-" re-points attacks (wam column), no bullet
            int weapon = int.Parse(c[0]), tpl = noBullet ? 0 : int.Parse(c[3]), id = WeaponBase + k * 100, wacId = WacBase + k, wamBase = WamBase + k * 100;
            int slot = int.Parse(c[12]); var pattern = new System.Text.RegularExpressions.Regex(c[13]);
            string Log(string wams, string res) => $"weapon {weapon}\t{c[1]}\t{id}\t{tpl}\t{wams}\t{res}";
            try
            {
                var w = wp[weapon] ?? throw new InvalidDataException($"weapon {weapon} missing");
                // rerunnable: our WAC / WAM / bullet rows are replaced; the weapon's own category is read through our clone
                int cur = I(w, "weaponActionCategoryId");
                var src = wac[cur] ?? throw new InvalidDataException($"WeaponActionCategoryParam {cur} missing");
                if (cur == wacId && System.Text.RegularExpressions.Regex.Match(src.Name ?? "", @"\(clone of (\d+)\)") is { Success: true } m0)
                { cur = int.Parse(m0.Groups[1].Value); src = wac[cur] ?? throw new InvalidDataException($"WeaponActionCategoryParam {cur} missing"); }
                if (cur == wacId && OriginalCategory(wac, wam, src, pattern, c.Length > 16 && c[16] is not ("" or "-"), id, wacId, wamBase) is int orig0)
                { cur = orig0; src = wac[cur]!; }
                if (cur == wacId) throw new InvalidDataException($"weapon {weapon} already on {wacId} and its original category is unknown");
                var tb = noBullet ? bl.Rows[0] : bl[tpl] ?? throw new InvalidDataException($"template bullet {tpl} missing");
                var td = noBullet ? dmg.Rows[0] : dmg[tpl] ?? throw new InvalidDataException($"template damage {tpl} missing");
                bl.Rows.RemoveAll(r => r.ID >= id && r.ID < id + 4); dmg.Rows.RemoveAll(r => r.ID >= id && r.ID < id + 4 || r.ID >= id + 50 && r.ID < id + 100);
                wac.Rows.RemoveAll(r => r.ID == wacId); wam.Rows.RemoveAll(r => r.ID >= wamBase && r.ID < wamBase + 100);
                var b = Clone(bl, tb, id, $"[GearPort bullet] {c[1]}"); var d = Clone(dmg, td, id, $"[GearPort bullet] {c[1]}");
                foreach (var (sl, n) in new[] { ("", 1), ("02", 2), ("03", 3) })
                {
                    int cb = I(tb, $"childeBulletId{sl}"), cd = I(tb, $"childeDamageId{sl}");
                    if (cb > 0 && bl[cb] is { } cbr) { bl.Rows.Add(Clone(bl, cbr, id + n, $"[GearPort bullet] {c[1]} child {n}")); Set(b, $"childeBulletId{sl}", id + n); }
                    if (cd > 0 && dmg[cd] is { } cdr)
                    {
                        var cdc = Clone(dmg, cdr, id + n, $"[GearPort bullet] {c[1]} child {n}");
                        Element(cdc, c[6]);
                        if (c[7] != "-1") Set(cdc, "damageRate", D(c[7]));
                        dmg.Rows.Add(cdc); Set(b, $"childeDamageId{sl}", id + n);
                    }
                }
                if (c[4] != "-1") Set(b, "bulletSfxId", int.Parse(c[4]));
                if (c[5] != "-1") Set(b, "explosionSfxId", int.Parse(c[5]));
                if (c[10] != "-1") Set(b, "bulletLife", D(c[10]));
                if (c[11] != "-1") { Set(b, "initialVelocity", D(c[11])); Set(b, "maxSpeed", Math.Max(D(c[11]), Get(b, "maxSpeed"))); }
                Element(d, c[6]);
                if (c[7] != "-1") Set(d, "damageRate", D(c[7]));
                if (c[8] != "-1") Set(d, "damage01", D(c[8]));
                if (c[9] != "-1") Set(d, "radius", D(c[9]));
                // optional columns (anim survey step 6, DS2 bow 2H L2 specials): set = BulletParam field=value;... (e.g. a
                // three-arrow fan); wam = the WAM row the matched attacks clone instead of the category's own (a bow's 2H L2
                // only aims; Bow of Want's L2 motion 20071900 shoots: its animation fires 2300 slots 0 and 1);
                // others = keep | clear the clone's other bullet slots (Bow of Want's slot 2 is its dark charge sfx).
                string Col(int i) => c.Length > i && c[i] != "" ? c[i] : "-";
                foreach (var kv in Col(15) == "-" ? [] : Col(15).Split(';'))
                {   // "dmg.field=value" sets the bullet's PlayerDamageParam row instead (e.g. dmg.durabilityDamage)
                    string key = kv.Split('=')[0].Trim();
                    if (key.StartsWith("dmg.")) Set(d, key[4..], D(kv.Split('=')[1])); else Set(b, key, D(kv.Split('=')[1]));
                }
                // wam: one WAM id for every matched attack, or SUFFIX=ID,SUFFIX=ID (each matched field ending in SUFFIX, e.g. Strong1st=10072100)
                var wamMap = Col(16).Contains('=') ? Col(16).Split(',').Select(x => x.Split('=')).ToDictionary(x => x[0].Trim(), x => int.Parse(x[1])) : null;
                int wamSrc = Col(16) == "-" || wamMap != null ? 0 : int.Parse(Col(16));
                bool clearOthers = Col(17) == "clear";
                if (!noBullet) { bl.Rows.Add(b); dmg.Rows.Add(d); Durability($"weapon {weapon}", id); }
                var nc = Clone(wac, src, wacId, $"[GearPort] {c[1]} (clone of {cur})");
                var clones = new Dictionary<int, int>(); var meleeClones = new Dictionary<int, int>();
                foreach (var cell in nc.Cells.Where(x => x.Def.InternalName.StartsWith("atkId") && pattern.IsMatch(x.Def.InternalName)))
                {
                    int orig = wamMap != null ? wamMap.Where(x => cell.Def.InternalName.EndsWith(x.Key)).Select(x => x.Value).FirstOrDefault() : wamSrc > 0 ? wamSrc : Convert.ToInt32(cell.Value);
                    if (orig <= 1) continue;
                    if (!clones.TryGetValue(orig, out int nid))
                    {
                        var o = wam[orig] ?? throw new InvalidDataException($"WAM {orig} ({cell.Def.InternalName}) missing");
                        nid = wamBase + clones.Count;
                        var r = Clone(wam, o, nid, $"[GearPort] {c[1]} {cell.Def.InternalName}");
                        if (clearOthers) foreach (int s2 in new[] { 1, 2 }) { Set(r, $"bulletId0{s2}", 0); Set(r, $"bulletDamageId0{s2}", 0); }
                        if (!noBullet) { Set(r, $"bulletId0{slot}", id); Set(r, $"bulletDamageId0{slot}", id); }
                        if (meleeRule.TryGetValue($"weapon {weapon}", out int mv))
                            foreach (int s3 in new[] { 1, 2, 3 })
                            {
                                int di = I(r, $"damageId0{s3}");
                                if (di <= 0 || dmg[di] is not { } dr || Get(dr, "durabilityDamage") <= mv) continue;
                                if (!meleeClones.TryGetValue(di, out int mid))
                                {
                                    mid = id + 50 + meleeClones.Count;
                                    var mc = Clone(dmg, dr, mid, $"[GearPort] {c[1]} melee hit (clone of {di})");
                                    Set(mc, "durabilityDamage", mv); dmg.Rows.Add(mc); meleeClones[di] = mid;
                                }
                                Set(r, $"damageId0{s3}", mid);
                            }
                        wam.Rows.Add(r); clones[orig] = nid;
                    }
                    Set(nc, cell.Def.InternalName, nid);
                }
                if (clones.Count == 0) throw new InvalidDataException($"no attack of category {cur} matches /{c[13]}/");
                wac.Rows.Add(nc);
                Set(w, "weaponActionCategoryId", wacId);
                log.Add(Log(string.Join(",", clones.Select(x => $"{x.Key}->{x.Value}")), $"ok; category {cur} -> {wacId}"));
            }
            catch (Exception e) { log.Add(Log("-", "FAILED: " + e.Message)); failed++; }
        }
        wac.Rows = wac.Rows.OrderBy(r => r.ID).ToList(); wam.Rows = wam.Rows.OrderBy(r => r.ID).ToList();
        bl.Rows = bl.Rows.OrderBy(r => r.ID).ToList(); dmg.Rows = dmg.Rows.OrderBy(r => r.ID).ToList();
        Directory.CreateDirectory(outDir);
        File.WriteAllLines(Path.Combine(outDir, "bullet-ports-ds2.log.tsv"), log);
        foreach (string l in log.Skip(1)) Console.WriteLine(l);
        if (!apply) { Console.WriteLine("report only (--apply 1 writes)"); return failed > 0 ? 2 : 0; }
        if (failed > 0) { Console.WriteLine($"{failed} failed: nothing written"); return 2; }
        foreach (var f in reg.Files)
            if (Path.GetFileNameWithoutExtension(f.Name.Replace('\\', '/')) is "BulletParam" or "PlayerDamageParam" or "WeaponAttackMotionParam" or "WeaponActionCategoryParam" or "WeaponParam")
                f.Bytes = ds2[Path.GetFileNameWithoutExtension(f.Name.Replace('\\', '/'))].Write();
        byte[] plain = Ds2RegulationCipher.WriteBnd(reg);
        // WriteBnd returns the DCX: its header holds the decompressed size, which DS2's fixed regulation buffer caps
        long regSize = plain.AsSpan(0, 4).SequenceEqual("DCX\0"u8) ? System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(plain.AsSpan(0x1C)) : plain.Length;
        if (regSize > MergeDs2.Ds2RegulationLimit)
        { Console.WriteLine($"the regulation would decompress to {regSize:N0} bytes, over DS2's {MergeDs2.Ds2RegulationLimit:N0}: nothing written"); return 2; }
        Directory.CreateDirectory(Path.Combine(outDir, "title"));
        File.WriteAllBytes(Path.Combine(outDir, "title", "enc_regulation.bnd.dcx"), Ds2RegulationCipher.Encrypt(plain, encrypted));
        Console.WriteLine($"written: {Path.Combine(outDir, "title", "enc_regulation.bnd.dcx")} (regulation {regSize:N0} bytes decompressed, {plain.Length:N0} compressed; cap {MergeDs2.Ds2RegulationLimit:N0})");
        return 0;
    }
}
