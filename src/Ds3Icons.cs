using Lordran.Tools.Textures;
using SoulsFormats;
using static GearPort.Cells;

namespace GearPort;

/// <summary>
/// port-ds3-icons --data0 IN --out DIR (run 22, 2026-11-15, Michael: "the icons for the weapons and armor in ds3 doesn't
/// seem to have ported"): the ported weapons, shields and armour in DS3 carried their DS3 template's iconId, so the
/// inventory showed the template's picture. Each now gets its own icon, from its source game:
/// <list type="bullet">
/// <item>Bonfire Collection's DS2 gear (its Rules\ds2-weapon-rows.tsv / ds2-armor-rows.tsv): the DS2 icon
/// data\ds2\menu\tex\icon\ic_NNNNNNNNNN.tpf (the DS2 item id; armour = ArmorParam id + 10,000,000).</item>
/// <item>GearPort's DS1 gear (out\ds3\ds1-to-ds3-weapons.tsv / -armor.tsv, result "new"): the DSR icon, sprite
/// "EquIcon_NNNN" of menu\menu.drb's "Icon" dialog on one of the Icon* atlases in menu\menu_N.tpf.dcx.</item>
/// </list>
/// DS3 draws an icon in two places, both found from the iconId alone:
/// <list type="bullet">
/// <item>the inventory grid: atlas texture MENU_Icon_{cat}{sheet:000} in menu\01_common.tpf.dcx, cat = iconId / 1000,
/// sheet = (iconId % 1000) / 144, a 12 x 12 grid of 160 px cells, cell = (iconId % 1000) % 144 (OBSERVED on vanilla
/// MENU_Icon_01000: weapon icons 1000.., "unused" cells marked, 2048 px sheets);</item>
/// <item>the item detail / codex picture: menu\knowledge\menu_knowledge_{iconId:00000}.tpf.dcx (512 x 512).</item>
/// </list>
/// Vanilla uses categories 0-9; the ports take IconBase (10000) + n, n in a stable order (DS2 weapons, DS2 armour, DS1
/// weapons, DS1 armour, each in its table's order), so reruns give the same ids. Every EquipParamWeapon row of an item
/// (base .. base + 9999: levels, infusions) gets iconId; EquipParamProtector gets iconIdM and iconIdF.
/// Writes DIR\Data0.bdt (a copy of IN, edited), DIR\menu\01_common.tpf.dcx (vanilla + the new sheets),
/// DIR\menu\knowledge\*.tpf.dcx and DIR\ds3-icons.tsv. Textures are BC7 (TPF format 102), as vanilla.
/// </summary>
public static class Ds3Icons
{
    public const int IconBase = 10000;   // no longer used for ids (see KnownSheets); kept for the log line
    /// <summary>The grid sheets DarkSoulsIII.exe names (OBSERVED: its string table; a new sheet name is never loaded).</summary>
    static readonly string[] KnownSheets = ["MENU_Icon_00000", "MENU_Icon_00001", "MENU_Icon_01000", "MENU_Icon_01001", "MENU_Icon_01002", "MENU_Icon_02000",
        "MENU_Icon_03000", "MENU_Icon_03001", "MENU_Icon_03002", "MENU_Icon_03003", "MENU_Icon_04000", "MENU_Icon_04001", "MENU_Icon_05000", "MENU_Icon_06000",
        "MENU_Icon_07000", "MENU_Icon_08000", "MENU_Icon_09000"];
    const int Cell = 160, Cols = 12, PerSheet = 144;
    // --reclaim 1 (2026-11-15, spell-look: 0 free cells left after run 22) counts / uses placeholder cells; OFF by default
    static bool ReclaimPlaceholders => Program.Paths.GetValueOrDefault("reclaim") == "1";

    sealed record Job(string Source, int SrcId, int Ds3, bool Armor, string Name, bool Spell = false);

    public static int Run()
    {
        if (!Program.Paths.TryGetValue("data0", out var data0) || !Program.Paths.TryGetValue("out", out var outDir))
        { Console.Error.WriteLine("port-ds3-icons needs --data0 Data0.bdt --out DIR"); return 1; }
        string data = Program.Paths["data"];
        string ds2Icons = Path.Combine(data, "ds2", "menu", "tex", "icon");
        string ds3Menu = Path.Combine(data, "ds3", "menu");
        string rules = Program.Paths.GetValueOrDefault("bc-rules", Path.Combine(data, "..", "src", "BonfireCollection", "Rules"));
        string outDs3 = Program.Paths.GetValueOrDefault("gp-out-ds3", Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "out", "ds3"));
        Directory.CreateDirectory(Path.Combine(outDir, "menu", "knowledge"));
        string work = Path.Combine(outDir, "Data0.bdt");
        if (!Path.GetFullPath(data0).Equals(Path.GetFullPath(work), StringComparison.OrdinalIgnoreCase)) File.Copy(data0, work, true);
        var reg = new Ds1ToDs3.Ds3Regulation(work);
        var wep = reg["EquipParamWeapon"]; var pro = reg["EquipParamProtector"]; var goods = reg["EquipParamGoods"];

        // ---- the items, in a stable order
        var jobs = new List<Job>();
        foreach (var (file, armor) in new[] { ("ds2-weapon-rows.tsv", false), ("ds2-armor-rows.tsv", true) })
            foreach (var c in File.ReadLines(Path.Combine(rules, file)).Where(l => l.Length > 0 && !l.StartsWith('#')).Select(l => l.Split('\t')))
                if (c.Length >= 2 && int.TryParse(c[0], out int a) && int.TryParse(c[1], out int b)) jobs.Add(new("ds2", a, b, armor, c.Length > 3 ? c[3] : ""));
        foreach (var (file, armor) in new[] { ("ds1-to-ds3-weapons.tsv", false), ("ds1-to-ds3-armor.tsv", true) })
        {
            var lines = File.ReadAllLines(Path.Combine(outDs3, file)).Select(l => l.Split('\t')).ToList();
            int C(string c) => Array.IndexOf(lines[0], c);
            foreach (var c in lines.Skip(1).Where(c => c.Length > C("ds3Id") && c[C("result")] == "new"))
                if (int.TryParse(c[C("ds1Id")], out int a) && int.TryParse(c[C("ds3Id")], out int b)) jobs.Add(new("dsr", a, b, armor, c[C("name")]));
        }
        // spells (2026-11-15, spell-look: all 70 showed their DS3 template's icon), after the gear so the gear keeps its ids:
        // out\ds3 spells.tsv (DS1: the sprite of the DSR Magic row's iconId) and ds2-spells.tsv (DS2: ic_ of the DS2 spell item)
        foreach (var (file, src) in new[] { ("spells.tsv", "dsr"), ("ds2-spells.tsv", "ds2") })
        {
            string sp = Path.Combine(outDs3, file);
            if (!File.Exists(sp)) continue;
            foreach (var c in File.ReadAllLines(sp).Skip(1).Select(l => l.Split('\t')).Where(c => c.Length > 3 && c[3] == "ok"))
                if (int.TryParse(c[0], out int a) && int.TryParse(c[2], out int b)) jobs.Add(new(src, a, b, false, c[1], Spell: true));
        }
        if (Program.Paths.GetValueOrDefault("only") == "spells") jobs.RemoveAll(j => !j.Spell);

        // ---- DSR sources: the "Icon" sprites and their atlases
        string dsr = Program.Paths.GetValueOrDefault("dsr", "");
        GameParams? dsrParams = null; DRB? drb = null; var sprites = new Dictionary<string, DRB.Shape.Sprite>(); var atlases = new Dictionary<string, Image>();
        string gp = Path.Combine(dsr, "param", "GameParam", "GameParam.parambnd.dcx");
        if (File.Exists(gp) && File.Exists(Path.Combine(dsr, "menu", "menu.drb.dcx")))
        {
            dsrParams = GameParams.LoadDsr(gp, Program.Paths["smithbox"]);
            drb = DRB.Read(DCX.Decompress(File.ReadAllBytes(Path.Combine(dsr, "menu", "menu.drb.dcx"))).ToArray(), DRB.DRBVersion.DarkSoulsRemastered);
            sprites = drb.Dlgs.First(d => d.Name == "Icon").Dlgos.Where(e => e.Shape is DRB.Shape.Sprite).ToDictionary(e => e.Name, e => (DRB.Shape.Sprite)e.Shape!);
            foreach (var f in Directory.GetFiles(Path.Combine(dsr, "menu"), "menu_*.tpf.dcx"))
                foreach (var t in TPF.Read(DCX.Decompress(File.ReadAllBytes(f)).ToArray()).Textures.Where(t => t.Name.StartsWith("Icon")))
                    atlases[t.Name] = Dds.Read(t.Bytes).DecodeTop();
        }
        else Console.WriteLine($"DS1-origin icons skipped: no DSR GameParam / menu.drb under '{dsr}'");

        Image? Source(Job j, out string why)
        {
            why = "";
            if (j.Source == "ds2")
            {
                string src = Path.Combine(ds2Icons, $"ic_{(j.Armor ? j.SrcId + 10_000_000 : j.SrcId):D10}.tpf");
                // a weapon variant row (Majestic Greatsword 1831000, Old Mirrah Greatsword 1911000) has no icon file of its own:
                // the base weapon's (1830000, 1910000) is the picture the game shows
                if (!File.Exists(src) && !j.Armor && !j.Spell) src = Path.Combine(ds2Icons, $"ic_{j.SrcId - j.SrcId % 10000:D10}.tpf");
                if (!File.Exists(src)) { why = "no DS2 icon"; return null; }
                return Dds.Read(TPF.Read(src).Textures[0].Bytes).DecodeTop();
            }
            if (dsrParams == null || drb == null) { why = "no DSR data"; return null; }
            var row = (j.Spell ? dsrParams["Magic"] : j.Armor ? dsrParams["EquipParamProtector"] : dsrParams["EquipParamWeapon"])[j.SrcId];
            int id = row == null ? -1 : j.Spell ? I(row, "iconId") : j.Armor ? (I(row, "iconIdM") > 0 ? I(row, "iconIdM") : I(row, "iconIdF")) : I(row, "iconId");
            if (!(sprites.TryGetValue($"EquIcon_{id:D4}", out var sp) || sprites.TryGetValue($"EquIcon_{id}", out sp)) || sp.TextureIndex < 0
                || !atlases.TryGetValue(drb.Textures[sp.TextureIndex].Name, out var atlas)) { why = $"no DSR icon sprite (iconId {id})"; return null; }
            int cw = sp.TexRightEdge - sp.TexLeftEdge, ch = sp.TexBottomEdge - sp.TexTopEdge;
            var crop = new Image(cw, ch);
            for (int y = 0; y < ch; y++) for (int x = 0; x < cw; x++) crop[x, y] = atlas[sp.TexLeftEdge + x, sp.TexTopEdge + y];
            return crop;
        }
        static Image Fit(Image img0, int box)
        {
            // trim the source's transparent margin (DS2 icons sit small in a tall canvas) and fill ~92% of the cell, as
            // vanilla DS3 icons do; centred
            int x0 = img0.Width, y0 = img0.Height, x1 = -1, y1 = -1;
            for (int y = 0; y < img0.Height; y++) for (int x = 0; x < img0.Width; x++)
                if (img0[x, y].A > 16) { if (x < x0) x0 = x; if (x > x1) x1 = x; if (y < y0) y0 = y; if (y > y1) y1 = y; }
            var img = img0;
            if (x1 >= x0 && y1 >= y0 && (x1 - x0 + 1 < img0.Width || y1 - y0 + 1 < img0.Height))
            {
                img = new Image(x1 - x0 + 1, y1 - y0 + 1);
                for (int y = 0; y < img.Height; y++) for (int x = 0; x < img.Width; x++) img[x, y] = img0[x0 + x, y0 + y];
            }
            int inner = (int)Math.Round(box * 0.92);
            int h0 = inner, w0 = (int)Math.Round(img.Width * (double)inner / img.Height);
            if (w0 > inner) (w0, h0) = (inner, (int)Math.Round(img.Height * (double)inner / img.Width));
            return img.ResizeArea(Math.Max(1, w0), Math.Max(1, h0)).PadTo(box, box);
        }
        static Image FitOld(Image img, int box)
        {
            int h = box, w = (int)Math.Round(img.Width * (double)box / img.Height);
            if (w > box) (w, h) = (box, (int)Math.Round(img.Height * (double)box / img.Width));
            return img.ResizeArea(Math.Max(1, w), Math.Max(1, h)).PadTo(box, box);
        }

        // ---- free icon ids: cells of the exe's 17 known sheets (DarkSoulsIII.exe lists MENU_Icon_00000 .. 09000 by name;
        // a sheet it doesn't list is never loaded) whose id no param uses; cells inside the sheet's current height first,
        // then the rows a short sheet gains when extended to 2048 px
        // --common-base FILE (2026-11-15, spell-look): the sheets start from an installed 01_common (run 22's gear cells kept)
        // instead of the vanilla one; with --only spells the gear keeps the ids it has
        var common = TPF.Read(DCX.Decompress(File.ReadAllBytes(Program.Paths.GetValueOrDefault("common-base", Path.Combine(ds3Menu, "01_common.tpf.dcx"))), out var commonComp).ToArray());
        var used = new HashSet<int>();
        foreach (var pn in reg.Params.Params.Keys)
        {
            var p = reg[pn];
            var f = p.AppliedParamdef.Fields.Select((d, i) => (d, i)).Where(x => x.d.InternalName.Contains("icon", StringComparison.OrdinalIgnoreCase)).Select(x => x.i).ToList();
            foreach (var r in p.Rows) foreach (int i in f) if (r.Cells[i].Value is IConvertible v && v is not float && v is not double && v is not string) used.Add(Convert.ToInt32(v));
        }
        // run 22 (test boot ct4): cells of MENU_Icon_08000 / 09000 (vanilla 2048 x 32) drew as an empty pedestal in game even
        // when painted, so those two sheets are not used. To make up for them, a cell a param does name but whose vanilla
        // art is only a placeholder (the red "???" cell, the red "Dummy" cell, or fully transparent) is reclaimed: the
        // rows naming it are cut/dummy rows that showed the placeholder anyway. OFF (coordinator, 2026-11-15): a placeholder
        // cell some param names may still be drawn elsewhere (buff bar, menus), so only cells no param names are taken.
        // --use-0809 1 (2026-11-16, spell-look): the gfx import records of MENU_DummyIcon_08000 / 09000 declare 32 x 32 (all other sheets
        // 160 x 160, one cell), which is why their cells drew empty (run 22); with the 30 menu gfx patched to 160 x 160
        // (ds3-gfx-icon-size) the two sheets hold 288 cells
        var unusable = Program.Paths.GetValueOrDefault("use-0809") == "1" ? new HashSet<string>() : new HashSet<string> { "MENU_Icon_08000", "MENU_Icon_09000" };
        var vanillaSheets = KnownSheets.Where(n => !unusable.Contains(n)).ToDictionary(n => n, n => Dds.Read(common.Textures.First(t => t.Name == n).Bytes).DecodeTop());
        static Image CellOf(Image sheet, int c) { var im = new Image(Cell, Cell); int ox = (c % Cols) * Cell, oy = (c / Cols) * Cell; for (int y = 0; y < Cell; y++) for (int x = 0; x < Cell; x++) im[x, y] = sheet[ox + x, oy + y]; return im; }
        var templates = new[] { CellOf(vanillaSheets["MENU_Icon_01000"], 4), CellOf(vanillaSheets["MENU_Icon_00000"], 27) };
        static double Diff(Image a, Image b) { long s = 0; for (int i = 0; i < a.Pixels.Length; i++) { var p = a.Pixels[i]; var q = b.Pixels[i]; s += Math.Abs(p.R - q.R) + Math.Abs(p.G - q.G) + Math.Abs(p.B - q.B) + Math.Abs(p.A - q.A); } return s / (double)(a.Pixels.Length * 4); }
        static bool Empty(Image a) => a.Pixels.All(p => p.A < 8);
        var free = new List<(int Id, int Rank)>();   // rank 0 = free inside the vanilla height, 1 = placeholder reclaimed, 2 = extension rows
        foreach (var sheetName in KnownSheets.Where(n => !unusable.Contains(n)))
        {
            int key = int.Parse(sheetName[10..]), cat = key / 1000, s = key % 1000;
            var van = vanillaSheets[sheetName];
            int rowsNow = Math.Min(Cols, van.Height / Cell);
            for (int c = 0; c < PerSheet; c++)
            {
                int idx = s * PerSheet + c; if (idx >= 1000) break;
                int id = cat * 1000 + idx;
                bool inside = c / Cols < rowsNow;
                if (!used.Contains(id)) free.Add((id, inside ? 0 : 2));
                else if (inside && ReclaimPlaceholders) { var cell = CellOf(van, c); if (Empty(cell) || templates.Any(t => Diff(cell, t) < 6)) free.Add((id, 1)); }
            }
        }
        var freeIds = free.OrderBy(x => x.Rank).Select(x => x.Id).ToList();
        Console.WriteLine($"cells: {free.Count(x => x.Rank == 0)} free inside, {free.Count(x => x.Rank == 1)} placeholder cells reclaimed, {free.Count(x => x.Rank == 2)} in extension rows (sheets 08000/09000 not used)");

        // ---- icons: knowledge file + grid cell
        var shell = TPF.Read(DCX.Decompress(File.ReadAllBytes(Path.Combine(ds3Menu, "knowledge", "menu_knowledge_00001.tpf.dcx")), out var shellComp).ToArray());
        var cells = new Image?[jobs.Count]; var log = new string?[jobs.Count]; var ids = new int[jobs.Count];
        int n = 0; var seen = new Dictionary<string, int>();
        for (int k = 0; k < jobs.Count; k++)
        {
            var j = jobs[k];
            bool hasRow = j.Spell ? goods[j.Ds3] != null : j.Armor ? pro[j.Ds3] != null : wep[j.Ds3] != null;
            if (!hasRow) { log[k] = $"{j.Source}\t{j.SrcId}\t{j.Ds3}\t-\t{j.Name}\tno DS3 row"; continue; }
            var img = Source(j, out var why);
            if (img == null) { log[k] = $"{j.Source}\t{j.SrcId}\t{j.Ds3}\t-\t{j.Name}\t{why}: template's kept"; continue; }
            var fitted = Fit(img, Cell);
            // the same picture twice (DS2 / DS1 reuse one icon file, or two rows of one item) shares one cell
            string key = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(fitted.Pixels.SelectMany(p => new[] { p.R, p.G, p.B, p.A }).ToArray()));
            if (seen.TryGetValue(key, out int shared))
            {
                ids[k] = shared;
                if (j.Spell) Set(goods[j.Ds3]!, "iconId", shared);
                else if (j.Armor) { var r = pro[j.Ds3]; Set(r, "iconIdM", shared); Set(r, "iconIdF", shared); }
                else foreach (var r in wep.Rows.Where(r => r.ID >= j.Ds3 && r.ID < j.Ds3 + 10000)) Set(r, "iconId", shared);
                log[k] = $"{j.Source}\t{j.SrcId}\t{j.Ds3}\t{shared}\t{j.Name}\tok (shares an identical picture)";
                continue;
            }
            if (n >= freeIds.Count) { log[k] = $"{j.Source}\t{j.SrcId}\t{j.Ds3}\t-\t{j.Name}\tno free icon cell left: template's kept"; continue; }
            ids[k] = freeIds[n++];
            seen[key] = ids[k];
            cells[k] = fitted;
            var know = Fit(img, 512);
            var tpf = new TPF { Platform = shell.Platform, Encoding = shell.Encoding, Flag2 = shell.Flag2 };
            tpf.Textures.Add(new TPF.Texture($"MENU_Knowledge_{ids[k]:D5}", 102, shell.Textures[0].Flags1, Dds.Encode(know, BcFormat.BC7, mipmaps: false), shell.Platform) { Type = shell.Textures[0].Type, Mipmaps = 1 });
            File.WriteAllBytes(Path.Combine(outDir, "menu", "knowledge", $"menu_knowledge_{ids[k]:D5}.tpf.dcx"), DCX.Compress(tpf.Write(), shellComp));
            if (j.Spell) Set(goods[j.Ds3]!, "iconId", ids[k]);
            else if (j.Armor) { var r = pro[j.Ds3]; Set(r, "iconIdM", ids[k]); Set(r, "iconIdF", ids[k]); }
            else foreach (var r in wep.Rows.Where(r => r.ID >= j.Ds3 && r.ID < j.Ds3 + 10000)) Set(r, "iconId", ids[k]);
            log[k] = $"{j.Source}\t{j.SrcId}\t{j.Ds3}\t{ids[k]}\t{j.Name}\tok";
        }

        // ---- the cells, drawn into the vanilla sheets (a short sheet is extended downwards, its vanilla rows unchanged)
        var bySheet = Enumerable.Range(0, jobs.Count).Where(k => cells[k] != null).GroupBy(k => (ids[k] / 1000) * 1000 + (ids[k] % 1000) / PerSheet);
        var t0 = common.Textures.First(t => t.Name == "MENU_Icon_01000");
        int sheets = 0;
        foreach (var g in bySheet.OrderBy(g => g.Key))
        {
            string sheetName = $"MENU_Icon_{g.Key:D5}";
            var vanilla = Dds.Read(common.Textures.First(t => t.Name == sheetName).Bytes).DecodeTop();
            int maxCell = g.Max(k => (ids[k] % 1000) % PerSheet);
            int rowsUsed = maxCell / Cols + 1, height = Math.Max(256, vanilla.Height); while (height < rowsUsed * Cell) height *= 2;
            var sheet = new Image(2048, height);
            for (int y = 0; y < vanilla.Height; y++) for (int x = 0; x < Math.Min(2048, vanilla.Width); x++) sheet[x, y] = vanilla[x, y];
            foreach (int k in g)
            {
                int c = (ids[k] % 1000) % PerSheet, ox = (c % Cols) * Cell, oy = (c / Cols) * Cell;
                var cell = cells[k]!;
                for (int y = 0; y < Cell; y++) for (int x = 0; x < Cell; x++) sheet[ox + x, oy + y] = cell[x, y];
            }
            string name = $"MENU_Icon_{g.Key:D5}";
            common.Textures.RemoveAll(t => t.Name == name);
            common.Textures.Add(new TPF.Texture(name, 102, t0.Flags1, Dds.Encode(sheet, BcFormat.BC7, mipmaps: false), common.Platform) { Type = t0.Type, Mipmaps = 1 });
            sheets++;
        }
        File.WriteAllBytes(Path.Combine(outDir, "menu", "01_common.tpf.dcx"), DCX.Compress(common.Write(), commonComp));

        reg.Save("EquipParamWeapon"); reg.Save("EquipParamProtector"); reg.Save("EquipParamGoods");
        File.WriteAllLines(Path.Combine(outDir, "ds3-icons.tsv"), new[] { "source\tsrcItem\tds3Row\ticonId\tname\tresult" }.Concat(log.Where(l => l != null).Select(l => l!)));
        int ok = log.Count(l => l != null && l.Contains("\tok")), sharedN = log.Count(l => l != null && l.Contains("identical picture"));
        Console.WriteLine($"DS3 icons: {ok} of {jobs.Count} items ({jobs.Count(j => j.Source == "ds2")} DS2, {jobs.Count(j => j.Source == "dsr")} DS1), {sheets} grid sheets changed, {sharedN} sharing an identical picture, {n} of {freeIds.Count} free cells used ({free.Count(x => x.Rank < 2)} inside the sheets' current heights) -> {outDir}");
        return 0;
    }
}


