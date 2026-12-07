using Lordran.Tools.Formats;

namespace BonfireCollection.Commands;

/// <summary>ds2-item-check [spells|rings|goods|all]: which DS2 items the shared resolver (Ds2Treasure.Resolver) gives
/// no DS3 item for, by kind (ItemParam spellParamId / ringParamId / plain goods), to grow Rules\ds2-item-map.tsv.</summary>
public static class Ds2ItemCheck
{
    public static int Run(string[] args)
    {
        string kind = args.Length > 1 ? args[1] : "all";
        var ds2 = ParamStore.LoadDs2(ExtractDs2.DefaultGame, Ds2Collision.DefaultData);
        var resolve = Ds2Treasure.Resolver(ds2);
        int ok = 0;
        var missing = new SortedSet<string>();
        foreach (var r in ds2.Params["ItemParam"].Rows)
        {
            int spell = System.Convert.ToInt32(r["spellParamId"]!.Value), ring = System.Convert.ToInt32(r["ringParamId"]!.Value);
            int wp = System.Convert.ToInt32(r["weaponParamId"]!.Value), ap = System.Convert.ToInt32(r["armorParamId"]!.Value);
            bool want = kind switch { "spells" => spell > 0, "rings" => ring > 0, "goods" => spell <= 0 && ring <= 0 && wp <= 0 && ap <= 0, _ => true };
            if (!want) continue;
            string name = ds2.RowName("ItemParam", r.ID) ?? "";
            if (!Ds2WeaponParams.PlayerItem(name)) continue;
            if (resolve(r.ID) != null) ok++; else missing.Add(name);
        }
        Console.WriteLine($"DS2 {kind}: {ok} resolve to a DS3 item, {missing.Count} don't:");
        Console.WriteLine(string.Join(" | ", missing));
        return 0;
    }
}
