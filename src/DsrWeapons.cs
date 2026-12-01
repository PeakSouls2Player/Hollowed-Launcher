using SoulsFormats;
using static GearPort.Cells;

namespace GearPort;

/// <summary>
/// port-dsr-weapons: every DS3 player weapon and shield into DSR (DS1 Remastered).
/// <list type="bullet">
/// <item>Same English name in DSR (Claymore, Zweihander...): DSR's own item, nothing new.</item>
/// <item>Otherwise a DSR template weapon gives the moveset, hitboxes (behaviorVariationId), upgrade path and infusion
/// rows: the DSR wepmotionCategory that DS3's category maps to on the shared weapons (majority), else DS3's
/// weaponCategory's, then the nearest by weight, preferring plain movesets (spAtkcategory 0) and the same infusability.</item>
/// <item>Ids (OBSERVED free: vanilla DSR weapons stop at 2,000,000 apart from 9M NPC rows, models at 2026): family
/// 7,000,000 + 1000·k with the template family's rows at the same offsets (+100 Crystal ... +900 Chaos), originEquipWep
/// remapped into the family; model WP_A_(3000 + k).</item>
/// <item>Numbers: DS3 value × the median DSR/DS3 ratio over the shared weapons, per field (DS3 dark folds into magic);
/// infusion rows scale the template's by new/template base.</item>
/// <item>Text (msg\ENGLISH\item.msgbnd.dcx): every entry of the template family in every FMG (names per level "+5",
/// infusion names, short and long descriptions, base and patch FMGs) with the template's name swapped for the DS3 one;
/// long descriptions keep the template's "Weapon type / Attack type" header and take DS3's caption.</item>
/// </list>
/// Writes out\dsr\param\GameParam\GameParam.parambnd.dcx, out\dsr\msg\ENGLISH\item.msgbnd.dcx, out\dsr\parts\ and
/// out\dsr\weapons.tsv. Icons stay the template's (DSR icons are atlas sprites in menu\menu_N.tpf + menu.drb).
/// </summary>
public static class DsrWeapons
{
    public const int FamilyBase = 7_000_000, ModelBase = 3000;

    static readonly (string Dsr, string Ds3)[] Fields =
    {
        ("weight", "weight"), ("attackBasePhysics", "atkBasePhysics"), ("attackBaseMagic", "atkBaseMagic"), ("attackBaseFire", "atkBaseFire"),
        ("attackBaseThunder", "atkBaseThunder"), ("correctStrength", "correctStrength"), ("correctAgility", "correctAgility"),
        ("correctMagic", "corretMagic"), ("correctFaith", "corretFaith"), ("properStrength", "properStrength"), ("properAgility", "properAgility"),
        ("properMagic", "properMagic"), ("properFaith", "properFaith"), ("physGuardCutRate", "physGuardCutRate"), ("magGuardCutRate", "magGuardCutRate"),
        ("fireGuardCutRate", "fireGuardCutRate"), ("thunGuardCutRate", "thunGuardCutRate"), ("staminaGuardDef", "staminaGuardDef"),
    };
    public static readonly string[] Attack = { "attackBasePhysics", "attackBaseMagic", "attackBaseFire", "attackBaseThunder" };

    /// <summary>A DSR game file: under --dsr (the game folder, unpacked: param\GameParam\..., msg\ENGLISH\...; on the PC the
    /// Steam folder by default) or the flat copy in DATA\dsr (param\GameParam.parambnd.dcx, msg\item.msgbnd.dcx).</summary>
    public static string DsrData(params string[] p)
    {
        string root = Program.Paths.TryGetValue("dsr", out var r) ? r : Path.Combine(Program.Paths["data"], "dsr");
        // GameParam and item text start from data\dsr-base (the game's files with the spells and item-standard patches,
        // saved 2026-10-30): the launcher's mount leaves the install stock between Collection boots
        if (p[0] is "param" or "msg")
        {
            string baseDir = Program.Paths.GetValueOrDefault("dsr-base", Path.Combine(Program.Paths["out"], "..", "data", "dsr-base"));
            string inBase = Path.Combine(baseDir, p[0] == "param" ? Path.Combine("param", "GameParam", p[^1]) : Path.Combine("msg", "ENGLISH", p[^1]));
            if (File.Exists(inBase)) return inBase;
        }
        string flat = Path.Combine([root, .. p]);
        if (File.Exists(flat) || Directory.Exists(flat)) return flat;
        string game = p[0] switch { "param" => Path.Combine(root, "param", "GameParam", p[^1]), "msg" => Path.Combine(root, "msg", "ENGLISH", p[^1]), _ => flat };
        return game;
    }
    public static string OutDsr(params string[] p) => Path.Combine([Program.Paths["out"], "dsr", .. p]);
    /// <summary>--prev DIR (2026-11-09): an earlier out folder whose dsr\*.tsv ids are kept (saves carry them) and whose
    /// dsr\parts count as already converted. Defaults to --out, so a rerun keeps its own ids.</summary>
    public static string PrevDsr(params string[] p) => Path.Combine([Program.Paths.GetValueOrDefault("prev", Program.Paths["out"]), "dsr", .. p]);
    /// <summary>A tsv's rows as column-name dictionaries (none when the file is missing).</summary>
    public static List<Dictionary<string, string>> Rows(string path)
    {
        if (!File.Exists(path)) return [];
        var lines = File.ReadAllLines(path).Select(l => l.TrimEnd('\r').Split('\t')).ToList();
        return lines.Skip(1).Select(c => lines[0].Select((h, i) => (h, v: i < c.Length ? c[i] : "")).GroupBy(x => x.h).ToDictionary(g => g.Key, g => g.First().v)).ToList();
    }
    /// <summary>A part converted in this run's out or in --prev's.</summary>
    public static bool PartDone(string file) => File.Exists(OutDsr("parts", file)) || File.Exists(PrevDsr("parts", file));
    /// <summary>run 19: --resume keeps a part only if written after its converter's last change (ConverterVersions).</summary>
    public static bool PartDone(string file, DateTime since) => ConverterVersions.Keep(File.Exists(OutDsr("parts", file)) ? OutDsr("parts", file) : PrevDsr("parts", file), since);
    public static int Run()
    {
        var ds3 = GameParams.LoadDs3(Program.Paths["ds3-reg"], Program.Paths["smithbox"]);
        var ds3Text = ItemText.FromBinders(Program.Paths["ds3-msg"]);
        string paramPath = Program.Paths.GetValueOrDefault("dsr-param", DsrData("param", "GameParam.parambnd.dcx"));
        var paramBnd = BND3.Read(paramPath);
        var dsr = GameParams.LoadDsr(paramPath, Program.Paths["smithbox"]);
        var msg = new DsrMsg(Program.Paths.GetValueOrDefault("dsr-msg", DsrData("msg", "item.msgbnd.dcx")));
        var weapons = dsr["EquipParamWeapon"];
        string partsDir = DsrData("parts");

        // DSR player weapons: named base rows of a family whose model part exists
        var dsrBases = weapons.Rows.Where(r => r.ID % 1000 == 0 && r.ID < 2_000_000 && msg.Get(11, r.ID) is var n && n != "" && !n.StartsWith('[') && I(r, "weaponCategory") is not (13 or 14))
            .Where(r => File.Exists(Path.Combine(partsDir, $"WP_A_{I(r, "equipModelId"):D4}.partsbnd.dcx"))).ToList();
        bool DsrInfusable(PARAM.Row r) => weapons[r.ID + 100] != null;
        var byName = dsrBases.GroupBy(r => Survey.Norm(msg.Get(11, r.ID))).ToDictionary(g => g.Key, g => g.First());

        var ds3Rows = ds3["EquipParamWeapon"].Rows.Where(r => r.ID % 10000 == 0 && r.ID < 40_000_000).OrderBy(r => r.ID)
            .Select(r => (Row: r, Name: ds3Text.GetDs3(11, r.ID))).Where(t => t.Name != "" && !t.Name.Contains('?') && I(t.Row, "weaponCategory") is not (13 or 14)).ToList();   // DLC weapons: FMG 211/251
        bool Ds3Infusable(PARAM.Row r) => ds3["EquipParamWeapon"][r.ID + 100] != null;

        var pairs = ds3Rows.Where(t => byName.ContainsKey(Survey.Norm(t.Name))).Select(t => (D3: t.Row, R: byName[Survey.Norm(t.Name)])).ToList();
        Dictionary<int, int> Majority(Func<PARAM.Row, int> d3, Func<PARAM.Row, int> r) =>
            pairs.GroupBy(p => d3(p.D3)).ToDictionary(g => g.Key, g => g.GroupBy(p => r(p.R)).OrderByDescending(x => x.Count()).First().Key);
        var motionMap = Majority(r => I(r, "wepmotionCategory"), r => I(r, "wepmotionCategory"));
        var catMap = Majority(r => I(r, "weaponCategory"), r => I(r, "weaponCategory"));
        double Median(IEnumerable<double> xs) { var a = xs.Where(x => double.IsFinite(x) && x > 0).Order().ToArray(); return a.Length == 0 ? 1 : a[a.Length / 2]; }
        // fields with few shared samples (fire, magic guard...) borrow physical attack's ratio, or 1
        var ratio = new Dictionary<string, double>();
        foreach (var f in Fields)
        {
            var xs = pairs.Where(p => Get(p.D3, f.Ds3) > 0 && Get(p.R, f.Dsr) > 0).Select(p => Get(p.R, f.Dsr) / Get(p.D3, f.Ds3)).ToList();
            ratio[f.Dsr] = xs.Count >= 5 ? Median(xs) : f.Dsr.StartsWith("attack") ? ratio["attackBasePhysics"] : 1;
        }
        double Ds3Value(PARAM.Row d3, (string Dsr, string Ds3) f) => (Get(d3, f.Ds3) + (f.Dsr == "attackBaseMagic" ? Get(d3, "atkBaseDark") : 0)) * ratio[f.Dsr];

        // 2026-12-01 (anim survey): a DS3 shield's L2 skill picks the DSR shield set. DS3 names it as a weapon art; DSR has
        // the same three behaviours as whole sets: Shield Bash / Shield Strike (FMG 70004 / 70057) = DSR's bash-instead-of-
        // parry set spAtk 93 (Pierce, Spiked, Crystal Shield); a Parry art (FMG 70001) = the DSR behaviour variation the
        // shared shields with that art have (art 90: small shields, 4801; art 91: 4800). Only when the class list has it.
        var arts3 = ds3["SwordArtsParam"];
        int ArtText(PARAM.Row d) => arts3[I(d, "swordArtsParamId")] is { } a ? I(a, "textId") : 0;
        var parryVar = pairs.Where(p => I(p.D3, "weaponCategory") == 12 && ArtText(p.D3) == 70001)
            .GroupBy(p => I(p.D3, "swordArtsParamId")).ToDictionary(g => g.Key, g => g.GroupBy(p => I(p.R, "behaviorVariationId")).OrderByDescending(x => x.Count()).First().Key);
        List<PARAM.Row> ShieldSet(PARAM.Row d3, List<PARAM.Row> list, out string why)
        {
            why = "";
            if (I(d3, "weaponCategory") != 12) return list;
            if (ArtText(d3) is 70004 or 70057 && list.Where(r => I(r, "spAtkcategory") == 93).ToList() is { Count: > 0 } bash)
            { why = $"; DS3 skill Shield Bash ({I(d3, "swordArtsParamId")}) -> DSR bash set spAtk 93"; return bash; }
            if (ArtText(d3) == 70001 && parryVar.TryGetValue(I(d3, "swordArtsParamId"), out int v)
                && list.Where(r => I(r, "behaviorVariationId") == v && I(r, "spAtkcategory") is 0 or 91 && (I(d3, "spAtkCategory") == 91) == (I(r, "spAtkcategory") == 91)).ToList() is { Count: > 0 } parry
                && parry.Count < list.Count)
            { why = $"; DS3 Parry art {I(d3, "swordArtsParamId")} -> DSR shields of variation {v}"; return parry; }
            return list;
        }

        Directory.CreateDirectory(OutDsr("parts"));
        var lines = new List<string> { "ds3Id\tname\tkind\thow\tdsrTemplate\ttemplateName\tdsrId\tdsrModel\ttemplateModel\tds3Model\tresult\tnotes\tds3Cat\tds3Motion\tbehaviourTemplate" };
        var newRows = new List<PARAM.Row>();
        int ported = 0, same = 0, unmapped = 0, failed = 0;
        // families already handed out stay (saves carry the ids); new weapons (the DLC ones, 2026-11-09) take the next k
        var prevK = Rows(PrevDsr("weapons.tsv")).Where(r => r["result"] is "ok" or "pending" && int.TryParse(r["dsrId"], out _))
            .ToDictionary(r => int.Parse(r["ds3Id"]), r => (int.Parse(r["dsrId"]) - FamilyBase) / 1000);
        int k = prevK.Count == 0 ? 0 : prevK.Values.Max() + 1;
        foreach (var (d3, name) in ds3Rows)
        {
            int cat = I(d3, "weaponCategory"), motion = I(d3, "wepmotionCategory");
            string kind = cat == 12 ? "shield" : "weapon";
            if (byName.TryGetValue(Survey.Norm(name), out var own))
            {
                lines.Add($"{d3.ID}\t{name}\t{kind}\tsame weapon in DSR\t{own.ID}\t{msg.Get(11, own.ID)}\t{own.ID}\t{I(own, "equipModelId")}\t\t{I(d3, "equipModelId")}\tsame\t\t{I(d3, "weaponCategory")}\t{I(d3, "wepmotionCategory")}");
                same++; continue;
            }
            if (cat == 12 && motion == 49) { lines.Add($"{d3.ID}\t{name}\ttorch\tskip: DSR has no torch weapon\t\t\t\t\t\t\tskip\t"); continue; }
            if (d3.ID == 110000) continue;   // Fists

            // DS3 files curved greatswords (Old Wolf, Exile, Carthus) under curved swords; DSR's (Server, Murakumo) use
            // the greatsword moveset 25 in class 3
            bool curvedGreat = cat == 3 && motion == 28 && Get(d3, "weight") >= 7 && I(d3, "isDualBlade") == 0;
            int m = curvedGreat ? 25 : motionMap.GetValueOrDefault(motion, -1), c = catMap.GetValueOrDefault(cat, -1);
            var list = dsrBases.Where(r => m >= 0 ? I(r, "wepmotionCategory") == m : I(r, "weaponCategory") == c).ToList();
            if (list.Any(r => I(r, "weaponCategory") == c)) list = list.Where(r => I(r, "weaponCategory") == c).ToList();
            if (motion == 45 && list.Any(r => I(r, "spAtkcategory") == 83)) list = list.Where(r => I(r, "spAtkcategory") == 83).ToList();   // greatbows: DSR's Dragonslayer Greatbow set
            // casting tools: sorcery (DS3 and DSR enableMagic), miracles (enableMiracle), pyromancy (DS3 enablePyromancy = DSR enableSorcery)
            (int, int, int) Casts3(PARAM.Row r) => (I(r, "enableMagic"), I(r, "enableMiracle"), I(r, "enablePyromancy"));
            (int, int, int) CastsR(PARAM.Row r) => (I(r, "enableMagic"), I(r, "enableMiracle"), I(r, "enableSorcery"));
            if (list.Any(r => CastsR(r) != (0, 0, 0)) && Casts3(d3) is var cs && cs != (0, 0, 0))
            {
                var matching = list.Where(r => CastsR(r) == cs).ToList();
                if (matching.Count == 0) matching = list.Where(r => (cs.Item1 == 1 && I(r, "enableMagic") == 1) || (cs.Item1 == 0 && cs.Item2 == 1 && I(r, "enableMiracle") == 1)).ToList();
                if (matching.Count > 0) list = matching;
            }
            string how = curvedGreat ? "curved greatsword → 25" : m >= 0 ? $"moveset {motion}→{m}" : $"class {cat}→{c}";
            // 2026-12-01 rule: the shield set is a BEHAVIOUR template only (BehaviourFields); the family and its numbers come from the class pick
            string setWhy = "";
            var behaviourList = list.Count > 0 ? ShieldSet(d3, list, out setWhy) : list;
            if (list.Count == 0) { lines.Add($"{d3.ID}\t{name}\t{kind}\tUNMAPPED cat {cat} motion {motion}\t\t\t\t\t\t\tskip\t"); unmapped++; continue; }
            bool inf = Ds3Infusable(d3);
            double weight = Get(d3, "weight") * ratio["weight"];
            // the class's usual R2 set (DSR gives whole classes an spAtkcategory, e.g. 51 for curved greatswords); others are uniques
            PARAM.Row Pick(List<PARAM.Row> l) { int u = l.GroupBy(r => I(r, "spAtkcategory")).OrderByDescending(g => g.Count()).First().Key;
                return l.OrderBy(r => I(r, "spAtkcategory") == u ? 0 : 1).ThenBy(r => DsrInfusable(r) == inf ? 0 : 1).ThenBy(r => Math.Abs(Get(r, "weight") - weight)).First(); }
            var template = Pick(list);
            var behaviour = behaviourList == list ? template : Pick(behaviourList);
            if (behaviour != template) how += setWhy + $" (behaviour from {behaviour.ID}, numbers from {template.ID})";

            int kk = prevK.TryGetValue(d3.ID, out int pk) ? pk : k++;
            int family = FamilyBase + 1000 * kk, model = ModelBase + kk;
            int tModel = I(template, "equipModelId"), ds3Model = I(d3, "equipModelId");
            string tName = msg.Get(11, template.ID);
            var notes = new List<string>();
            try
            {
                string src = Program.Data("ds3", "parts", $"wp_a_{ds3Model:0000}.partsbnd.dcx");
                string outPart = OutDsr("parts", $"WP_A_{model:D4}.partsbnd.dcx");
                if (!PartDone($"WP_A_{model:D4}.partsbnd.dcx", ConverterVersions.DsrWeaponModel))
                {
                    if (Program.OutOfTime) { lines.Add($"{d3.ID}\t{name}\t{kind}\t{how}\t{template.ID}\t{tName}\t{family}\t{model}\t{tModel}\t{ds3Model}\tpending\t\t{cat}\t{motion}"); continue; }
                    AtomicFile.WriteAllBytes(outPart, DsrWeaponModel.Convert(src, Path.Combine(partsDir, $"WP_A_{tModel:D4}.partsbnd.dcx"), tModel, model, notes));
                }
            }
            catch (Exception e) { notes.Add("model FAILED: " + e.Message + "; template's model used"); model = tModel; failed++; }

            // the family: every template row at its offset, numbers from DS3
            var values = Fields.ToDictionary(f => f.Dsr, f => f.Dsr.StartsWith("proper") ? Math.Min(99, Ds3Value(d3, f)) : f.Dsr.StartsWith("correct") ? Math.Round(Ds3Value(d3, f)) : Ds3Value(d3, f));
            var fam = Family(weapons, template, family, name, model, values, (I(d3, "enableMagic"), I(d3, "enableMiracle"), I(d3, "enablePyromancy")));
            if (behaviour != template) foreach (var fr in fam) BehaviourFields.Copy(behaviour, fr, BehaviourFields.Dsr);
            newRows.AddRange(fam);
            // the text family (weapon type line, level and infusion names) follows the behaviour template: it names the class
            msg.CloneFamily(behaviour.ID, family, msg.Get(11, behaviour.ID), name, DsrMsg.Caption(ds3Text.GetDs3(25, d3.ID)));
            lines.Add($"{d3.ID}\t{name}\t{kind}\t{how}\t{template.ID}\t{tName}\t{family}\t{model}\t{tModel}\t{ds3Model}\tok\t{string.Join("; ", notes)}\t{cat}\t{motion}\t{(behaviour != template ? behaviour.ID : "")}");
            ported++;
        }

        // test shops (--test-shops 1): Andre, the Giant Blacksmith, then the Undead Merchant
        dsr["ShopLineupParam"].Rows.RemoveAll(r => I(r, "equipType") == 0 && I(r, "equipId") >= FamilyBase && I(r, "equipId") < FamilyBase + 500_000);
        var shopRows = new List<(int, int, int, string)>();
        foreach (var l in lines.Skip(1).Select(l => l.Split('\t')).Where(c => c[10] == "ok"))
            shopRows.Add((int.Parse(l[6]), 0, DsrShop.Price(dsr["ShopLineupParam"], int.Parse(l[4]), 0, l[2] == "shield" ? 2500 : 3000), l[1]));
        if (Program.TestShops)
        {
            var shopLog = DsrShop.Add(dsr["ShopLineupParam"], shopRows, (1400, 1499, "Andre"), (6200, 6299, "Giant Blacksmith"), (1100, 1199, "Undead Merchant - Male"));
            File.WriteAllLines(OutDsr("weapon-shops.tsv"), shopLog);
        }
        foreach (var f in paramBnd.Files)
            if (Path.GetFileNameWithoutExtension(f.Name.Replace('\\', '/')) == "ShopLineupParam") f.Bytes = dsr["ShopLineupParam"].Write();

        weapons.Rows.AddRange(newRows);
        weapons.Rows = weapons.Rows.OrderBy(r => r.ID).ToList();
        foreach (var f in paramBnd.Files)
            if (Path.GetFileNameWithoutExtension(f.Name.Replace('\\', '/')) == "EquipParamWeapon") f.Bytes = weapons.Write();
        Directory.CreateDirectory(OutDsr("param", "GameParam"));
        AtomicFile.Save(OutDsr("param", "GameParam", "GameParam.parambnd.dcx"), t => paramBnd.Write(t));
        msg.Write(OutDsr("msg", "ENGLISH", "item.msgbnd.dcx"));
        File.WriteAllLines(OutDsr("weapons.tsv"), lines);
        File.WriteAllLines(OutDsr("weapon-ratios.tsv"), ratio.Select(kv => $"{kv.Key}\t{kv.Value:0.###}")
            .Concat(motionMap.Select(kv => $"motion {kv.Key}\t{kv.Value}")).Concat(catMap.Select(kv => $"category {kv.Key}\t{kv.Value}")));
        int pending = lines.Count(l => l.Contains("\tpending\t"));
        Console.WriteLine($"DSR weapons: {ported} new ({failed} on the template's model), {same} already in DSR, {unmapped} unmapped{(pending > 0 ? $", {pending} models left for the next run" : "")} → {OutDsr()}");
        return pending > 0 ? 3 : 0;
    }

    /// <summary>The template's family (base + infusion rows at their offsets) as a new family: the base takes
    /// <paramref name="values"/> (DSR field → value); infusion rows scale the template's by new/template base (attack the
    /// template lacks by total attack); requirements as the base; casting flags (sorcery, miracle, pyromancy) on casting tools.</summary>
    public static List<PARAM.Row> Family(PARAM weapons, PARAM.Row template, int family, string name, int model, Dictionary<string, double> values, (int Sorc, int Mir, int Pyro) casts)
    {
        var rows = new List<PARAM.Row>();
        var nBase = Clone(weapons, template, family, name);
        foreach (var (f, v) in values) Set(nBase, f, v);
        double tSum = Attack.Sum(a => Get(template, a)), nSum = Attack.Sum(a => Get(nBase, a));
        foreach (var t in weapons.Rows.Where(r => r.ID >= template.ID && r.ID < template.ID + 1000).ToList())
        {
            var row = t.ID == template.ID ? nBase : Clone(weapons, t, family + (t.ID - template.ID), name);
            if (t.ID != template.ID)
                foreach (var f in values.Keys)
                {
                    if (f.StartsWith("proper")) { Set(row, f, Get(nBase, f)); continue; }
                    double tb = Get(template, f), ti = Get(t, f);
                    double v = tb > 0 ? ti * Get(nBase, f) / tb : f.StartsWith("attack") && tSum > 0 ? ti * nSum / tSum : ti;
                    Set(row, f, f.StartsWith("correct") ? Math.Round(v) : v);
                }
            Set(row, "equipModelId", model);
            if (I(t, "enableMagic") + I(t, "enableMiracle") + I(t, "enableSorcery") > 0)
            { Set(row, "enableMagic", casts.Sorc); Set(row, "enableMiracle", casts.Mir); Set(row, "enableSorcery", casts.Pyro); }
            foreach (var o in Enumerable.Range(0, 16).Select(i => i == 0 ? "originEquipWep" : $"originEquipWep{i}"))
                if (I(row, o) is int oid && oid >= template.ID && oid < template.ID + 1000) Set(row, o, family + (oid - template.ID));
            rows.Add(row);
        }
        return rows;
    }
}

/// <summary>DSR item text (msg\ENGLISH\item.msgbnd.dcx, BND3 of FMGs).</summary>
public sealed class DsrMsg
{
    readonly BND3 bnd;
    readonly Dictionary<int, FMG> fmgs = new();

    public DsrMsg(string path)
    {
        bnd = BND3.Read(path);
        foreach (var f in bnd.Files) fmgs[f.ID] = FMG.Read(f.Bytes);
    }

    public IEnumerable<int> Ids => fmgs.Keys;

    /// <summary>The FMGs a spell's text lives in (goods 10/20/24 and DLC 111/110/100, magic 14/28/29 and DLC 118/105).
    /// Spell ids (3000-5999) are also NPC ids in 18/119 and hair ids in 12/117, so a spell must never write elsewhere:
    /// copying the template's entry in every FMG renamed Ornstein, Gwyn and the Four Kings (2026-10-30).</summary>
    public static readonly int[] SpellFmgs = [10, 14, 20, 24, 28, 29, 100, 105, 110, 111, 118];

    public string Get(int fmg, int id) => fmgs.TryGetValue(fmg, out var f) && f.Entries.FirstOrDefault(e => e.ID == id) is { Text: { } t } ? t.Trim() : "";

    public void Set(int fmg, int id, string text)
    {
        var f = fmgs[fmg];
        if (f.Entries.FirstOrDefault(e => e.ID == id) is { } e) e.Text = text; else f.Entries.Add(new FMG.Entry(id, text));
    }

    /// <summary>Copies every entry of [from, from+1000) in every FMG to [to, ...), names swapped; long descriptions
    /// ("Weapon type: ..." headers) take <paramref name="caption"/> after the header when given.</summary>
    public void CloneFamily(int from, int to, string oldName, string newName, string caption)
    {
        foreach (var (id, f) in fmgs)
            foreach (var e in f.Entries.Where(e => e.ID >= from && e.ID < from + 1000 && e.Text != null).ToList())
            {
                string text = oldName != "" ? e.Text.Replace(oldName, newName) : e.Text;
                int blank = text.IndexOf("\n\n", StringComparison.Ordinal);
                if (caption != "" && blank > 0 && text.StartsWith("Weapon type", StringComparison.Ordinal)) text = text[..(blank + 2)] + caption;
                Set(id, to + (e.ID - from), text);
            }
    }

    /// <summary>A DS3 caption for DSR's description box: the weapon-art ("Skill:") paragraph dropped (DSR has none),
    /// paragraphs wrapped at 42 characters as DSR's own descriptions are.</summary>
    public static string Caption(string ds3)
    {
        var paras = ds3.Replace("\r", "").Split("\n\n").Select(p => p.Trim()).Where(p => p != "" && !p.StartsWith("Skill:", StringComparison.Ordinal));
        return string.Join("\n\n", paras.Select(p =>
        {
            var lines = new List<string>(); string line = "";
            foreach (string w in p.Replace('\n', ' ').Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                if (line.Length > 0 && line.Length + 1 + w.Length > 42) { lines.Add(line); line = w; }
                else line = line.Length == 0 ? w : line + " " + w;
            }
            if (line != "") lines.Add(line);
            return string.Join("\n", lines);
        }));
    }

    public void Write(string path)
    {
        foreach (var f in bnd.Files) { var fmg = fmgs[f.ID]; fmg.Entries = fmg.Entries.OrderBy(e => e.ID).ToList(); f.Bytes = fmg.Write(); }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        AtomicFile.Save(path, t => bnd.Write(t));
    }
}

/// <summary>
/// DSR shop rows (ShopLineupParam). A merchant's talk script opens one id range, OBSERVED as hundreds blocks
/// (Undead Merchant 1100.., Andre 1400.., Giant Blacksmith 6200..; vanilla fills at most 1100-1134 etc.); INFERRED that
/// each opens its whole block (x00-x99), so new rows take the free ids of those blocks in order.
/// equipType: 0 weapon, 1 armour, 2 ring, 3 goods (spells are sold as goods).
/// </summary>
public static class DsrShop
{
    /// <summary>strip-dsr-shops: takes every GearPort merchant row out of out/dsr's GameParam (weapons 7,000,000+,
    /// armour 8,000,000+, spells whose goods row is named "GearPort ..."), leaving the gear itself.</summary>
    public static int Strip()
    {
        string paramPath = DsrWeapons.OutDsr("param", "GameParam", "GameParam.parambnd.dcx");
        if (!File.Exists(paramPath)) { Console.Error.WriteLine($"no {paramPath}"); return 1; }
        var paramBnd = BND3.Read(paramPath);
        var dsr = GameParams.LoadDsr(paramPath, Program.Paths["smithbox"]);
        var goods = dsr["EquipParamGoods"];
        int removed = dsr["ShopLineupParam"].Rows.RemoveAll(r => (I(r, "equipType"), I(r, "equipId")) switch
        {
            (0, >= 7_000_000 and < 8_000_000) or (1, >= 8_000_000 and < 9_000_000) => true,
            (3, var id) => goods[id]?.Name?.StartsWith("GearPort ") == true,
            _ => false,
        });
        foreach (var f in paramBnd.Files)
            if (Path.GetFileNameWithoutExtension(f.Name.Replace('\\', '/')) == "ShopLineupParam") f.Bytes = dsr["ShopLineupParam"].Write();
        AtomicFile.Save(paramPath, t => paramBnd.Write(t));
        Console.WriteLine($"DSR: {removed} GearPort merchant rows removed → {paramPath}");
        return 0;
    }

    public static List<string> Add(PARAM shop, IEnumerable<(int Id, int Type, int Value, string Name)> items, params (int From, int To, string Merchant)[] blocks)
    {
        var log = new List<string>();
        var free = blocks.SelectMany(b => Enumerable.Range(b.From, b.To - b.From + 1).Where(id => shop[id] == null).Select(id => (Id: id, b.Merchant))).GetEnumerator();
        var template = shop.Rows.First(r => I(r, "equipType") == 0);
        foreach (var it in items)
        {
            if (!free.MoveNext()) { log.Add($"{it.Id}\t{it.Name}\tno free shop row"); continue; }
            var row = Clone(shop, template, free.Current.Id, $"[{free.Current.Merchant}] {it.Name}");
            Set(row, "equipId", it.Id); Set(row, "equipType", it.Type); Set(row, "value", it.Value);
            Set(row, "mtrlId", -1); Set(row, "eventFlag", -1); Set(row, "qwcId", -1); Set(row, "sellQuantity", -1);
            shop.Rows.Add(row);
            log.Add($"{it.Id}\t{it.Name}\t{free.Current.Merchant} row {free.Current.Id}\t{it.Value}");
        }
        shop.Rows = shop.Rows.OrderBy(r => r.ID).ToList();
        return log;
    }

    /// <summary>What a vanilla shop asks for the item, else <paramref name="fallback"/>.</summary>
    public static int Price(PARAM shop, int id, int type, int fallback) =>
        shop.Rows.FirstOrDefault(r => I(r, "equipId") == id && I(r, "equipType") == type) is { } r ? I(r, "value") : fallback;
}
