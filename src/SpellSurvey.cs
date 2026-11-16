using static GearPort.Cells;

namespace GearPort;

/// <summary>spell-survey: DS3 player spells and DS2 spells side by side (out/ds3-spells.tsv, out/ds2-spells.tsv).</summary>
public static class SpellSurvey
{
    public static int Run()
    {
        var ds3 = GameParams.LoadDs3(Program.Paths["ds3-reg"], Program.Paths["smithbox"]);
        var text = ItemText.FromBinders(Program.Paths["ds3-msg"]);
        var ds2 = GameParams.LoadDs2(Program.Paths["ds2-reg"], Program.Paths["smithbox"]);
        string[] f3 = ["ezStateBehaviorType", "refCategory1", "refId1", "refCategory2", "refId2", "isEnchant", "isShieldEnchant", "requirementIntellect", "requirementFaith", "maxQuantity", "slotLength", "refIdFpCost1", "spEffectCategory", "sfxVariationId", "behaviorId"];
        var l3 = new List<string> { "id\tname\t" + string.Join("\t", f3) };
        foreach (var r in ds3["Magic"].Rows)
            if (text.Get(10, r.ID) is { Length: > 0 } n) l3.Add($"{r.ID}\t{n}\t" + string.Join("\t", f3.Select(f => Has(r, f) ? Get(r, f).ToString() : "-")));
        File.WriteAllLines(Path.Combine(Program.Paths["out"], "ds3-spells.tsv"), l3);
        string[] f2 = ["spellCategory", "intelligence", "faith", "baseSpellBulletId", "baseSpellDamageId", "usageCountLv1", "equipSlotNum", "single1HNormalAnimIdSpellCasting"];
        var l2 = new List<string> { "id\tname\t" + string.Join("\t", f2) };
        foreach (var r in ds2["SpellParam"].Rows)
            l2.Add($"{r.ID}\t{ds2.RowName("ItemParam", r.ID)}\t" + string.Join("\t", f2.Select(f => Get(r, f).ToString())));
        File.WriteAllLines(Path.Combine(Program.Paths["out"], "ds2-spells.tsv"), l2);
        Console.WriteLine($"{l3.Count - 1} DS3 spells, {l2.Count - 1} DS2 spells");
        return 0;
    }
}
