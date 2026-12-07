using SoulsFormats;
using static GearPort.Cells;

namespace GearPort.Ds1ToDs3;

/// <summary>
/// port-ds3-from-ds1-params [--infusions 1]: the EquipParamWeapon row of every "new" weapon/shield/catalyst/ammo in
/// out/ds3/ds1-to-ds3-weapons.tsv, written into a fresh out/ds3/Data0.bdt (started from the input regulation, encrypted
/// like Bonfire's), plus out/ds3/weapon-rows.tsv (log) and out/ds3/text-weapons.tsv (names and descriptions for the msg).
/// Numbers are DS1's, calibrated on the weapons both games have under the same name (DS1 row ↔ DS3 row, the "shared"
/// lines of the map), the way GearPort's DS3→DS2 and Echoes' DS1→DS2 ports do:
/// <list type="bullet">
/// <item>Clone of the DS3 template (moveset wepmotionCategory/spAtkCategory, hitbox dummies, weapon art, sounds,
/// menus, icon); DS1's own: model, weight, durability, requirements (same stat scale), name and description.</item>
/// <item>Attack per element (physical, magic, fire, lightning, stamina), scaling per stat, guard % per element, stability
/// and durability = DS1 × the median DS3/DS1 ratio over the shared pairs of the same kind (melee, shield, catalyst,
/// ranged, ammo; all pairs when a kind has fewer than 3). DS1 has no dark or luck: dark attack and luck scaling 0, dark
/// guard = the template's dark guard × our/the template's physical guard.</item>
/// <item>Upgrade path: the DS3 reinforceTypeId / reinforceShopCategory / materialSetId most shared weapons of the same
/// DS1 reinforceTypeId use (DS1 +15 titanite, +5 twinkling, +5 dragon scale …), else the template's.</item>
/// <item>Status on hit (DS1 spEffectBehaviorId → bleed/poison/toxic/curse buildup): the DS3 on-hit SpEffect vanilla
/// weapons use for that status whose buildup is nearest DS1's × the status ratio. DS1 passives (residentSpEffectId)
/// are not ported (logged). Template VFX/passive effects are cleared.</item>
/// <item>Infusion: DS3 looks infusions up as id + 100·k rows. Without --infusions those rows are not written and
/// disableGemAttr = 1 (the Blacksmith offers no infusion); with --infusions 1 each template infusion row is cloned
/// with our numbers × the template's infused/base ratios (≈15 rows per weapon: regulation size, see the notes).</item>
/// </list>
/// </summary>
public static class WeaponParams
{
    static readonly (string Ds1, string Ds3)[] Atk =
        [("attackBasePhysics", "atkBasePhysics"), ("attackBaseMagic", "atkBaseMagic"), ("attackBaseFire", "atkBaseFire"), ("attackBaseThunder", "atkBaseThunder"), ("attackBaseStamina", "atkBaseStamina")];
    static readonly (string Ds1, string Ds3)[] Correct =
        [("correctStrength", "correctStrength"), ("correctAgility", "correctAgility"), ("correctMagic", "corretMagic"), ("correctFaith", "corretFaith")];
    static readonly (string Ds1, string Ds3)[] Guard =
        [("physGuardCutRate", "physGuardCutRate"), ("magGuardCutRate", "magGuardCutRate"), ("fireGuardCutRate", "fireGuardCutRate"), ("thunGuardCutRate", "thunGuardCutRate"),
         ("staminaGuardDef", "staminaGuardDef")];
    static readonly (string Ds1, string Ds3)[] Proper =
        [("properStrength", "properStrength"), ("properAgility", "properAgility"), ("properMagic", "properMagic"), ("properFaith", "properFaith")];
    static readonly string[] Status = ["poizonAttackPower", "diseaseAttackPower", "bloodAttackPower", "curseAttackPower"];

    sealed record Pair(PARAM.Row D1, PARAM.Row D3, string Kind);

    public static int Run()
    {
        bool infusions = Program.Paths.GetValueOrDefault("infusions") == "1";
        var ds1 = Ds3From1.LoadDs1();
        var t1 = Ds3From1.Ds1Text();
        var reg = Ds3Regulation.Open(fresh: true);
        var w3 = reg["EquipParamWeapon"];
        var map = new Ds3From1.Table(Map.WeaponsTsv);
        // rerunnable: our whole weapon block goes first
        int removed = w3.Rows.RemoveAll(r => Ids.InWeapons(r.ID));

        var pairs = map.Rows.Where(c => c[map["result"]] == "shared").Select(c => new Pair(ds1["EquipParamWeapon"][int.Parse(c[map["ds1Id"]])]!, w3[int.Parse(c[map["ds3Id"]])]!, c[map["kind"]]))
            .Where(p => p.D1 != null && p.D3 != null).ToList();
        IEnumerable<Pair> Basis(string kind) => pairs.Count(p => p.Kind == kind) >= 3 ? pairs.Where(p => p.Kind == kind) : pairs.Where(p => p.Kind != "ammo");
        // a field with fewer than 3 pairs in the kind uses all non-ammo pairs, then its fallback field (elements → physical,
        // magic/faith scaling → strength): a ratio from one pair (DS1's only magic melee weapon) is not a calibration
        int N(IEnumerable<Pair> b, string f1, string f3) => b.Count(p => Get(p.D1, f1) > 0 && Get(p.D3, f3) > 0);
        double Ratio(string kind, string f1, string f3)
        {
            foreach (var b in new[] { Basis(kind), pairs.Where(p => p.Kind != "ammo") })
                if (N(b, f1, f3) >= 3) return Ds3From1.Median(b.Where(p => Get(p.D1, f1) > 0 && Get(p.D3, f3) > 0).Select(p => Get(p.D3, f3) / Get(p.D1, f1)));
            return f3 switch
            {
                "atkBaseMagic" or "atkBaseFire" or "atkBaseThunder" => Ratio(kind, "attackBasePhysics", "atkBasePhysics"),
                "corretMagic" or "corretFaith" => Ratio(kind, "correctStrength", "correctStrength"),
                _ => 1,
            };
        }
        var calib = new List<string> { "kind\tfield\tratio DS3/DS1\tpairs" };
        foreach (string kind in new[] { "melee", "shield", "catalyst", "ranged", "ammo", "lantern" })
            foreach (var (f1, f3) in Atk.Concat(Correct).Concat(Guard).Append(("weight", "weight")).Append(("durability", "durability")))
                calib.Add($"{kind}\t{f3}\t{Ratio(kind, f1, f3):0.###}\t{Basis(kind).Count(p => Get(p.D1, f1) > 0 && Get(p.D3, f3) > 0)}");

        // upgrade path per DS1 reinforceTypeId: the DS3 one most shared weapons with it use
        var upgrade = pairs.GroupBy(p => I(p.D1, "reinforceTypeId")).ToDictionary(g => g.Key, g => g.GroupBy(p => (I(p.D3, "reinforceTypeId"), I(p.D3, "reinforceShopCategory"), I(p.D3, "materialSetId")))
            .OrderByDescending(x => x.Count()).First().Key);
        foreach (var (k1, v) in upgrade) calib.Add($"upgrade\tDS1 reinforceTypeId {k1}\tDS3 reinforceTypeId {v.Item1} shop {v.Item2} materialSet {v.Item3}\t{pairs.Count(p => I(p.D1, "reinforceTypeId") == k1)}");

        // status: DS3 on-hit effects vanilla weapons use, by status
        var sp1 = ds1["SpEffectParam"]; var sp3 = reg["SpEffectParam"];
        var ds3OnHit = w3.Rows.Where(r => r.ID < 40_000_000).SelectMany(r => new[] { I(r, "spEffectBehaviorId0"), I(r, "spEffectBehaviorId1"), I(r, "spEffectBehaviorId2") })
            .Where(id => id > 0).Distinct().Select(id => sp3[id]).OfType<PARAM.Row>().ToList();
        double StatusOf(GameParams? g, PARAM sp, PARAM.Row w, string field, string prefix) =>
            Enumerable.Range(0, 3).Select(i => I(w, $"spEffectBehaviorId{i}")).Where(id => id > 0).Select(id => sp[id]).OfType<PARAM.Row>().Sum(e => Get(e, field));
        var statusRatio = Status.ToDictionary(s => s, s => Ds3From1.Median(pairs.Select(p => (a: StatusOf(null, sp1, p.D1, s, ""), b: StatusOf(null, sp3, p.D3, s, ""))).Where(x => x.a > 0 && x.b > 0).Select(x => x.b / x.a), 1));
        foreach (var (s, v) in statusRatio) calib.Add($"status\t{s}\t{v:0.###}\t{pairs.Count(p => StatusOf(null, sp1, p.D1, s, "") > 0 && StatusOf(null, sp3, p.D3, s, "") > 0)}");

        var rows = new List<string> { "ds1Id\tname\tds3Id\tmodel\ttemplate\tatk(phys/mag/fire/thun)\tscaling(str/dex/int/fth)\treinforceTypeId\tinfusion rows\tnotes" };
        var text = new List<string> { "fmg\tid\ttext" };
        int added = 0, infusionRows = 0;
        foreach (var c in map.Rows.Where(c => c[map["result"]] == "new"))
        {
            var d1 = ds1["EquipParamWeapon"][int.Parse(c[map["ds1Id"]])]!;
            var t = w3[int.Parse(c[map["templateId"]])]!;
            int id = int.Parse(c[map["ds3Id"]]), model = int.Parse(c[map["ds3Model"]]);
            string name = c[map["name"]], kind = c[map["kind"]];
            var notes = new List<string>();
            var r = Ds3From1.AddRow(w3, t, id, name);
            Set(r, "equipModelId", model);
            foreach (var (f1, f3) in Atk) Set(r, f3, Math.Round(Get(d1, f1) * Ratio(kind, f1, f3)));
            Set(r, "atkBaseDark", 0);
            foreach (var (f1, f3) in Correct) Set(r, f3, Math.Round(Get(d1, f1) * Ratio(kind, f1, f3)));
            Set(r, "correctLuck", 0);
            foreach (var (f1, f3) in Proper) Set(r, f3, Get(d1, f1));
            Set(r, "properLuck", 0);
            foreach (var (f1, f3) in Guard) Set(r, f3, Math.Clamp(Math.Round(Get(d1, f1) * Ratio(kind, f1, f3), 1), 0, f3 == "staminaGuardDef" ? 999 : 100));
            Set(r, "darkGuardCutRate", Get(t, "physGuardCutRate") > 0 ? Math.Clamp(Math.Round(Get(t, "darkGuardCutRate") * Get(r, "physGuardCutRate") / Get(t, "physGuardCutRate"), 1), 0, 100) : Get(t, "darkGuardCutRate"));
            Set(r, "weight", Math.Round(Get(d1, "weight") * Ratio(kind, "weight", "weight"), 1));
            double dur = Math.Max(1, Math.Round(Get(d1, "durability") * Ratio(kind, "durability", "durability")));
            Set(r, "durability", dur); Set(r, "durailityMax", dur);
            if (upgrade.TryGetValue(I(d1, "reinforceTypeId"), out var up))
            {
                Set(r, "reinforceTypeId", up.Item1); Set(r, "reinforceShopCategory", up.Item2); Set(r, "materialSetId", up.Item3);
            }
            else notes.Add($"upgrade: no shared weapon with DS1 reinforceTypeId {I(d1, "reinforceTypeId")}, the template's");
            for (int i = 0; i <= 15; i++) if (I(r, $"originEquipWep{i}") == t.ID) Set(r, $"originEquipWep{i}", id);
            // the template's passive/visual effects are its own, not the DS1 weapon's
            for (int i = 0; i < 8; i++) Set(r, $"weaponVfx{i}", -1);
            for (int i = 0; i < 3; i++) Set(r, $"residentSpEffectId{i}", -1);
            for (int i = 0; i < 3; i++) Set(r, $"spEffectBehaviorId{i}", -1);
            // run 14: a lantern lights like DS3's Torch (23000000): its lit-state SpEffect (401, cycles 402) and its weapon VFX
            // (402000, 206). Without them the DS1 Skull Lantern gave no light in DS3 (Catacombs test, 2026-11-10).
            if (kind == "lantern" && w3[23000000] is { } torch)
            {
                Set(r, "residentSpEffectId0", I(torch, "residentSpEffectId0")); Set(r, "weaponVfx0", I(torch, "weaponVfx0")); Set(r, "weaponVfx4", I(torch, "weaponVfx4"));
                notes.Add("light from DS3 Torch 23000000 (residentSpEffectId0, weaponVfx0, weaponVfx4)");
            }
            if (Enumerable.Range(0, 3).Select(i => I(d1, i == 0 ? "residentSpEffectId" : $"residentSpEffectId{i}")).Any(x => x > 0)) notes.Add("DS1 passive effect (residentSpEffectId) not ported");
            // status on hit
            int slot = 0;
            foreach (string s in Status)
            {
                double v1 = StatusOf(null, sp1, d1, s, "");
                if (v1 <= 0) continue;
                double want = v1 * statusRatio[s];
                var best = ds3OnHit.Where(e => Get(e, s) > 0 && Status.Where(o => o != s).All(o => Get(e, o) <= 0)).OrderBy(e => Math.Abs(Get(e, s) - want)).FirstOrDefault();
                if (best == null) { notes.Add($"status {s} {v1}: no DS3 on-hit effect"); continue; }
                Set(r, $"spEffectBehaviorId{slot++}", best.ID);
                notes.Add($"status {s} DS1 {v1} → DS3 SpEffect {best.ID} ({Get(best, s)}, wanted {want:0})");
            }
            Set(r, "disableGemAttr", infusions ? I(t, "disableGemAttr") : 1);
            text.Add($"11\t{id}\t{name}");
            if (t1.Get(21, d1.ID) is { Length: > 0 } sd) text.Add($"21\t{id}\t{Esc(sd)}");
            if (t1.Get(25, d1.ID) is { Length: > 0 } ld) text.Add($"25\t{id}\t{Esc(ld)}");

            int inf = 0;
            if (infusions)
                for (int j = 1; j <= 15; j++)
                {
                    var ti = w3[t.ID + 100 * j];
                    if (ti == null) continue;
                    var ri = Ds3From1.AddRow(w3, ti, id + 100 * j, name);
                    foreach (var cell in r.Cells)
                    {
                        string f = cell.Def.InternalName;
                        if (f is "equipModelId" or "weight" or "durability" or "durailityMax" or "disableGemAttr" || f.StartsWith("proper") || f.StartsWith("originEquipWep"))
                            ri.Cells.First(x => x.Def.InternalName == f).Value = cell.Value;
                    }
                    foreach (var f in Atk.Select(a => a.Ds3).Concat(Correct.Select(x => x.Ds3)).Append("atkBaseDark").Append("correctLuck"))
                    {
                        double baseT = Get(t, f), infT = Get(ti, f);
                        double ours = Get(r, f);
                        // infused value = ours × the template's infused/base ratio; an element the infusion adds (base 0) takes
                        // the template's infused value × our/template physical
                        double v = baseT > 0 ? ours * infT / baseT : infT * (Get(t, "atkBasePhysics") > 0 ? Get(r, "atkBasePhysics") / Get(t, "atkBasePhysics") : 1);
                        Set(ri, f, Math.Round(v));
                    }
                    string prefix = Map.Ds3Name(Ds3From1.Ds3Text(), 11, ti.ID).Split(' ')[0];
                    text.Add($"11\t{id + 100 * j}\t{prefix} {name}");
                    inf++;
                }
            infusionRows += inf;
            // 2026-12-01: a behaviour template (map column behaviourId) gives only the behaviour fields (BehaviourFields)
            if (map.Head.Contains("behaviourId") && c.Length > map["behaviourId"] && int.TryParse(c[map["behaviourId"]], out int bId) && w3[bId] is { } bRow)
            {
                var changed = BehaviourFields.Copy(bRow, r, BehaviourFields.Ds3);
                foreach (var k2 in Enumerable.Range(1, 15)) if (w3[id + 100 * k2] is { } infRow) BehaviourFields.Copy(bRow, infRow, BehaviourFields.Ds3);
                notes.Add($"behaviour from {bId}: {string.Join(", ", changed)}");
            }
            rows.Add($"{d1.ID}\t{name}\t{id}\t{model}\t{t.ID} {c[map["templateName"]]}\t{I(r, "atkBasePhysics")}/{I(r, "atkBaseMagic")}/{I(r, "atkBaseFire")}/{I(r, "atkBaseThunder")}\t{I(r, "correctStrength")}/{I(r, "correctAgility")}/{I(r, "corretMagic")}/{I(r, "corretFaith")}\t{I(r, "reinforceTypeId")}\t{inf}\t{string.Join("; ", notes)}");
            added++;
        }
        reg.Save("EquipParamWeapon");
        File.WriteAllLines(Path.Combine(Ds3From1.OutDir, "weapon-rows.tsv"), rows);
        File.WriteAllLines(Path.Combine(Ds3From1.OutDir, "weapon-calibration.tsv"), calib);
        File.WriteAllLines(Path.Combine(Ds3From1.OutDir, "text-weapons.tsv"), text);
        Console.WriteLine($"DS1 weapons as DS3 rows: {added} base rows{(infusions ? $" + {infusionRows} infusion rows" : " (no infusion rows: disableGemAttr 1)")}, calibrated on {pairs.Count} shared weapons{(removed > 0 ? $", {removed} earlier rows replaced" : "")} → {Ds3From1.RegOut}");
        return 0;
    }

    /// <summary>FMG text in a one-line TSV cell.</summary>
    public static string Esc(string s) => s.Replace("\\", "\\\\").Replace("\r", "").Replace("\n", "\\n").Replace("\t", " ");
    public static string Unesc(string s) => s.Replace("\\n", "\n").Replace("\\\\", "\\");
}
