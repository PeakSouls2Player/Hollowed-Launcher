using SoulsFormats;

namespace BonfireCollection.Commands;

/// <summary>
/// ds2-treasure-params: ItemLotParam rows per DS2 pickup (Rules\ds2-treasure.tsv): a chain lot, lot+1, ... with one
/// item each (category, id, count, base point 100 as vanilla single-item rows), the pickup flag as getItemFlagId. Copies vanilla row 3000000 for the other fields. Run after ds3-params. Rerunnable.
/// </summary>
public static class Ds2TreasureParams
{
    public static int Run(string[] args)
    {
        var rows = File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Rules", "ds2-treasure.tsv")).Where(l => l.Length > 0 && !l.StartsWith('#')).Select(l => l.Split('\t')).ToList();
        string regPath = Path.Combine(Program.BuildDir, "Data0.bdt");
        var reg = SoulsFormats.Cryptography.RegulationDecryptor.DecryptDS3Regulation(regPath);
        var file = reg.Files.First(f => Path.GetFileNameWithoutExtension(f.Name) == "ItemLotParam");
        var def = PARAMDEF.XmlDeserialize(@"C:\Modding\BonfireCollection\tools\smithbox\Assets\PARAM\DS3\Defs\ItemLotParam.xml");
        var p = PARAM.Read(file.Bytes); p.ApplyParamdef(def);
        var template = p.Rows.First(r => r.ID == 3000000);
        int written = 0;
        foreach (var c in rows)
        {
            // DS3 rolls ONE item per row (base points are weights) and gives every row of a chain (id, id+1, ...): one
            // row per DS2 item, the pickup flag on each
            int id = int.Parse(c[7]);
            var items = c[9].Split(',').Take(10).Select(x => x.Split(':')).ToList();
            p.Rows.RemoveAll(r => r.ID >= id && r.ID < id + 10);
            for (int k = 0; k < items.Count; k++)
            {
                var row = new PARAM.Row(id + k, c[2], def);
                foreach (var cell in row.Cells) cell.Value = template[cell.Def.InternalName]!.Value;
                void Set(string field, long v) { var cl = row[field]!; cl.Value = Convert.ChangeType(v, cl.Value.GetType()); }
                for (int s = 1; s <= 8; s++) { Set($"ItemLotId{s}", 0); Set($"LotItemNum{s}", 0); Set($"LotItemBasePoint0{s}", 0); Set($"LotItemCategory0{s}", 0); }
                Set("LotItemCategory01", Convert.ToUInt32(items[k][0], 16)); Set("ItemLotId1", int.Parse(items[k][1]));
                Set("LotItemNum1", int.Parse(items[k][2])); Set("LotItemBasePoint01", 100);
                Set("getItemFlagId", int.Parse(c[8]));
                p.Rows.Add(row); written++;
            }
        }        p.Rows.Sort((a, b) => a.ID.CompareTo(b.ID));
        file.Bytes = p.Write();
        SoulsFormats.Cryptography.RegulationDecryptor.EncryptDS3Regulation(regPath, reg);
        Console.WriteLine($"ItemLotParam: {rows.Count} DS2 pickups, {written} rows -> {regPath}");
        return 0;
    }
}
