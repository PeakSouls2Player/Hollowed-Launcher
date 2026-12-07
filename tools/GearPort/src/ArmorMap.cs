using static GearPort.Cells;

namespace GearPort;

/// <summary>
/// map-ds2-armor: every DS3 armour piece → DS2. A piece DS2 has under the same English name (or with the piece word
/// swapped within one class: Gauntlets/Gloves/Bracelets/Manchettes, Leggings/Boots/Trousers/Waistcloth) is DS2's own
/// item ("shared"); the rest are ported. Ids follow Echoes of Lordran's armour scheme (ArmorPorter): ArmorParam
/// 10,000,000 + model·1000 + 100 + piece (0 head, 1 body, 2 arms, 3 legs), ItemParam = ArmorParam + 10,000,000, with
/// DS3 sets on DS2 armour models 3400 + k (DS2 uses 1001–3340 and 5040–9950, Echoes' DS1 sets take 4000–4999).
/// One DS2 model per DS3 model id (all pieces of a DS3 set share it). Template rows: the shared DS2 piece of the same
/// slot with the nearest DS3 physical defence, then weight.
/// Writes out/ds3-to-ds2-armor.tsv.
/// </summary>
public static class ArmorMap
{
    internal static readonly string[][] PieceWords =
        [["Gauntlets", "Gloves", "Bracelets", "Manchettes", "Wrappings", "Bracers"], ["Leggings", "Boots", "Trousers", "Waistcloth", "Skirt", "Leg Wraps"],
         ["Helm", "Hood", "Mask", "Hat", "Cap", "Crown"], ["Armor", "Robe", "Coat", "Garb", "Cloak", "Attire"]];

    public static int Run()
    {
        var ds3 = GameParams.LoadDs3(Program.Paths["ds3-reg"], Program.Paths["smithbox"]);
        var text = ItemText.FromBinders(Program.Paths["ds3-msg"]);
        var ds2 = GameParams.LoadDs2(Program.Paths["ds2-reg"], Program.Paths["smithbox"]);

        // DS2 player armour items (vanilla ranges; Echoes' DS1 ports sit on models 4000-4999)
        var ds2Armor = ds2["ItemParam"].Rows.Where(r => I(r, "armorParamId") > 0 && ds2["ArmorParam"][I(r, "armorParamId")] is { } a && I(a, "modelId") is < 4000 or > 4999)
            .Select(r => (Item: r, A: ds2["ArmorParam"][I(r, "armorParamId")]!, Name: ds2.RowName("ItemParam", r.ID))).Where(t => t.Name != "").ToList();
        var byName = ds2Armor.GroupBy(t => Survey.Norm(t.Name)).ToDictionary(g => g.Key, g => g.First());
        var usedModels = ds2["ArmorParam"].Rows.Select(r => I(r, "modelId")).ToHashSet();

        var pieces = ds3["EquipParamProtector"].Rows.Where(r => r.ID % 1000 == 0).Select(r => (Row: r, Name: text.GetDs3(12, r.ID)))   // DLC sets: FMG 212/252
            .Where(t => t.Row.ID >= 1_000_000 && t.Name != "" && !t.Name.Contains('?')).OrderBy(t => t.Row.ID).ToList();   // below 1,000,000: DS1 leftovers and naked rows
        // Models already handed out stay (saves carry the item ids): the previous map's DS3 model -> DS2 model. 2026-11-09: every
        // DS3 piece is its own DS2 item (Michael 2026-11-08: same-named armour is each game's own item), so a piece DS2 has under
        // the same name is ported too ("new"); the DS2 piece is kept in ds2Same as the template pool. DLC sets (names only in
        // the DLC FMGs) were skipped before and are ported now.
        var modelOf = new Dictionary<int, int>();
        string prevPath = Path.Combine(Program.Paths["out"], "ds3-to-ds2-armor.tsv");
        if (File.Exists(prevPath))
        {
            var ph = File.ReadLines(prevPath).First().Split('\t');
            int P(string n) => Array.IndexOf(ph, n);
            foreach (var c in WeaponMap.Tsv(prevPath).Skip(1).Where(c => c.Length > P("ds2Model") && c[P("result")] == "new"))
                modelOf.TryAdd(int.Parse(c[P("ds3Model")]), int.Parse(c[P("ds2Model")]));
        }
        usedModels.UnionWith(modelOf.Values);
        int next = 3400;
        var lines = new List<string> { "ds3Id\tname\tslot\tds3Model\tgender\tresult\tds2Item\tds2Name\tds2ArmorParam\tds2Model\tds2Same" };
        int sharedN = 0, newN = 0;
        foreach (var (r, name) in pieces)
        {
            int slot = ArmorSlot(r);
            (SoulsFormats.PARAM.Row Item, SoulsFormats.PARAM.Row A, string Name)? same = byName.TryGetValue(Survey.Norm(name), out var s) ? s : Renamed(name, byName);
            if (same != null) sharedN++;
            int ds3Model = I(r, "equipModelId");
            if (!modelOf.TryGetValue(ds3Model, out int model))
            {
                while (usedModels.Contains(next) || next is >= 4000 and <= 4999) next++;
                modelOf[ds3Model] = model = next++;
            }
            int armorId = 10_000_000 + model * 1000 + 100 + slot;
            lines.Add($"{r.ID}\t{name}\t{slot}\t{ds3Model}\t{I(r, "equipModelGender")}\tnew\t{armorId + 10_000_000}\t\t{armorId}\t{model}\t{same?.Item.ID}");
            newN++;
        }
        File.WriteAllLines(Path.Combine(Program.Paths["out"], "ds3-to-ds2-armor.tsv"), lines);
        Console.WriteLine($"DS3 armour → DS2: {newN} new ({sharedN} of them have a same-named DS2 piece, kept as templates) on {modelOf.Count} models (3400..{next - 1}) → out/ds3-to-ds2-armor.tsv");
        return 0;
    }

    /// <summary>0 head, 1 body, 2 arms, 3 legs from the equip-slot bits; protectorCategory is off by one on some rows
    /// (Chain Leggings says arms).</summary>
    public static int ArmorSlot(SoulsFormats.PARAM.Row r) =>
        I(r, "headEquip") != 0 ? 0 : I(r, "bodyEquip") != 0 ? 1 : I(r, "armEquip") != 0 ? 2 : I(r, "legEquip") != 0 ? 3 : I(r, "protectorCategory");

    /// <summary>DS2's piece of the same set under another piece word ("Elite Knight Gauntlets" ↔ "Elite Knight Gloves").</summary>
    static (SoulsFormats.PARAM.Row, SoulsFormats.PARAM.Row, string)? Renamed(string name, Dictionary<string, (SoulsFormats.PARAM.Row Item, SoulsFormats.PARAM.Row A, string Name)> byName)
    {
        foreach (var cls in PieceWords)
            foreach (string w in cls.Where(w => name.EndsWith(" " + w, StringComparison.OrdinalIgnoreCase)))
                foreach (string alt in cls.Where(a => a != w))
                    if (byName.TryGetValue(Survey.Norm(name[..^w.Length] + alt), out var hit)) return hit;
        return null;
    }
}
