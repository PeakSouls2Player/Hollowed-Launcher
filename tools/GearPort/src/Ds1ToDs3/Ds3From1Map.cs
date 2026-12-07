using SoulsFormats;
using static GearPort.Cells;

namespace GearPort.Ds1ToDs3;

/// <summary>
/// Ids this port gives DS1 gear in DS3, chosen free of vanilla DS3 (probe-ds3-from-ds1 ranges) and of Bonfire
/// Collection's DS2 → DS3 equipment (EquipParamWeapon 40,000,000-59,999,999 with its rerun wipe of that whole block,
/// EquipParamProtector 80,000,000 + k·1000, weapon models 4000-4291 / shields 5600-5683, armour models 1300-1464, Handmaid shop rows from 112000).
/// Every id stays below 0x10000000 (DS3 inventory ids carry the item category in the top nibble).
/// </summary>
public static class Ids
{
    public const int WeaponBase = 60_000_000, ShieldBase = 64_000_000, WeaponStep = 10_000;   // vanilla's next: 63,990,000 (debug arrow), 67,000,000 (debug bolt)
    public const int WeaponModelBase = 5000, ShieldModelBase = 5800;                          // DS3 leaves 4000-5999 free; Bonfire: 4000-4291, 5600-5683
    public const int ArmorBase = 110_000_000, ArmorStep = 1000;                               // vanilla protectors end at 99,503,000
    public const int ArmorModelBase = 1600, ArmorModelMax = 1899;                             // vanilla uses 1300/1400/1500 (proto rows), 1900, 1950
    public const int SpellBase = 4_000_000, SpellStep = 1000;                                 // Magic / EquipParamGoods 4M: empty in vanilla
    public const int SpellRefBase = 14_000_000;                                               // Bullet / AtkParam_Pc / SpEffectParam 14M: empty in vanilla
    public const int ShopFirst = 116_000, ShopLast = 119_899;                                 // the Handmaid's range 110000-119899, above Bonfire's
    /// <summary>Our weapon block (≤ 300 weapons, ≤ 200 shields): 60.00M-62.99M and 64.00M-65.99M, clear of vanilla's 63,990,000.</summary>
    public static bool InWeapons(int id) => id >= WeaponBase && id < WeaponBase + 300 * WeaponStep || id >= ShieldBase && id < ShieldBase + 200 * WeaponStep;
    public static bool InArmor(int id) => id >= ArmorBase && id < ArmorBase + 1_000_000;
    public static bool InSpells(int id) => id >= SpellBase && id < SpellBase + 1_000_000;
    public static bool InSpellRefs(int id) => id >= SpellRefBase && id < SpellRefBase + 1_000_000;
}

/// <summary>
/// map-ds3-from-ds1: every DS1R weapon/shield/catalyst/ammo, armour piece and spell → DS3. Writes
/// out/ds3/ds1-to-ds3-{weapons,armor,spells}.tsv (the input of the port steps) and out/ds3/ds1-ds3-weapon-classes.tsv
/// (the moveset-class evidence).
/// <list type="bullet">
/// <item>Shared: DS3's own item of the same English name (DS3 FMG 11/211/251, 12/212/252, 10/14/210/250; vanilla rows
/// below Bonfire's id blocks), or a Rules/ds1-ds3-weapon-overrides.tsv "shared" line, or for armour the same set under
/// another piece word (Gauntlets/Gloves/Bracelets…, as map-ds2-armor). Shared items keep DS3's own rows and models.</item>
/// <item>Weapon class: DS1 and DS3 number movesets alike (wepmotionCategory = TAE id; the shared weapons show it, see
/// ds1-ds3-weapon-classes.tsv). Template: the DS3 player weapon of that wepmotionCategory and weaponCategory with no
/// unique moveset of its own (spAtkCategory 0, not paired), catalysts of the same school, nearest in weight; an
/// overrides line "template" names one. Its moveset, weapon art, hitbox, sounds and icon come with it.</item>
/// <item>Ids (<see cref="Ids"/>): weapons 60,000,000 + k·10,000 and models 5000 + k; shields 64,000,000 + k·10,000 and
/// models 5800 + k, in DS1 id order. A DS1 weapon without a mesh (Dark Hand) or ammo keeps the template's model.</item>
/// <item>Armour: model 1600 + n per DS1 equipModelId (a DS1 set's pieces share it), EquipParamProtector 110,000,000 +
/// k·1000 in DS1 id order. Hair rows (protectorCategory 4) and unnamed rows are not items.</item>
/// <item>Spells: Magic/EquipParamGoods 4,000,000 + k·1000, the template from Rules/ds1-ds3-spell-templates.tsv.</item>
/// </list>
/// Same English name twice in DS1 (alternate rows of one item) keeps the first.
/// </summary>
public static class Map
{
    public static readonly string WeaponsTsv = Path.Combine(Ds3From1.OutDir, "ds1-to-ds3-weapons.tsv");
    public static readonly string ArmorTsv = Path.Combine(Ds3From1.OutDir, "ds1-to-ds3-armor.tsv");
    public static readonly string SpellsTsv = Path.Combine(Ds3From1.OutDir, "ds1-to-ds3-spells.tsv");

    static readonly string[][] PieceWords =
        [["Gauntlets", "Gloves", "Bracelets", "Manchettes", "Wrappings", "Bracers"], ["Leggings", "Boots", "Trousers", "Waistcloth", "Skirt", "Leg Wraps", "Tights"],
         ["Helm", "Hood", "Mask", "Hat", "Cap", "Crown"], ["Armor", "Robe", "Coat", "Garb", "Cloak", "Attire", "Cuirass"]];

    public static string Kind(PARAM.Row w) => I(w, "weaponCategory") switch
    {
        12 => "shield",
        13 or 14 => "ammo",
        10 or 11 => "ranged",
        8 when I(w, "lanternWep") != 0 => "lantern",
        8 => "catalyst",
        _ => "melee",
    };

    /// <summary>A catalyst's school: DS1 enableMagic/enableMiracle/enableSorcery (DS1's pyromancy flag), DS3 enableMagic/enableMiracle/enablePyromancy.</summary>
    public static string School(PARAM.Row w) =>
        I(w, "enableMagic") != 0 ? "sorcery" : I(w, "enableMiracle") != 0 ? "miracle" : I(w, "enableSorcery") != 0 || I(w, "enablePyromancy") != 0 ? "pyromancy" : "";

    /// <summary>DS3's English name of a row: base, DLC1 and DLC2 FMGs.</summary>
    public static string Ds3Name(ItemText t, int fmg, int id) => t.Get(fmg, id) is { Length: > 0 } s ? s : t.Get(fmg + 200, id) is { Length: > 0 } s1 ? s1 : t.Get(fmg + 240, id);

    static bool PlayerName(string n) => n.Length > 0 && !n.Contains('?') && !n.StartsWith('[') && !n.Contains("Debug", StringComparison.OrdinalIgnoreCase)
        && !n.StartsWith("Unused", StringComparison.OrdinalIgnoreCase) && !n.StartsWith("TestData", StringComparison.OrdinalIgnoreCase)
        && !System.Text.RegularExpressions.Regex.IsMatch(n, @"\+\s*\d+$");   // an upgrade-level row ("Pyromancy Flame+10")

    /// <summary>A DS3 player weapon's base row: id % 10000 == 0, ammo id % 100 == 0 (DS3 arrows are 400000 + 100·k).</summary>
    public static bool Ds3BaseWeapon(PARAM.Row r) => r.ID < 40_000_000 && (r.ID % 10000 == 0 || I(r, "weaponCategory") is 13 or 14 && r.ID % 100 == 0);

    public static int Run()
    {
        var ds1 = Ds3From1.LoadDs1();
        var t1 = Ds3From1.Ds1Text();
        var ds3 = Ds3From1.LoadDs3();
        var t3 = Ds3From1.Ds3Text();
        int rc = Weapons(ds1, t1, ds3, t3);
        Armour(ds1, t1, ds3, t3);
        Spells(ds1, t1, ds3, t3);
        return rc;
    }

    // ---- weapons ---------------------------------------------------------------------------------------------------

    sealed record Override(string Ds1Name, string Action, string Value, string Why);

    /// <summary>
    /// 2026-12-01 (anim survey, part A): what a DS1 shield / bow does on L2 or its shot must survive the class rule, which
    /// only looks at plain movesets (spAtkCategory 0) and weight.
    /// <list type="bullet">
    /// <item>Same set: DS3 kept DS1's numbers for several shield and bow sets (bows 81-85, shields 91 / 93 / 94 / 126).
    /// A DS1 shield or bow on such a set takes the nearest-weight DS3 row of the same set (DS1 Crystal Shield, spAtk 93
    /// bash instead of parry -> Pierce Shield; DS1 Darkmoon Bow, short-bow set 81 -> Short / Composite Bow).</item>
    /// <item>Parry: a DS1 shield that parries (enableParry 1) whose class template's skill is not Parry (DS3 art 60/70/80
    /// "Weapon Skill" = L2 plays the right weapon's skill; Shield Bash) takes a template whose skill is Parry: the parry
    /// art DS3 gives the shared shields of the same DS1 behaviour variation (4801 small: art 90, 4800 medium: art 91), on
    /// the class's plain or usual set and the class's usual behaviour variation (no spell-parry burst), nearest weight.</item>
    /// </list>
    /// Returns null when the class template already fits.
    /// </summary>
    static ((PARAM.Row Row, string Name) T, string How)? ShieldOrBowSet(PARAM.Row r, string kind, List<(PARAM.Row Row, string Name)> ofClass,
        List<(PARAM.Row D1, PARAM.Row D3, string Name)> pairs, GameParams ds3, double weight)
    {
        if (kind is not ("shield" or "ranged")) return null;
        (PARAM.Row Row, string Name) Nearest(IEnumerable<(PARAM.Row Row, string Name)> p) =>
            p.OrderBy(x => Math.Abs(Get(x.Row, "weight") - weight)).ThenBy(x => x.Row.ID).First();
        int sp = I(r, "spAtkcategory");
        var same = ofClass.Where(x => sp != 0 && I(x.Row, "spAtkCategory") == sp && I(x.Row, "isDualBlade") == 0).ToList();
        if (same.Count > 0) { var t = Nearest(same); return (t, $"same set: DS1 spAtk {sp} = DS3 spAtk {sp}, nearest weight ({weight} vs {Get(t.Row, "weight")})"); }
        if (kind != "shield" || I(r, "enableParry") == 0) return null;
        var arts = ds3["SwordArtsParam"];
        bool Parries(PARAM.Row w) => arts[I(w, "swordArtsParamId")] is { } a && I(a, "textId") == 70001;   // FMG 70001 "Parry"
        var cls = ofClass.Where(x => I(x.Row, "isDualBlade") == 0).ToList();
        if (cls.Count == 0) return null;
        // the class template the caller picked can parry already: keep it
        var plain = cls.Where(x => I(x.Row, "spAtkCategory") == 0).ToList();
        int usualSp = cls.GroupBy(x => I(x.Row, "spAtkCategory")).OrderByDescending(g => g.Count()).First().Key;
        int usualVar = cls.GroupBy(x => I(x.Row, "behaviorVariationId")).OrderByDescending(g => g.Count()).First().Key;
        var classPick = (plain.Count > 0 ? plain : cls).OrderBy(x => I(x.Row, "weaponCategory") == I(r, "weaponCategory") ? 0 : 1).ThenBy(x => Math.Abs(Get(x.Row, "weight") - weight)).ThenBy(x => x.Row.ID).First();
        if (Parries(classPick.Row)) return null;
        int bv = I(r, "behaviorVariationId");
        int wantArt = pairs.Where(p => I(p.D1, "behaviorVariationId") == bv && I(p.D1, "wepmotionCategory") == I(r, "wepmotionCategory") && Parries(p.D3))
            .GroupBy(p => I(p.D3, "swordArtsParamId")).OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault();
        var pool = cls.Where(x => Parries(x.Row) && (wantArt == 0 || I(x.Row, "swordArtsParamId") == wantArt)
            && I(x.Row, "spAtkCategory") is var s && (s == 0 || s == usualSp) && I(x.Row, "behaviorVariationId") == usualVar).ToList();
        if (pool.Count == 0) return null;
        var t2 = Nearest(pool);
        return (t2, $"parry: DS1 parries (enableParry 1, variation {bv}), the class pick {classPick.Name} has skill {I(classPick.Row, "swordArtsParamId")} (no parry); Parry art {I(t2.Row, "swordArtsParamId")}, nearest weight ({weight} vs {Get(t2.Row, "weight")})");
    }

    static int Weapons(GameParams ds1, ItemText t1, GameParams ds3, ItemText t3)
    {
        var overrides = File.Exists(Path.Combine(Ds3From1.Rules, "ds1-ds3-weapon-overrides.tsv"))
            ? Ds3From1.Tsv(Path.Combine(Ds3From1.Rules, "ds1-ds3-weapon-overrides.tsv")).Select(c => new Override(c[0], c[1], c[2], c.Length > 3 ? c[3] : "")).ToDictionary(o => o.Ds1Name.StartsWith("id:") ? o.Ds1Name : Survey.Norm(o.Ds1Name))
            : new();
        // DS3 player weapons: base rows (id % 10000 == 0) below Bonfire's 40M block, with an English name
        var ds3Weapons = ds3["EquipParamWeapon"].Rows.Where(Ds3BaseWeapon)
            .Select(r => (Row: r, Name: Ds3Name(t3, 11, r.ID))).Where(x => PlayerName(x.Name)).ToList();
        var ds3ByName = ds3Weapons.GroupBy(x => Survey.Norm(x.Name)).ToDictionary(g => g.Key, g => g.First());

        // DS1 base rows: id % 1000 == 0 with an English name and an icon (iconId 0: the [Ghost] rows phantoms carry)
        var ds1Weapons = ds1["EquipParamWeapon"].Rows.Where(r => r.ID % 1000 == 0 && I(r, "iconId") != 0)
            .Select(r => (Row: r, Name: overrides.TryGetValue($"id:{r.ID}", out var rn) && rn.Action == "rename" ? rn.Value : t1.Get(11, r.ID))).Where(x => PlayerName(x.Name)).ToList();

        // moveset classes: DS1 wepmotionCategory → DS3 wepmotionCategory over the weapons both games share by name
        var pairs = ds1Weapons.Where(x => ds3ByName.ContainsKey(Survey.Norm(x.Name))).Select(x => (D1: x.Row, D3: ds3ByName[Survey.Norm(x.Name)].Row, x.Name)).ToList();
        var classLines = new List<string> { "ds1Motion\tds3Motion\tpairs\tagree\texamples" };
        var motionMap = new Dictionary<int, int>();
        foreach (var g in pairs.GroupBy(p => I(p.D1, "wepmotionCategory")).OrderBy(g => g.Key))
        {
            var best = g.GroupBy(p => I(p.D3, "wepmotionCategory")).OrderByDescending(x => x.Count()).First();
            motionMap[g.Key] = best.Key;
            classLines.Add($"{g.Key}\t{best.Key}\t{g.Count()}\t{best.Count()}\t{string.Join(", ", g.Take(6).Select(p => $"{p.Name}({I(p.D3, "wepmotionCategory")})"))}");
        }
        File.WriteAllLines(Path.Combine(Ds3From1.OutDir, "ds1-ds3-weapon-classes.tsv"), classLines);

        var head = "ds1Id\tname\tkind\tds1Category\tds1Motion\tds1SpAtk\tds1Model\tresult\tds3Id\tds3Model\ttemplateId\ttemplateName\thow\tds3Motion\tds3SpAtk\tswordArt\tfallbacks\tbehaviourId";
        var lines = new List<string> { head };
        var seen = new HashSet<string>();
        int kw = 0, ks = 0, shared = 0, ported = 0, unmapped = 0;
        // ids already handed out stay (saves carry them): the previous map (--prev DIR, default --out). New items take
        // the next free k after the previous map's highest (2026-11-09: before, k counted up in DS1 id order, so one
        // more item would have moved every later id).
        var prevK = new Dictionary<int, int>();
        string prevPath = Path.Combine(Program.Paths.GetValueOrDefault("prev", Program.Paths["out"]), "ds3", "ds1-to-ds3-weapons.tsv");
        if (File.Exists(prevPath))
        {
            var pt = new Ds3From1.Table(prevPath);
            foreach (var c in pt.Rows.Where(c => c.Length > pt["ds3Id"] && c[pt["result"]] == "new"))
            {
                int pid = int.Parse(c[pt["ds3Id"]]);
                prevK[int.Parse(c[pt["ds1Id"]])] = pid >= Ids.ShieldBase ? (pid - Ids.ShieldBase) / Ids.WeaponStep : (pid - Ids.WeaponBase) / Ids.WeaponStep;
            }
            foreach (var c in pt.Rows.Where(c => c.Length > pt["ds3Id"] && c[pt["result"]] == "new"))
            {
                int pid = int.Parse(c[pt["ds3Id"]]);
                if (pid >= Ids.ShieldBase) ks = Math.Max(ks, (pid - Ids.ShieldBase) / Ids.WeaponStep + 1);
                else kw = Math.Max(kw, (pid - Ids.WeaponBase) / Ids.WeaponStep + 1);
            }
        }
        foreach (var (r, name) in ds1Weapons.OrderBy(x => x.Row.ID))
        {
            string kind = Kind(r), norm = Survey.Norm(name);
            string Base() => $"{r.ID}\t{name}\t{kind}\t{I(r, "weaponCategory")}\t{I(r, "wepmotionCategory")}\t{I(r, "spAtkcategory")}\t{I(r, "equipModelId")}";
            if (!seen.Add(norm)) { lines.Add($"{Base()}\tskip\t\t\t\t\tduplicate name (an alternate DS1 row of the same item)\t\t\t\t"); continue; }
            if (!overrides.TryGetValue(norm, out var ov) || ov.Action == "rename") ov = null;
            if (ov?.Action == "skip") { lines.Add($"{Base()}\tskip\t\t\t\t\t{ov.Why}\t\t\t\t"); continue; }
            var same = ov?.Action == "shared" ? ds3ByName.GetValueOrDefault(Survey.Norm(ov.Value)) : ds3ByName.GetValueOrDefault(norm);
            if (same.Row != null)
            {
                lines.Add($"{Base()}\tshared\t{same.Row.ID}\t{I(same.Row, "equipModelId")}\t{same.Row.ID}\t{same.Name}\t{(ov?.Action == "shared" ? "override: " + ov.Why : "same name in DS3")}\t{I(same.Row, "wepmotionCategory")}\t{I(same.Row, "spAtkCategory")}\t{I(same.Row, "swordArtsParamId")}\t");
                shared++; continue;
            }

            // template
            (PARAM.Row Row, string Name) template = default, behaviour = default;
            string how;
            int motion = motionMap.TryGetValue(I(r, "wepmotionCategory"), out int mm) ? mm : I(r, "wepmotionCategory");
            if (ov?.Action == "template")
            {
                template = ds3ByName.GetValueOrDefault(Survey.Norm(ov.Value));
                how = $"override: {ov.Why}";
                if (template.Row == null) { lines.Add($"{Base()}\tUNMAPPED\t\t\t\t\toverride template '{ov.Value}' is not a DS3 weapon\t\t\t\t"); unmapped++; continue; }
            }
            else
            {
                string school = kind == "catalyst" ? School(r) : "";
                var ofClass = ds3Weapons.Where(x => I(x.Row, "wepmotionCategory") == motion && Kind(x.Row) == kind && (school == "" || School(x.Row) == school)).ToList();
                var pool = ofClass.Where(x => I(x.Row, "spAtkCategory") == 0 && I(x.Row, "isDualBlade") == 0).ToList();
                if (pool.Count == 0) pool = ofClass.Where(x => I(x.Row, "isDualBlade") == 0).ToList();
                if (pool.Count == 0) pool = ofClass;
                if (pool.Count == 0) { lines.Add($"{Base()}\tUNMAPPED\t\t\t\t\tno DS3 {kind} {school} of wepmotionCategory {motion}\t\t\t\t"); unmapped++; continue; }
                double weight = Get(r, "weight");
                // same weaponCategory first, then nearest weight
                template = pool.OrderBy(x => I(x.Row, "weaponCategory") == I(r, "weaponCategory") ? 0 : 1).ThenBy(x => Math.Abs(Get(x.Row, "weight") - weight)).ThenBy(x => x.Row.ID).First();
                how = $"class: wepmotionCategory {I(r, "wepmotionCategory")} → {motion}{(school != "" ? $", {school}" : "")}, plain moveset, nearest weight ({weight} vs {Get(template.Row, "weight")})";
                // 2026-12-01 rule: a refined set changes BEHAVIOUR only (moveset, art, parry, variation); every number stays the class template's (BehaviourFields)
                if (ShieldOrBowSet(r, kind, ofClass, pairs, ds3, weight) is { } set) { behaviour = set.T; how += $"; behaviour: {set.How}"; }
            }

            bool shield = kind == "shield";
            int k = prevK.TryGetValue(r.ID, out int pk) ? pk : shield ? ks++ : kw++;
            int id = (shield ? Ids.ShieldBase : Ids.WeaponBase) + k * Ids.WeaponStep;
            int model = (shield ? Ids.ShieldModelBase : Ids.WeaponModelBase) + k;
            var fallbacks = new List<string>();
            if (kind == "ammo") { model = I(template.Row, "equipModelId"); fallbacks.Add("model: the DS3 template's ammo model (DS1 ammo share one model)"); }
            else if (!HasMesh(I(r, "equipModelId"))) { model = I(template.Row, "equipModelId"); fallbacks.Add("model: DS1 draws no mesh, the template's model"); }
            if (I(r, "spAtkcategory") != 0) fallbacks.Add($"moveset: DS1 unique moveset (spAtk {I(r, "spAtkcategory")}) → the DS3 class moveset of {template.Name}");
            if (I(template.Row, "spAtkCategory") != 0) fallbacks.Add($"moveset: the template's own unique moveset (DS3 spAtk {I(template.Row, "spAtkCategory")})");
            if (I(template.Row, "swordArtsParamId") > 0 && kind is "melee" or "shield") fallbacks.Add($"weapon art: DS3 skill {I(template.Row, "swordArtsParamId")} of {template.Name} (DS1 has none)");
            fallbacks.Add("sounds/effects: the template's");
            var b = behaviour.Row != null ? behaviour : template;
            lines.Add($"{Base()}\tnew\t{id}\t{model}\t{template.Row.ID}\t{template.Name}\t{how}\t{I(b.Row, "wepmotionCategory")}\t{I(b.Row, "spAtkCategory")}\t{I(b.Row, "swordArtsParamId")}\t{string.Join("; ", fallbacks)}\t{(behaviour.Row != null ? behaviour.Row.ID : "")}");
            ported++;
        }
        File.WriteAllLines(WeaponsTsv, lines);
        Console.WriteLine($"DS1 weapons → DS3: {shared} shared, {ported} new ({kw} weapons/catalysts/ammo, {ks} shields), {unmapped} unmapped; moveset classes from {pairs.Count} shared weapons → {WeaponsTsv}");
        return unmapped > 0 ? 2 : 0;
    }

    /// <summary>Whether DS1's WP_A_NNNN part has any vertices.</summary>
    public static bool HasMesh(int ds1Model)
    {
        string p = Path.Combine(Ds3From1.Dsr, "parts", $"WP_A_{ds1Model:0000}.partsbnd.dcx");
        if (!File.Exists(p)) return false;
        var b = BND3.Read(p);
        return b.Files.FirstOrDefault(f => f.ID == 200 || f.Name.EndsWith(".flver", StringComparison.OrdinalIgnoreCase)) is { } f && FLVER2.Read(f.Bytes).Meshes.Any(m => m.Vertices.Count > 0);
    }

    // ---- armour ----------------------------------------------------------------------------------------------------

    /// <summary>0 head, 1 body, 2 arms, 3 legs (DS1 and DS3 share the equip-slot bits).</summary>
    public static int Slot(PARAM.Row r) => I(r, "headEquip") != 0 ? 0 : I(r, "bodyEquip") != 0 ? 1 : I(r, "armEquip") != 0 ? 2 : I(r, "legEquip") != 0 ? 3 : I(r, "protectorCategory");

    static void Armour(GameParams ds1, ItemText t1, GameParams ds3, ItemText t3)
    {
        var ds3Pieces = ds3["EquipParamProtector"].Rows.Where(r => r.ID >= 1_000_000 && r.ID % 1000 == 0)
            .Select(r => (Row: r, Name: Ds3Name(t3, 12, r.ID))).Where(x => PlayerName(x.Name)).ToList();
        var byName = ds3Pieces.GroupBy(x => Survey.Norm(x.Name)).ToDictionary(g => g.Key, g => g.First());
        var pieces = ds1["EquipParamProtector"].Rows.Where(r => r.ID % 1000 == 0 && I(r, "protectorCategory") <= 3)
            .Select(r => (Row: r, Name: t1.Get(12, r.ID))).Where(x => PlayerName(x.Name)).OrderBy(x => x.Row.ID).ToList();
        var lines = new List<string> { "ds1Id\tname\tslot\tds1Model\tds1Gender\tresult\tds3Id\tds3Name\tds3Model\tds3Gender\thow\tds3Same" };
        var modelOf = new Dictionary<int, int>();
        var seen = new HashSet<string>();
        int k = 0, sharedN = 0, newN = 0;
        // ids and models already handed out stay (saves carry them): the previous map (--prev DIR, default --out)
        var prevId = new Dictionary<int, int>();
        string prevPath = Path.Combine(Program.Paths.GetValueOrDefault("prev", Program.Paths["out"]), "ds3", "ds1-to-ds3-armor.tsv");
        if (File.Exists(prevPath))
        {
            var pt = new Ds3From1.Table(prevPath);
            foreach (var c in pt.Rows.Where(c => c.Length > pt["ds3Model"] && c[pt["result"]] == "new"))
            {
                prevId[int.Parse(c[pt["ds1Id"]])] = int.Parse(c[pt["ds3Id"]]);
                modelOf.TryAdd(int.Parse(c[pt["ds1Model"]]), int.Parse(c[pt["ds3Model"]]));
            }
            if (prevId.Count > 0) k = (prevId.Values.Max() - Ids.ArmorBase) / Ids.ArmorStep + 1;
        }
        int nextModel = modelOf.Count == 0 ? Ids.ArmorModelBase : modelOf.Values.Max() + 1;
        foreach (var (r, name) in pieces)
        {
            int slot = Slot(r), m1 = I(r, "equipModelId"), g1 = I(r, "equipModelGender");
            string b = $"{r.ID}\t{name}\t{slot}\t{m1}\t{g1}";
            // DS1's bare-body rows (900000-903000), the "No Travel Gear" naked set (950000-953000) and the Egg parasite
            // (1010000) are body states, not equipment a player picks up
            if (r.ID is >= 900_000 and <= 953_000 or 1_010_000) { lines.Add($"{b}\tskip\t\t\t\t\tnot equipment (bare body / no travel gear / Egg parasite)"); continue; }
            if (!seen.Add(Survey.Norm(name))) { lines.Add($"{b}\tskip\t\t\t\t\tduplicate name"); continue; }
            // 2026-11-09: a piece DS3 has under the same name is ported too (Michael 2026-11-08: same-named armour is each
            // game's own item); the DS3 piece is kept in ds3Same, the template pool of port-ds3-from-ds1-armor
            var same = byName.TryGetValue(Survey.Norm(name), out var s) ? s : Renamed(name, byName);
            string ds3Same = same.Row != null && Slot(same.Row) == slot ? same.Row.ID.ToString() : "";
            if (ds3Same != "") sharedN++;
            if (!modelOf.TryGetValue(m1, out int m3)) modelOf[m1] = m3 = nextModel++;
            if (m3 > Ids.ArmorModelMax) throw new InvalidOperationException($"DS1 armour models do not fit {Ids.ArmorModelBase}-{Ids.ArmorModelMax}");
            // DS1 gender 0 = one unisex "A" part → DS3 4 "Shared" (one _m file); 3 = M and F parts → DS3 3 "Split by Gender"
            int g3 = g1 == 0 ? 4 : 3;
            int id = prevId.TryGetValue(r.ID, out int pid) ? pid : Ids.ArmorBase + k++ * Ids.ArmorStep;
            lines.Add($"{b}\tnew\t{id}\t\t{m3}\t{g3}\tmodel per DS1 model {m1}\t{ds3Same}");
            newN++;
        }
        File.WriteAllLines(ArmorTsv, lines);
        Console.WriteLine($"DS1 armour → DS3: {newN} new ({sharedN} with a same-named DS3 piece, kept as templates) on {modelOf.Count} models ({Ids.ArmorModelBase}..{nextModel - 1}) → {ArmorTsv}");
    }

    static (PARAM.Row Row, string Name) Renamed(string name, Dictionary<string, (PARAM.Row Row, string Name)> byName)
    {
        foreach (var cls in PieceWords)
            foreach (string w in cls.Where(w => name.EndsWith(" " + w, StringComparison.OrdinalIgnoreCase)))
                foreach (string alt in cls.Where(a => a != w))
                    if (byName.TryGetValue(Survey.Norm(name[..^w.Length] + alt), out var hit)) return hit;
        return default;
    }

    // ---- spells ----------------------------------------------------------------------------------------------------

    static void Spells(GameParams ds1, ItemText t1, GameParams ds3, ItemText t3)
    {
        var ds3Spells = ds3["Magic"].Rows.Select(r => (Row: r, Name: Ds3Name(t3, 10, r.ID) is { Length: > 0 } n ? n : Ds3Name(t3, 14, r.ID))).Where(x => PlayerName(x.Name) && ds3["EquipParamGoods"][x.Row.ID] != null).ToList();
        var byName = ds3Spells.GroupBy(x => Survey.Norm(x.Name)).ToDictionary(g => g.Key, g => g.First());
        var templates = SpellTemplates();
        var lines = new List<string> { "ds1Id\tname\tschool\tresult\tds3Id\tds3Name\ttemplate\thow" };
        int k = 0, sharedN = 0, newN = 0, missing = 0;
        // ids already handed out stay (as for armour and weapons): the previous map (--prev DIR, default --out); new spells
        // take the next k after the highest id in use, skipping the ids --fx-test lines reserve (id=N)
        var prevId = new Dictionary<int, int>();
        string prevPath = Path.Combine(Program.Paths.GetValueOrDefault("prev", Program.Paths["out"]), "ds3", "ds1-to-ds3-spells.tsv");
        if (File.Exists(prevPath))
        {
            var pt = new Ds3From1.Table(prevPath);
            foreach (var c in pt.Rows.Where(c => c.Length > pt["ds3Id"] && c[pt["result"]] == "new" && c[pt["ds3Id"]] != ""))
                prevId[int.Parse(c[pt["ds1Id"]])] = int.Parse(c[pt["ds3Id"]]);
        }
        var reserved = templates.Values.SelectMany(t => t.Ops.Split(';')).Where(o => o.StartsWith("id=")).Select(o => int.Parse(o[3..])).ToHashSet();
        if (prevId.Count > 0) k = (prevId.Values.Max() - Ids.SpellBase) / Ids.SpellStep + 1;
        int NextId() { int i; do i = Ids.SpellBase + k++ * Ids.SpellStep; while (reserved.Contains(i) || prevId.ContainsValue(i)); return i; }
        // "shared" needs a real DS3 item: a Magic row with an EquipParamGoods row of the same id (DS3 keeps cut Magic rows
        // with DS1 names and no goods row, e.g. Dark Orb 2600000 and Combustion 2410000: those are ported)
        foreach (var r in ds1["Magic"].Rows.OrderBy(r => r.ID))
        {
            string name = t1.Get(14, r.ID);
            if (!PlayerName(name)) continue;
            // DS1 internal entries: no attunement slots or a negative max (Karmic Justice's explosion 5710)
            if (I(r, "slotLength") == 0 || I(r, "maxQuantity") < 0) { lines.Add($"{r.ID}\t{name}\t\tskip\t\t\t\tinternal entry (slotLength 0 / maxQuantity < 0)"); continue; }
            string school = I(r, "ezStateBehaviorType") switch { 0 => "sorcery", 1 => "miracle", 2 => "pyromancy", _ => "?" };
            if (byName.TryGetValue(Survey.Norm(name), out var same) && ds3["EquipParamGoods"][same.Row.ID] != null)
            {
                lines.Add($"{r.ID}\t{name}\t{school}\tshared\t{same.Row.ID}\t{same.Name}\t\tsame name in DS3");
                sharedN++; continue;
            }
            int id = prevId.TryGetValue(r.ID, out int pid) ? pid : NextId();
            if (!templates.TryGetValue(r.ID, out var t)) { lines.Add($"{r.ID}\t{name}\t{school}\tnew\t{id}\t\t\tNO TEMPLATE: add a line to Rules/ds1-ds3-spell-templates.tsv"); missing++; newN++; continue; }
            lines.Add($"{r.ID}\t{name}\t{school}\tnew\t{id}\t\t{t.Template}\t{t.Why}");
            newN++;
        }
        File.WriteAllLines(SpellsTsv, lines);
        Console.WriteLine($"DS1 spells → DS3: {sharedN} shared, {newN} new ({missing} without a template) → {SpellsTsv}");
    }

    public sealed record SpellTemplate(int Ds1, int Template, int Anchor, string Ops, string Why);

    /// <summary>Rules/ds1-ds3-spell-templates.tsv: ds1_id, name, ds3_template, anchor_ds1, ops, why.</summary>
    public static Dictionary<int, SpellTemplate> SpellTemplates()
    {
        string p = Path.Combine(Ds3From1.Rules, "ds1-ds3-spell-templates.tsv");
        if (!File.Exists(p)) return new();
        return File.ReadLines(p).Where(l => l.Length > 0 && char.IsDigit(l[0])).Select(l => l.Split('\t'))
            .Select(c => new SpellTemplate(int.Parse(c[0]), int.Parse(c[2]), c[3] == "-" ? 0 : int.Parse(c[3]), c[4], c[5])).ToDictionary(t => t.Ds1);
    }
}
