namespace Lordran.Tools.Build;

/// <summary>
/// DS1-only goods as new DS2 goods (session 6, first for the Asylum's keys). The item map lists 55 DS1 goods as "new"
/// (boss souls, Lordran keys, quest items); this ports them on demand: ItemParam cloned from a DS2 key item (keys can't be
/// used, dropped or sold), DS1 name / short / long description, DS1 icon on the template's canvas.
/// Ids: 52,000,000 + DS1 id × 1000 (Dungeon Cell Key 2010 → 54,010,000), clear of DS2's goods and our ammo (66M) range.
/// </summary>
public static class GoodsPorter
{
    const int KeyTemplate = 50870000; // Lenigrast's Key

    public static int Id(int ds1Id) => 52_000_000 + ds1Id * 1000;

    /// <summary>Ports the DS1 goods once per pack; returns the DS2 item id.</summary>
    public static int Port(Pack pack, Ds1Source ds1, int ds1Id)
    {
        int id = Id(ds1Id);
        var items = pack.Param("ItemParam");
        if (items[id] != null) return id; // already ported in this pack
        if (ds1.Params.Params["EquipParamGoods"][ds1Id] is not { } src) throw new InvalidDataException($"DS1 goods {ds1Id} not found");
        string name = ds1.Text("Item_name_", ds1Id);
        var item = pack.AddRow("ItemParam", items[KeyTemplate]!, id, $"[Lordran] {name}");
        item["iconId"].Value = System.Convert.ChangeType(id, item["iconId"].Value.GetType());
        WeaponPorter.PortIcon(ds1, pack, System.Convert.ToInt32(src["iconId"].Value), id, KeyTemplate);
        pack.SetText("itemname", id, name);
        pack.SetText("simpleexplanation", id, ds1.Text("Item_description_", ds1Id));
        pack.SetText("detailedexplanation", id, ds1.LoreText("Item_long_desc_", ds1Id));
        pack.Note($"goods {ds1Id} {name} → item {id} (key template {KeyTemplate})");
        return id;
    }
}
