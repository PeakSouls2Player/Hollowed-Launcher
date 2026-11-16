using Lordran.Tools.Formats;
using SoulsFormats;

namespace BonfireCollection.Commands;

/// <summary>
/// ds2-armor-params: every DS2 armour piece whose model ds2-armor converted (Rules\ds2-armor-models.tsv) as a DS3
/// EquipParamProtector row in our regulation (run after ds3-params, with ds2-weapon-params, before ds3-travel).
/// - DS2 slot = ArmorParam id's last digit (0 head, 1 body, 2 arms, 3 legs; ids 1MMMM10S);
/// - template per slot = the first vanilla DS3 piece of that slot whose model ships both _M and _F parts files (so the
///   game loads our _F file on a female character, as it does for those), taken for defences, sounds, flags and icon;
/// - DS2's own: model (DS3 1300+ id), weight, durability, name; row ids 120000000 + k*1000 in DS2 id order (checked free:
///   vanilla protectors end at 99,503,000, GearPort's DS1 armour is 110M; the old 80M block overlapped 59 vanilla rows such as Alva Helm);
/// - names into item_dlc1/item_dlc2 FMG 12 (防具名). DS2 rows without a name (NPC-only pieces) are skipped.
/// Writes Rules\ds2-armor-rows.tsv (ds2 id, ds3 row, slot, name) for the shop step.
/// </summary>
public static class Ds2ArmorParams
{
    const int Base = 120000000;
    static readonly string[] Prefix = { "hd", "bd", "am", "lg" };

    /// <summary>DS2 rows that are no player item though they carry a name: the balance-test rows ("Balance adjustment armor"),
    /// the nameless "UNKNOWN", the naked body ("1001 [Body] - chest"), work-in-progress model rows named by their model id
    /// ("3060 [Demon Armor: Captain] Arms", "3081 (Making) ...") and the NPC-only copies ("Hunter's Hat (NPC exclusive)").</summary>
    public static bool DevOrNpcRow(string name) => name.StartsWith("Balance adjustment", StringComparison.OrdinalIgnoreCase)
        || name.Trim().Equals("UNKNOWN", StringComparison.OrdinalIgnoreCase) || (name.Length > 0 && char.IsDigit(name[0]))
        || name.Contains("NPC exclusive", StringComparison.OrdinalIgnoreCase);

    public static int Run(string[] args)
    {
        var ds2 = ParamStore.LoadDs2(ExtractDs2.DefaultGame, Ds2Collision.DefaultData);
        var ap = ds2.Params["ArmorParam"];
        var models = File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Rules", "ds2-armor-models.tsv")).Where(l => l.Length > 0 && !l.StartsWith('#')).Select(l => l.Split('\t'))
            .ToDictionary(c => int.Parse(c[0]), c => int.Parse(c[1]));
        string parts = Path.Combine(Program.BuildDir, "parts");

        string regPath = Path.Combine(Program.BuildDir, "Data0.bdt");
        var reg = SoulsFormats.Cryptography.RegulationDecryptor.DecryptDS3Regulation(regPath);
        var file = reg.Files.First(f => f.Name.Contains("EquipParamProtector"));
        var def = PARAMDEF.XmlDeserialize(@"C:\Modding\BonfireCollection\tools\smithbox\Assets\PARAM\DS3\Defs\EquipParamProtector.xml");
        var p = PARAM.Read(file.Bytes); p.ApplyParamdef(def);
        p.Rows.RemoveAll(r => r.ID >= Base && r.ID < Base + 10000000);   // rerunnable
        if (p.Rows.Any(r => r.ID >= Base && r.ID < Base + 10000000)) throw new InvalidOperationException("protector id block in use");

        // templates: a vanilla piece per slot with both genders' parts
        string vanillaParts = Path.Combine(Program.DataDir, "parts");
        var templates = new PARAM.Row[4];
        for (int s = 0; s < 4; s++)
        {
            string flag = new[] { "headEquip", "bodyEquip", "armEquip", "legEquip" }[s];
            templates[s] = p.Rows.Where(r => r.ID >= 1000000 && Convert.ToBoolean(r[flag]!.Value))
                .First(r => { int m = Convert.ToInt32(r["equipModelId"]!.Value); return m > 0 && File.Exists(Path.Combine(vanillaParts, $"{Prefix[s]}_f_{m:0000}.partsbnd.dcx")) && File.Exists(Path.Combine(vanillaParts, $"{Prefix[s]}_m_{m:0000}.partsbnd.dcx")); });
            Console.WriteLine($"  template {Prefix[s]}: {templates[s].ID} {templates[s].Name} (model {templates[s]["equipModelId"]!.Value}, gender {templates[s]["equipModelGender"]!.Value})");
        }

        var names = new Dictionary<int, string>();
        var rowsOut = new List<string> { "# ds2Armor\tds3Row\tslot\tname" };
        int k = 0, missing = 0, devSkipped = 0;
        foreach (var r2 in ap.Rows.OrderBy(r => r.ID))
        {
            int slot = r2.ID % 10, model = Convert.ToInt32(r2["modelId"]!.Value);
            if (slot > 3 || !models.TryGetValue(model, out int ds3Model)) continue;
            string name = ds2.RowName("ArmorParam", r2.ID);
            if (string.IsNullOrWhiteSpace(name)) name = ds2.RowName("ItemParam", r2.ID + 10000000);
            if (!Ds2WeaponParams.PlayerItem(name)) continue;
            if (!File.Exists(Path.Combine(parts, $"{Prefix[slot]}_m_{ds3Model:0000}.partsbnd.dcx"))) { missing++; continue; }
            int id = Base + k++ * 1000;
            // run 22: DS2's developer and NPC-only rows are not player items; their ids stay reserved so every other piece keeps
            // the DS3 row it has always had (saves, icons, shops and treasure point at those ids)
            if (DevOrNpcRow(name)) { devSkipped++; continue; }
            var row = new PARAM.Row(id, name, def);
            foreach (var cell in row.Cells) cell.Value = templates[slot][cell.Def.InternalName]!.Value;
            row["equipModelId"]!.Value = (short)ds3Model;
            // the template splits by sex (gender 3: _M_ and _F_ files); a model converted for one sex only is shared (gender 4: the
            // _M_ file for both, as 352 vanilla rows are), else a female character draws nothing in that slot (run 22, 2026-11-16)
            if (Convert.ToInt32(row["equipModelGender"]!.Value) == 3 && !File.Exists(Path.Combine(parts, $"{Prefix[slot]}_f_{ds3Model:0000}.partsbnd.dcx"))) row["equipModelGender"]!.Value = (byte)4;
            row["weight"]!.Value = Convert.ToSingle(r2["weight"]!.Value);
            short dura = (short)Math.Clamp(Convert.ToSingle(r2["durability"]!.Value), 1, short.MaxValue);
            row["durability"]!.Value = dura; row["durabilityMax"]!.Value = dura;
            p.Rows.Add(row);
            names[id] = name;
            rowsOut.Add($"{r2.ID}\t{id}\t{slot}\t{name}");
        }
        p.Rows.Sort((a, b) => a.ID.CompareTo(b.ID));
        file.Bytes = p.Write();
        SoulsFormats.Cryptography.RegulationDecryptor.EncryptDS3Regulation(regPath, reg);
        Ds2WeaponParams.WriteNames(names, 12);
        File.WriteAllLines(Path.Combine(AppContext.BaseDirectory, "Rules", "ds2-armor-rows.tsv"), rowsOut);
        File.WriteAllLines(@"C:\Modding\BonfireCollection\src\BonfireCollection\Rules\ds2-armor-rows.tsv", rowsOut);
        Console.WriteLine($"DS2 armour in EquipParamProtector: {k - devSkipped} pieces (+ names in item FMG 12), {missing} skipped (part not converted), {devSkipped} developer/NPC rows left out -> {regPath}");
        return 0;
    }
}
