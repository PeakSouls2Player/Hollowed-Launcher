using SoulsFormats;

namespace BonfireCollection.Commands;

/// <summary>
/// ds2-npc-variants: the NpcParam rows ds2-spawns asked for (Rules\ds2-npc-variants.tsv: id, template:masks): a copy of
/// the DS3 AI template row (Hollow variants) with modelDispMaskNN on for the masks listed (the DS2 variant's weapons,
/// ds2-chr-masks). Run after ds3-params, with the other ds2-*-params steps. Rerunnable.
/// </summary>
public static class Ds2NpcVariants
{
    public static int Run(string[] args)
    {
        var rows = File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Rules", "ds2-npc-variants.tsv")).Where(l => l.Length > 0 && !l.StartsWith('#')).Select(l => l.Split('\t')).ToList();
        string regPath = Path.Combine(Program.BuildDir, "Data0.bdt");
        var reg = SoulsFormats.Cryptography.RegulationDecryptor.DecryptDS3Regulation(regPath);
        var file = reg.Files.First(f => Path.GetFileNameWithoutExtension(f.Name) == "NpcParam");
        var def = PARAMDEF.XmlDeserialize(@"C:\Modding\BonfireCollection\tools\smithbox\Assets\PARAM\DS3\Defs\NpcParam.xml");
        var p = PARAM.Read(file.Bytes); p.ApplyParamdef(def);
        foreach (var c in rows)
        {
            int id = int.Parse(c[0]);
            var parts = c[1].Split(':');
            var template = p.Rows.First(r => r.ID == int.Parse(parts[0]));
            p.Rows.RemoveAll(r => r.ID == id);
            var row = new PARAM.Row(id, $"DS2 variant {c[1]}", def);
            foreach (var cell in row.Cells) cell.Value = template[cell.Def.InternalName]!.Value;
            foreach (string m in parts[1].Split(',')) { var cell = row[$"modelDispMask{m}"]!; cell.Value = Convert.ChangeType(1, cell.Value.GetType()); }
            p.Rows.Add(row);
        }
        p.Rows.Sort((a, b) => a.ID.CompareTo(b.ID));
        file.Bytes = p.Write();
        SoulsFormats.Cryptography.RegulationDecryptor.EncryptDS3Regulation(regPath, reg);
        Console.WriteLine($"NpcParam: {rows.Count} DS2 enemy variant rows -> {regPath}");
        return 0;
    }
}
