using SoulsFormats;
using static GearPort.Cells;

namespace GearPort;

/// <summary>
/// port-ds2-spells: DS3 player spells → DS2, Echoes of Lordran's SpellPorter rules (SP1-SP8) with DS3 as the source:
/// <list type="bullet">
/// <item>Which: DS3 Magic rows with a goods name (100). A spell DS2 has under the same English name (or Seek Guidance =
/// Guidance) is DS2's own ("shared", 49); the rest (51) are ported.</item>
/// <item>Behaviour: a DS2 spell is ItemParam → SpellParam → BulletParam / PlayerDamageParam (+ child bullets) →
/// SpEffectSpell.emevd events, all inside the spell's 10,000-id block. DS3 bullets, SpEffects and FXR effects can't be
/// loaded by DS2, so each spell clones the closest DS2 spell's block (Rules/ds3-ds2-spell-templates.tsv: template, DS3
/// anchor, body, ops, why) with every id renumbered. A template of another school takes its SpellParam body (cast
/// animations, category) from a same-school DS2 spell.</item>
/// <item>Ids: school block + 330,000 + k × 5,000 (k = order within the school; vanilla ends at +320,000 (Outcry) and
/// Echoes' DS1 spells start at +500,000).</item>
/// <item>Numbers: with an anchor (the DS3 copy of the template's spell) every number is the template's × DS3(spell) /
/// DS3(anchor): requirements, casts (DS3 FP: fewer FP = more casts), damage (largest AtkParam_Pc total along the DS3
/// bullet chain), effect durations. Without one, the median DS2/DS3 ratio over the shared spells of the school.</item>
/// <item>Flight and hit size: the DS3 spell's own on the cloned bullets where both games fire a moving projectile
/// (<see cref="Behaviour"/>); the template's cast animation, effects and sounds stay.</item>
/// <item>Ops: element=N (weapon buffs), dmgtype=N (damage element of the cloned damage rows: 0 phys, 1 magic, 2 lightning,
/// 3 fire, 4 dark), cast=DS2ID (the hand effects sfx0/sfx1 of that DS2 spell, where the body's do not fit the DS3 spell's look).</item>
/// </list>
/// Reads out/ds2/regulation.bnd (from port-ds2-params) or the DS2 regulation, writes it back with the rows and events,
/// plus out/ds2/spells.tsv and out/ds2/spell-names.tsv.
/// </summary>
public static class Ds2Spells
{
    const string Script = "SpEffectSpell";
    static readonly Dictionary<int, int> SchoolCategory = new() { [0] = 0, [1] = 1, [2] = 2 };   // DS3 ezStateBehaviorType → DS2 spellCategory
    static readonly Dictionary<int, int> SchoolBase = new() { [0] = 31_000_000, [1] = 32_000_000, [2] = 33_000_000 };
    static readonly Dictionary<string, string> Renamed = new(StringComparer.OrdinalIgnoreCase) { ["Seek Guidance"] = "Guidance" };
    sealed record Template(int Ds3, int Ds2, int Anchor, int Body, string Ops, string Why);

    public static int Run()
    {
        var ds3 = GameParams.LoadDs3(Program.Paths["ds3-reg"], Program.Paths["smithbox"]);
        var text = ItemText.FromBinders(Program.Paths["ds3-msg"]);
        string outDir = Path.Combine(Program.Paths["out"], "ds2"); Directory.CreateDirectory(outDir);
        string regIn = File.Exists(Path.Combine(outDir, "regulation.bnd")) ? Path.Combine(outDir, "regulation.bnd") : Program.Paths["ds2-reg"];
        var reg = BND4.Read(regIn);
        var ds2 = GameParams.LoadDs2(regIn, Program.Paths["smithbox"]);
        var vanilla = GameParams.LoadDs2(Program.Paths["ds2-reg"], Program.Paths["smithbox"]);
        var scriptFile = reg.Files.First(f => Path.GetFileNameWithoutExtension(f.Name.Replace('\\', '/')).Equals(Script, StringComparison.OrdinalIgnoreCase));
        var script = EMEVD.Read(scriptFile.Bytes);
        var vanillaScript = EMEVD.Read(BND4.Read(Program.Paths["ds2-reg"]).Files.First(f => Path.GetFileNameWithoutExtension(f.Name.Replace('\\', '/')).Equals(Script, StringComparison.OrdinalIgnoreCase)).Bytes);

        var templates = File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Rules", "ds3-ds2-spell-templates.tsv")).Skip(1)
            .Where(l => l.Length > 0 && char.IsDigit(l[0])).Select(l => l.Split('\t'))
            .Select(c => new Template(int.Parse(c[0]), int.Parse(c[2]), c[3] == "-" ? 0 : int.Parse(c[3]), c[4] == "-" ? 0 : int.Parse(c[4]), c[5], c[6]))
            .ToDictionary(t => t.Ds3);

        // DS2 spells by name; DS3 spells; shared pairs (DS3 Magic id → DS2 spell id)
        var ds2ByName = vanilla["SpellParam"].Rows.Select(r => (r.ID, Name: vanilla.RowName("ItemParam", r.ID))).Where(t => t.Name != "")
            .GroupBy(t => t.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().ID, StringComparer.OrdinalIgnoreCase);
        var spells = ds3["Magic"].Rows.Select(r => (Row: r, Name: text.GetDs3(10, r.ID))).Where(t => t.Name != "").ToList();
        var shared = new Dictionary<int, int>();
        foreach (var (r, name) in spells)
            if (ds2ByName.TryGetValue(Renamed.GetValueOrDefault(name, name), out int d2)) shared[r.ID] = d2;

        var src3 = new Ds3Source(ds3);
        var calib = new Calibration(ds3, vanilla, vanillaScript, shared, src3);
        var log = new List<string> { "ds3Id\tname\tresult\tds2Item\ttemplate\tnotes" };
        var names = new List<string> { "ds2Item\tname\tdescription" };
        int ported = 0, failed = 0;
        var nextK = new Dictionary<int, int>();
        foreach (var (src, name) in spells.OrderBy(s => text.IsDs3Dlc(10, s.Row.ID)).ThenBy(s => s.Row.ID))
        {
            if (shared.TryGetValue(src.ID, out int same)) { log.Add($"{src.ID}\t{name}\tshared\t{same}\t\tDS2's own {vanilla.RowName("ItemParam", same)}"); continue; }
            if (!templates.TryGetValue(src.ID, out var t)) { log.Add($"{src.ID}\t{name}\tFAILED\t\t\tno row in Rules/ds3-ds2-spell-templates.tsv"); failed++; continue; }
            int school = I(src, "ezStateBehaviorType");
            int k = nextK.GetValueOrDefault(school); nextK[school] = k + 1;
            int newId = SchoolBase[school] + 330_000 + k * 5000;
            try
            {
                string notes = Port(src, name, t, newId, SchoolCategory[school], ds2, vanilla, vanillaScript, script, src3, calib);
                names.Add($"{newId}\t{name}\t{text.GetDs3(24, src.ID).Replace('\n', ' ').Replace('\r', ' ')}");
                log.Add($"{src.ID}\t{name}\tok\t{newId}\t{t.Ds2} {vanilla.RowName("ItemParam", t.Ds2)}\t{notes}");
                ported++;
            }
            catch (Exception e) { log.Add($"{src.ID}\t{name}\tFAILED\t{newId}\t{t.Ds2}\t{e.Message} @ {e.StackTrace?.Split('\n').FirstOrDefault(l => l.Contains("GearPort"))?.Trim()}"); failed++; }
        }
        script.Events.Sort((a, b) => a.ID.CompareTo(b.ID));
        scriptFile.Bytes = script.Write();
        foreach (var f in reg.Files)
        {
            string n = Path.GetFileNameWithoutExtension(f.Name.Replace('\\', '/'));
            if (n is "ItemParam" or "SpellParam" or "BulletParam" or "PlayerDamageParam" or "SpellSoulConsumeParam") f.Bytes = ds2[n].Write();
        }
        reg.Write(Path.Combine(outDir, "regulation.bnd"));
        File.WriteAllLines(Path.Combine(outDir, "spells.tsv"), log);
        File.WriteAllLines(Path.Combine(outDir, "spell-names.tsv"), names);
        Console.WriteLine($"DS3 spells → DS2: {shared.Count} shared, {ported} ported, {failed} failed → {outDir}");
        return failed == 0 ? 0 : 2;
    }

    static string Port(PARAM.Row src, string name, Template t, int newId, int category, GameParams ds2, GameParams vanilla, EMEVD vanillaScript, EMEVD script, Ds3Source s3, Calibration calib)
    {
        int T = t.Ds2;
        var tSpell = vanilla["SpellParam"][T] ?? throw new KeyNotFoundException($"DS2 SpellParam {T}");
        var body = vanilla["SpellParam"][t.Body > 0 ? t.Body : T]!;
        if (I(body, "spellCategory") != category) throw new InvalidDataException($"body {body.ID} is category {I(body, "spellCategory")}, school needs {category} (give a body)");
        foreach (string p in new[] { "ItemParam", "SpellParam", "BulletParam", "PlayerDamageParam" })
            if (vanilla[p].Rows.Any(r => r.ID >= newId && r.ID < newId + 5000)) throw new InvalidOperationException($"{p} block {newId} is used in DS2");
        if (Enumerable.Range(T + 5000, 5000).Any(i => vanilla["BulletParam"][i] != null || vanilla["PlayerDamageParam"][i] != null))
            throw new InvalidDataException($"template {T} uses offsets ≥ 5000");
        var notes = new List<string>();
        if (t.Body > 0) notes.Add($"body {t.Body} {vanilla.RowName("ItemParam", t.Body)}");
        var anchor = t.Anchor > 0 ? s3.Magic(t.Anchor) : null;
        notes.Add(anchor != null ? $"anchor DS3 {t.Anchor}" : "no anchor: school calibration");
        int Remap(long v) => v >= T && v < T + 10000 ? (int)(newId + (v - T)) : (int)v;
        bool InBlock(int id) => id >= T && id < T + 10000;

        // clone the template's block: bullets, damages, soul consume, events
        var clonedDamage = new List<PARAM.Row>();
        foreach (string p in new[] { "BulletParam", "PlayerDamageParam", "SpellSoulConsumeParam" })
            foreach (var r in vanilla[p].Rows.Where(r => InBlock(r.ID)).ToList())
            {
                var row = AddRow(ds2[p], r, Remap(r.ID), name);
                foreach (var c in row.Cells)
                    switch (c.Value)
                    {
                        case int i when InBlock(i): c.Value = Remap(i); break;
                        case uint u when u < int.MaxValue && InBlock((int)u): c.Value = (uint)Remap(u); break;
                    }
                if (p == "PlayerDamageParam") clonedDamage.Add(row);
            }
        var events = new List<EMEVD.Event>();
        foreach (var ve in vanillaScript.Events.Where(e => InBlock((int)e.ID)))
        {
            var ev = new EMEVD.Event(Remap(ve.ID), ve.RestBehavior);
            foreach (var x in ve.Instructions)
            {
                var a = x.ArgData.ToArray();
                for (int o = 0; o + 4 <= a.Length; o += 4)
                {
                    uint v = BitConverter.ToUInt32(a, o);
                    if (v >= T && v < T + 10000) BitConverter.GetBytes((uint)Remap(v)).CopyTo(a, o);
                }
                ev.Instructions.Add(new EMEVD.Instruction(x.Bank, x.ID, a));
            }
            script.Events.RemoveAll(e => e.ID == ev.ID);
            script.Events.Add(ev);
            events.Add(ev);
        }
        notes.Add($"cloned {events.Count} events, {clonedDamage.Count} damage rows");

        // SpellParam: the body's casting, the template's behaviour
        var spell = AddRow(ds2["SpellParam"], body, newId, name);
        foreach (string f in new[] { "baseSpellBulletId", "baseSpellDamageId", "baseLeftHandSpellBulletId", "baseLeftHandSpellDamageId", "soulConsumeParamId",
                     "lockonAvailableDistanceScale", "canWaitShoot", "canPredictShot" })
            if (Has(spell, f)) Set(spell, f, f.EndsWith("Id") ? Remap(I(tSpell, f)) : Get(tSpell, f));
        Set(spell, "equipSlotNum", Math.Max(1, I(src, "slotLength")));
        foreach (var (d2, d3) in new[] { ("intelligence", "requirementIntellect"), ("faith", "requirementFaith") })
        {
            double v = Get(src, d3) <= 0 ? 0
                : anchor != null && Get(anchor, d3) > 0 ? Get(tSpell, d2) * Get(src, d3) / Get(anchor, d3)
                : Get(src, d3) * calib.Requirement(category, d2, d3);
            Set(spell, d2, Math.Round(v));
        }
        // casts: DS3 spends FP, DS2 counts casts. Fewer FP = more casts, but DS3's 3-4 FP darts and charged spells would give
        // 70+ casts, so the FP ratio counts as its square root and the result stays within 0.5-1.5 × the template's
        double fp = Math.Max(1, Get(src, "refIdFpCost1")), tCasts = Math.Max(1, Get(tSpell, "usageCountLv1"));
        double raw = anchor != null && Get(anchor, "refIdFpCost1") > 0 ? tCasts * Get(anchor, "refIdFpCost1") / fp : calib.CastsTimesFp(category) / fp;
        double casts1 = tCasts * Math.Clamp(Math.Sqrt(raw / tCasts), 0.5, 1.5);
        for (int lv = 1; lv <= 10; lv++)
            Set(spell, $"usageCountLv{lv}", Math.Clamp(Math.Round(casts1 * Get(tSpell, $"usageCountLv{lv}") / Math.Max(1, Get(tSpell, "usageCountLv1"))), 1, 99));
        notes.Add($"req int {I(spell, "intelligence")} fth {I(spell, "faith")}, slots {I(spell, "equipSlotNum")}, casts {I(spell, "usageCountLv1")}-{I(spell, "usageCountLv10")}");

        // damage
        double atkS = s3.Atk(src), mainRate = Strength(clonedDamage);
        if (atkS > 0 && mainRate > 0)
        {
            double atkA = anchor != null ? s3.Atk(anchor) : 0;
            double factor = atkA > 0 ? atkS / atkA : atkS * calib.DamageRatio(category) / mainRate;
            foreach (var r in clonedDamage)
            {
                if (Get(r, "damageRate") > 0) Set(r, "damageRate", Math.Round(Get(r, "damageRate") * factor, 3));
                if (Get(r, "damage01") > 0) Set(r, "damage01", Math.Max(1, Math.Round(Get(r, "damage01") * factor)));
            }
            notes.Add($"damage ×{factor:0.###} (DS3 atk {atkS}{(atkA > 0 ? $" / anchor {atkA}" : "")}) → rate {mainRate * factor:0.###}");
        }

        // flight and hit size: the DS3 spell's own (Behaviour) where DS3 and the template both fire a moving projectile
        notes.Add(Behaviour(src, tSpell, ds2, s3.Ds3, Remap));

        // effect durations
        double durS = s3.Duration(src);
        var durs = events.SelectMany(Durations).ToList();
        if (durS > 0 && durs.Count > 0)
        {
            double durA = anchor != null ? s3.Duration(anchor) : 0;
            double templateMax = durs.Select(d => (double)BitConverter.ToSingle(d.X.ArgData, d.Offset)).Max();
            double factor = durA > 0 ? durS / durA : templateMax > 0 ? durS * calib.DurationRatio() / templateMax : 1;
            foreach (var (x, o) in durs)
            {
                float cur = BitConverter.ToSingle(x.ArgData, o);
                if (cur > 0) BitConverter.GetBytes((float)Math.Round(cur * factor, 1)).CopyTo(x.ArgData, o);
            }
            notes.Add($"duration ×{factor:0.##} (DS3 {durS} s)");
        }

        foreach (string op in t.Ops.Split(',', StringSplitOptions.RemoveEmptyEntries).Where(o => o != "-"))
        {
            if (op.StartsWith("element="))
            {
                int el = int.Parse(op[8..]);
                foreach (var x in events.SelectMany(e => e.Instructions))
                {
                    if (x is { Bank: 100080, ID: 1 }) BitConverter.GetBytes(el).CopyTo(x.ArgData, 4);
                    if (x is { Bank: 100090, ID: 2 }) BitConverter.GetBytes((short)el).CopyTo(x.ArgData, 4);
                }
                notes.Add($"element → {el}");
            }
            else if (op.StartsWith("dmgtype="))
            {
                int el = int.Parse(op[8..]);
                int n = 0;
                foreach (var r in clonedDamage.Where(r => (Get(r, "damageRate") > 0 || Get(r, "damage01") > 0) && I(r, "damageType01") is >= 0 and <= 4)) { Set(r, "damageType01", el); n++; }
                notes.Add($"damage element → {el} ({n} rows)");
            }
            else if (op.StartsWith("cast="))
            {
                // the hand effects while casting (sfx0/sfx1 with their attach points) of another DS2 spell, where the body's do
                // not fit the DS3 spell's look (2026-11-03 cast-effect audit: dark spells on Soul Arrow / Force / Guidance bodies)
                var from = vanilla["SpellParam"][int.Parse(op[5..])] ?? throw new InvalidDataException($"cast: no DS2 spell {op[5..]}");
                foreach (string f in new[] { "sfx0Id", "sfx0AttachTarget", "sfx0AttachDummyPolyIdRight", "sfx0AttachDummyPolyIdLeft", "sfx0DisableEraseFade",
                             "sfx1Id", "sfx1AttachTarget", "sfx1AttachDummyPolyIdRight", "sfx1AttachDummyPolyIdLeft", "sfx1DisableEraseFade" })
                    if (Has(spell, f) && Has(from, f)) Set(spell, f, Get(from, f));
                notes.Add($"cast effects of {from.ID} {vanilla.RowName("ItemParam", from.ID)} (sfx {I(spell, "sfx0Id")}/{I(spell, "sfx1Id")})");
            }
            else throw new InvalidDataException($"unknown op {op}");
        }

        // item
        var tItem = vanilla["ItemParam"][T]!;
        var item = AddRow(ds2["ItemParam"], vanilla["ItemParam"][body.ID] ?? tItem, newId, name);
        Set(item, "spellParamId", newId);
        Set(item, "price", Get(tItem, "price"));
        Set(item, "salePrice", Get(tItem, "salePrice"));
        if (I(item, "specialEffectId") > 0) Set(item, "specialEffectId", Remap(I(item, "specialEffectId")));
        return string.Join("; ", notes);
    }

    /// <summary>
    /// The DS3 spell's flight and hit size on the cloned DS2 bullets. DS2 chain: SpellParam baseSpellBulletId /
    /// baseSpellDamageId, then each bullet's childeBulletId / childeDamageId; DS3 chain: the first bullet ref, then each
    /// hitBulletId (damage: atkBullet_Id → hit radius). Paired by place, only where both bullets move (DS3 initVellocity
    /// or maxVellocity &gt; 0, DS2 initialVelocity or maxSpeed &gt; 0): orbiting, summoned or area bullets keep the template's.
    /// Field map (checked on the 49 spells both games have, spell-bullet-probe): life → bulletLife (when &gt; 0),
    /// initVellocity → initialVelocity, maxVellocity → maxSpeed, accelInRange → acceleration, gravityInRange →
    /// gravityValue, homingAngle degrees → radians (DS2 Soul Arrow 0.349 = 20°); hitRadius → PlayerDamageParam radius,
    /// hitRadiusMax → expandSize and spreadTime → expandTime (a growing hitbox, when DS3 has one).
    /// </summary>
    static string Behaviour(PARAM.Row src, PARAM.Row tSpell, GameParams ds2, GameParams ds3, Func<long, int> remap)
    {
        var c3 = DsrSpells.Ds3Chain(ds3, src);
        var c2 = new List<(PARAM.Row Bullet, PARAM.Row? Damage)>();
        int bid = remap(I(tSpell, "baseSpellBulletId")), did = remap(I(tSpell, "baseSpellDamageId"));
        while (bid > 0 && c2.Count < 6 && ds2["BulletParam"][bid] is { } b && c2.All(x => x.Bullet != b))
        {
            c2.Add((b, did > 0 ? ds2["PlayerDamageParam"][did] : null));
            bid = I(b, "childeBulletId"); did = I(b, "childeDamageId");
        }
        if (c3.Count == 0) return "flight: the template's (the DS3 spell fires no bullet)";
        if (c2.Count == 0) return "flight: the template's (it fires no bullet)";
        static bool Moves3(PARAM.Row b) => Get(b, "initVellocity") > 0 || Get(b, "maxVellocity") > 1;
        static bool Moves2(PARAM.Row b) => Get(b, "initialVelocity") > 0;
        int paired = 0;
        for (int i = 0; i < Math.Min(c3.Count, c2.Count); i++)
        {
            var (b2, d2) = c2[i]; var b3 = c3[i];
            if (!Moves3(b3) || !Moves2(b2)) continue;
            if (Get(b3, "life") > 0) Set(b2, "bulletLife", Get(b3, "life"));
            Set(b2, "initialVelocity", Get(b3, "initVellocity"));
            Set(b2, "maxSpeed", Math.Max(Get(b3, "maxVellocity"), Get(b3, "initVellocity")));
            Set(b2, "acceleration", Get(b3, "accelInRange"));
            Set(b2, "gravityValue", Get(b3, "gravityInRange"));
            b2["homingAngle"]!.Value = (float)Math.Round(Get(b3, "homingAngle") * Math.PI / 180, 3);   // angle32: an f32 in radians
            if (d2 != null && ds3["AtkParam_Pc"][I(b3, "atkBullet_Id")] is not null && Get(b3, "hitRadius") > 0)
            {
                Set(d2, "radius", Get(b3, "hitRadius"));
                if (Get(b3, "hitRadiusMax") > Get(b3, "hitRadius") && Has(d2, "expandSize")) { Set(d2, "expandSize", Get(b3, "hitRadiusMax")); Set(d2, "expandTime", Get(b3, "spreadTime")); }
            }
            paired++;
        }
        return paired > 0 ? $"flight: DS3's own on {paired} bullet(s) (chain DS3 {c3.Count}, DS2 {c2.Count})"
                          : $"flight: the template's (no moving bullet pair; chain DS3 {c3.Count}, DS2 {c2.Count})";
    }

    static PARAM.Row AddRow(PARAM p, PARAM.Row template, int id, string name)
    {
        p.Rows.RemoveAll(r => r.ID == id);
        var row = Clone(p, template, id, name);
        int at = p.Rows.FindIndex(r => r.ID > id);
        p.Rows.Insert(at < 0 ? p.Rows.Count : at, row);
        return row;
    }

    /// <summary>Duration f32 arguments of the instruction forms known from vanilla spells (Echoes' SpellPorter).</summary>
    static IEnumerable<(EMEVD.Instruction X, int Offset)> Durations(EMEVD.Event e)
    {
        foreach (var x in e.Instructions)
        {
            if (x.Bank == 100080 && x.ID == 1 && x.ArgData.Length >= 4) yield return (x, 0);
            else if (x.Bank == 100090 && x.ID is 2 or 4 or 5 or 9 && x.ArgData.Length >= 4) yield return (x, 0);
            else if (x.Bank == 1000 && x.ID is 0 or 1 or 3 or 9 && x.ArgData.Length >= 8) yield return (x, 4);
            else if (x.Bank == 100070 && x.ID == 0 && x.ArgData.Length == 32) yield return (x, 12);
        }
    }

    /// <summary>A DS2 spell's strength: its largest PlayerDamageParam.damageRate, or its largest flat damage01.</summary>
    static double Strength(IEnumerable<PARAM.Row> rows)
    {
        var l = rows.ToList();
        double rate = l.Select(r => Get(r, "damageRate")).DefaultIfEmpty(0).Max();
        return rate > 0 ? rate : l.Select(r => Get(r, "damage01")).DefaultIfEmpty(0).Max();
    }

    static double Median(IEnumerable<double> xs, double fallback = 1)
    {
        var a = xs.Where(x => double.IsFinite(x) && x > 0).Order().ToArray();
        if (a.Length == 0) return fallback;
        return a.Length % 2 == 1 ? a[a.Length / 2] : (a[a.Length / 2 - 1] + a[a.Length / 2]) / 2;
    }

    /// <summary>DS3 spell numbers: attack along the bullet chain, effect durations.</summary>
    sealed class Ds3Source(GameParams ds3)
    {
        public GameParams Ds3 => ds3;
        public PARAM.Row? Magic(int id) => ds3["Magic"][id];

        /// <summary>Largest AtkParam_Pc total (phys + magic + fire + lightning + dark) the spell's refs reach: a bullet chain
        /// (hitBulletId), an attack row, or a BehaviorParam_PC row naming either. A stream (shootInterval &gt; 0 without a
        /// shared hit list) counts one second of it.</summary>
        public double Atk(PARAM.Row magic)
        {
            double best = 0;
            foreach (var (cat, id) in new[] { (I(magic, "refCategory1"), I(magic, "refId1")), (I(magic, "refCategory2"), I(magic, "refId2")) })
            {
                if (id <= 0) continue;
                if (cat == 1) best = Math.Max(best, BulletAtk(id));
                else
                {
                    best = Math.Max(best, AtkOf(id));
                    if (ds3.Params.TryGetValue("BehaviorParam_PC", out var bp) && bp[id] is { } b)
                        best = Math.Max(best, I(b, "refType") == 1 ? BulletAtk(I(b, "refId")) : AtkOf(I(b, "refId")));
                }
            }
            return best;
        }

        // DS3's AtkParam def spells the element fields AtkPhys..AtkThun but atkDark
        static readonly string[] AtkFields = ["AtkPhys", "AtkMag", "AtkFire", "AtkThun", "atkDark", "atkPhys", "atkMag", "atkFire", "atkThun", "AtkDark"];
        double AtkOf(int id) => id > 0 && ds3["AtkParam_Pc"][id] is { } a ? AtkFields.Sum(f => Get(a, f)) : 0;

        double BulletAtk(int bulletId)
        {
            var bullets = ds3["Bullet"];
            var first = bullets[bulletId];
            double best = 0;
            for (int depth = 0; depth < 6 && bulletId > 0; depth++)
            {
                var b = bullets[bulletId];
                if (b == null) break;
                best = Math.Max(best, AtkOf(I(b, "atkBullet_Id")));
                bulletId = I(b, "hitBulletId");
            }
            if (first != null && Get(first, "shootInterval") > 0 && I(first, "IsUseShardHitList") == 0) best /= Get(first, "shootInterval");
            return best;
        }

        /// <summary>Effect duration: the Magic row's SpEffect, or its bullet's shooter / hit effect.</summary>
        public double Duration(PARAM.Row magic)
        {
            var sp = ds3["SpEffectParam"];
            int refId = I(magic, "refId1");
            if (I(magic, "refCategory1") == 2) return sp[refId] is { } e ? Get(e, "effectEndurance") : 0;
            var b = ds3["Bullet"][refId];
            foreach (string f in new[] { "spEffectIdForShooter", "spEffectId0" })
                if (b != null && I(b, f) > 0 && sp[I(b, f)] is { } e2 && Get(e2, "effectEndurance") > 0) return Get(e2, "effectEndurance");
            return 0;
        }
    }

    /// <summary>Median DS2 / DS3 ratios over the shared spells (no anchor).</summary>
    sealed class Calibration(GameParams ds3, GameParams ds2, EMEVD vanillaScript, Dictionary<int, int> shared, Ds3Source s3)
    {
        IEnumerable<(PARAM.Row D3, PARAM.Row D2)> Pairs(int category) =>
            shared.Select(p => (D3: ds3["Magic"][p.Key]!, D2: ds2["SpellParam"][p.Value]!)).Where(p => p.D2 != null && (category < 0 || I(p.D2, "spellCategory") == category));

        IEnumerable<(PARAM.Row D3, PARAM.Row D2)> SchoolOrAll(int category) => Pairs(category).Any() ? Pairs(category) : Pairs(-1);

        /// <summary>DS2 requirement per DS3 point; 0 when most shared spells of the school need none in DS2 (pyromancies).</summary>
        public double Requirement(int category, string d2, string d3)
        {
            var pairs = SchoolOrAll(category).Where(p => Get(p.D3, d3) > 0).ToList();
            if (pairs.Count(p => Get(p.D2, d2) <= 0) * 2 > pairs.Count) return 0;
            return Median(pairs.Select(p => Get(p.D2, d2) / Get(p.D3, d3)));
        }
        public double CastsTimesFp(int category) => Median(SchoolOrAll(category).Select(p => Get(p.D2, "usageCountLv1") * Get(p.D3, "refIdFpCost1")), 100);
        public double DamageRatio(int category)
        {
            var r = SchoolOrAll(category).Select(p => Strength(ds2["PlayerDamageParam"].Rows.Where(x => x.ID >= p.D2.ID && x.ID < p.D2.ID + 10000)) / s3.Atk(p.D3)).ToList();
            return Median(r, 0.01);
        }
        public double DurationRatio() => Median(Pairs(-1).Select(p =>
        {
            double d3 = s3.Duration(p.D3);
            double d2 = vanillaScript.Events.Where(e => e.ID >= p.D2.ID && e.ID < p.D2.ID + 10000).SelectMany(Durations)
                .Select(t => (double)BitConverter.ToSingle(t.X.ArgData, t.Offset)).DefaultIfEmpty(0).Max();
            return d3 > 0 ? d2 / d3 : 0;
        }));
    }
}
