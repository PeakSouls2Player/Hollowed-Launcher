using Lordran.Tools.Formats;
using Lordran.Tools.Textures;
using SoulsFormats;
using static GearPort.Cells;

namespace GearPort;

/// <summary>
/// port-goods-ds2 --pack PACK --sandbox DIR (2026-11-10): DS1 and DS3 goods as Collection DS2 goods, from
/// Rules/goods-ports-ds2.tsv, the way port-rings-ds2 does rings. ItemParam cloned from the line's DS2 template goods; the
/// effect is an SpEffectActiveItem event (event id = item id): the template's ("copy"), a soul item ("souls:N"), explicit
/// instructions, or none. Name and long description from the source game; DS3 icons on the template's canvas. Ids: DS1
/// 52,000,000 + id x 1000 (the item standard's scheme), DS3 56,000,000 + id x 1000. Writes a sandbox pack for
/// Lordran.Tools collection-ds1-merge to check and install, like port-rings-ds2.
/// </summary>
public static class GoodsPortsDs2
{
    public sealed record Line(string StdId, string Name, string From, int FromId, int ToId, int Template, string Events, string Why);

    public static List<Line> Load() =>
        File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Rules", "goods-ports-ds2.tsv")).Where(l => l.Length > 0 && !l.StartsWith('#'))
            .Select(l => l.Split('\t')).Where(c => c[0] != "std_id")
            .Select(c => new Line(c[0], c[1], c[2], int.Parse(c[3]), int.Parse(c[4]), int.Parse(c[5]), c[6], c[7])).ToList();

    public static int Run()
    {
        if (!Program.Paths.TryGetValue("pack", out var pack) || !Program.Paths.TryGetValue("sandbox", out var sandbox))
        { Console.Error.WriteLine("port-goods-ds2 needs --pack PACK --sandbox DIR"); return 1; }
        if (Directory.Exists(sandbox) && Directory.EnumerateFileSystemEntries(sandbox).Any()) { Console.Error.WriteLine($"{sandbox} is not empty"); return 1; }
        var lines = Load();
        string regPath = Path.Combine(pack, "title", "enc_regulation.bnd.dcx");
        byte[] encrypted = File.ReadAllBytes(regPath);
        var reg = BND4.Read(Ds2RegulationCipher.Decrypt(encrypted));
        var ds2 = GameParams.LoadDs2(reg, Program.Paths["smithbox"]);
        var ds3 = GameParams.LoadDs3(Program.Paths["ds3-reg"], Program.Paths["smithbox"]);
        var ds3Text = ItemText.FromBinders(Program.Paths["ds3-msg"]);
        string knowledge = Path.Combine(Program.Paths["data"], "ds3", "menu", "knowledge");
        string iconDir = Path.Combine(sandbox, "gamedata", "menu", "tex", "icon");
        Directory.CreateDirectory(iconDir);
        var scriptFile = reg.Files.First(f => Path.GetFileNameWithoutExtension(f.Name.Replace('\\', '/')).Equals("SpEffectActiveItem", StringComparison.OrdinalIgnoreCase));
        var script = EMEVD.Read(scriptFile.Bytes);
        var names = new Dictionary<int, string>();
        var descriptions = new Dictionary<int, string>();
        var dsrText = Ds1ToDs3.Ds3From1.Ds1Text();
        var log = new List<string> { "std_id\tname\tfrom\tfromId\tds2Id\ttemplate\tresult\tnotes" };
        int failed = 0;
        foreach (var l in lines)
        {
            string Log(string result, string notes) => $"{l.StdId}\t{l.Name}\t{l.From}\t{l.FromId}\t{l.ToId}\t{l.Template}\t{result}\t{notes}";
            try
            {
                if (ds2["ItemParam"][l.ToId] is { } have)
                {
                    // a DS1 goods row Echoes put in the pack shows a template's picture (no ic_ file of its own, 2026-11-16):
                    // give it its DSR sprite, as new DS1-origin rows get
                    string keptIcon = "";
                    if (l.From == "dsr" && !File.Exists(Path.Combine(pack, "gamedata", "menu", "tex", "icon", $"ic_{l.ToId:D10}.tpf")))
                    {
                        keptIcon = DsrIcon(l.FromId, I(have, "iconId"), l.ToId, pack, iconDir);
                        if (keptIcon.StartsWith("icon:")) Set(have, "iconId", l.ToId);
                    }
                    log.Add(Log("kept", "the pack already has this id" + (keptIcon != "" ? "; " + keptIcon : ""))); continue;
                }
                var tItem = ds2["ItemParam"][l.Template] ?? throw new InvalidDataException($"template ring {l.Template} not in the pack");
                var item = Add(ds2["ItemParam"], tItem, l.ToId, $"[GearPort goods] {l.Name}");
                // events: "copy" = the template's SpEffectActiveItem event (same effect), "souls:N" = a soul item worth N
                // (DS2 boss souls: 100130:1 (1, 0x3A2, 0, N)), else bank:id:hex instructions, "" = no effect
                var ev = new EMEVD.Event(l.ToId);
                if (l.Events == "copy")
                {
                    var src = script.Events.FirstOrDefault(e => e.ID == l.Template);
                    if (src != null) foreach (var x in src.Instructions) ev.Instructions.Add(new EMEVD.Instruction(x.Bank, x.ID, x.ArgData.ToArray()));
                }
                else if (l.Events.StartsWith("souls:"))
                {
                    var a = new byte[16];
                    BitConverter.GetBytes(1).CopyTo(a, 0); BitConverter.GetBytes(0x3A2).CopyTo(a, 4); BitConverter.GetBytes(int.Parse(l.Events[6..])).CopyTo(a, 12);
                    ev.Instructions.Add(new EMEVD.Instruction(100130, 1, a));
                }
                else
                    foreach (string ins in l.Events.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    {
                        var p = ins.Split(':');
                        ev.Instructions.Add(new EMEVD.Instruction(int.Parse(p[0]), int.Parse(p[1]), Convert.FromHexString(p[2])));
                    }
                Set(item, "specialEffectId", ev.Instructions.Count > 0 ? l.ToId : -1);
                script.Events.RemoveAll(e => e.ID == l.ToId);
                if (ev.Instructions.Count > 0) script.Events.Add(ev);
                string name = l.From == "dsr" ? dsrText.Get(10, l.FromId) : ds3Text.GetDs3(10, l.FromId);
                names[l.ToId] = name.Length > 0 ? name : l.Name;
                string desc = l.From == "dsr" ? dsrText.Get(24, l.FromId) : ds3Text.GetDs3(24, l.FromId);
                // an inert carry says why in its description (2026-11-16, as ring ports do)
                if (l.Why.StartsWith("No effect in", StringComparison.OrdinalIgnoreCase)) desc = (desc.TrimEnd() + "\n\n" + l.Why.Split(". ")[0].TrimEnd('.') + ".").TrimStart('\n');
                if (desc.Length > 0) descriptions[l.ToId] = desc;
                string iconNote = l.From == "ds3" ? Icon(ds3["EquipParamGoods"][l.FromId] is { } g ? I(g, "iconId") : 0, I(tItem, "iconId"), l.ToId, knowledge, pack, iconDir) : DsrIcon(l.FromId, I(tItem, "iconId"), l.ToId, pack, iconDir);
                Set(item, "iconId", iconNote.StartsWith("icon:") ? l.ToId : I(tItem, "iconId"));
                log.Add(Log("ok", $"{ev.Instructions.Count} instructions; {iconNote}; {l.Why}"));
            }
            catch (Exception e) { log.Add(Log("FAILED", e.Message)); failed++; }
        }
        script.Events.Sort((a, b) => a.ID.CompareTo(b.ID));
        scriptFile.Bytes = script.Write();
        foreach (var f in reg.Files)
            if (Path.GetFileNameWithoutExtension(f.Name.Replace('\\', '/')) is "ItemParam") f.Bytes = ds2[Path.GetFileNameWithoutExtension(f.Name.Replace('\\', '/'))].Write();
        Directory.CreateDirectory(Path.Combine(sandbox, "title"));
        File.WriteAllBytes(Path.Combine(sandbox, "title", "enc_regulation.bnd.dcx"), Ds2RegulationCipher.Encrypt(Ds2RegulationCipher.WriteBnd(reg), encrypted));
        string textDir = Path.Combine("gamedata", "menu", "text", "english");
        Directory.CreateDirectory(Path.Combine(sandbox, textDir));
        foreach (var (fmgName, values) in new[] { ("itemname", names), ("detailedexplanation", descriptions) })
        {
            var fmg = FMG.Read(Path.Combine(pack, textDir, fmgName + ".fmg"));
            fmg.Entries.RemoveAll(e => values.ContainsKey(e.ID));
            fmg.Entries.AddRange(values.Select(v => new FMG.Entry(v.Key, v.Value)));
            fmg.Entries.Sort((a, b) => a.ID.CompareTo(b.ID));
            File.WriteAllBytes(Path.Combine(sandbox, textDir, fmgName + ".fmg"), fmg.Write());
        }
        File.WriteAllLines(Path.Combine(sandbox, "..", "goods-ports-ds2.tsv"), log);
        foreach (string x in log.Skip(1)) Console.WriteLine(x);
        Console.WriteLine($"DS2 goods: {lines.Count - failed} done, {failed} failed -> {sandbox}");
        return failed > 0 ? 2 : 0;
    }

    static PARAM.Row Add(PARAM p, PARAM.Row template, int id, string name)
    {
        var r = new PARAM.Row(id, name, p.AppliedParamdef);
        for (int i = 0; i < template.Cells.Count; i++) r.Cells[i].Value = template.Cells[i].Value;
        int at = p.Rows.FindIndex(x => x.ID > id);
        p.Rows.Insert(at < 0 ? p.Rows.Count : at, r);
        return r;
    }

    /// <summary>The DS3 icon on the DS2 template icon's canvas as ic_ID.tpf (Ds2Icons' rule), or why not.</summary>
    static string Icon(int ds3Icon, int templateIcon, int id, string knowledge, string pack, string outDir)
    {
        string src = Path.Combine(knowledge, $"menu_knowledge_{ds3Icon:D5}.tpf.dcx");
        if (ds3Icon <= 0 || !File.Exists(src)) return $"no DS3 icon {ds3Icon}: template's";
        return Place(Dds.Read(TPF.Read(src).Textures[0].Bytes).DecodeTop(), templateIcon, id, pack, outDir) ?? $"icon: DS3 {ds3Icon}";
    }

    // DSR menu sprites (2026-11-16): a DS1 goods row's iconId names menu.drb's "Icon" sprite EquIcon_NNNN, a cell of an Icon*
    // atlas in the stock menu_*.tpf.dcx (as port-ds3-icons reads them for DS1 spells)
    static DRB? dsrDrb; static Dictionary<string, DRB.Shape.Sprite>? dsrSprites; static Dictionary<string, Image>? dsrAtlases; static GameParams? dsrParams;
    static string DsrIcon(int dsrGoods, int templateIcon, int id, string pack, string outDir)
    {
        if (dsrDrb == null)
        {
            string menu = DsrWeapons.DsrData("menu");
            dsrDrb = DRB.Read(DCX.Decompress(File.ReadAllBytes(Path.Combine(menu, "menu.drb.dcx"))).ToArray(), DRB.DRBVersion.DarkSoulsRemastered);
            dsrSprites = dsrDrb.Dlgs.First(d => d.Name == "Icon").Dlgos.Where(e => e.Shape is DRB.Shape.Sprite).ToDictionary(e => e.Name, e => (DRB.Shape.Sprite)e.Shape!);
            dsrAtlases = new();
            foreach (var f in Directory.GetFiles(menu, "menu_*.tpf.dcx"))
                foreach (var t in TPF.Read(DCX.Decompress(File.ReadAllBytes(f)).ToArray()).Textures.Where(t => t.Name.StartsWith("Icon")))
                    dsrAtlases[t.Name] = Dds.Read(t.Bytes).DecodeTop();
            dsrParams = GameParams.LoadDsr(Program.Paths.GetValueOrDefault("dsr-param", DsrWeapons.DsrData("param", "GameParam.parambnd.dcx")), Program.Paths["smithbox"]);
        }
        int icon = dsrParams!["EquipParamGoods"][dsrGoods] is { } r ? I(r, "iconId") : -1;
        if (!(dsrSprites!.TryGetValue($"EquIcon_{icon:D4}", out var sp) || dsrSprites.TryGetValue($"EquIcon_{icon}", out sp)) || sp.TextureIndex < 0
            || !dsrAtlases!.TryGetValue(dsrDrb!.Textures[sp.TextureIndex].Name, out var atlas)) return $"no DSR icon sprite (iconId {icon}): template's";
        int cw = sp.TexRightEdge - sp.TexLeftEdge, ch = sp.TexBottomEdge - sp.TexTopEdge;
        var crop = new Image(cw, ch);
        for (int y = 0; y < ch; y++) for (int x = 0; x < cw; x++) crop[x, y] = atlas[sp.TexLeftEdge + x, sp.TexTopEdge + y];
        return Place(crop, templateIcon, id, pack, outDir) ?? $"icon: DSR {icon}";
    }

    /// <summary>The picture on the template's DS2 icon canvas, written as ic_ID.tpf; null when done, else why not.</summary>
    static string? Place(Image icon, int templateIcon, int id, string pack, string outDir)
    {
        string tPath = Path.Combine(pack, "gamedata", "menu", "tex", "icon", $"ic_{templateIcon:D10}.tpf");
        if (!File.Exists(tPath)) tPath = Path.Combine(Program.Paths["data"], "ds2", "menu", "tex", "icon", $"ic_{templateIcon:D10}.tpf");
        if (!File.Exists(tPath)) return $"no DS2 template icon {templateIcon}: template's";
        var tpf = TPF.Read(tPath);
        var tex = tpf.Textures[0];
        var size = Dds.Read(tex.Bytes);
        int width = size.Width, height = (int)Math.Round(icon.Height * (double)size.Width / icon.Width);
        if (height > size.Height) (width, height) = ((int)Math.Round(icon.Width * (double)size.Height / icon.Height), size.Height);
        tex.Name = tex.Name.Replace($"{templateIcon:D10}", $"{id:D10}");
        tex.Bytes = Dds.Encode(icon.ResizeArea(width, height).PadTo(size.Width, size.Height), BcFormat.BC3, mipmaps: false);
        tex.Format = 5;
        tex.Mipmaps = 1;
        File.WriteAllBytes(Path.Combine(outDir, $"ic_{id:D10}.tpf"), tpf.Write());
        return null;
    }
}
