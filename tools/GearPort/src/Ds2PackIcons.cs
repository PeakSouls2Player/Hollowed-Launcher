using SoulsFormats;
using Lordran.Tools.Formats;
using Lordran.Tools.Textures;
using static GearPort.Cells;

namespace GearPort;

/// <summary>
/// ds2-pack-icons --pack PACK --out DIR (2026-11-15, spell-look): the source icons of GearPort's DS3 -> DS2 spells in an
/// existing DS2 pack (the Ds2Collection pack: its later add-only installs mean it is not rebuilt from out\ds2). In the live
/// pack every one of the 61 kept its template's iconId (31010000 Soul Arrow, ...) though their DS3 pictures were in it: an
/// out\ds2 regulation rebuilt after port-ds2-spells left port-ds2-icons without the rows, so iconId was never set.
/// For each out\ds2\spells.tsv port (result ok) whose DS3 goods row has a knowledge picture: the icon TPF made fresh
/// (Ds2Icons.SpellIcon: fitted into the DS2 template icon's opaque area) and ItemParam.iconId = the item id.
/// Writes DIR\title\enc_regulation.bnd.dcx (PACK's, only ItemParam changed) and DIR\gamedata\menu\tex\icon\ic_*.tpf, plus
/// DIR\ds2-pack-icons.tsv. PACK is only read. Installing = copying DIR's files over the pack's (with a backup).
/// </summary>
public static class Ds2PackIcons
{
    public static int Run(string[] args)
    {
        string pack = Program.Paths.GetValueOrDefault("pack") ?? "", outDir = Program.Paths.GetValueOrDefault("out-stage") ?? "";
        if (pack.Length == 0 || outDir.Length == 0) { Console.Error.WriteLine("ds2-pack-icons needs --pack PACK --out-stage DIR"); return 1; }
        string data = Program.Paths["data"];
        string knowledge = Path.Combine(data, "ds3", "menu", "knowledge"), ds2Icons = Path.Combine(data, "ds2", "menu", "tex", "icon");
        string regPath = Path.Combine(pack, "title", "enc_regulation.bnd.dcx");
        byte[] encrypted = File.ReadAllBytes(regPath);
        var reg = BND4.Read(Ds2RegulationCipher.Decrypt(encrypted));
        var ds2 = GameParams.LoadDs2(reg, Program.Paths["smithbox"]);
        var ds3 = GameParams.LoadDs3(Program.Paths["ds3-reg"], Program.Paths["smithbox"]);
        var items = ds2["ItemParam"];
        string iconOut = Path.Combine(outDir, "gamedata", "menu", "tex", "icon");
        Directory.CreateDirectory(iconOut); Directory.CreateDirectory(Path.Combine(outDir, "title"));
        var lines = File.ReadAllLines(Path.Combine(Program.Paths["out"], "ds2", "spells.tsv")).Select(l => l.Split('\t')).ToList();
        int C(string c) => Array.IndexOf(lines[0], c);
        var log = new List<string> { "ds2Item\tname\ticonBefore\ticonAfter\tnote" };
        int set = 0, kept = 0;
        foreach (var c in lines.Skip(1).Where(c => c.Length > C("template") && c[C("result")] == "ok"))
        {
            int item = int.Parse(c[C("ds2Item")]), ds3Id = int.Parse(c[C("ds3Id")]);
            int tpl = int.TryParse(c[C("template")].Split(' ')[0], out int t) ? t : 0;
            var row = items[item];
            if (row == null) { log.Add($"{item}\t{c[C("name")]}\t-\t-\tnot in the pack's ItemParam"); kept++; continue; }
            int before = I(row, "iconId");
            int ds3Icon = ds3["EquipParamGoods"][ds3Id] is { } g ? I(g, "iconId") : -1;
            string src = Path.Combine(knowledge, $"menu_knowledge_{ds3Icon:D5}.tpf.dcx"), tp = Path.Combine(ds2Icons, $"ic_{tpl:D10}.tpf");
            if (ds3Icon <= 0 || !File.Exists(src) || !File.Exists(tp))
            { log.Add($"{item}\t{c[C("name")]}\t{before}\t{before}\tno DS3 picture (iconId {ds3Icon}) or template icon: kept"); kept++; continue; }
            File.WriteAllBytes(Path.Combine(iconOut, $"ic_{item:D10}.tpf"), Ds2Icons.SpellIcon(tp, Dds.Read(TPF.Read(src).Textures[0].Bytes).DecodeTop(), tpl, item));
            Set(row, "iconId", item);
            log.Add($"{item}\t{c[C("name")]}\t{before}\t{item}\tDS3 {ds3Icon} on template {tpl}");
            set++;
        }
        foreach (var f in reg.Files)
            if (Path.GetFileNameWithoutExtension(f.Name.Replace('\\', '/')) == "ItemParam") f.Bytes = items.Write();
        byte[] plain = Ds2RegulationCipher.WriteBnd(reg);
        File.WriteAllBytes(Path.Combine(outDir, "title", "enc_regulation.bnd.dcx"), Ds2RegulationCipher.Encrypt(plain, encrypted));
        File.WriteAllLines(Path.Combine(outDir, "ds2-pack-icons.tsv"), log);
        Console.WriteLine($"ds2-pack-icons: {set} spells get their DS3 icon, {kept} kept -> {outDir}");
        return 0;
    }
}
