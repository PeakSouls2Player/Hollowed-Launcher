using SoulsFormats;

namespace BonfireCollection.Commands;

/// <summary>
/// ds2-shop [--test-shops] [--price N]: test builds only (Michael: unique items come only from their home game and
/// are carried over by the player; without --test-shops this just removes our earlier rows). With it, every DS2 weapon, shield and armour piece (Rules\ds2-weapon-rows.tsv, ds2-armor-rows.tsv) for
/// sale at the Shrine Handmaid. Her talk script (m40 t400210) opens ShopLineupParam 110000-119899 (esd-ints); vanilla
/// uses ~370 of those ids, ours take the free ones in order after 112000 (weapons, then armour). Each row copies the
/// Handmaid's Dagger row (110000) with our item, equipType 0 weapon / 1 armour, unlimited stock, no release flag
/// (always on sale), default price 100 souls. Run after ds2-weapon-params and ds2-armor-params.
/// </summary>
public static class Ds2Shop
{
    public static int Run(string[] args)
    {
        int price = 100;
        bool test = args.Contains("--test-shops");
        for (int i = 1; i < args.Length; i++) if (args[i] == "--price") price = int.Parse(args[++i]);
        IEnumerable<(int Row, byte Type)> Rows(string file, byte type) =>
            File.Exists(Path.Combine(AppContext.BaseDirectory, "Rules", file))
                ? File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Rules", file)).Where(l => l.Length > 0 && !l.StartsWith('#')).Select(l => (int.Parse(l.Split('\t')[1]), type))
                : Enumerable.Empty<(int, byte)>();
        var items = Rows("ds2-weapon-rows.tsv", 0).Concat(Rows("ds2-armor-rows.tsv", 1)).ToList();

        string regPath = Path.Combine(Program.BuildDir, "Data0.bdt");
        var reg = SoulsFormats.Cryptography.RegulationDecryptor.DecryptDS3Regulation(regPath);
        var file = reg.Files.First(f => Path.GetFileNameWithoutExtension(f.Name) == "ShopLineupParam");
        var def = PARAMDEF.XmlDeserialize(@"C:\Modding\BonfireCollection\tools\smithbox\Assets\PARAM\DS3\Defs\ShopLineupParam.xml");
        var p = PARAM.Read(file.Bytes); p.ApplyParamdef(def);
        var ours = items.Select(x => x.Row).ToHashSet();
        p.Rows.RemoveAll(r => r.ID >= 110000 && r.ID <= 119899 && ours.Contains(Convert.ToInt32(r["equipId"]!.Value)));   // rerunnable (row names are stripped by reg-finalize)
        if (!test)
        {
            file.Bytes = p.Write();
            SoulsFormats.Cryptography.RegulationDecryptor.EncryptDS3Regulation(regPath, reg);
            Console.WriteLine($"Shrine Handmaid: no DS2 items on sale (ds2-shop --test-shops for a test build) -> {regPath}");
            return 0;
        }
        var template = p.Rows.First(r => r.ID == 110000);
        var used = p.Rows.Select(r => r.ID).ToHashSet();
        int id = 112000, added = 0;
        foreach (var (row, type) in items)
        {
            while (used.Contains(id)) id++;
            if (id > 119899) { Console.Error.WriteLine($"Handmaid shop range full after {added} items"); return 2; }
            var r = new PARAM.Row(id, $"[DS2] {row}", def);
            foreach (var cell in r.Cells) cell.Value = template[cell.Def.InternalName]!.Value;
            void Set(string field, long v) { var c = r[field]!; c.Value = Convert.ChangeType(v, c.Value.GetType()); }
            Set("equipId", row); Set("equipType", type); Set("value", price); Set("sellQuantity", -1);
            Set("eventFlag_forStock", 0); Set("eventFlag_forRelease", 0);
            p.Rows.Add(r); used.Add(id); added++;
        }
        p.Rows.Sort((a, b) => a.ID.CompareTo(b.ID));
        file.Bytes = p.Write();
        SoulsFormats.Cryptography.RegulationDecryptor.EncryptDS3Regulation(regPath, reg);
        Console.WriteLine($"Shrine Handmaid: {added} DS2 items on sale at {price} souls (ShopLineupParam 112000..{id}) -> {regPath}");
        return 0;
    }
}
