using static GearPort.Cells;

namespace GearPort;

/// <summary>
/// survey: every DS3 player weapon with its class data, and the DS2 weapons with the same English name (the shared
/// weapons that calibrate DS3 motion category → DS2 weapon type). Writes out/ds3-weapons.tsv and out/ds3-ds2-shared.tsv.
/// </summary>
public static class Survey
{
    public static int Run()
    {
        var ds3 = GameParams.LoadDs3(Program.Paths["ds3-reg"], Program.Paths["smithbox"]);
        var text = ItemText.FromBinders(Program.Paths["ds3-msg"]);
        var ds2 = GameParams.LoadDs2(Program.Paths["ds2-reg"], Program.Paths["smithbox"]);
        Console.WriteLine($"DS3 params {ds3.Params.Count}, DS2 params {ds2.Params.Count}");

        var ds2ByName = ds2["ItemParam"].Rows
            .Where(r => (r.ID < 6_000_000 || r.ID is >= 11_000_000 and < 12_000_000) && I(r, "weaponParamId") > 0 && ds2["WeaponParam"][I(r, "weaponParamId")] != null)
            .GroupBy(r => Norm(ds2.RowName("ItemParam", r.ID))).Where(g => g.Key != "").ToDictionary(g => g.Key, g => g.First());

        var lines = new List<string> { "ds3Id\tname\tweaponCategory\twepmotion\tspAtkCategory\tswordArt\tdualBlade\tmodel\tweight\tds2Item\tds2Type\tds2ActionCat" };
        foreach (var r in ds3["EquipParamWeapon"].Rows.Where(r => r.ID % 10000 == 0 && r.ID < 40_000_000))
        {
            string name = text.Get(11, r.ID);
            if (name == "" || name.Contains('?')) continue;
            string m = "", t = "", a = "";
            if (ds2ByName.TryGetValue(Norm(name), out var it))
            {
                var w = ds2["WeaponParam"][I(it, "weaponParamId")]!;
                m = it.ID.ToString(); t = I(w, "weaponTypeId").ToString(); a = I(w, "weaponActionCategoryId").ToString();
            }
            lines.Add($"{r.ID}\t{name}\t{I(r, "weaponCategory")}\t{I(r, "wepmotionCategory")}\t{I(r, "spAtkCategory")}\t{I(r, "swordArtsParamId")}\t{I(r, "isDualBlade")}\t{I(r, "equipModelId")}\t{Get(r, "weight")}\t{m}\t{t}\t{a}");
        }
        File.WriteAllLines(Path.Combine(Program.Paths["out"], "ds3-weapons.tsv"), lines);
        Console.WriteLine($"{lines.Count - 1} DS3 player weapons, {lines.Count(l => l.Split('\t')[9] != "") - 1} share a name with a DS2 weapon");

        var types = new List<string> { "ds2Type\tname\texamples" };
        foreach (var g in ds2["ItemParam"].Rows.Where(r => r.ID < 6_000_000 || r.ID is >= 11_000_000 and < 12_000_000)
                     .Where(r => I(r, "weaponParamId") > 0 && ds2["WeaponParam"][I(r, "weaponParamId")] != null)
                     .GroupBy(r => I(ds2["WeaponParam"][I(r, "weaponParamId")]!, "weaponTypeId")).OrderBy(g => g.Key))
            types.Add($"{g.Key}\t{ds2.RowName("WeaponTypeParam", g.Key)}\t{string.Join(", ", g.Take(6).Select(r => ds2.RowName("ItemParam", r.ID)))}");
        File.WriteAllLines(Path.Combine(Program.Paths["out"], "ds2-weapon-types.tsv"), types);
        return 0;
    }

    public static string Norm(string s) => new string(s.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
}
