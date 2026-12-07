using SoulsFormats;
using static GearPort.Cells;

namespace GearPort.Ds1ToDs3;

/// <summary>
/// port-ds3-from-ds2-spells: the DS2 SotFS spells DS3 lacks (Rules/ds2-ds3-spell-templates.tsv, 48: Bonfire Collection
/// ports DS2 gear but no spells) as DS3 spells, on out/ds3/Data0.bdt after port-ds3-from-ds1-spells.
/// <list type="bullet">
/// <item>Rows: each spell clones its DS3 template's Magic and EquipParamGoods rows (first free million block from 5M,
/// + k·1000) and the Bullet / AtkParam_Pc / SpEffectParam rows its refs reach (first free block from 15M, + k·1000 + j),
/// as the DS1 port does; every row is named "GearPort DS2 …" and replaced on a rerun.
/// The template's cast animation, FXR effects and sounds are what the spell looks like (FALLBACK, every spell).</item>
/// <item>School: DS2 spellCategory 0/1/2 as in DS3, staff hexes (3) → sorcery, chime hexes (4) → miracle, like DS3's own
/// dark sorceries and dark miracles; ops school=N overrides.</item>
/// <item>Flight and hit size from DS2 (<see cref="Flight"/>): DS2 chain = SpellParam baseSpellBulletId / baseSpellDamageId,
/// then childeBulletId / childeDamageId; paired by place with the template's chain where both move.</item>
/// <item>Numbers: slots and casts from the shared spell standard (DS3 FP = the school constant ÷ casts, as
/// SpellStandard estimates); requirements = DS2's × the median DS3/DS2 ratio over the spells both games have, per stat;
/// damage = template × DS2(spell) / DS2(anchor) where the anchor is the DS2 spell with the template's DS3 name, else
/// DS2(spell) × the median DS3/DS2 attack ratio ÷ the template's attack.</item>
/// </list>
/// Writes out/ds3/ds2-spells.tsv (log, read by ds3-spells for the casts table) and out/ds3/text-ds2-spells.tsv, then
/// rewrites the item text (Shop.Text).
/// </summary>
public static class SpellsFromDs2
{
    public const int Step = 1000;
    const string Tag = "GearPort DS2 ";
    /// <summary>First free million block (Magic/Goods from 5M, refs from 15M) with no row of the input regulation or of
    /// anything but this step in the working one; rows of this step are named <see cref="Tag"/>….</summary>
    static int FreeBlock(GameParams input, GameParams reg, string[] ps, int from)
    {
        for (int b = from; b < from + 5_000_000; b += 1_000_000)
            if (ps.All(p => !input[p].Rows.Any(r => r.ID >= b && r.ID < b + 1_000_000) && !reg[p].Rows.Any(r => r.ID >= b && r.ID < b + 1_000_000 && r.Name?.StartsWith(Tag) != true)))
                return b;
        throw new InvalidOperationException($"no free million block from {from}");
    }
    static readonly string[] Atk3 = ["AtkPhys", "AtkMag", "AtkFire", "AtkThun", "atkDark"];
    static readonly Dictionary<string, string> Element = new(StringComparer.OrdinalIgnoreCase)
    { ["phys"] = "AtkPhys", ["magic"] = "AtkMag", ["fire"] = "AtkFire", ["lightning"] = "AtkThun", ["dark"] = "atkDark" };
    static readonly int[] CastsTimesFp = [150, 120, 82];
    public static string LogTsv => Path.Combine(Ds3From1.OutDir, "ds2-spells.tsv");

    sealed record Template(int Ds2, string Name, int Ds3, string Ops, string Why);

    public static int Run()
    {
        var ds2 = GameParams.LoadDs2(Program.Paths["ds2-reg"], Program.Paths["smithbox"]);
        var input = Ds3From1.LoadDs3();
        var t3 = ItemText.FromBinders(Program.Paths["ds3-msg"]);
        var reg = Ds3Regulation.Open();
        PARAM magic = reg["Magic"], goods = reg["EquipParamGoods"];
        string[] spellParams = ["Magic", "EquipParamGoods"], refParams = ["Bullet", "AtkParam_Pc", "SpEffectParam"];
        int SpellBase = FreeBlock(input, reg.Params, spellParams, 5_000_000), RefBase = FreeBlock(input, reg.Params, refParams, 15_000_000);
        int removed = spellParams.Concat(refParams).Sum(p => reg[p].Rows.RemoveAll(r => r.Name?.StartsWith(Tag) == true));
        Console.WriteLine($"DS2 spells → DS3: Magic/Goods at {SpellBase}, Bullet/AtkParam_Pc/SpEffectParam at {RefBase}");

        var templates = File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Rules", "ds2-ds3-spell-templates.tsv"))
            .Where(l => l.Length > 0 && char.IsDigit(l[0])).Select(l => l.Split('\t'))
            .Select(c => new Template(int.Parse(c[0]), c[1], int.Parse(c[2]), c[3], c[4])).ToList();
        var standard = SpellStandard.Load();

        // DS2 spells by name, DS3 spells by name, and the pairs both games have
        var ds2ByName = ds2["SpellParam"].Rows.Select(r => (r.ID, Name: ds2.RowName("ItemParam", r.ID))).Where(t => t.Name != "")
            .GroupBy(t => t.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().ID, StringComparer.OrdinalIgnoreCase);
        var pairs = input["Magic"].Rows.Select(m => (D3: m, Name: t3.Get(10, m.ID))).Where(x => x.Name != "" && ds2ByName.ContainsKey(x.Name))
            .Select(x => (x.D3, D2: ds2["SpellParam"][ds2ByName[x.Name]]!)).Where(x => x.D2 != null).ToList();
        double reqInt = Ds3From1.Median(pairs.Where(p => Get(p.D2, "intelligence") > 0).Select(p => Get(p.D3, "requirementIntellect") / Get(p.D2, "intelligence")));
        double reqFth = Ds3From1.Median(pairs.Where(p => Get(p.D2, "faith") > 0).Select(p => Get(p.D3, "requirementFaith") / Get(p.D2, "faith")));
        double atkRatio = Ds3From1.Median(pairs.Select(p => Strength(ds2, p.D2) > 0 ? Atk3Of(input, p.D3) / Strength(ds2, p.D2) : 0));
        var schoolGoodsType = new Dictionary<int, int>();
        foreach (var m in input["Magic"].Rows)
            if (input["EquipParamGoods"][m.ID] is { } g && !schoolGoodsType.ContainsKey(I(m, "ezStateBehaviorType"))) schoolGoodsType[I(m, "ezStateBehaviorType")] = I(g, "goodsType");

        var log = new List<string> { "ds2Id\tname\tds3Id\tresult\tnotes" };
        var text = new List<string> { "fmg\tid\ttext" };
        int ok = 0, failed = 0, k = 0;
        foreach (var t in templates)
        {
            int id = SpellBase + k * Step, refBase = RefBase + k * Step;
            k++;
            var s2 = ds2["SpellParam"][t.Ds2];
            if (s2 == null || input["Magic"][t.Ds3] is not { } tm || input["EquipParamGoods"][t.Ds3] is not { } tg)
            { log.Add($"{t.Ds2}\t{t.Name}\t{id}\tFAILED\tno DS2 spell {t.Ds2} or no DS3 template {t.Ds3}"); failed++; continue; }
            var notes = new List<string> { $"template {t.Ds3} {t3.Get(10, t.Ds3)}" };
            var ops = t.Ops.Split(';', StringSplitOptions.RemoveEmptyEntries).Where(o => o != "-").Select(o => o.Split('=')).ToDictionary(o => o[0], o => o.Length > 1 ? o[1] : "");
            int cat = I(s2, "spellCategory");
            int school = ops.TryGetValue("school", out var sc) ? int.Parse(sc) : cat switch { 3 => 0, 4 => 1, _ => cat };
            var anchor = ds2ByName.TryGetValue(t3.Get(10, t.Ds3), out int aId) ? ds2["SpellParam"][aId] : null;
            notes.Add(anchor != null ? $"anchor DS2 {anchor.ID}" : "no anchor: median DS3/DS2 ratios");

            var st = standard.FirstOrDefault(e => e.Ds2 == t.Ds2);
            int casts = st?.Casts ?? Math.Max(1, I(s2, "usageCountLv1")), slots = st?.Slots ?? Math.Max(1, I(s2, "equipSlotNum"));
            double fp = Math.Clamp(Math.Round(CastsTimesFp[Math.Clamp(school, 0, 2)] / (double)casts), 1, 200);

            var m = Ds3From1.AddRow(magic, tm, id, Tag + t.Name);
            var g = Ds3From1.AddRow(goods, tg, id, Tag + t.Name);
            Set(m, "refIdFpCost1", fp);
            Set(m, "slotLength", slots);
            Set(m, "ezStateBehaviorType", school);
            if (school != I(tm, "ezStateBehaviorType") && schoolGoodsType.TryGetValue(school, out int gt)) { Set(g, "goodsType", gt); notes.Add($"cast as school {school}"); }
            Set(m, "requirementIntellect", Math.Round(Get(s2, "intelligence") * reqInt));
            Set(m, "requirementFaith", Math.Round(Get(s2, "faith") * reqFth));
            notes.Add($"FP {fp} (casts {casts}), slots {slots}, int {I(m, "requirementIntellect")} faith {I(m, "requirementFaith")}");

            double s2Str = Strength(ds2, s2), aStr = anchor != null ? Strength(ds2, anchor) : 0, tAtk = Atk3Of(input, tm);
            double atkFactor = s2Str > 0 && aStr > 0 ? s2Str / aStr : s2Str > 0 && tAtk > 0 ? s2Str * atkRatio / tAtk : 1;
            if (atkFactor != 1) notes.Add($"attack ×{atkFactor:0.###} (DS2 {s2Str:0.###}{(aStr > 0 ? $" / anchor {aStr:0.###}" : $" × ratio {atkRatio:0.###} vs template {tAtk}")})");

            // flight pairing: template's bullet → the DS2 bullet/damage at its place
            var c3 = DsrSpells.Ds3Chain(input, tm);
            var c2 = Ds2Chain(ds2, s2);
            var flight = new Dictionary<int, (PARAM.Row B, PARAM.Row? D)>();
            for (int i = 0; i < Math.Min(c3.Count, c2.Count); i++)
                if ((Get(c3[i], "initVellocity") > 0 || Get(c3[i], "maxVellocity") > 1) && Get(c2[i].B, "initialVelocity") > 0) flight[c3[i].ID] = c2[i];

            // fx=ds2: the DS2 spell's visible effect (the first bulletSfxId in its bullet tree) converted by port-ds3-fx-from-ds2
            // replaces, on every cloned bullet, the template effect it was built on (whichever sfx field holds it)
            (int Ds3, int Template)? fx2 = null;
            var fxSet = new List<string>();
            // production since 2026-11-04 (b2l: variant E, the emitter-slot conversion, draws Fire Snake's ground flame);
            // --fx-test 0 leaves the template's effect
            if (ops.TryGetValue("fx", out var fxv) && fxv == "ds2" && Program.Paths.GetValueOrDefault("fx-test") != "0")
            {
                int ds2Fx = Ds2VisibleSfx(ds2, s2);
                if (ds2Fx > 0 && Fx.Ds2ToDs3Fx.Map().TryGetValue(ds2Fx, out var conv)) fx2 = conv;
                else notes.Add($"fx=ds2: DS2 effect {ds2Fx} not converted (run port-ds3-fx-from-ds2): the template's");
            }

            var clones = new Dictionary<(string, int), int>();
            int next = 0;
            int Clone(string param, int oldId)
            {
                if (oldId <= 0 || input[param][oldId] is not { } src) return oldId;
                if (clones.TryGetValue((param, oldId), out int done)) return done;
                if (next >= Step) throw new InvalidOperationException($"{t.Name}: more than {Step} rows in its chain");
                int nid = refBase + next++;
                clones[(param, oldId)] = nid;
                var r = Ds3From1.AddRow(reg[param], src, nid, $"{Tag}{t.Name} ({param} from {oldId})");
                if (param == "Bullet")
                {
                    if (flight.TryGetValue(oldId, out var f2)) Flight(r, f2.B, f2.D);
                    if (fx2 is { } c)
                        foreach (string f in new[] { "sfxIdBullet", "sfxIdHit", "sfxIdFlick" })
                            if (Has(r, f) && I(r, f) == c.Template) { Set(r, f, c.Ds3); fxSet.Add($"{nid} {f}"); }
                    Set(r, "atkBullet_Id", Clone("AtkParam_Pc", I(src, "atkBullet_Id")));
                    Set(r, "hitBulletId", Clone("Bullet", I(src, "hitBulletId")));
                    if (Has(r, "intervalCreateBulletId")) Set(r, "intervalCreateBulletId", Clone("Bullet", I(src, "intervalCreateBulletId")));
                    foreach (string f in new[] { "spEffectIdForShooter", "spEffectId0", "spEffectId1", "spEffectId2", "spEffectId3", "spEffectId4" })
                        if (I(src, f) > 0) Set(r, f, Clone("SpEffectParam", I(src, f)));
                }
                else if (param == "AtkParam_Pc")
                {
                    foreach (string f in Atk3) Set(r, f, Math.Round(Get(src, f) * atkFactor));
                    if (ops.TryGetValue("dmg", out var e) && Element.TryGetValue(e, out var to))
                    {
                        double sum = Atk3.Sum(f => Get(r, f));
                        foreach (string f in Atk3) Set(r, f, f == to ? sum : 0);
                    }
                }
                return nid;
            }
            for (int s = 1; s <= 4; s++)
            {
                int rc = I(m, $"refCategory{s}"), rid = I(m, $"refId{s}");
                if (rid <= 0) continue;
                if (rc == 1) Set(m, $"refId{s}", Clone("Bullet", rid));
                else if (rc == 2) Set(m, $"refId{s}", Clone("SpEffectParam", rid));
            }
            // cast=MAGICID: the hand effects while casting (CastSfx1/2) of another DS3 spell, where the template's do not fit the source
            // look (batch2 b2f 2026-11-03: Fire Snake kept Black Serpent's black hand flame 524070/524071)
            if (ops.TryGetValue("cast", out var castFrom) && input["Magic"][int.Parse(castFrom)] is { } cm)
            {
                foreach (string f in new[] { "CastSfx1", "CastSfx2", "CastSfx3" })
                    if (Has(m, f) && Has(cm, f)) Set(m, f, I(cm, f));
                notes.Add($"cast effects of {castFrom} {t3.Get(10, cm.ID)} ({I(m, "CastSfx1")}/{I(m, "CastSfx2")})");
            }
            if (ops.TryGetValue("dmg", out var el)) notes.Add($"damage moved to {el}");
            notes.Add(flight.Count > 0 ? $"flight: DS2's own on {flight.Count} bullet(s)" : "flight: the template's");
            notes.Add($"{clones.Count} rows cloned");
            if (fx2 is { } fc) notes.Add($"fx=ds2: DS2's own effect, converted: {fc.Ds3} in place of the template's {fc.Template} on {string.Join(", ", fxSet)}");
            notes.Add(fxSet.Count > 0 ? "FALLBACK: the template's cast effects (CastSfx), sounds and cast animation" : "FALLBACK: the template's effects, sounds and cast animation");
            text.Add($"10\t{id}\t{t.Name}"); text.Add($"14\t{id}\t{t.Name}");
            text.Add($"20\t{id}\t{WeaponParams.Esc(t.Name + " (Dark Souls II)")}");
            log.Add($"{t.Ds2}\t{t.Name}\t{id}\tok\t{string.Join("; ", notes)}; why: {t.Why}");
            ok++;
        }
        reg.Save("Magic", "EquipParamGoods", "Bullet", "AtkParam_Pc", "SpEffectParam");
        File.WriteAllLines(LogTsv, log);
        File.WriteAllLines(Path.Combine(Ds3From1.OutDir, "text-ds2-spells.tsv"), text);
        Console.WriteLine($"DS2 spells → DS3: {ok} ported, {failed} failed{(removed > 0 ? $" ({removed} earlier rows replaced)" : "")} → {Ds3From1.RegOut}");
        Shop.Text();
        return failed > 0 ? 2 : 0;
    }

    /// <summary>DS2 flight and hit size on a cloned DS3 bullet (the DS3 → DS2 map of Ds2Spells.Behaviour, read back):
    /// bulletLife → life, initialVelocity → initVellocity, maxSpeed → maxVellocity, acceleration → accelInRange,
    /// gravityValue → gravityInRange, homingAngle radians → degrees; damage radius → hitRadius, expandSize/Time →
    /// hitRadiusMax/spreadTime.</summary>
    static void Flight(PARAM.Row b3, PARAM.Row b2, PARAM.Row? d2)
    {
        if (Get(b2, "bulletLife") > 0) Set(b3, "life", Get(b2, "bulletLife"));
        Set(b3, "initVellocity", Get(b2, "initialVelocity"));
        Set(b3, "maxVellocity", Math.Max(Get(b2, "maxSpeed"), Get(b2, "initialVelocity")));
        Set(b3, "accelInRange", Get(b2, "acceleration"));
        Set(b3, "gravityInRange", Get(b2, "gravityValue"));
        Set(b3, "homingAngle", Math.Round(Get(b2, "homingAngle") * 180 / Math.PI));
        if (d2 != null && Get(d2, "radius") > 0)
        {
            Set(b3, "hitRadius", Get(d2, "radius"));
            if (Has(d2, "expandSize") && Get(d2, "expandSize") > Get(d2, "radius")) { Set(b3, "hitRadiusMax", Get(d2, "expandSize")); Set(b3, "spreadTime", Get(d2, "expandTime")); }
        }
    }

    /// <summary>The first bulletSfxId in a DS2 spell's bullet tree (childeBulletId / 02 / 03, breadth first): Fire Snake's flame
    /// is on 33300010, which every step spawns as childeBulletId03.</summary>
    static int Ds2VisibleSfx(GameParams ds2, PARAM.Row spell)
    {
        var queue = new Queue<int>([I(spell, "baseSpellBulletId")]);
        var seen = new HashSet<int>();
        while (queue.Count > 0 && seen.Count < 64)
        {
            int bid = queue.Dequeue();
            if (bid <= 0 || !seen.Add(bid) || ds2["BulletParam"][bid] is not { } b) continue;
            if (I(b, "bulletSfxId") > 0) return I(b, "bulletSfxId");
            foreach (string f in new[] { "childeBulletId", "childeBulletId02", "childeBulletId03" }) queue.Enqueue(I(b, f));
        }
        return 0;
    }

    static List<(PARAM.Row B, PARAM.Row? D)> Ds2Chain(GameParams ds2, PARAM.Row spell)
    {
        var list = new List<(PARAM.Row, PARAM.Row?)>();
        int bid = I(spell, "baseSpellBulletId"), did = I(spell, "baseSpellDamageId");
        while (bid > 0 && list.Count < 6 && ds2["BulletParam"][bid] is { } b && list.All(x => x.Item1 != b))
        {
            list.Add((b, did > 0 ? ds2["PlayerDamageParam"][did] : null));
            bid = I(b, "childeBulletId"); did = I(b, "childeDamageId");
        }
        return list;
    }

    /// <summary>A DS2 spell's strength: its block's largest PlayerDamageParam.damageRate, or largest flat damage01.</summary>
    static double Strength(GameParams ds2, PARAM.Row spell)
    {
        var rows = ds2["PlayerDamageParam"].Rows.Where(x => x.ID >= spell.ID && x.ID < spell.ID + 10000).ToList();
        double rate = rows.Select(r => Get(r, "damageRate")).DefaultIfEmpty(0).Max();
        return rate > 0 ? rate : rows.Select(r => Get(r, "damage01")).DefaultIfEmpty(0).Max();
    }

    static double Atk3Of(GameParams ds3, PARAM.Row magic) =>
        DsrSpells.Ds3Chain(ds3, magic).Select(b => ds3["AtkParam_Pc"][I(b, "atkBullet_Id")] is { } a ? Atk3.Sum(f => Get(a, f)) : 0).DefaultIfEmpty(0).Max();
}
