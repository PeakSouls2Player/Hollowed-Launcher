using System.Numerics;
using Lordran.Tools.Textures;
using SoulsFormats;
using static GearPort.Cells;

namespace GearPort;

/// <summary>
/// port-dsr-ds2-weapons: every DS2 SotFS player weapon and shield into DSR, after the DS3 steps (reads and rewrites
/// out\dsr). Same shape as port-dsr-weapons, with DS2 as the source:
/// <list type="bullet">
/// <item>Skipped: DS2 weapons DSR has under the same English name, and those already ported from DS3 (one copy each).</item>
/// <item>Template: the DSR moveset (wepmotionCategory) and class that DS2's weaponTypeId maps to on the shared weapons
/// (majority), then the class's usual spAtkcategory and the nearest weight.</item>
/// <item>Ids: families 7,500,000 + 1000·k, models WP_A_(3500 + k).</item>
/// <item>Numbers: DS2 +0 attack (WeaponReinforceParam minimum*, dark folded into magic), guard (physical/magic/fire/
/// thunder), stability, weight × the median DSR/DS2 ratio over the shared weapons; requirements as they are; scaling
/// (DS2 curves have no letter grades) stays the template's.</item>
/// <item>Model (OBSERVED: DS2's Claymore wp_1820 is DSR's WP_A_0266 with X and Z swapped): DS2 weapons lie across Z,
/// DSR's across X: (x, y, z) → (z, y, −x); shields share DSR's frame. DS2 textures: _d as is, _n DXT5nm (X = A, Y = G)
/// → BC5, the packed _s (R = intensity) → a grey specular colour.</item>
/// <item>Text: DS2's itemname / detailedexplanation (ids = item ids).</item>
/// </list>
/// </summary>
public static class DsrFromDs2
{
    public const int FamilyBase = 7_500_000, ModelBase = 3500;

    public static int Weapons()
    {
        string paramPath = DsrWeapons.OutDsr("param", "GameParam", "GameParam.parambnd.dcx"), msgPath = DsrWeapons.OutDsr("msg", "ENGLISH", "item.msgbnd.dcx");
        if (!File.Exists(paramPath)) { Console.Error.WriteLine("run port-dsr-weapons first"); return 1; }
        var ds2 = GameParams.LoadDs2(Program.Paths["ds2-reg"], Program.Paths["smithbox"]);
        var (names2, desc2) = Ds2Text();
        var paramBnd = BND3.Read(paramPath);
        var dsr = GameParams.LoadDsr(paramPath, Program.Paths["smithbox"]);
        var msg = new DsrMsg(msgPath);
        var weapons = dsr["EquipParamWeapon"];
        weapons.Rows.RemoveAll(r => r.ID >= FamilyBase && r.ID < 8_000_000);   // a rerun starts from no DS2 weapons
        dsr["ShopLineupParam"].Rows.RemoveAll(r => I(r, "equipType") == 0 && I(r, "equipId") >= FamilyBase && I(r, "equipId") < 8_000_000);
        string partsDir = DsrWeapons.DsrData("parts"), outParts = DsrWeapons.OutDsr("parts");

        var dsrBases = weapons.Rows.Where(r => r.ID % 1000 == 0 && r.ID < 2_000_000 && msg.Get(11, r.ID) is var n && n != "" && !n.StartsWith('[') && I(r, "weaponCategory") is not (13 or 14))
            .Where(r => File.Exists(Path.Combine(partsDir, $"WP_A_{I(r, "equipModelId"):D4}.partsbnd.dcx"))).ToList();
        var byName = dsrBases.GroupBy(r => Survey.Norm(msg.Get(11, r.ID))).ToDictionary(g => g.Key, g => g.First());
        var fromDs3 = File.Exists(DsrWeapons.OutDsr("weapons.tsv"))
            ? File.ReadLines(DsrWeapons.OutDsr("weapons.tsv")).Skip(1).Select(l => l.Split('\t')).Where(c => c.Length > 10 && c[10] == "ok").Select(c => Survey.Norm(c[1])).ToHashSet() : new HashSet<string>();

        string Name(PARAM.Row item) => names2.TryGetValue(item.ID, out var s) && s != "" ? s : ds2.RowName("ItemParam", item.ID);
        var players = ds2["ItemParam"].Rows
            .Where(r => (r.ID < 6_000_000 || r.ID is >= 11_000_000 and < 12_000_000) && I(r, "weaponParamId") > 0)
            .Select(r => (Item: r, W: ds2["WeaponParam"][I(r, "weaponParamId")]))
            .Where(t => t.W != null && ds2["WeaponReinforceParam"][I(t.W, "weaponReinforceId")] != null)
            .Select(t => (t.Item, W: t.W!, R: ds2["WeaponReinforceParam"][I(t.W!, "weaponReinforceId")]!, Name: Name(t.Item)))
            .Where(t => t.Name != "" && t.Name != "UNKNOWN" && !t.Name.Contains('?') && I(t.W, "weaponTypeId") > 0).GroupBy(t => Survey.Norm(t.Name)).Select(g => g.First()).ToList();

        var pairs = players.Where(p => byName.ContainsKey(Survey.Norm(p.Name))).Select(p => (p.W, p.R, D: byName[Survey.Norm(p.Name)])).ToList();
        var typeMap = pairs.GroupBy(p => I(p.W, "weaponTypeId")).ToDictionary(g => g.Key,
            g => g.GroupBy(p => (I(p.D, "wepmotionCategory"), I(p.D, "weaponCategory"))).OrderByDescending(x => x.Count()).First().Key);
        // DS2 types with no shared weapon: the shared type of the same family (weaponTypeId / 10)
        var familyMap = pairs.GroupBy(p => I(p.W, "weaponTypeId") / 10).ToDictionary(g => g.Key,
            g => g.GroupBy(p => (I(p.D, "wepmotionCategory"), I(p.D, "weaponCategory"))).OrderByDescending(x => x.Count()).First().Key);
        // Rules/ds2-dsr-weapon-types.tsv: DS2 types no shared weapon covers (or covers wrongly)
        var rules = WeaponMap.Tsv(Path.Combine(AppContext.BaseDirectory, "Rules", "ds2-dsr-weapon-types.tsv")).Skip(1)
            .ToDictionary(c => int.Parse(c[0]), c => (Motion: int.Parse(c[1]), Category: int.Parse(c[2]), Casts: c.Length > 3 ? c[3] : ""));
        double Median(IEnumerable<double> xs, double fallback) { var a = xs.Where(x => double.IsFinite(x) && x > 0).Order().ToArray(); return a.Length < 5 ? fallback : a[a.Length / 2]; }
        double atk = Median(pairs.Select(p => Get(p.D, "attackBasePhysics") / Get(p.R, "minimumPhysical")), 1);
        double weightR = Median(pairs.Select(p => Get(p.D, "weight") / Get(p.W, "weight")), 1);
        double stab = Median(pairs.Select(p => Get(p.D, "staminaGuardDef") / Get(p.R, "stabilityRate0")), 1);
        var guards = new[] { ("physGuardCutRate", "physical"), ("magGuardCutRate", "magic"), ("fireGuardCutRate", "fire"), ("thunGuardCutRate", "thunder") };
        var guardR = guards.ToDictionary(g => g.Item1, g => Median(pairs.Select(p => Get(p.D, g.Item1) / Get(p.R, g.Item2)), 1));
        Console.WriteLine($"DS2 → DSR calibration on {pairs.Count} shared weapons: attack ×{atk:0.###}, weight ×{weightR:0.###}, stability ×{stab:0.###}");

        Directory.CreateDirectory(outParts);
        var lines = new List<string> { "ds2Item\tname\tkind\thow\tdsrTemplate\ttemplateName\tdsrId\tdsrModel\ttemplateModel\tds2Model\tresult\tnotes\tbehaviourTemplate" };
        var newRows = new List<PARAM.Row>();
        var shopRows = new List<(int, int, int, string)>();
        int ported = 0, same = 0, unmapped = 0, failed = 0, pending = 0;
        var prevK = DsrWeapons.Rows(DsrWeapons.PrevDsr("ds2-weapons.tsv")).Where(r => r["result"] is "ok" or "pending" && int.TryParse(r["dsrId"], out _))
            .GroupBy(r => int.Parse(r["ds2Item"])).ToDictionary(g => g.Key, g => (int.Parse(g.First()["dsrId"]) - FamilyBase) / 1000);
        int k = prevK.Count == 0 ? 0 : prevK.Values.Max() + 1;
        bool QuickParry(PARAM.Row w2) => ds2["WeaponActionCategoryParam"][I(w2, "weaponActionCategoryId")] is { } wac
            && ds2["WeaponAttackMotionParam"][I(wac, "atkIdSingle1HandStrong1st")] is { } wam && I(wam, "attackAnim") == 44010290;
        foreach (var (item, w, r, name) in players.OrderBy(p => p.Item.ID))
        {
            if (byName.ContainsKey(Survey.Norm(name))) { same++; continue; }
            if (fromDs3.Contains(Survey.Norm(name))) { lines.Add($"{item.ID}\t{name}\t\tfrom DS3 already\t\t\t\t\t\t\tskip\t"); continue; }
            int type = I(w, "weaponTypeId");
            string casts = "";
            if (rules.TryGetValue(type, out var rule)) casts = rule.Casts;
            var mc = rule != default ? (rule.Motion, rule.Category) : default;
            if (rule == default && !typeMap.TryGetValue(type, out mc) && !familyMap.TryGetValue(type / 10, out mc))
            { lines.Add($"{item.ID}\t{name}\t\tUNMAPPED type {type}\t\t\t\t\t\t\tskip\t"); unmapped++; continue; }
            var list = dsrBases.Where(x => I(x, "wepmotionCategory") == mc.Item1 && I(x, "weaponCategory") == mc.Item2).ToList();
            if (list.Count == 0) list = dsrBases.Where(x => I(x, "wepmotionCategory") == mc.Item1).ToList();
            if (casts == "" && name.Contains("Greatbow")) casts = "spatk=83";
            // 2026-12-01 rule: behaviour-only keys pick a BEHAVIOUR template (BehaviourFields); the family and its numbers
            // stay the class pick's. "var=N": DSR shields of behaviour variation N (4801 = DSR's small shields); "bspatk=N":
            // DSR's set N. DS2's quick parry (the small-shield parry animation 44010290 on the shield's L2 / 1H Strong slot:
            // Buckler, Magic Shield, Manikin Shield, Phoenix Parma, Transgressor's Leather Shield) is the Buckler / Target set 91.
            var bKeys = casts.Split(';', StringSplitOptions.RemoveEmptyEntries).Where(p => p.StartsWith("var=") || p.StartsWith("bspatk=")).ToList();
            if (mc.Item2 == 12 && QuickParry(w)) bKeys.Add("bspatk=91");
            casts = string.Join(";", casts.Split(';', StringSplitOptions.RemoveEmptyEntries).Where(p => !p.StartsWith("var=") && !p.StartsWith("bspatk=")));
            if (casts.StartsWith("spatk=")) { int sp = int.Parse(casts[6..]); if (list.Any(x => I(x, "spAtkcategory") == sp)) list = list.Where(x => I(x, "spAtkcategory") == sp).ToList(); casts = ""; }
            if (casts != "" && list.Where(x => I(x, casts == "sorc" ? "enableMagic" : casts == "mir" ? "enableMiracle" : "enableSorcery") == 1).ToList() is { Count: > 0 } casting) list = casting;
            var bList = list;
            foreach (string part in bKeys)
            {
                bool isVar = part.StartsWith("var="); int v = int.Parse(part[(part.IndexOf('=') + 1)..]);
                var f = bList.Where(x => I(x, isVar ? "behaviorVariationId" : "spAtkcategory") == v).ToList();
                if (f.Count > 0) bList = f;
            }
            double weight = Get(w, "weight") * weightR;
            PARAM.Row Pick(List<PARAM.Row> l) { int u = l.GroupBy(x => I(x, "spAtkcategory")).OrderByDescending(g => g.Count()).First().Key;
                return l.OrderBy(x => I(x, "spAtkcategory") == u ? 0 : 1).ThenBy(x => Math.Abs(Get(x, "weight") - weight)).First(); }
            var template = Pick(list);
            var behaviour = bList == list ? template : Pick(bList);
            bool shield = I(template, "weaponCategory") == 12;
            int kk = prevK.TryGetValue(item.ID, out int pk) ? pk : k++;
            int family = FamilyBase + 1000 * kk, model = ModelBase + kk, tModel = I(template, "equipModelId"), ds2Model = I(w, "weaponModelId");
            string tName = msg.Get(11, template.ID), kind = shield ? "shield" : "weapon";
            var notes = new List<string>();
            try
            {
                string outPart = Path.Combine(outParts, $"WP_A_{model:D4}.partsbnd.dcx");
                if (!DsrWeapons.PartDone(Path.GetFileName(outPart), new[] { ConverterVersions.DsrFromDs2, ConverterVersions.DsrWeaponModel, ConverterVersions.DsrFromDs2Weapons }.Max()))
                {
                    if (Program.OutOfTime) { pending++; lines.Add($"{item.ID}\t{name}\t{kind}\t\t{template.ID}\t{tName}\t{family}\t{model}\t{tModel}\t{ds2Model}\tpending\t"); continue; }
                    AtomicFile.WriteAllBytes(outPart, Model(ds2Model, Path.Combine(partsDir, $"WP_A_{tModel:D4}.partsbnd.dcx"), tModel, model, notes));
                }
            }
            catch (Exception e) { notes.Add("model FAILED: " + e.Message + "; template's model used"); model = tModel; failed++; }

            double magic = Get(r, "minimumMagic") + Get(r, "minimumDark");
            var values = new Dictionary<string, double>
            {
                ["weight"] = Math.Round(weight, 1), ["attackBasePhysics"] = Get(r, "minimumPhysical") * atk, ["attackBaseMagic"] = magic * atk,
                ["attackBaseFire"] = Get(r, "minimumFire") * atk, ["attackBaseThunder"] = Get(r, "minimumThunder") * atk,
                ["properStrength"] = Math.Min(99, Get(w, "requiredStrength")), ["properAgility"] = Math.Min(99, Get(w, "requiredDexterity")),
                ["properMagic"] = Math.Min(99, Get(w, "requiredIntelligence")), ["properFaith"] = Math.Min(99, Get(w, "requiredFaith")),
                ["staminaGuardDef"] = Get(r, "stabilityRate0") * stab,
            };
            foreach (var (gd, g2) in guards) values[gd] = Math.Clamp(Get(r, g2) * guardR[gd], 0, 100);
            if (I(template, "enableMagic") + I(template, "enableMiracle") + I(template, "enableSorcery") > 0)
                foreach (string a in DsrWeapons.Attack) values.Remove(a);   // catalysts keep the template's bash
            var fam = DsrWeapons.Family(weapons, template, family, name, model, values, (I(template, "enableMagic"), I(template, "enableMiracle"), I(template, "enableSorcery")));
            if (behaviour != template) { foreach (var fr in fam) BehaviourFields.Copy(behaviour, fr, BehaviourFields.Dsr); notes.Add($"behaviour from {behaviour.ID}, numbers from {template.ID}"); }
            newRows.AddRange(fam);
            msg.CloneFamily(behaviour.ID, family, msg.Get(11, behaviour.ID), name, desc2.TryGetValue(item.ID, out var d) ? DsrMsg.Caption(d) : "");   // text follows the behaviour template (class name)
            shopRows.Add((family, 0, DsrShop.Price(dsr["ShopLineupParam"], template.ID, 0, shield ? 2500 : 3000), name));
            lines.Add($"{item.ID}\t{name}\t{kind}\ttype {type}→{mc.Item1}/{mc.Item2}\t{template.ID}\t{tName}\t{family}\t{model}\t{tModel}\t{ds2Model}\tok\t{string.Join("; ", notes)}\t{(behaviour != template ? behaviour.ID : "")}");
            ported++;
        }
        File.WriteAllLines(DsrWeapons.OutDsr("ds2-weapons.tsv"), lines);
        if (pending > 0) { Console.WriteLine($"DS2 weapons → DSR: {pending} models left for the next run"); return 3; }

        if (Program.TestShops)
            File.WriteAllLines(DsrWeapons.OutDsr("ds2-weapon-shops.tsv"), DsrShop.Add(dsr["ShopLineupParam"], shopRows,
                (1400, 1499, "Andre"), (6200, 6299, "Giant Blacksmith"), (1100, 1199, "Undead Merchant - Male"), (1500, 1599, "Domhnall of Zena"), (6300, 6399, "Vamos"), (6100, 6199, "Darkstalker Kaathe")));
        weapons.Rows.AddRange(newRows);
        weapons.Rows = weapons.Rows.OrderBy(x => x.ID).ToList();
        foreach (var f in paramBnd.Files)
        {
            string n = Path.GetFileNameWithoutExtension(f.Name.Replace('\\', '/'));
            if (n is "EquipParamWeapon" or "ShopLineupParam") f.Bytes = dsr[n].Write();
        }
        AtomicFile.Save(paramPath, t => paramBnd.Write(t));
        msg.Write(msgPath);
        Console.WriteLine($"DS2 weapons → DSR: {ported} new ({failed} on the template's model), {same} already in DSR, {unmapped} unmapped → {DsrWeapons.OutDsr("ds2-weapons.tsv")}");
        return 0;
    }

    public const int ArmorIdBase = 8_500_000, ArmorModelBase = 3500;

    /// <summary>
    /// port-dsr-ds2-armor: every DS2 armour piece DSR lacks (and DS3 did not bring), after port-dsr-ds2-weapons. As
    /// port-dsr-armor, with DS2's part binders (one .flv, a TPF per texture, no display groups) and DS2's player rig
    /// (bd_1060_m's skeleton; its bone names are DS1's) as the source. Ids 8,500,000 + 10,000·set + 1000·slot, models
    /// 3500 + set. Numbers: the shared DSR piece of the same slot nearest in DS2 physical defence and weight is the
    /// template; defences and resistances scale by DS2 source ÷ template (ArmorReinforceParam min*), weight likewise.
    /// </summary>
    public static int Armor()
    {
        string paramPath = DsrWeapons.OutDsr("param", "GameParam", "GameParam.parambnd.dcx"), msgPath = DsrWeapons.OutDsr("msg", "ENGLISH", "item.msgbnd.dcx");
        if (!File.Exists(paramPath)) { Console.Error.WriteLine("run port-dsr-weapons first"); return 1; }
        var ds2 = GameParams.LoadDs2(Program.Paths["ds2-reg"], Program.Paths["smithbox"]);
        var (names2, desc2) = Ds2Text();
        var paramBnd = BND3.Read(paramPath);
        var dsr = GameParams.LoadDsr(paramPath, Program.Paths["smithbox"]);
        var msg = new DsrMsg(msgPath);
        var protectors = dsr["EquipParamProtector"];
        // ids 8,500,000 up to port-dsr-armor's high sets (12,000,000)
        static bool Ours(int id) => id >= ArmorIdBase && id < DsrArmor.HighBase;
        protectors.Rows.RemoveAll(r => Ours(r.ID));
        dsr["ShopLineupParam"].Rows.RemoveAll(r => I(r, "equipType") == 1 && Ours(I(r, "equipId")));
        string partsDir = DsrWeapons.DsrData("parts"), outParts = DsrWeapons.OutDsr("parts"), ds2Parts = Path.Combine(Program.Paths["data"], "ds2", "model", "parts");
        Directory.CreateDirectory(outParts);

        var dsrPieces = protectors.Rows.Where(r => r.ID % 1000 == 0 && r.ID >= 10000 && r.ID < 7_000_000 && I(r, "equipModelId") > 0
            && msg.Get(12, r.ID) is var n && n != "" && !n.StartsWith('[')).ToList();
        var byName = dsrPieces.GroupBy(r => Survey.Norm(msg.Get(12, r.ID))).ToDictionary(g => g.Key, g => g.First());
        PARAM.Row? Same(string name)
        {
            if (byName.TryGetValue(Survey.Norm(name), out var hit)) return hit;
            foreach (var cls in ArmorMap.PieceWords)
                foreach (string w in cls.Where(w => name.EndsWith(" " + w, StringComparison.OrdinalIgnoreCase)))
                    foreach (string alt in cls.Where(a => a != w))
                        if (byName.TryGetValue(Survey.Norm(name[..^w.Length] + alt), out hit)) return hit;
            return null;
        }
        int DsrSlot(PARAM.Row r) => I(r, "headEquip") != 0 ? 0 : I(r, "bodyEquip") != 0 ? 1 : I(r, "armEquip") != 0 ? 2 : 3;
        var fromDs3 = File.Exists(DsrWeapons.OutDsr("armor.tsv"))
            ? File.ReadLines(DsrWeapons.OutDsr("armor.tsv")).Skip(1).Select(l => l.Split('\t')).Where(c => c.Length > 3 && c[3] == "ok").Select(c => Survey.Norm(c[1])).ToHashSet() : new HashSet<string>();

        var pieces = ds2["ItemParam"].Rows.Where(r => I(r, "armorParamId") > 0 && r.ID < 30_000_000)
            .Select(r => (Item: r, A: ds2["ArmorParam"][I(r, "armorParamId")], Name: names2.GetValueOrDefault(r.ID, "")))
            .Where(t => t.A != null && t.Name != "" && !t.Name.Contains('?') && I(t.A!, "modelId") is > 0 and (< 4000 or > 4999) && I(t.A!, "armorCategory") is >= 1 and <= 4)
            .Select(t => (t.Item, A: t.A!, R: ds2["ArmorReinforceParam"][I(t.A!, "armorReinforceId")], t.Name)).Where(t => t.R != null)
            .GroupBy(t => Survey.Norm(t.Name)).Select(g => g.First()).OrderBy(t => t.Item.ID).ToList();
        var shared = pieces.Select(p => (p.A, R: p.R!, D: Same(p.Name))).Where(p => p.D != null && DsrSlot(p.D) == I(p.A, "armorCategory") - 1).Select(p => (p.A, p.R, D: p.D!)).ToList();

        var skelBnd = BND4.Read(Path.Combine(ds2Parts, "body", "bd_1060_m.bnd"));
        var ds2Full = FLVER2.Read(skelBnd.Files.First(f => f.Name.EndsWith(".flv", StringComparison.OrdinalIgnoreCase)).Bytes);
        var ds2Skel = new FLVER2 { Nodes = ds2Full.Nodes.Take(ds2Full.Nodes.FindIndex(x => x.Name.StartsWith("BD_", StringComparison.OrdinalIgnoreCase))).ToList() };
        var dsrSkel = FLVER2.Read(BND3.Read(DsrWeapons.DsrData("chr", "c0000.chrbnd.dcx")).Files.First(f => f.ID == 200).Bytes);
        var rig = new Ds2Armor.Rig(ds2Skel, dsrSkel.Nodes);
        var frame = rig.FrameCheck();
        Console.WriteLine($"DS2 → DSR rig frame check: {frame.Bones} bones, worst {frame.Worst} {frame.MaxDeg:0.00}°");
        string[] prefix = ["HD", "BD", "AM", "LG"], folder = ["head", "body", "arm", "leg"], templates = ["HD_A_9200", "BD_A_9200", "AM_A_9200", "LG_M_9200"];
        (string Ds2, string Dsr)[] defs = [("Physical", "defensePhysics"), ("Slash", "defenseSlash"), ("Strike", "defenseBlow"), ("Thrust", "defenseThrust"), ("Magic", "defenseMagic"),
            ("Fire", "defenseFire"), ("Thunder", "defenseThunder"), ("Poison", "resistPoison"), ("Bleeding", "resistBlood"), ("Curse", "resistCurse")];

        // sets already handed out keep their number (saves carry the ids). 2026-11-09: every DS2 piece is its own DSR item
        // (Michael 2026-11-08), so pieces DSR or the DS3 port have under the same name are ported too
        var setOf = new Dictionary<int, int>();
        foreach (var pr in DsrWeapons.Rows(DsrWeapons.PrevDsr("ds2-armor.tsv")).Where(r => r["result"] is "ok" or "pending" && int.TryParse(r["dsrId"], out _)))
            if (ds2["ItemParam"][int.Parse(pr["ds2Item"])] is { } pi && ds2["ArmorParam"][I(pi, "armorParamId")] is { } pa)
                setOf.TryAdd(I(pa, "modelId"), (int.Parse(pr["dsrId"]) - ArmorIdBase) / 10_000);
        int nextSet = setOf.Count == 0 ? 0 : setOf.Values.Max() + 1;
        var lines = new List<string> { "ds2Item\tname\tslot\tresult\tdsrId\tdsrModel\tgender\ttemplate\tnotes" };
        var newRows = new List<PARAM.Row>();
        var shopItems = new List<(int, int, int, string)>();
        int ok = 0, same = 0, failed = 0, pending = 0;
        foreach (var (item, a, r, name) in pieces)
        {
            int slot = I(a, "armorCategory") - 1;
            if (Same(name) is not null || fromDs3.Contains(Survey.Norm(name))) same++;
            int ds2Model = I(a, "modelId");
            if (!setOf.TryGetValue(ds2Model, out int set)) setOf[ds2Model] = set = nextSet++;
            if (ArmorIdBase + 10_000 * (set + 1) > DsrArmor.HighBase) throw new InvalidOperationException("DS2 armour sets reached port-dsr-armor's high range");
            int id = ArmorIdBase + 10_000 * set + 1000 * slot, model = ArmorModelBase + set, gender = 0;
            var t = shared.Where(s => DsrSlot(s.D) == slot)
                .OrderBy(s => Math.Abs(Get(s.R, "minPhysical") - Get(r!, "minPhysical")) + Math.Abs(Get(s.A, "weight") - Get(a, "weight")) * 3).First();
            var notes = new List<string>();
            try
            {
                // a sex whose binder has no mesh (Velstadt's female helm) leaves the other as the one (A) part
                var have = new[] { "m", "f" }.Where(g => DsrArmor.HasMesh(Path.Combine(ds2Parts, folder[slot], $"{prefix[slot].ToLowerInvariant()}_{ds2Model}_{g}.bnd"))).ToList();
                if (have.Count == 0) throw new FileNotFoundException($"no DS2 part {prefix[slot]}_{ds2Model}_? with a mesh");
                gender = have.Count == 2 ? 3 : 0;
                foreach (string g in have)
                {
                    string part = $"{prefix[slot]}_{(have.Count == 2 ? g.ToUpperInvariant() : "A")}_{model:D4}";
                    if (DsrWeapons.PartDone(part + "_M.partsbnd.dcx", ConverterVersions.DsrFromDs2)) continue;
                    if (Program.OutOfTime) { pending++; throw new TimeoutException(); }
                    var bnds = DsrArmor.ConvertDs2(Path.Combine(ds2Parts, folder[slot], $"{prefix[slot].ToLowerInvariant()}_{ds2Model}_{g}.bnd"),
                        Path.Combine(partsDir, templates[slot] + ".partsbnd.dcx"), templates[slot], part, slot, rig, dsrSkel, notes);
                    AtomicFile.WriteAllBytes(Path.Combine(outParts, part + ".partsbnd.dcx"), bnds.Main);
                    AtomicFile.WriteAllBytes(Path.Combine(outParts, part + "_M.partsbnd.dcx"), bnds.M);
                }
            }
            catch (TimeoutException) { lines.Add($"{item.ID}\t{name}\t{slot}\tpending\t{id}\t{model}"); continue; }
            catch (Exception e) { notes.Add($"model FAILED: {e.Message}; the template's model"); failed++; model = I(t.D, "equipModelId"); gender = I(t.D, "equipModelGender"); }

            var row = Clone(protectors, t.D, id, name);
            Set(row, "equipModelId", model); Set(row, "equipModelGender", gender);
            foreach (var o in Enumerable.Range(0, 16).Select(i => i == 0 ? "originEquipPro" : $"originEquipPro{i}"))
                if (I(row, o) is int oid && oid >= t.D.ID && oid < t.D.ID + 1000) Set(row, o, id + (oid - t.D.ID));
            foreach (var (d2, dr) in defs)
                if (Get(t.R, "min" + d2) > 0) Set(row, dr, Math.Round(Get(t.D, dr) * Get(r!, "min" + d2) / Get(t.R, "min" + d2)));
            if (Get(t.A, "weight") > 0) Set(row, "weight", Math.Round(Get(t.D, "weight") * Get(a, "weight") / Get(t.A, "weight"), 1));
            newRows.Add(row);
            msg.CloneFamily(t.D.ID, id, msg.Get(12, t.D.ID), name, "");
            if (desc2.TryGetValue(item.ID, out var d) && DsrMsg.Caption(d) is var caption && caption != "")
                foreach (int f in new[] { 26, 108 }) if (msg.Get(f, t.D.ID) != "" || f == 26) msg.Set(f, id, "\n" + caption);
            shopItems.Add((id, 1, DsrShop.Price(dsr["ShopLineupParam"], t.D.ID, 1, 1500), name));
            lines.Add($"{item.ID}\t{name}\t{slot}\tok\t{id}\t{model}\t{gender}\t{t.D.ID} {msg.Get(12, t.D.ID)}\t{string.Join("; ", notes)}");
            ok++;
        }
        File.WriteAllLines(DsrWeapons.OutDsr("ds2-armor.tsv"), lines);
        if (pending > 0) { Console.WriteLine($"DS2 armour → DSR: {pending} parts left for the next run"); return 3; }
        protectors.Rows.AddRange(newRows);
        protectors.Rows = protectors.Rows.OrderBy(x => x.ID).ToList();
        if (Program.TestShops)
            File.WriteAllLines(DsrWeapons.OutDsr("ds2-armor-shops.tsv"), DsrShop.Add(dsr["ShopLineupParam"], shopItems,
                (1600, 1699, "Patches"), (1700, 1799, "Shiva of the East"), (5300, 5399, "Crestfallen Merchant"), (6400, 6499, "Marvellous Chester"), (6500, 6599, "Elizabeth"), (6600, 6699, "Hawkeye Gough")));
        foreach (var f in paramBnd.Files)
        {
            string n = Path.GetFileNameWithoutExtension(f.Name.Replace('\\', '/'));
            if (n is "EquipParamProtector" or "ShopLineupParam") f.Bytes = dsr[n].Write();
        }
        AtomicFile.Save(paramPath, t => paramBnd.Write(t));
        msg.Write(msgPath);
        Console.WriteLine($"DS2 armour → DSR: {ok} new pieces on {setOf.Count} sets ({failed} without a model), {same} already in DSR → {DsrWeapons.OutDsr("ds2-armor.tsv")}");
        return failed > 0 ? 2 : 0;
    }

    /// <summary>
    /// port-dsr-ds2-spells: the DS2 spells DSR lacks (and DS3 did not bring), after port-dsr-spells; as port-dsr-spells with
    /// Rules/ds2-dsr-spell-templates.tsv. Requirements (intelligence, faith) and slots (equipSlotNum) as DS2 has them;
    /// casts = template casts × DS2 casts ÷ the DS2 casts of the template's DS2 namesake, clamped 0.5-1.5×.
    /// </summary>
    public static int Spells()
    {
        string paramPath = DsrWeapons.OutDsr("param", "GameParam", "GameParam.parambnd.dcx"), msgPath = DsrWeapons.OutDsr("msg", "ENGLISH", "item.msgbnd.dcx");
        if (!File.Exists(paramPath)) { Console.Error.WriteLine("run port-dsr-weapons first"); return 1; }
        var ds2 = GameParams.LoadDs2(Program.Paths["ds2-reg"], Program.Paths["smithbox"]);
        var (names2, desc2) = Ds2Text();
        var paramBnd = BND3.Read(paramPath);
        var dsr = GameParams.LoadDsr(paramPath, Program.Paths["smithbox"]);
        var msg = new DsrMsg(msgPath);
        var magic = dsr["Magic"]; var goods = dsr["EquipParamGoods"]; var shop = dsr["ShopLineupParam"];
        magic.Rows.RemoveAll(r => r.Name?.StartsWith("GearPort DS2 ") == true);
        goods.Rows.RemoveAll(r => r.Name?.StartsWith("GearPort DS2 ") == true);
        shop.Rows.RemoveAll(r => I(r, "equipType") == 3 && goods[I(r, "equipId")] == null && I(r, "equipId") is >= 3000 and < 6000);

        var dsrByName = magic.Rows.Where(r => r.ID < 10000 && msg.Get(14, r.ID) != "").GroupBy(r => Survey.Norm(msg.Get(14, r.ID))).ToDictionary(g => g.Key, g => g.First());
        var spells = ds2["SpellParam"].Rows.Select(r => (Row: r, Name: names2.GetValueOrDefault(r.ID, ""))).Where(t => t.Name != "" && !t.Name.Contains('?'))
            .GroupBy(t => Survey.Norm(t.Name)).Select(g => g.First()).ToList();
        var ds2ByName = spells.ToDictionary(t => Survey.Norm(t.Name), t => t.Row);
        string rulesPath = Path.Combine(AppContext.BaseDirectory, "Rules", "ds2-dsr-spell-templates.tsv");
        var rules = File.Exists(rulesPath) ? WeaponMap.Tsv(rulesPath).Skip(1).ToDictionary(c => Survey.Norm(c[0]), c => c[1]) : new();
        var casts = File.Exists(rulesPath) ? DsrSpells.CastRules(rulesPath) : new();

        var standard = File.Exists(Path.Combine(AppContext.BaseDirectory, "Rules", "spell-standard.tsv")) ? SpellStandard.Load() : new();
        var lines = new List<string> { "ds2Id\tname\tresult\tdsrId\ttemplate\tnotes" };
        var shopItems = new Dictionary<int, List<(int, int, int, string)>>();
        int ok = 0, same = 0, missing = 0;
        foreach (var (src, name) in spells.OrderBy(t => t.Row.ID))
        {
            if (dsrByName.ContainsKey(Survey.Norm(name))) { same++; continue; }
            if (name is "No Item" or "No Spell") continue;
            if (!rules.TryGetValue(Survey.Norm(name), out string? tName) || !dsrByName.TryGetValue(Survey.Norm(tName), out var t))
            { lines.Add($"{src.ID}\t{name}\tno template\t\t\tcategory {I(src, "spellCategory")}"); missing++; continue; }
            int block = t.ID / 1000 * 1000, id = block;
            while (id < block + 1000 && (magic[id] != null || goods[id] != null)) id += 10;
            if (id >= block + 1000) { lines.Add($"{src.ID}\t{name}\tno free id\t\t{t.ID} {tName}\t"); missing++; continue; }
            var m = Clone(magic, t, id, "GearPort DS2 " + name);
            Set(m, "requirementIntellect", I(src, "intelligence")); Set(m, "requirementFaith", I(src, "faith"));
            string castNote = DsrSpells.Cast(m, casts, dsrByName, name);
            Set(m, "slotLength", Math.Max(1, I(src, "equipSlotNum")));
            string note = "";
            if (ds2ByName.TryGetValue(Survey.Norm(tName), out var t2) && I(t2, "usageCountLv1") > 0 && I(src, "usageCountLv1") > 0)
            {
                double k = Math.Clamp(Get(src, "usageCountLv1") / Get(t2, "usageCountLv1"), 0.5, 1.5);
                Set(m, "maxQuantity", Math.Max(1, Math.Round(Get(t, "maxQuantity") * k)));
                note = $"casts {I(t, "maxQuantity")}→{I(m, "maxQuantity")}";
            }
            if ((standard.FirstOrDefault(e => e.Ds2 == src.ID) ?? standard.FirstOrDefault(e => Survey.Norm(e.Name) == Survey.Norm(name))) is { } st)
            { Set(m, "slotLength", st.Slots); Set(m, "maxQuantity", st.Casts); note = $"standard: slots {st.Slots}, casts {st.Casts}"; }
            // stock DSR spells take 1 or 2 slots (2026-11-04 verify-dsr-spells: DS2 Climax came in with 4)
            if (I(m, "slotLength") > 2) { note += $"; slots {I(m, "slotLength")} -> 2 (DSR's largest)"; Set(m, "slotLength", 2); }
            // 2026-11-11 (cast kit r9): the template's covenant lock came along. Darkmoon Blade 5910 casts only in the Darkmoon
            // covenant (vowType8 alone), so Dark Weapon 5450 and Resonant Weapon 5480 were refused to everyone else in DSR while a
            // vanilla weapon buff (Magic Weapon) cast from the same hands. DS2 spells have no covenant lock: every vowType on.
            string vowNote = DsrSpells.OpenCovenants(m);
            if (vowNote.Length > 0) note += (note.Length > 0 ? "; " : "") + vowNote;
            magic.Rows.Add(m);
            // magicId = the port's Magic row (it kept the template's, so the goods row attuned and cast the template spell) and
            // refId -1 as on every vanilla spell goods row (2026-11-05 p9; see DsrSpells)
            if (goods[t.ID] is { } tg) { var g = Clone(goods, tg, id, "GearPort DS2 " + name); Set(g, "refId", -1); if (Has(g, "magicId")) Set(g, "magicId", id); goods.Rows.Add(g); }
            string caption = desc2.TryGetValue(src.ID, out var d) ? DsrMsg.Caption(d) : "";
            foreach (int f in DsrMsg.SpellFmgs.Where(msg.Ids.Contains))
            {
                string text = msg.Get(f, t.ID);
                if (text == "") continue;
                msg.Set(f, id, text == tName ? name : text.Contains('\n') && caption != "" ? caption : text.Replace(tName, name));
            }
            (shopItems.TryGetValue(block, out var l) ? l : shopItems[block] = new()).Add((id, 3, DsrShop.Price(shop, t.ID, 3, 2000), name));
            lines.Add($"{src.ID}\t{name}\tok\t{id}\t{t.ID} {tName}\treq int {I(m, "requirementIntellect")} fth {I(m, "requirementFaith")}, slots {I(m, "slotLength")}; {note}{castNote}");
            ok++;
        }
        magic.Rows = magic.Rows.OrderBy(r => r.ID).ToList();
        goods.Rows = goods.Rows.OrderBy(r => r.ID).ToList();
        if (Program.TestShops)
        {
            var log = new List<string>();
            foreach (var (block, items) in shopItems)
                log.AddRange(block switch
                {
                    3000 => DsrShop.Add(shop, items, (2000, 2099, "Griggs of Vinheim"), (5000, 5099, "Griggs of Vinheim - Logan in DA"), (2200, 2299, "Dusk of Oolacile")),
                    4000 => DsrShop.Add(shop, items, (3000, 3099, "Laurentius"), (3400, 3499, "Quelana of Izalith"), (3200, 3299, "Eingyi")),
                    _ => DsrShop.Add(shop, items, (4000, 4099, "Petrus of Thorolund"), (4200, 4299, "Rhea of Thorolund"), (4400, 4499, "Oswald of Carim")),
                });
            File.WriteAllLines(DsrWeapons.OutDsr("ds2-spell-shops.tsv"), log);
        }
        foreach (var f in paramBnd.Files)
        {
            string n = Path.GetFileNameWithoutExtension(f.Name.Replace('\\', '/'));
            if (n is "Magic" or "EquipParamGoods" or "ShopLineupParam") f.Bytes = dsr[n].Write();
        }
        AtomicFile.Save(paramPath, t => paramBnd.Write(t));
        msg.Write(msgPath);
        File.WriteAllLines(DsrWeapons.OutDsr("ds2-spells.tsv"), lines);
        Console.WriteLine($"DS2 spells → DSR: {ok} new, {same} already in DSR, {missing} without a template → {DsrWeapons.OutDsr("ds2-spells.tsv")}");
        return 0;
    }

    /// <summary>DS2 item names and long descriptions (menu\text\english\itemname.fmg, detailedexplanation.fmg; id = item id).</summary>
    public static (Dictionary<int, string> Names, Dictionary<int, string> Descriptions) Ds2Text()
    {
        string dir = Path.Combine(Program.Paths["data"], "ds2", "menu", "text", "english");
        Dictionary<int, string> Read(string f) => File.Exists(Path.Combine(dir, f))
            ? FMG.Read(Path.Combine(dir, f)).Entries.Where(e => !string.IsNullOrWhiteSpace(e.Text)).GroupBy(e => e.ID).ToDictionary(g => g.Key, g => g.First().Text.Trim()) : new();
        return (Read("itemname.fmg"), Read("detailedexplanation.fmg"));
    }

    /// <summary>DS2 wp_/sd_NNNN_m.bnd → a DSR WP_A part on the template's binder.</summary>
    internal static byte[] Model(int ds2Model, string templateParts, int templateModel, int modelId, List<string> notes)
    {
        string root = Path.Combine(Program.Paths["data"], "ds2", "model", "parts");
        string wp = Path.Combine(root, "weapon", $"wp_{ds2Model}_m.bnd"), sd = Path.Combine(root, "shield", $"sd_{ds2Model}_m.bnd");
        bool shield = !File.Exists(wp);
        string path = shield ? sd : wp;
        if (!File.Exists(path)) throw new FileNotFoundException($"no DS2 model wp/sd_{ds2Model}_m.bnd");
        var bnd = BND4.Read(path);
        var src = FLVER2.Read(bnd.Files.First(f => f.Name.EndsWith(".flv", StringComparison.OrdinalIgnoreCase)).Bytes);
        if (src.Meshes.Sum(m => m.Vertices.Count) == 0) throw new InvalidDataException("DS2 model has no mesh");
        var tex = bnd.Files.Where(f => f.Name.EndsWith(".tpf", StringComparison.OrdinalIgnoreCase)).SelectMany(f => TPF.Read(f.Bytes).Textures)
            .GroupBy(t => t.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var sets = new List<((byte[] Bytes, byte Format) D, byte[] N, (byte[] Bytes, byte Format) S)>();
        foreach (var m in src.Materials)
        {
            TPF.Texture? Find(string param) => m.Textures.FirstOrDefault(t => t.ParamName == param) is { } t && !string.IsNullOrEmpty(t.Path)
                && tex.TryGetValue(Path.GetFileNameWithoutExtension(t.Path.Replace('\\', '/')), out var x) ? x : null;
            var a = Find("g_DiffuseTexture"); var n = Find("g_BumpmapTexture"); var s = Find("g_SpecularTexture");
            if (a == null) notes.Add($"material {m.Name}: no albedo, grey");
            sets.Add((a != null ? DsrWeaponModel.Color(a.Bytes) : DsrWeaponModel.GreyD, n != null ? Normal(n.Bytes) : DsrWeaponModel.FlatN, s != null ? Specular(s.Bytes) : DsrWeaponModel.GreyS));
        }
        // 2026-11-17: DS2 models its staves and some chimes head-up (+Y: cast point 200 at +0.39..+1.04) where DSR's catalysts
        // run head-down (-Y: Sorcerer's Catalyst WP_A_0910 tip 100 at the -0.53 end, glow points 206 along it), so these
        // were held upside down, tip and glow on the butt. A DS2 model whose business end (200, else trail tip 161) lies
        // above the grip is also turned 180 degrees about X: (x, y, z) -> (z, -y, x), still a rotation. Catalysts only.
        var end = src.Dummies.FirstOrDefault(d => d.ReferenceID == 200 && MathF.Abs(d.Position.Y) > 0.05f)
                  ?? src.Dummies.FirstOrDefault(d => d.ReferenceID == 161 && MathF.Abs(d.Position.Y) > 0.05f);
        // only on DSR's catalyst templates (WP_A_09xx): DS2 crossbows and twinblades also carry an end above the grip
        bool headUp = !shield && templateModel / 100 == 9 && end != null && end.Position.Y > 0;
        if (headUp) notes.Add("turned head-down (DS2 head-up model)");
        // 2026-11-17 (Michael: "The bone fists should look like they're being worn as the player's hands"): DS2 fists and claws
        // are modelled in their own frame (attach dummy 1 forward -Y, up -X; FistFrame), so the sword turn laid them a quarter
        // turn off: knuckles/claws pointing out of the back of the hand instead of forward. They take (x, y, z) -> (z, -x, -y),
        // which maps DS2's Caestus onto DSR's exactly; dummies past the template's mesh keep their distance beyond it.
        bool fist = !shield && !headUp && FistFrame.IsDs2Fist(src);
        if (fist) notes.Add("DS2 fist frame: knuckles forward (z, -x, -y)");
        return DsrWeaponModel.Build(src, sets, shield ? p => p : headUp ? p => new Vector3(p.Z, -p.Y, p.X) : fist ? FistFrame.FromDs2 : p => new Vector3(p.Z, p.Y, -p.X), templateParts, templateModel, modelId, fist);
    }

    /// <summary>DS2 DXT5nm (X = A, Y = G) → BC5 (X = R, Y = G).</summary>
    public static byte[] Normal(byte[] dds)
    {
        var img = DsrWeaponModel.Capped(dds);
        for (int i = 0; i < img.Pixels.Length; i++) img.Pixels[i] = new Rgba(img.Pixels[i].A, img.Pixels[i].G, 0, 255);
        return Dds.Encode(img, BcFormat.BC5);
    }

    /// <summary>DS2's packed specular (R intensity 0..70, G gloss) → a grey specular colour (R × 2).</summary>
    public static (byte[] Bytes, byte Format) Specular(byte[] dds)
    {
        var img = DsrWeaponModel.Capped(dds);
        for (int i = 0; i < img.Pixels.Length; i++) { byte v = (byte)Math.Min(255, img.Pixels[i].R * 2); img.Pixels[i] = new Rgba(v, v, v, 255); }
        return (Dds.Encode(img, BcFormat.BC1), 0);
    }
}
