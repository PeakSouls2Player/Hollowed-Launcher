using SoulsFormats;
using static GearPort.Cells;

namespace GearPort.Ds1ToDs3;

/// <summary>
/// port-ds3-from-ds1-spells: every "new" spell of out/ds3/ds1-to-ds3-spells.tsv as a DS3 spell, Echoes of Lordran's
/// SpellPorter rules with DS1 as the source and DS3 as the target:
/// <list type="bullet">
/// <item>Behaviour: DS1's bullets, SpEffects and FFX effects can't be loaded by DS3, so each spell clones the closest DS3
/// spell (Rules/ds1-ds3-spell-templates.tsv: template, DS1 anchor, ops, why): its Magic and EquipParamGoods rows
/// (4,000,000 + k·1000) and the Bullet / AtkParam_Pc / SpEffectParam rows its refs reach (14,000,000 + k·1000 + j), so
/// the scaled numbers never touch the template's own rows. Each cloned bullet then takes the DS1 bullet's behaviour
/// (<see cref="BulletBehaviour"/>: flight, homing, hit size, spread) at the same place in the chain, so the spell flies
/// and hits as in DS1. The template's FXR effects, sounds and animations are what the spell looks and sounds like
/// (FALLBACK, every spell).</item>
/// <item>Numbers: with an anchor (the DS1 spell whose DS3 copy is the template) each number is the template's ×
/// DS1(spell) / DS1(anchor): casts → FP (DS3 FP × DS1 casts is constant for a spell), attack (largest AtkParam_Pc total
/// along the bullet chain), effect duration. Without one: DS1(spell) × the median DS3/DS1 ratio over the shared spells
/// of the school. Requirements: DS1's own × the school's median ratio (DS1 pyromancies have none: the template's);
/// attunement slots: DS1's own.</item>
/// <item>Ops: school=N (cast as sorcery 0 / miracle 1 / pyromancy 2: ezStateBehaviorType, goodsType and the
/// requirement stat from a DS3 spell of that school); dmg=E (every element of the cloned attack rows moved to E);
/// ds1atk=ID (measure DS1's attack and take the bullets of that Magic row: Karmic Justice's explosion is the internal
/// 5710); behaviour=template (keep the template's bullet behaviour).</item>
/// </list>
/// Writes the rows into out/ds3/Data0.bdt, out/ds3/spells.tsv (per spell: template, numbers, fallbacks) and
/// out/ds3/text-spells.tsv (names and descriptions for the shop step).
/// </summary>
public static class Spells
{
    static readonly string[] Atk3 = ["AtkPhys", "AtkMag", "AtkFire", "AtkThun", "atkDark"];
    static readonly string[] Atk1 = ["atkPhys", "atkMag", "atkFire", "atkThun"];
    /// <summary>Bullet fields that are the spell's behaviour (flight, homing, hit size, spread, damping, damage type),
    /// DS3 name → DS1R name (BulletParam.xml of both games: same meaning, same unit). Copied from the DS1 bullet onto the
    /// template's clone at the same place in the chain. Not copied: ids (attack, child bullet, SpEffects, FFX, sounds),
    /// which stay the template's clones, and the hit material (which hit sound/spark set the engine plays).</summary>
    public static readonly (string Ds3, string Ds1)[] BulletBehaviour =
    [
        ("life", "life"), ("dist", "dist"), ("shootInterval", "shootInterval"), ("gravityInRange", "gravityInRange"),
        ("gravityOutRange", "gravityOutRange"), ("initVellocity", "initVellocity"), ("accelInRange", "accelInRange"),
        ("accelOutRange", "accelOutRange"), ("maxVellocity", "maxVellocity"), ("minVellocity", "minVellocity"),
        ("accelTime", "accelTime"), ("homingBeginDist", "homingBeginDist"), ("hitRadius", "hitRadius"),
        ("hitRadiusMax", "hitRadiusMax"), ("spreadTime", "spreadTime"), ("expDelay", "expDelay"),
        ("dmgHitRecordLifeTime", "dmgHitRecordLifeTime"), ("externalForce", "externalForce"), ("numShoot", "numShoot"),
        ("homingAngle", "homingAngle"), ("shootAngle", "shootAngle"), ("shootAngleInterval", "shootAngleInterval"),
        ("shootAngleXInterval", "shootAngleXInterval"), ("shootAngleXZ", "shootAngleXZ"), ("lockShootLimitAng", "lockShootLimitAng"),
        ("damageDamp", "damageDamp"), ("magicDamageDamp", "spelDamageDamp"), ("fireDamageDamp", "fireDamageDamp"),
        ("thunderDamageDamp", "thunderDamageDamp"), ("staminaDamp", "staminaDamp"), ("knockbackDamp", "knockbackDamp"),
        ("isPenetrate", "isPenetrate"), ("IsPenetrateMap", "isPenetrateMap"), ("IsEndlessHit", "isEndlessHit"),
        ("IsHitBothTeam", "isHitBothTeam"), ("IsUseShardHitList", "isUseSharedHitList"), ("IsUseMultiDmyPolyIfPlace", "isUseMultiDmyPolyIfPlace"),
        ("IsHitForceMagic", "isHitForceMagic"), ("IsHitDarkForceMagic", "isHitDarkForceMagic"),
        ("IsIgnoreSfxIfHitWater", "isIgnoreSfxIfHitWater"), ("IsIgnoreMoveStateIfHitWater", "isIgnoreMoveStateIfHitWater"),
        ("homingStopRange", "hormingStopRange"), ("homingOffsetRange", "hormingOffsetRange"), ("prevVellocityDirRate", "prevVelocityDirRate"),
        ("atkAttribute", "atkAttribute"), ("spAttribute", "spAttribute"),
        ("launchConditionType", "launchConditionType"), ("FollowType", "FollowType"), ("EmittePosType", "EmittePosType"),
    ];

    static readonly Dictionary<string, string> Element = new(StringComparer.OrdinalIgnoreCase)
    { ["phys"] = "AtkPhys", ["magic"] = "AtkMag", ["fire"] = "AtkFire", ["lightning"] = "AtkThun", ["dark"] = "atkDark" };

    public static int Run()
    {
        var ds1 = Ds3From1.LoadDs1();
        var t1 = Ds3From1.Ds1Text();
        var input = Ds3From1.LoadDs3();
        var map = new Ds3From1.Table(Map.SpellsTsv);
        var templates = Map.SpellTemplates();
        var reg = Ds3Regulation.Open();
        PARAM magic = reg["Magic"], goods = reg["EquipParamGoods"], bullet = reg["Bullet"], atk = reg["AtkParam_Pc"], sp = reg["SpEffectParam"];

        // our ranges must be empty in the input regulation (vanilla or Bonfire's)
        foreach (var (n, p, inRange) in new (string, string, Func<int, bool>)[] { ("Magic", "Magic", Ids.InSpells), ("EquipParamGoods", "EquipParamGoods", Ids.InSpells),
                     ("Bullet", "Bullet", Ids.InSpellRefs), ("AtkParam_Pc", "AtkParam_Pc", Ids.InSpellRefs), ("SpEffectParam", "SpEffectParam", Ids.InSpellRefs) })
            if (input[p].Rows.Any(r => inRange(r.ID))) { Console.Error.WriteLine($"{n}: the input regulation already has rows in our range: refusing to overwrite them"); return 2; }
        int removed = magic.Rows.RemoveAll(r => Ids.InSpells(r.ID)) + goods.Rows.RemoveAll(r => Ids.InSpells(r.ID))
            + bullet.Rows.RemoveAll(r => Ids.InSpellRefs(r.ID)) + atk.Rows.RemoveAll(r => Ids.InSpellRefs(r.ID)) + sp.Rows.RemoveAll(r => Ids.InSpellRefs(r.ID));

        var s1 = new Ds1Source(ds1);
        var s3 = new Ds3Source(input);
        var shared = map.Rows.Where(c => c[map["result"]] == "shared")
            .Select(c => (D1: ds1["Magic"][int.Parse(c[map["ds1Id"]])]!, D3: input["Magic"][int.Parse(c[map["ds3Id"]])]!)).Where(x => x.D1 != null && x.D3 != null).ToList();
        var calib = new Dictionary<int, (double FpCasts, double Atk, double Dur, double Int, double Fth)>();
        var calibLog = new List<string> { "school\tpairs\tfp×casts\tatk DS3/DS1\tduration DS3/DS1\tint DS3/DS1\tfaith DS3/DS1" };
        foreach (int school in new[] { 0, 1, 2 })
        {
            var ps = shared.Where(x => I(x.D1, "ezStateBehaviorType") == school).ToList();
            double fc = Ds3From1.Median(ps.Where(x => I(x.D1, "maxQuantity") > 0).Select(x => Get(x.D3, "refIdFpCost1") * I(x.D1, "maxQuantity")), 100);
            double ar = Ds3From1.Median(ps.Select(x => s1.Atk(x.D1) > 0 ? s3.Atk(x.D3) / s1.Atk(x.D1) : 0));
            double dr = Ds3From1.Median(ps.Select(x => s1.Duration(x.D1) > 0 ? s3.Duration(x.D3) / s1.Duration(x.D1) : 0));
            double ir = Ds3From1.Median(ps.Select(x => Get(x.D1, "requirementIntellect") > 0 ? Get(x.D3, "requirementIntellect") / Get(x.D1, "requirementIntellect") : 0));
            double fr = Ds3From1.Median(ps.Select(x => Get(x.D1, "requirementFaith") > 0 ? Get(x.D3, "requirementFaith") / Get(x.D1, "requirementFaith") : 0));
            calib[school] = (fc, ar, dr, ir, fr);
            calibLog.Add($"{school}\t{ps.Count}\t{fc:0.#}\t{ar:0.###}\t{dr:0.###}\t{ir:0.###}\t{fr:0.###}");
        }
        // a DS3 spell of each school: goodsType for a school change
        var schoolGoodsType = new Dictionary<int, int>();
        foreach (var m in input["Magic"].Rows)
            if (input["EquipParamGoods"][m.ID] is { } g && !schoolGoodsType.ContainsKey(I(m, "ezStateBehaviorType"))) schoolGoodsType[I(m, "ezStateBehaviorType")] = I(g, "goodsType");

        var log = new List<string> { "ds1Id\tname\tds3Id\tresult\tnotes" };
        var text = new List<string> { "fmg\tid\ttext" };
        int ok = 0, failed = 0, k = 0;
        // fx=dsr: converted DSR effects (port-ds3-fx-from-dsr, out/ds3/sfx/fx-map.tsv: DSR effect id -> DS3 effect id)
        var fxMap = Fx.DsrToDs3Fx.Map();
        var rows = map.Rows.Where(c => c[map["result"]] == "new")
            .Select(c => (Ds1: int.Parse(c[map["ds1Id"]]), Id: int.Parse(c[map["ds3Id"]]), Name: c[map["name"]])).ToList();
        // --fx-test 1: template lines with the op "test" (a spell DS3 shares by name, e.g. Soul Arrow) also become their own
        // DS3 spell at op id=N, named "<name> (DS1 FX)", to show a converted effect in game next to DS3's own spell.
        if (Program.Paths.GetValueOrDefault("fx-test") == "1")
            foreach (var tt in templates.Values.Where(tt => tt.Ops.Split(';').Contains("test")))
            {
                var idOp = tt.Ops.Split(';').FirstOrDefault(o => o.StartsWith("id="));
                if (idOp == null || !Ids.InSpells(int.Parse(idOp[3..])) || rows.Any(r => r.Id == int.Parse(idOp[3..])))
                { log.Add($"{tt.Ds1}\t\t\tFAILED\ttest line needs a free id=N in the 4M spell block"); failed++; continue; }
                rows.Add((tt.Ds1, int.Parse(idOp[3..]), $"{(t1.Get(14, tt.Ds1) is { Length: > 0 } nm ? nm : tt.Ds1.ToString())} (DS1 FX)"));
            }
        foreach (var (ds1Id, id, name) in rows)
        {
            int refBase = Ids.SpellRefBase + (id - Ids.SpellBase);   // 14M + the same k·1000 as the spell
            k++;
            var d1 = ds1["Magic"][ds1Id]!;
            if (!templates.TryGetValue(ds1Id, out var t) || input["Magic"][t.Template] is not { } tm)
            {
                log.Add($"{ds1Id}\t{name}\t{id}\tFAILED\tno template in Rules/ds1-ds3-spell-templates.tsv"); failed++; continue;
            }
            var notes = new List<string> { $"template {t.Template} {input.RowName("Magic", t.Template)}" };
            var ops = t.Ops.Split(';', StringSplitOptions.RemoveEmptyEntries).Where(o => o != "-").Select(o => o.Split('=')).ToDictionary(o => o[0], o => o.Length > 1 ? o[1] : "");
            int school = ops.TryGetValue("school", out var sc) ? int.Parse(sc) : I(tm, "ezStateBehaviorType");
            int ds1School = I(d1, "ezStateBehaviorType");
            var d1Atk = ops.TryGetValue("ds1atk", out var da) ? ds1["Magic"][int.Parse(da)]! : d1;
            var anchor = t.Anchor > 0 ? ds1["Magic"][t.Anchor] : null;
            var cal = calib[ds1School];

            // numbers
            double casts = I(d1, "maxQuantity");
            double fp = anchor != null && I(anchor, "maxQuantity") > 0 ? Get(tm, "refIdFpCost1") * I(anchor, "maxQuantity") / casts : cal.FpCasts / casts;
            fp = Math.Clamp(Math.Round(fp), 1, 200);
            double atkFactor = 1, durFactor = 1;
            double a1 = s1.Atk(d1Atk), aT = s3.Atk(tm);
            if (a1 > 0 && aT > 0)
            {
                double a1A = anchor != null ? s1.Atk(anchor) : 0;
                atkFactor = a1A > 0 ? a1 / a1A : a1 * cal.Atk / aT;
                notes.Add($"attack ×{atkFactor:0.###} (DS1 {a1}{(a1A > 0 ? $" / anchor {a1A}" : $" × school {cal.Atk:0.###}")} vs template {aT})");
            }
            else if (aT > 0) notes.Add("attack: template's (DS1 has none to scale by)");
            double u1 = s1.Duration(d1), uT = s3.Duration(tm);
            if (u1 > 0 && uT > 0)
            {
                double u1A = anchor != null ? s1.Duration(anchor) : 0;
                durFactor = u1A > 0 ? u1 / u1A : u1 * cal.Dur / uT;
                notes.Add($"duration ×{durFactor:0.###} (DS1 {u1}s{(u1A > 0 ? $" / anchor {u1A}s" : $" × school {cal.Dur:0.###}")} vs template {uT}s)");
            }

            int durEffect = s3.DurationEffect(tm);

            // rows
            var m = Ds3From1.AddRow(magic, tm, id, name);
            var tg = input["EquipParamGoods"][t.Template];
            if (tg == null) { log.Add($"{ds1Id}\t{name}\t{id}\tFAILED\ttemplate {t.Template} has no EquipParamGoods row"); failed++; magic.Rows.Remove(m); continue; }
            var g = Ds3From1.AddRow(goods, tg, id, name);
            Set(m, "refIdFpCost1", fp);
            Set(m, "slotLength", I(d1, "slotLength"));
            Set(m, "ezStateBehaviorType", school);
            if (school != I(tm, "ezStateBehaviorType") && schoolGoodsType.TryGetValue(school, out int gt)) { Set(g, "goodsType", gt); notes.Add($"cast as school {school} (goodsType {gt})"); }
            double rInt = I(d1, "requirementIntellect") * cal.Int, rFth = I(d1, "requirementFaith") * cal.Fth;
            if (school == 2) { /* DS1 pyromancies have no requirements: the template's */ }
            else
            {
                double req = Math.Round(Math.Max(rInt, rFth));
                if (req <= 0) req = Math.Max(I(tm, "requirementIntellect"), I(tm, "requirementFaith"));
                Set(m, "requirementIntellect", school == 0 ? req : 0);
                Set(m, "requirementFaith", school == 1 ? req : 0);
            }
            notes.Add($"FP {fp} (DS1 {casts} casts{(anchor != null ? $", anchor {anchor.ID} {I(anchor, "maxQuantity")} casts" : "")}), slots {I(d1, "slotLength")}, int {I(m, "requirementIntellect")} faith {I(m, "requirementFaith")}");

            // DS1's bullet chain against the template's (refId → hit bullet → ...), depth by depth: each template bullet
            // takes the behaviour of the DS1 bullet at its place. Op "behaviour=template" keeps the template's.
            var source = new Dictionary<int, PARAM.Row>();
            bool ownBehaviour = !(ops.TryGetValue("behaviour", out var bh) && bh == "template");
            if (ownBehaviour)
            {
                var c1 = s1.Chain(d1Atk);
                var c3 = s3.Chain(tm);
                for (int j = 0; j < Math.Min(c1.Count, c3.Count); j++) source.TryAdd(c3[j].ID, c1[j]);
                if (c1.Count != c3.Count && c1.Count > 0 && c3.Count > 0)
                    notes.Add($"bullet chain DS1 {c1.Count} vs template {c3.Count}: {Math.Min(c1.Count, c3.Count)} paired");
                else if (c1.Count > 0 && c3.Count == 0) notes.Add("DS1 fires a bullet, the template none: behaviour is the template's");
            }
            int behaviourSet = 0;
            // fx=dsr: a cloned bullet whose DS1 bullet's FFX was converted (port-ds3-fx-from-dsr) shows the converted effect
            bool fxDsr = ops.TryGetValue("fx", out var fxv) && fxv == "dsr";
            var fxSet = new List<string>(); var fxMissing = new SortedSet<int>();

            // the template's bullet / attack / effect rows, renumbered and scaled
            var clones = new Dictionary<(string, int), int>();
            int next = 0;
            int Clone(string param, int oldId)
            {
                if (oldId <= 0) return oldId;
                var pIn = input[param]; var src = pIn[oldId];
                if (src == null) return oldId;
                if (clones.TryGetValue((param, oldId), out int done)) return done;
                if (next >= Ids.SpellStep) throw new InvalidOperationException("more than 1000 rows in one spell's chain");
                int nid = refBase + next++;
                clones[(param, oldId)] = nid;
                var dst = reg[param];
                var r = Ds3From1.AddRow(dst, src, nid, $"{name} ({param} from {oldId})");
                if (param == "Bullet")
                {
                    if (source.TryGetValue(oldId, out var b1))
                    {
                        foreach (var (f3, f1) in BulletBehaviour)
                            if (Has(r, f3) && Has(b1, f1)) Set(r, f3, Get(b1, f1));
                        behaviourSet++;
                        if (fxDsr)
                            foreach (var (f3, f1) in new[] { ("sfxIdBullet", "sfxId_Bullet"), ("sfxIdHit", "sfxId_Hit") })
                            {
                                int dsrFx = I(b1, f1);
                                if (dsrFx <= 0 || !Has(r, f3)) continue;
                                if (fxMap.TryGetValue(dsrFx, out int ds3Fx)) { Set(r, f3, ds3Fx); fxSet.Add($"{f3} {ds3Fx} (DSR {dsrFx})"); }
                                else fxMissing.Add(dsrFx);
                            }
                    }
                    Set(r, "atkBullet_Id", Clone("AtkParam_Pc", I(src, "atkBullet_Id")));
                    Set(r, "hitBulletId", Clone("Bullet", I(src, "hitBulletId")));
                    if (Has(r, "intervalCreateBulletId")) Set(r, "intervalCreateBulletId", Clone("Bullet", I(src, "intervalCreateBulletId")));
                    foreach (string f in new[] { "spEffectIdForShooter", "spEffectId0", "spEffectId1", "spEffectId2", "spEffectId3", "spEffectId4" })
                        if (I(src, f) > 0) Set(r, f, CloneEffect(I(src, f)));
                }
                else if (param == "AtkParam_Pc")
                {
                    foreach (string f in Atk3) Set(r, f, Math.Round(Get(src, f) * atkFactor));
                    if (ops.TryGetValue("dmg", out var e) && Element.TryGetValue(e, out var to))
                    {
                        double sum = Atk3.Sum(f => Get(r, f));
                        foreach (string f in Atk3) Set(r, f, f == to ? sum : 0);
                        foreach (string f in new[] { "AtkPhysCorrection", "AtkMagCorrection", "AtkFireCorrection", "AtkThunCorrection", "atkDarkCorrection" })
                            if (Get(src, f) > 0) { Set(r, to == "atkDark" ? "atkDarkCorrection" : to + "Correction", Get(src, f)); break; }
                    }
                }
                return nid;
            }
            int CloneEffect(int oldId)
            {
                int nid = Clone("SpEffectParam", oldId);
                if (nid != oldId && oldId == durEffect && reg["SpEffectParam"][nid] is { } e && durFactor != 1)
                {
                    Set(e, "effectEndurance", Math.Round(Get(e, "effectEndurance") * durFactor, 1));
                    notes.Add($"effect {nid} lasts {Get(e, "effectEndurance")}s");
                }
                return nid;
            }
            for (int s = 1; s <= 4; s++)
            {
                int cat = I(m, $"refCategory{s}"), rid = I(m, $"refId{s}");
                if (rid <= 0) continue;
                if (cat == 1) Set(m, $"refId{s}", Clone("Bullet", rid));
                else if (cat == 2) Set(m, $"refId{s}", CloneEffect(rid));
                else notes.Add($"ref{s} {rid} (an attack behaviour): the template's, unscaled");
            }
            // chain=spawner;radius=R (2026-11-10, Gravelord dances; b2p / b2q / b2r): DS1 fires a 0.06 s spawner (EmittePosType 1)
            // whose hit bullet is the blade, and several blade rows share the blade's sfxId_Bullet (6410-6413, 6510-6513). The
            // template has one bullet, so pairing by depth keeps the spawner and drops the blade. Here the cloned first bullet stays
            // the spawner (DS1's behaviour, no effect / attack / hit effect, numShoot = the blade rows, randomCreateRadius R) and a
            // child row refBase + 100 becomes the blade: a copy of it with DS1 blade's life / hitRadius / numShoot / EmittePosType /
            // shared hit list, the template's attack and hit effect, and fx=dsr's converted blade effect.
            if (ops.TryGetValue("chain", out var chainOp) && chainOp == "spawner")
            {
                var dc1 = s1.Chain(d1Atk);
                int spId = Enumerable.Range(1, 4).Where(s => I(m, $"refCategory{s}") == 1).Select(s => I(m, $"refId{s}")).FirstOrDefault();
                var spRow = spId > 0 ? reg["Bullet"][spId] : null;
                if (dc1.Count < 2 || spRow == null || next >= 100) notes.Add($"chain=spawner: NOT applied (DS1 chain {dc1.Count}, spawner {spId}, rows {next})");
                else
                {
                    var blade = dc1[1];
                    int bladeFx = I(blade, "sfxId_Bullet");
                    var dsrBullets = ds1["Bullet"];
                    // DS1 has 4 blade rows per dance (6410-6413, 6510-6513; only the first is the spawner's hit bullet). Op
                    // count=N pins the blades per cast: the rules keep b2r's tested 3 / 2 until 4 is seen in game.
                    int dsBlades = Enumerable.Range(blade.ID, 10).Count(bid => dsrBullets[bid] is { } br && I(br, "sfxId_Bullet") == bladeFx);
                    int blades = ops.TryGetValue("count", out var cv) ? int.Parse(cv) : dsBlades;
                    if (blades != dsBlades) notes.Add($"chain=spawner: count {blades} (DS1 has {dsBlades} blade rows)");
                    int childId = refBase + 100;
                    var child = Ds3From1.AddRow(reg["Bullet"], spRow, childId, $"{name} (blade, DS1 {blade.ID})");
                    foreach (var (f3, f1) in new[] { ("life", "life"), ("hitRadius", "hitRadius"), ("numShoot", "numShoot"),
                                                     ("EmittePosType", "EmittePosType"), ("IsUseShardHitList", "isUseSharedHitList") })
                        Set(child, f3, Get(blade, f1));
                    Set(child, "randomCreateRadius", 0);
                    Set(child, "hitBulletId", -1);
                    if (fxDsr && fxMap.TryGetValue(bladeFx, out int bladeDs3)) { Set(child, "sfxIdBullet", bladeDs3); fxSet.Add($"blade sfxIdBullet {bladeDs3} (DSR {bladeFx})"); }
                    else if (fxDsr) fxMissing.Add(bladeFx);
                    int radius = ops.TryGetValue("radius", out var rv) ? int.Parse(rv) : 0;
                    foreach (string f in new[] { "sfxIdBullet", "sfxIdHit", "atkBullet_Id" }) Set(spRow, f, -1);
                    Set(spRow, "numShoot", blades);
                    Set(spRow, "randomCreateRadius", radius);
                    Set(spRow, "hitBulletId", childId);
                    notes.Add($"chain=spawner: {spId} spawns {blades} × blade {childId} (DS1 {blade.ID}, life {Get(child, "life")}, hitRadius {Get(child, "hitRadius")}) in radius {radius}");
                }
            }
            // cast=MAGICID: the hand effects while casting (CastSfx1/2) of another DS3 spell, where the template's do not fit the DS1
            // spell's look or school (2026-11-03 cast-effect audit, as Ds3From2Spells)
            if (ops.TryGetValue("cast", out var castFrom) && input["Magic"][int.Parse(castFrom)] is { } cm)
            {
                foreach (string f in new[] { "CastSfx1", "CastSfx2", "CastSfx3" })
                    if (Has(m, f) && Has(cm, f)) Set(m, f, I(cm, f));
                notes.Add($"cast effects of {castFrom} {input.RowName("Magic", cm.ID)} ({I(m, "CastSfx1")}/{I(m, "CastSfx2")})");
            }
            // anim=MAGICID: the cast animation (refType) of another DS3 spell, where the template's never spawns a cast effect
            // (b2j / b2l 2026-11-04: Dark Fog on Poison Mist's mist animation, refType 9, showed none; every vanilla mist on it has
            // CastSfx -1)
            if (ops.TryGetValue("anim", out var animFrom) && input["Magic"][int.Parse(animFrom)] is { } am)
            {
                int was = I(m, "refType");
                Set(m, "refType", I(am, "refType"));
                notes.Add($"cast animation of {animFrom} {input.RowName("Magic", am.ID)} (refType {was}→{I(m, "refType")})");
            }
            // var=MAGICID: the catalyst effect variation (sfxVariationId) of another DS3 spell. cast= copies only CastSfx1-3, so
            // a spell cast in another school keeps its template's variation (2026-11-06: Dark Fog, a sorcery on Poison Mist's
            // body, kept the pyromancy flame's 17 and showed no clear hand effect in b2m; Pestilent Mist, whose CastSfx and
            // cast animation it already takes, has 6. INFERRED fix, needs a DS3 boot to judge).
            if (ops.TryGetValue("var", out var varFrom) && input["Magic"][int.Parse(varFrom)] is { } vm)
            {
                int was = I(m, "sfxVariationId");
                Set(m, "sfxVariationId", I(vm, "sfxVariationId"));
                notes.Add($"cast effect variation of {varFrom} {input.RowName("Magic", vm.ID)} (sfxVariationId {was}→{I(m, "sfxVariationId")})");
            }
            if (ops.TryGetValue("dmg", out var el)) notes.Add($"damage moved to {el}");
            notes.Add($"{clones.Count} rows cloned ({string.Join(", ", clones.GroupBy(x => x.Key.Item1).Select(gr => $"{gr.Count()} {gr.Key}"))})");
            notes.Add(behaviourSet > 0 ? $"behaviour: DS1's own on {behaviourSet} bullet(s) (flight, homing, hit size, spread, damping)"
                                       : "behaviour: the template's");
            if (fxDsr)
            {
                if (fxSet.Count > 0) notes.Add($"fx=dsr: DS1's own effect, converted: {string.Join(", ", fxSet)}");
                if (fxMissing.Count > 0) notes.Add($"fx=dsr: DSR effect(s) {string.Join(",", fxMissing)} not converted (run port-ds3-fx-from-dsr): the template's");
            }
            notes.Add(fxSet.Count > 0 ? "FALLBACK: the template's cast effects (CastSfx), other sounds and cast animation" : "FALLBACK: the template's effects, sounds and cast animation");

            text.Add($"10\t{id}\t{name}"); text.Add($"14\t{id}\t{name}");
            if (t1.Get(28, ds1Id) is { Length: > 0 } sd) { text.Add($"20\t{id}\t{WeaponParams.Esc(sd)}"); text.Add($"28\t{id}\t{WeaponParams.Esc(sd)}"); }
            if (t1.Get(29, ds1Id) is { Length: > 0 } ld) { text.Add($"24\t{id}\t{WeaponParams.Esc(ld)}"); text.Add($"29\t{id}\t{WeaponParams.Esc(ld)}"); }
            log.Add($"{ds1Id}\t{name}\t{id}\tok\t{string.Join("; ", notes)}; why: {t.Why}");
            ok++;
        }
        reg.Save("Magic", "EquipParamGoods", "Bullet", "AtkParam_Pc", "SpEffectParam");
        File.WriteAllLines(Path.Combine(Ds3From1.OutDir, "spells.tsv"), log);
        File.WriteAllLines(Path.Combine(Ds3From1.OutDir, "spell-calibration.tsv"), calibLog);
        File.WriteAllLines(Path.Combine(Ds3From1.OutDir, "text-spells.tsv"), text);
        Console.WriteLine($"DS1 spells → DS3: {ok} ported, {failed} failed{(removed > 0 ? $" ({removed} earlier rows replaced)" : "")} → {Ds3From1.RegOut}");
        return failed > 0 ? 2 : 0;
    }

    /// <summary>DS1 spell numbers: attack along the bullet chain, effect durations.</summary>
    sealed class Ds1Source(GameParams ds1)
    {
        double AtkOf(int id) => id > 0 && ds1["AtkParam_Pc"][id] is { } a ? Atk1.Sum(f => Get(a, f)) : 0;
        public double Atk(PARAM.Row magic)
        {
            if (I(magic, "refCategory") != 1) return 0;
            int id = I(magic, "refId");
            double best = 0;
            for (int depth = 0; depth < 6 && id > 0; depth++)
            {
                var b = ds1["Bullet"][id];
                if (b == null) break;
                best = Math.Max(best, AtkOf(I(b, "atkId_Bullet")));
                id = I(b, "HitBulletID");
            }
            return best;
        }
        /// <summary>The spell's bullets in firing order: the Magic row's bullet, then each hit bullet.</summary>
        public List<PARAM.Row> Chain(PARAM.Row magic)
        {
            var list = new List<PARAM.Row>();
            if (I(magic, "refCategory") != 1) return list;
            for (int id = I(magic, "refId"); id > 0 && list.Count < 6 && ds1["Bullet"][id] is { } b && !list.Contains(b); id = I(b, "HitBulletID")) list.Add(b);
            return list;
        }
        public double Duration(PARAM.Row magic)
        {
            var sp = ds1["SpEffectParam"]; int id = I(magic, "refId");
            if (I(magic, "refCategory") == 2) return sp[id] is { } e ? Get(e, "effectEndurance") : 0;
            var b = ds1["Bullet"][id];
            foreach (string f in new[] { "spEffectIDForShooter", "spEffectId0" })
                if (b != null && I(b, f) > 0 && sp[I(b, f)] is { } e2 && Get(e2, "effectEndurance") > 0) return Get(e2, "effectEndurance");
            return 0;
        }
    }

    /// <summary>DS3 spell numbers, as GearPort's Ds2Spells measures them (largest AtkParam_Pc total along the bullet
    /// chain, per hit: the scale applies to per-hit rows; effect duration of the Magic row's SpEffect or its bullet's).</summary>
    sealed class Ds3Source(GameParams ds3)
    {
        double AtkOf(int id) => id > 0 && ds3["AtkParam_Pc"][id] is { } a ? Atk3.Sum(f => Get(a, f)) : 0;
        public double Atk(PARAM.Row magic)
        {
            double best = 0;
            for (int s = 1; s <= 2; s++)
            {
                int cat = I(magic, $"refCategory{s}"), id = I(magic, $"refId{s}");
                if (id <= 0 || cat != 1) continue;
                double b0 = 0;
                for (int depth = 0; depth < 6 && id > 0; depth++)
                {
                    var b = ds3["Bullet"][id];
                    if (b == null) break;
                    b0 = Math.Max(b0, AtkOf(I(b, "atkBullet_Id")));
                    id = I(b, "hitBulletId");
                }
                best = Math.Max(best, b0);
            }
            return best;
        }
        /// <summary>The spell's first bullet chain in firing order (refId1 if it is a bullet, then each hit bullet).</summary>
        public List<PARAM.Row> Chain(PARAM.Row magic)
        {
            var list = new List<PARAM.Row>();
            for (int s = 1; s <= 4 && list.Count == 0; s++)
            {
                if (I(magic, $"refCategory{s}") != 1) continue;
                for (int id = I(magic, $"refId{s}"); id > 0 && list.Count < 6 && ds3["Bullet"][id] is { } b && !list.Contains(b); id = I(b, "hitBulletId")) list.Add(b);
            }
            return list;
        }
        public double Duration(PARAM.Row magic) => DurationEffect(magic) is int id and > 0 ? Get(ds3["SpEffectParam"][id]!, "effectEndurance") : 0;

        /// <summary>The SpEffect whose duration is the spell's: the Magic row's own, or its bullet's shooter / first hit effect.</summary>
        public int DurationEffect(PARAM.Row magic)
        {
            var sp = ds3["SpEffectParam"]; int id = I(magic, "refId1");
            if (I(magic, "refCategory1") == 2) return sp[id] is { } e && Get(e, "effectEndurance") > 0 ? id : 0;
            var b = ds3["Bullet"][id];
            foreach (string f in new[] { "spEffectIdForShooter", "spEffectId0" })
                if (b != null && I(b, f) > 0 && sp[I(b, f)] is { } e2 && Get(e2, "effectEndurance") > 0) return I(b, f);
            return 0;
        }
    }
}
