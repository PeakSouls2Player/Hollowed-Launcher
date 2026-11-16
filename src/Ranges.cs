using static GearPort.Cells;

namespace GearPort;

/// <summary>ranges: occupied id ranges in DS2 (ItemParam by million, weapon/shield/armour model ids by hundred) so the
/// ported gear can take free ones.</summary>
public static class Ranges
{
    public static int Run()
    {
        var ds2 = GameParams.LoadDs2(Program.Paths["ds2-reg"], Program.Paths["smithbox"]);
        Console.WriteLine("ItemParam by million: " + string.Join(" ", ds2["ItemParam"].Rows.GroupBy(r => r.ID / 1_000_000).OrderBy(g => g.Key).Select(g => $"{g.Key}M:{g.Count()}")));
        var wp = ds2["WeaponParam"].Rows;
        bool Shield(SoulsFormats.PARAM.Row r) => I(r, "weaponTypeId") is >= 410 and <= 469 or >= 580 and <= 589;
        Console.WriteLine("weapon models by hundred: " + string.Join(" ", wp.Where(r => !Shield(r)).GroupBy(r => I(r, "weaponModelId") / 100).OrderBy(g => g.Key).Select(g => $"{g.Key}:{g.Select(x => I(x, "weaponModelId")).Distinct().Count()}")));
        Console.WriteLine("shield models by hundred: " + string.Join(" ", wp.Where(Shield).GroupBy(r => I(r, "weaponModelId") / 100).OrderBy(g => g.Key).Select(g => $"{g.Key}:{g.Select(x => I(x, "weaponModelId")).Distinct().Count()}")));
        Console.WriteLine("WeaponParam by million: " + string.Join(" ", wp.GroupBy(r => r.ID / 1_000_000).OrderBy(g => g.Key).Select(g => $"{g.Key}M:{g.Count()}")));
        Console.WriteLine("WeaponReinforceParam by 10k: " + string.Join(" ", ds2["WeaponReinforceParam"].Rows.GroupBy(r => r.ID / 10000).OrderBy(g => g.Key).Select(g => $"{g.Key}:{g.Count()}")));
        foreach (var p in new[] { "ArmorParam", "ArmorReinforceParam" })
            if (ds2.Params.ContainsKey(p)) Console.WriteLine($"{p} by million: " + string.Join(" ", ds2[p].Rows.GroupBy(r => r.ID / 1_000_000).OrderBy(g => g.Key).Select(g => $"{g.Key}M:{g.Count()}")));
        var armorFields = ds2["ArmorParam"].Rows[0].Cells.Select(c => c.Def.InternalName).ToList();
        Console.WriteLine("ArmorParam fields: " + string.Join(",", armorFields));
        Console.WriteLine("ItemParam fields: " + string.Join(",", ds2["ItemParam"].Rows[0].Cells.Select(c => c.Def.InternalName)));
        Console.WriteLine("WeaponParam fields: " + string.Join(",", wp[0].Cells.Select(c => c.Def.InternalName)));
        return 0;
    }
}
