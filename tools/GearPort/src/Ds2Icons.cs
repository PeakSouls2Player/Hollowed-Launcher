using Lordran.Tools.Textures;
using SoulsFormats;
using static GearPort.Cells;

namespace GearPort;

/// <summary>
/// port-ds2-icons: the DS3 menu icon of every ported weapon, shield, armour piece and spell as its DS2 icon, the way
/// Echoes' WeaponPorter.PortIcon does it for DS1: the DS3 icon (menu\knowledge\menu_knowledge_NNNNN.tpf.dcx; weapons
/// EquipParamWeapon.iconId, armour EquipParamProtector.iconIdM (F when M has none), spells EquipParamGoods.iconId) scaled
/// onto the canvas of the DS2 template's icon (menu\tex\icon\ic_NNNNNNNNNN.tpf), keeping its aspect, as BC3. The icon id
/// is the item id (ItemParam.iconId). Runs after the params steps (reads and rewrites out\ds2\regulation.bnd); writes
/// out\ds2\pack\gamedata\menu\tex\icon\ for merge-ds2.
/// </summary>
public static class Ds2Icons
{
    public static int Run()
    {
        string data = Program.Paths["data"], outDs2 = Path.Combine(Program.Paths["out"], "ds2");
        string knowledge = Path.Combine(data, "ds3", "menu", "knowledge"), ds2Icons = Path.Combine(data, "ds2", "menu", "tex", "icon");
        if (!Directory.Exists(knowledge) || !Directory.Exists(ds2Icons)) { Console.WriteLine($"icons skipped: needs {knowledge} and {ds2Icons}"); return 0; }
        var ds3 = GameParams.LoadDs3(Program.Paths["ds3-reg"], Program.Paths["smithbox"]);
        string regPath = Path.Combine(outDs2, "regulation.bnd");
        var reg = BND4.Read(regPath);
        var ds2 = GameParams.LoadDs2(reg, Program.Paths["smithbox"]);
        string outDir = Path.Combine(outDs2, "pack", "gamedata", "menu", "tex", "icon");
        Directory.CreateDirectory(outDir);

        var jobs = new List<(int Item, int Ds3Icon, string Name, int Template)>();
        foreach (var (file, param, icon) in new[] { ("weapon-rows.tsv", "EquipParamWeapon", "iconId"), ("armor.tsv", "EquipParamProtector", "iconIdM"), ("spells.tsv", "EquipParamGoods", "iconId") })
        {
            string path = Path.Combine(outDs2, file);
            if (!File.Exists(path)) continue;
            var lines = File.ReadAllLines(path).Select(l => l.Split('\t')).ToList();
            int C(string c) => Array.IndexOf(lines[0], c);
            foreach (var c in lines.Skip(1).Where(c => c.Length > C("ds2Item") && int.TryParse(c[C("ds2Item")], out _) && int.TryParse(c[C("ds3Id")], out _)))
            {
                if (C("result") >= 0 && c[C("result")] != "ok") continue;
                var row = ds3[param][int.Parse(c[C("ds3Id")])];
                if (row == null) continue;
                int id = I(row, icon);
                if (id <= 0 && icon == "iconIdM") id = I(row, "iconIdF");
                // spells (2026-11-15, spell-look): the DS2 template item (spells.tsv "template", e.g. "31010000 Soul Arrow") gives
                // the canvas, so the icon is made even when this regulation lacks the spell's ItemParam row
                int tpl = file == "spells.tsv" && C("template") >= 0 && int.TryParse(c[C("template")].Split(' ')[0], out int t) ? t : 0;
                jobs.Add((int.Parse(c[C("ds2Item")]), id, c[C("name")], tpl));
            }
        }

        var log = new System.Collections.Concurrent.ConcurrentBag<string>();
        int ok = 0, missing = 0;
        var items = ds2["ItemParam"];
        Parallel.ForEach(jobs, j =>
        {
            string src = Path.Combine(knowledge, $"menu_knowledge_{j.Ds3Icon:D5}.tpf.dcx");
            var item = items[j.Item];
            if (j.Template > 0)
            {
                // a spell: the icon file does not need the row; iconId = the item id is set where the row is (here or at merge)
                if (j.Ds3Icon <= 0 || !File.Exists(src)) { log.Add($"{j.Item}\t{j.Name}\tno DS3 icon {j.Ds3Icon}: template's kept"); Interlocked.Increment(ref missing); return; }
                string tp = Path.Combine(ds2Icons, $"ic_{j.Template:D10}.tpf");
                if (!File.Exists(tp)) { log.Add($"{j.Item}\t{j.Name}\tno DS2 template icon {j.Template}: template's kept"); Interlocked.Increment(ref missing); return; }
                File.WriteAllBytes(Path.Combine(outDir, $"ic_{j.Item:D10}.tpf"), SpellIcon(tp, Dds.Read(TPF.Read(src).Textures[0].Bytes).DecodeTop(), j.Template, j.Item));
                if (item != null) lock (items) Set(item, "iconId", j.Item);
                Interlocked.Increment(ref ok);
                return;
            }
            if (item == null || j.Ds3Icon <= 0 || !File.Exists(src)) { log.Add($"{j.Item}\t{j.Name}\tno DS3 icon {j.Ds3Icon}: template's kept"); Interlocked.Increment(ref missing); return; }
            int templateIcon = I(item, "iconId");
            string tPath = Path.Combine(ds2Icons, $"ic_{templateIcon:D10}.tpf");
            if (!File.Exists(tPath)) { log.Add($"{j.Item}\t{j.Name}\tno DS2 template icon {templateIcon}: template's kept"); Interlocked.Increment(ref missing); return; }
            var tpf = TPF.Read(tPath);
            var tex = tpf.Textures[0];
            var size = Dds.Read(tex.Bytes);
            var icon = Dds.Read(TPF.Read(src).Textures[0].Bytes).DecodeTop();
            int width = size.Width, height = (int)Math.Round(icon.Height * (double)size.Width / icon.Width);
            if (height > size.Height) (width, height) = ((int)Math.Round(icon.Width * (double)size.Height / icon.Height), size.Height);
            var canvas = icon.ResizeArea(width, height).PadTo(size.Width, size.Height);
            tex.Name = tex.Name.Replace($"{templateIcon:D10}", $"{j.Item:D10}");
            tex.Bytes = Dds.Encode(canvas, BcFormat.BC3, mipmaps: false);
            tex.Format = 5;
            tex.Mipmaps = 1;
            File.WriteAllBytes(Path.Combine(outDir, $"ic_{j.Item:D10}.tpf"), tpf.Write());
            lock (items) Set(item, "iconId", j.Item);
            Interlocked.Increment(ref ok);
        });
        foreach (var f in reg.Files)
            if (Path.GetFileNameWithoutExtension(f.Name.Replace('\\', '/')) == "ItemParam") f.Bytes = items.Write();
        reg.Write(regPath);
        File.WriteAllLines(Path.Combine(outDs2, "icons.tsv"), new[] { "ds2Item\tname\tnote" }.Concat(log.Order()));
        Console.WriteLine($"DS2 icons: {ok} from DS3, {missing} keep the template's → {outDir}");
        return 0;
    }

    static int Fail(string m) { Console.Error.WriteLine(m); return 1; }

    /// <summary>A DS2 spell icon TPF (BC3, texture renamed to the item id) from a source picture on a DS2 template icon's
    /// canvas: the source's transparent margin trimmed, then fitted (aspect kept, centred) into the template picture's own
    /// opaque area, so it fills the frame as vanilla DS2 spell icons do (2026-11-15: the plain width fit left DS3 pictures
    /// small, spell-look proto-ds2-icons.jpg).</summary>
    public static byte[] SpellIcon(string templateTpf, Image source, int templateId, int item)
    {
        var tpf = TPF.Read(templateTpf); var tex = tpf.Textures[0];
        var tmpl = Dds.Read(tex.Bytes).DecodeTop();
        var canvas = FitToTemplate(source, tmpl);
        tex.Name = tex.Name.Replace($"{templateId:D10}", $"{item:D10}");
        tex.Bytes = Dds.Encode(canvas, BcFormat.BC3, mipmaps: false); tex.Format = 5; tex.Mipmaps = 1;
        return tpf.Write();
    }

    static (int X0, int Y0, int X1, int Y1) Opaque(Image img)
    {
        int x0 = img.Width, y0 = img.Height, x1 = -1, y1 = -1;
        for (int y = 0; y < img.Height; y++) for (int x = 0; x < img.Width; x++)
            if (img[x, y].A > 16) { if (x < x0) x0 = x; if (x > x1) x1 = x; if (y < y0) y0 = y; if (y > y1) y1 = y; }
        return x1 < x0 ? (0, 0, img.Width - 1, img.Height - 1) : (x0, y0, x1, y1);
    }

    public static Image FitToTemplate(Image source, Image template)
    {
        var (sx0, sy0, sx1, sy1) = Opaque(source);
        var src = source.Crop(sx0, sy0, sx1 - sx0 + 1, sy1 - sy0 + 1);
        var (tx0, ty0, tx1, ty1) = Opaque(template);
        int bw = tx1 - tx0 + 1, bh = ty1 - ty0 + 1;
        int w = bw, h = (int)Math.Round(src.Height * (double)bw / src.Width);
        if (h > bh) (w, h) = ((int)Math.Round(src.Width * (double)bh / src.Height), bh);
        var scaled = src.ResizeArea(Math.Max(1, w), Math.Max(1, h));
        var canvas = new Image(template.Width, template.Height);
        int ox = tx0 + (bw - scaled.Width) / 2, oy = ty0 + (bh - scaled.Height) / 2;
        for (int y = 0; y < scaled.Height; y++) for (int x = 0; x < scaled.Width; x++) canvas[ox + x, oy + y] = scaled[x, y];
        return canvas;
    }
}
