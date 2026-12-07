using SoulsFormats;
using static GearPort.Cells;

namespace GearPort;

/// <summary>
/// port-ds2-params: the DS2 rows for every "new" weapon of out/ds3-to-ds2-weapons.tsv (ItemParam → WeaponParam →
/// WeaponReinforceParam), written into a copy of the DS2 regulation (out/ds2/regulation.bnd, decrypted BND4) plus
/// out/ds2/weapon-rows.tsv and out/ds2/weapon-names.tsv for the text step.
/// Numbers follow Echoes of Lordran's DS1→DS2 rules (WeaponPorter), calibrated on the 84 weapons both games have
/// under the same name (DS3 row ↔ DS2 row):
/// <list type="bullet">
/// <item>Attack per element at +0 = DS3 base × median(DS2 minimumPhysical / DS3 atkBasePhysics); at max upgrade × the
/// template's own max/min growth. Unused elements repeat physical with rate 0, as vanilla does.</item>
/// <item>Scaling (statsAffectId): the shared weapon whose DS3 correctStrength/Agility/Magic/Faith is nearest, same DS2
/// weapon class first.</item>
/// <item>Guard % per element, stability (DS3 staminaGuardDef) and durability by the same median ratios.</item>
/// <item>Everything else (moveset, upgrade track and cost, hit radii, menus, icon) is the template's.</item>
/// </list>
/// </summary>
public static class Ds2WeaponParams
{
    static readonly (string Ds3, string Ds2)[] Elements =
        [("atkBasePhysics", "Physical"), ("atkBaseMagic", "Magic"), ("atkBaseThunder", "Thunder"), ("atkBaseFire", "Fire"), ("atkBaseDark", "Dark")];
    static readonly (string Ds3, string Ds2)[] Guards =
        [("physGuardCutRate", "physical"), ("magGuardCutRate", "magic"), ("thunGuardCutRate", "thunder"), ("fireGuardCutRate", "fire"), ("darkGuardCutRate", "dark")];

    public static int Run()
    {
        var ds3 = GameParams.LoadDs3(Program.Paths["ds3-reg"], Program.Paths["smithbox"]);
        var reg = BND4.Read(Program.Paths["ds2-reg"]);
        var ds2 = GameParams.LoadDs2(Program.Paths["ds2-reg"], Program.Paths["smithbox"]);
        var map = WeaponMap.Tsv(Path.Combine(Program.Paths["out"], "ds3-to-ds2-weapons.tsv")).Skip(1).ToList();
        int C(string name) => Array.IndexOf(File.ReadLines(Path.Combine(Program.Paths["out"], "ds3-to-ds2-weapons.tsv")).First().Split('\t'), name);
        int cId = C("ds3Id"), cName = C("name"), cHow = C("how"), cTemplate = C("templateItem"), cItem = C("ds2Item"), cModel = C("ds2Model"), cReinf = C("ds2Reinforce"), cKind = C("kind");

        var items = ds2["ItemParam"]; var weapons = ds2["WeaponParam"]; var reinforce = ds2["WeaponReinforceParam"];
        // calibration pairs: same English name in both games
        var pairs = map.Where(c => c[cHow].StartsWith("same weapon")).Select(c =>
        {
            var d3 = ds3["EquipParamWeapon"][int.Parse(c[cId])]!;
            var it = items[int.Parse(c[cTemplate])]!; var w = weapons[I(it, "weaponParamId")]!; var r = reinforce[I(w, "weaponReinforceId")]!;
            return (D3: d3, Item: it, W: w, R: r);
        }).ToList();
        double Median(IEnumerable<double> xs) { var a = xs.Where(x => double.IsFinite(x) && x > 0).Order().ToArray(); return a.Length == 0 ? 1 : a[a.Length / 2]; }
        double atkRatio = Median(pairs.Select(p => Get(p.R, "minimumPhysical") / Get(p.D3, "atkBasePhysics")));
        double durRatio = Median(pairs.Select(p => Get(p.W, "durability") / Get(p.D3, "durability")));
        double stabRatio = Median(pairs.Select(p => Get(p.R, "stabilityRate0") / Get(p.D3, "staminaGuardDef")));
        var guardRatio = Guards.ToDictionary(g => g.Ds2, g => Median(pairs.Select(p => Get(p.R, g.Ds2) / Get(p.D3, g.Ds3))));
        double priceRatio = Median(pairs.Select(p => Get(p.Item, "price") / Get(p.D3, "basicPrice")));
        Console.WriteLine($"calibration on {pairs.Count} shared weapons: atk ×{atkRatio:0.###}, durability ×{durRatio:0.###}, stability ×{stabRatio:0.###}, price ×{priceRatio:0.###}, guard " +
                          string.Join(" ", guardRatio.Select(g => $"{g.Key}×{g.Value:0.###}")));

        var rows = new List<string> { "ds3Id\tname\tds2Item\tds2Weapon\tds2Reinforce\tds2Model\ttemplate\tstatsAffectFrom\tatk(+0)" };
        var names = new List<string> { "ds2Item\tname" };
        int added = 0;
        foreach (var c in map.Where(c => c[cItem] != "" && !c[cHow].StartsWith("same weapon") && !c[cHow].StartsWith("skip")))
        {
            var d3 = ds3["EquipParamWeapon"][int.Parse(c[cId])]!;
            var tItem = items[int.Parse(c[cTemplate])]!; var tW = weapons[I(tItem, "weaponParamId")]!; var tR = reinforce[I(tW, "weaponReinforceId")]!;
            int itemId = int.Parse(c[cItem]), modelId = int.Parse(c[cModel]), reinfId = int.Parse(c[cReinf]);
            string name = c[cName];

            var r = Add(reinforce, tR, reinfId, name);
            double growth = Get(tR, "minimumPhysical") > 0 ? Get(tR, "maximumPhysical") / Get(tR, "minimumPhysical") : 1;
            double physical = Get(d3, "atkBasePhysics") * atkRatio;
            bool catalyst = c[cKind] == "catalyst";
            foreach (var (e3, e2) in Elements)
            {
                if (catalyst) break;   // catalysts keep the template's bash and spell schools
                double v = Get(d3, e3) * atkRatio;
                double baseValue = v > 0 ? v : physical;
                Set(r, "minimum" + e2, Math.Round(baseValue));
                Set(r, "maximum" + e2, Math.Round(baseValue * growth));
                Set(r, (e2 == "Physical" ? "physical" : e2.ToLowerInvariant()) + "Rate", v > 0 ? 100 : 0);
            }
            foreach (var (g3, g2) in Guards) Set(r, g2, Math.Clamp(Get(d3, g3) * guardRatio[g2], 0, 100));
            double stability = Get(d3, "staminaGuardDef") * stabRatio, sGrowth = Get(tR, "stabilityRate0") > 0 ? Get(tR, "stabilityRate10") / Get(tR, "stabilityRate0") : 1;
            for (int lv = 0; lv <= 10; lv++) Set(r, $"stabilityRate{lv}", Math.Round(stability * (1 + (sGrowth - 1) * lv / 10.0), 1));
            (PARAM.Row D3, PARAM.Row Item, PARAM.Row W, PARAM.Row R)? scaleFrom = catalyst ? null : pairs.OrderBy(p => (I(p.W, "weaponTypeId") / 10 == I(tW, "weaponTypeId") / 10 ? 0 : 1000) + Math.Abs(Get(p.D3, "correctStrength") - Get(d3, "correctStrength")) + Math.Abs(Get(p.D3, "correctAgility") - Get(d3, "correctAgility"))
                                                     + Math.Abs(Get(p.D3, "corretMagic") - Get(d3, "corretMagic")) + Math.Abs(Get(p.D3, "corretFaith") - Get(d3, "corretFaith"))).First();
            if (scaleFrom != null) Set(r, "statsAffectId", I(scaleFrom.Value.R, "statsAffectId"));

            var w = Add(weapons, tW, itemId, name);
            if (Has(w, "weaponId")) Set(w, "weaponId", itemId);
            // run 19: Rules/ds2-model-fallbacks.tsv: ported models DS2 crashes on use the template's (or a named) model instead
            if (ModelFallbacks.TryGetValue(itemId, out var fb)) { int was = modelId; modelId = fb == "template" ? I(tW, "weaponModelId") : int.Parse(fb); Console.WriteLine($"model fallback: {name} ({itemId}) model {was} -> {modelId}"); }
            Set(w, "weaponModelId", modelId);
            Set(w, "weaponReinforceId", reinfId);
            Set(w, "requiredStrength", Get(d3, "properStrength"));
            Set(w, "requiredDexterity", Get(d3, "properAgility"));
            Set(w, "requiredIntelligence", Get(d3, "properMagic"));
            Set(w, "requiredFaith", Get(d3, "properFaith"));
            Set(w, "weight", Get(d3, "weight"));
            Set(w, "durability", Math.Max(1, Math.Round(Get(d3, "durability") * durRatio)));
            // 2026-12-01 rule: a behaviour template (map column behaviourItem) gives only the moveset and weapon type
            int cBehaviour = C("behaviourItem");
            if (cBehaviour >= 0 && c.Length > cBehaviour && int.TryParse(c[cBehaviour], out int bItem) && items[bItem] is { } bIt && weapons[I(bIt, "weaponParamId")] is { } bW)
                BehaviourFields.Copy(bW, w, BehaviourFields.Ds2Weapon);

            var it = Add(items, tItem, itemId, name);
            Set(it, "weaponParamId", itemId);
            Set(it, "price", Math.Round(Get(d3, "basicPrice") * priceRatio));
            Set(it, "specialEffectId", -1);   // the template's passive is not the DS3 weapon's

            rows.Add($"{d3.ID}\t{name}\t{itemId}\t{itemId}\t{reinfId}\t{modelId}\t{tItem.ID}\t{(scaleFrom == null ? "template" : ds2.RowName("ItemParam", scaleFrom.Value.Item.ID))}\t{Math.Round(physical)}");
            names.Add($"{itemId}\t{name}");
            added++;
        }
        foreach (var f in reg.Files)
        {
            string n = Path.GetFileNameWithoutExtension(f.Name.Replace('\\', '/'));
            if (n is "ItemParam" or "WeaponParam" or "WeaponReinforceParam") f.Bytes = ds2[n].Write();
        }
        string outDir = Path.Combine(Program.Paths["out"], "ds2"); Directory.CreateDirectory(outDir);
        reg.Write(Path.Combine(outDir, "regulation.bnd"));
        File.WriteAllLines(Path.Combine(outDir, "weapon-rows.tsv"), rows);
        File.WriteAllLines(Path.Combine(outDir, "weapon-names.tsv"), names);
        Console.WriteLine($"{added} DS3 weapons/shields as DS2 rows → {outDir}");
        return 0;
    }

    /// <summary>run 19 (2026-11-13): DS2 item id -> "template" or a DS2 model id, from Rules/ds2-model-fallbacks.tsv. A ported
    /// model DS2 crashes on (Butcher Knife wp_7880: DarkSoulsII.exe+0xB338CF on weapon switch) stays out of the build.</summary>
    static readonly Dictionary<int, string> ModelFallbacks = LoadModelFallbacks();
    static Dictionary<int, string> LoadModelFallbacks()
    {
        string p = Path.Combine(AppContext.BaseDirectory, "Rules", "ds2-model-fallbacks.tsv");
        if (!File.Exists(p)) return [];
        return File.ReadLines(p).Where(l => l.Length > 0 && !l.StartsWith('#')).Select(l => l.Split('\t')).Where(c => c.Length >= 3 && int.TryParse(c[0], out _))
            .ToDictionary(c => int.Parse(c[0]), c => c[2].Trim());
    }

    static PARAM.Row Add(PARAM p, PARAM.Row template, int id, string name)
    {
        p.Rows.RemoveAll(r => r.ID == id);
        var row = Clone(p, template, id, name);
        int at = p.Rows.FindIndex(r => r.ID > id);
        p.Rows.Insert(at < 0 ? p.Rows.Count : at, row);
        return row;
    }
}
