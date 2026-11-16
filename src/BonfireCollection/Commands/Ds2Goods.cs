using SoulsFormats;

namespace BonfireCollection.Commands;

/// <summary>
/// ds2-goods: DS2 key items DS3 has nothing for (the Majula house keys, Soldier Key, Rotunda Lockstone ...) as DS3
/// goods, so DS2's locked doors and switches can ask for them and its pickups can give them. Which: every item a
/// preset call names (Rules\ds2-preset-calls.tsv arguments with アイテム) plus every DS2 ItemParam whose English name
/// says Key or Lockstone, that the shared resolver (Ds2Treasure.Resolver) can't place. Rows: EquipParamGoods
/// 2900 + n, copies of DS3's Lift Chamber Key (2001: a key, kept in the key item list, not consumed); the DS2 name in
/// item FMG 10. Writes Rules\ds2-goods-rows.tsv (DS2 item id, DS3 goods id, name) for the resolver, the key doors and
/// the switch presets. Run in the params chain (after ds3-params).
/// </summary>
public static class Ds2Goods
{
    public const int First = 2900;

    public static int Run(string[] args)
    {
        string data = Ds2Collision.DefaultData;
        var store = Lordran.Tools.Formats.ParamStore.LoadDs2(ExtractDs2.DefaultGame, data);
        string rulesPath = Path.Combine(AppContext.BaseDirectory, "Rules", "ds2-goods-rows.tsv");
        if (File.Exists(rulesPath)) File.Delete(rulesPath);   // the resolver must not see our own earlier rows
        var resolve = Ds2Treasure.Resolver(store);
        var wanted = new SortedSet<int>();
        string calls = Path.Combine(AppContext.BaseDirectory, "Rules", "ds2-preset-calls.tsv");
        if (File.Exists(calls))
            foreach (var c in File.ReadLines(calls).Where(l => l.Length > 0 && !l.StartsWith('#')).Select(l => l.Split('\t')))
                foreach (var kv in c[5].Split(';').Select(p => p.Split('=', 2)).Where(p => p.Length == 2 && p[0].Contains("アイテム") && int.TryParse(p[1], out _)))
                    if (int.Parse(kv[1]) > 0) wanted.Add(int.Parse(kv[1]));
        foreach (var r in store.Params["ItemParam"].Rows)
        {
            string n = store.RowName("ItemParam", r.ID) ?? "";
            if (System.Text.RegularExpressions.Regex.IsMatch(n, @"\bKey\b|Lockstone", System.Text.RegularExpressions.RegexOptions.IgnoreCase)) wanted.Add(r.ID);
        }

        string regPath = Path.Combine(Program.BuildDir, "Data0.bdt");
        var reg = SoulsFormats.Cryptography.RegulationDecryptor.DecryptDS3Regulation(regPath);
        var file = reg.Files.First(f => Path.GetFileNameWithoutExtension(f.Name) == "EquipParamGoods");
        var def = PARAMDEF.XmlDeserialize(@"C:\Modding\BonfireCollection\tools\smithbox\Assets\PARAM\DS3\Defs\EquipParamGoods.xml");
        var p = PARAM.Read(file.Bytes); p.ApplyParamdef(def);
        var template = p.Rows.First(r => r.ID == 2001);
        var rows = new List<string> { "# DS2 key items as DS3 goods (ds2-goods)", "# ds2Item\tds3Goods\tname" };
        var names = new Dictionary<int, string>();
        int next = First;
        foreach (int item in wanted)
        {
            if (resolve(item) != null) continue;
            string name = store.RowName("ItemParam", item) ?? "";
            if (string.IsNullOrWhiteSpace(name)) continue;   // unnamed DS2 helper items (duel tokens, flags)
            while (p.Rows.Any(r => r.ID == next) && !p.Rows.First(r => r.ID == next).Name.StartsWith("DS2 ")) next++;
            p.Rows.RemoveAll(r => r.ID == next);
            var row = new PARAM.Row(next, $"DS2 {name}", def);
            foreach (var cell in row.Cells) cell.Value = template[cell.Def.InternalName]!.Value;
            p.Rows.Add(row);
            names[next] = name;
            rows.Add($"{item}\t{next}\t{name}");
            next++;
        }
        p.Rows.Sort((a, b) => a.ID.CompareTo(b.ID));
        file.Bytes = p.Write();
        SoulsFormats.Cryptography.RegulationDecryptor.EncryptDS3Regulation(regPath, reg);
        Ds2WeaponParams.WriteNames(names, 10);
        File.WriteAllLines(rulesPath, rows);
        File.WriteAllLines(@"C:\Modding\BonfireCollection\src\BonfireCollection\Rules\ds2-goods-rows.tsv", rows);
        Console.WriteLine($"EquipParamGoods: {names.Count} DS2 key items as goods {First}.. ({string.Join(", ", names.Values.Take(12))}) -> {regPath}");
        return 0;
    }
}
