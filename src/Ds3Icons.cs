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
/// <item>Vanilla DS3 rows with no icon (iconIdM 0, the TEST DATA cell) named "ds3:armour" in Rules\ds3-icon-overrides.tsv: the
/// unused vanilla DS3 picture made for them (stock 01_common cell + menu_knowledge file), in a cell of their own.</item>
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

    /// <summary>Kind "" = weapon / armour / spell by the flags; "goods" (EquipParamGoods) and "ring" (EquipParamAccessory) are
    /// the goods / ring ports (2026-11-16, out\goods-ports.tsv / ring-ports.tsv rows with to = ds3).</summary>
    sealed record Job(string Source, int SrcId, int Ds3, bool Armor, string Name, bool Spell = false, string Kind = "");

    // ---- extension rows (2026-11-16, DSCollection dscboot [ds3_icons], docs/research/ds3-icon-sheets.md): icon id 20000 + k
    // is drawn by dscboot's MakeIconSpec hook from host sheet k / 156, row 12 + (k % 156) / 12, column k % 12 (160 px cells).
    // The game alone draws no icon for 20000+ (MakeIconSpec: category > 9), so these ids never show another item's picture.
    public const int ExtBase = 20000, ExtPerHost = 156, ExtFirstRow = 12, ExtHeight = 4096;
    static readonly int[] ExtHosts = [0, 1, 1000, 1001, 1002, 2000, 3000, 3001, 3002, 3003, 4000, 4001, 5000, 6000, 7000];
    public static int ExtCount => ExtHosts.Length * ExtPerHost;   // 2340
    /// <summary>(host sheet key, pixel x, pixel y) of an extension id.</summary>
    public static (int Key, int X, int Y) ExtCell(int id)
    {
        int k = id - ExtBase, c = k % ExtPerHost;
        return (ExtHosts[k / ExtPerHost], c % Cols * Cell, (ExtFirstRow + c / Cols) * Cell);
    }
    static bool IsExt(int id) => id >= ExtBase && id < ExtBase + ExtCount;

    // ---- strips (2026-12-06, boot isf3; DSCollection dscboot [ds3_icons] strip range): in the menus a stock sheet taller than
    // 2048 px draws its own cells squashed (the cell below in the other half: the red "Dummy" placeholder under the Estus
    // Flask), so the extension rows above are retired: an installed extension id is moved (installed picture kept) and new
    // ports go to spare cells or strips. Icon id 23000 + k: MENU_Icon_08000 (k < 132) or 09000, row 1 + (k % 132) / 12,
    // column k % 12. Those two sheets (vanilla 2048 x 32: the 26 px status strip in rows 0-31) become 2048 x 2048, and their
    // menu gfx import records 160 x 160 (Ds3GfxIconSize, written to OUT\menu with every run).
    public const int StripBase = 23000, StripPerSheet = 132, StripCount = 264;
    static readonly int[] StripKeys = [8000, 9000];
    public static bool IsStrip(int id) => id >= StripBase && id < StripBase + StripCount;
    public static (int Key, int X, int Y) StripCell(int id)
    {
        int k = id - StripBase, c = k % StripPerSheet;
        return (StripKeys[k / StripPerSheet], c % Cols * Cell, (1 + c / Cols) * Cell);
    }

    /// <summary>Copies into BC7 DDS <paramref name="enc"/> (encW x encH) every 4 x 4 block of BC7 DDS <paramref name="base"/>
    /// (baseW x baseH, same width) that lies outside the given 160 px cells; returns the blocks copied (0 = formats differ).
    /// BC7 blocks are independent, so the kept area decodes to exactly the base's pixels.</summary>
    static int SpliceBlocks(byte[] enc, int encW, int encH, byte[] base_, int baseW, int baseH, List<(int X, int Y)> newCells)
    {
        int eh = BcHeader(enc, encW, encH), bh = BcHeader(base_, baseW, baseH);
        if (eh == 0 || bh == 0 || encW != baseW) return 0;
        int bw = encW / 4, rows = Math.Min(encH, baseH) / 4, n = 0;
        for (int by = 0; by < rows; by++)
            for (int bx = 0; bx < bw; bx++)
            {
                int px = bx * 4, py = by * 4;
                if (newCells.Any(c => px >= c.X && px < c.X + Cell && py >= c.Y && py < c.Y + Cell)) continue;
                Buffer.BlockCopy(base_, bh + (by * bw + bx) * 16, enc, eh + (by * bw + bx) * 16, 16); n++;
            }
        return n;
    }

    /// <summary>Header length of a BC7 DDS (magic + header + DX10 header) when its data is exactly one BC7 level of w x h,
    /// else 0.</summary>
    static int BcHeader(byte[] dds, int w, int h)
    {
        if (dds.Length < 148 || BitConverter.ToUInt32(dds, 0) != 0x20534444) return 0;
        bool dx10 = BitConverter.ToUInt32(dds, 84) == 0x30315844;   // "DX10"
        if (!dx10) return 0;
        uint fmt = BitConverter.ToUInt32(dds, 128);
        if (fmt is not (97 or 98 or 99)) return 0;                     // BC7_TYPELESS / UNORM / UNORM_SRGB
        int head = 148, data = (w + 3) / 4 * ((h + 3) / 4) * 16;
        return dds.Length >= head + data ? head : 0;
    }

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
        // goods and rings (2026-11-16): GearPort's goods / ring ports into DS3 (out\goods-ports.tsv, out\ring-ports.tsv: to = ds3,
        // result ok; toId = the DS3 EquipParamGoods / EquipParamAccessory row), after everything else so earlier ids stay
        string gpOut = Path.GetFullPath(Path.Combine(outDs3, ".."));
        foreach (var (file, kind) in new[] { ("goods-ports.tsv", "goods"), ("ring-ports.tsv", "ring") })
        {
            string fp = Path.Combine(gpOut, file);
            if (!File.Exists(fp)) { Console.WriteLine($"{file} not found under {gpOut}: no {kind} icons"); continue; }
            var lines = File.ReadAllLines(fp).Select(l => l.Split('\t')).ToList();
            int C(string c) => Array.IndexOf(lines[0], c);
            foreach (var c in lines.Skip(1).Where(c => c.Length > C("result") && c[C("to")] == "ds3" && c[C("result")] == "ok" && (c[C("from")] is "ds2" or "dsr")))
                if (int.TryParse(c[C("fromId")], out int a) && int.TryParse(c[C("toId")], out int b)) jobs.Add(new(c[C("from")], a, b, false, c[C("name")], Kind: kind));
        }
        // vanilla DS3 rows with no icon of their own (2026-12-04, Man Serpent's Mask 59500000: iconIdM 0 = the TEST DATA cell):
        // Rules\ds3-icon-overrides.tsv lines "ds3:armour ROW VANILLA_ICON" name the unused vanilla picture made for them. Last in
        // the order, so every earlier item keeps its id.
        string ovFile = Path.Combine(AppContext.BaseDirectory, "Rules", "ds3-icon-overrides.tsv");
        if (File.Exists(ovFile))
            foreach (var c in File.ReadLines(ovFile).Where(l => l.StartsWith("ds3:armour\t")).Select(l => l.Split('\t')))
                if (c.Length >= 3 && int.TryParse(c[1], out int row)) jobs.Add(new("ds3", row, row, true, c.Length > 3 ? c[3] : ""));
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

        SoulsFormats.PARAM? ds2Items = null;
        // Rules\ds3-icon-overrides.tsv (queue 2026-12-03): source, srcId, the source icon id to use instead (DSR: an EquIcon sprite id)
        // for items whose own source icon is blank (DSR Dragon Head / Body / Arms / Legs: iconId 0 = an empty sprite). Such an item is
        // re-picked even in incremental runs (its installed id is not kept).
        var overrides = new Dictionary<(string, int), int>();
        string ovPath = Path.Combine(AppContext.BaseDirectory, "Rules", "ds3-icon-overrides.tsv");
        if (File.Exists(ovPath))
            foreach (var c in File.ReadLines(ovPath).Where(l => l.Length > 0 && !l.StartsWith('#')).Select(l => l.Split('\t')))
                if (c.Length >= 3 && int.TryParse(c[1], out int a) && int.TryParse(c[2], out int b)) overrides[(c[0], a)] = b;
        // key: the source plus the row kind (a DSR weapon and a DSR armour piece can share an id: 1002000)
        static string OvKey(Job j) => j.Source + (j.Spell ? ":spell" : j.Kind != "" ? ":" + j.Kind : j.Armor ? ":armour" : ":weapon");
        // vanilla DS3 sources (Source "ds3"): the stock 01_common (not --common-base: its free cells may hold ports by now) and the
        // stock knowledge files
        TPF? vanillaCommon = null;
        Image? VanillaCell(int icon)
        {
            vanillaCommon ??= TPF.Read(DCX.Decompress(File.ReadAllBytes(Path.Combine(ds3Menu, "01_common.tpf.dcx"))).ToArray());
            int cat = icon / 1000, idx = icon % 1000, c = idx % PerSheet;
            var tex = vanillaCommon.Textures.FirstOrDefault(t => t.Name == $"MENU_Icon_{cat:D2}{idx / PerSheet:D3}");
            if (tex == null) return null;
            var s = Dds.Read(tex.Bytes).DecodeTop();
            int ox = c % Cols * Cell, oy = c / Cols * Cell;
            if (s.Height < oy + Cell) return null;
            var im = new Image(Cell, Cell);
            for (int y = 0; y < Cell; y++) for (int x = 0; x < Cell; x++) im[x, y] = s[ox + x, oy + y];
            return im.Pixels.Any(p => p.A >= 8) ? im : null;
        }
        Image? Source(Job j, out string why)
        {
            why = "";
            if (j.Source == "ds3")
            {
                int icon = overrides.GetValueOrDefault((OvKey(j), j.SrcId), -1);
                string kf = Path.Combine(ds3Menu, "knowledge", $"menu_knowledge_{icon:D5}.tpf.dcx");
                if (icon <= 0 || !File.Exists(kf) || VanillaCell(icon) == null) { why = $"no vanilla DS3 picture {icon}"; return null; }
                return Dds.Read(TPF.Read(kf).Textures[0].Bytes).DecodeTop();
            }
            if (j.Source == "ds2")
            {
                string src = Path.Combine(ds2Icons, $"ic_{(j.Armor ? j.SrcId + 10_000_000 : j.SrcId):D10}.tpf");
                // a weapon variant row (Majestic Greatsword 1831000, Old Mirrah Greatsword 1911000) has no icon file of its own:
                // the base weapon's (1830000, 1910000) is the picture the game shows
                if (!File.Exists(src) && !j.Armor && !j.Spell && j.Kind == "") src = Path.Combine(ds2Icons, $"ic_{j.SrcId - j.SrcId % 10000:D10}.tpf");
                // as DsrIcons: a ring's +1 / +2 row uses the base ring's file; goods whose picture is another id's (boss souls)
                // name it in ItemParam iconId
                if (!File.Exists(src) && j.Kind == "ring") src = Path.Combine(ds2Icons, $"ic_{j.SrcId - j.SrcId % 1000:D10}.tpf");
                if (!File.Exists(src) && j.Kind == "goods")
                {
                    ds2Items ??= GameParams.LoadDs2(Program.Paths["ds2-reg"], Program.Paths["smithbox"])["ItemParam"];
                    if (ds2Items[j.SrcId] is { } it) src = Path.Combine(ds2Icons, $"ic_{I(it, "iconId"):D10}.tpf");
                }
                if (!File.Exists(src)) { why = "no DS2 icon"; return null; }
                return Dds.Read(TPF.Read(src).Textures[0].Bytes).DecodeTop();
            }
            if (dsrParams == null || drb == null) { why = "no DSR data"; return null; }
            var row = (j.Kind == "goods" ? dsrParams["EquipParamGoods"] : j.Kind == "ring" ? dsrParams["EquipParamAccessory"]
                : j.Spell ? dsrParams["Magic"] : j.Armor ? dsrParams["EquipParamProtector"] : dsrParams["EquipParamWeapon"])[j.SrcId];
            int id = row == null ? -1 : j.Spell ? I(row, "iconId") : j.Armor ? (I(row, "iconIdM") > 0 ? I(row, "iconIdM") : I(row, "iconIdF")) : I(row, "iconId");
            if (overrides.TryGetValue((OvKey(j), j.SrcId), out int ovId)) id = ovId;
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
        var acc = reg["EquipParamAccessory"];
        PARAM.Row? RowOf(Job j) => j.Kind == "ring" ? acc[j.Ds3] : j.Spell || j.Kind == "goods" ? goods[j.Ds3] : j.Armor ? pro[j.Ds3] : wep[j.Ds3];
        void SetIcon(Job j, int id)
        {
            if (j.Kind == "ring") Set(acc[j.Ds3]!, "iconId", id);
            else if (j.Spell || j.Kind == "goods") Set(goods[j.Ds3]!, "iconId", id);
            else if (j.Armor) { var r = pro[j.Ds3]; Set(r, "iconIdM", id); Set(r, "iconIdF", id); }
            else foreach (var r in wep.Rows.Where(r => r.ID >= j.Ds3 && r.ID < j.Ds3 + 10000)) Set(r, "iconId", id);
        }
        // --ext-rows 1 (default; 0 = off): items left without a free stock cell get extension ids (see ExtCell)
        // with --common-base (an installed 01_common whose cells match the params), a port whose row already holds its own
        // icon id (one no row of the pre-port regulation uses, so not its template's) keeps it: the cell is in the base
        // sheet already. Reruns therefore only add; ids never move.
        bool incremental = Program.Paths.ContainsKey("common-base");
        var templateIds = new HashSet<int>();
        if (incremental)
        {
            var before = GameParams.LoadDs3(Program.Paths["ds3-reg"], Program.Paths["smithbox"]);
            foreach (var (pn, p) in before.Params)
                foreach (var r in p.Rows)
                    foreach (var c in r.Cells.Where(c => c.Def.InternalName.Contains("icon", StringComparison.OrdinalIgnoreCase)))
                        if (c.Value is IConvertible v && v is not float && v is not double && v is not string) templateIds.Add(Convert.ToInt32(v));
        }
        int extUsed = 0;
        var kept = new bool[jobs.Count];
        var moved = new Dictionary<int, int>();   // job -> its installed extension id (20000-22339, the old taller-sheet layout)
        var keptStrip = new HashSet<int>(); var keptStock = new HashSet<int>();
        if (incremental)
            for (int k = 0; k < jobs.Count; k++)
            {
                var j = jobs[k]; var row = RowOf(j);
                if (row == null) continue;
                int cur = j.Armor && j.Kind == "" && !j.Spell ? I(row, "iconIdM") : I(row, "iconId");
                bool isOverride = overrides.ContainsKey((OvKey(j), j.SrcId));
                if (cur > 0 && IsExt(cur) && !templateIds.Contains(cur)) { moved[k] = cur; continue; }
                if (isOverride) continue;
                if (cur > 0 && !templateIds.Contains(cur) && (cur < 10000 || IsStrip(cur)))
                {
                    kept[k] = true; ids[k] = cur;
                    if (IsStrip(cur)) keptStrip.Add(cur); else keptStock.Add(cur);
                    log[k] = $"{j.Source}\t{j.SrcId}\t{j.Ds3}\t{cur}\t{j.Name}\tok (kept: its own icon is installed)";
                }
            }
        // 2026-12-06 (queue\ds3-iconsheet-fix3, boot isf3): no stock sheet grows past 2048 px (in the menus a taller sheet's
        // stock cells draw squashed with the cell below, the red "Dummy" under the Estus Flask). A port without a free stock
        // cell gets, in order, a spare cell (Rules\ds3-icon-strips.tsv "spare": vanilla placeholder art only cut rows name)
        // or a strip id 23000-23263 (rows 1-11 of MENU_Icon_08000 / 09000, see StripCell; dscboot [ds3_icons] draws them).
        var stripRules = File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Rules", "ds3-icon-strips.tsv")).Where(l => l.Length > 0 && !l.StartsWith('#')).Select(l => l.Split('\t')).ToList();
        var spares = stripRules.Where(c => c[0] == "spare").Select(c => int.Parse(c[1])).Where(id => !keptStock.Contains(id)).ToList();
        var spareSet = new HashSet<int>(stripRules.Where(c => c[0] == "spare").Select(c => int.Parse(c[1])));
        var shares = stripRules.Where(c => c[0] == "share").ToDictionary(c => int.Parse(c[1]), c => int.Parse(c[2]));
        int spareAt = 0, nextStrip = StripBase;
        int NextCell()
        {
            if (spareAt < spares.Count) return spares[spareAt++];
            while (nextStrip < StripBase + StripCount && keptStrip.Contains(nextStrip)) nextStrip++;
            return nextStrip < StripBase + StripCount ? nextStrip++ : -1;
        }
        // the installed cells of moved items (old layout: host sheets taller than 2048), read before any sheet is rewritten
        var baseSheets = new Dictionary<int, Image>();
        Image? InstalledCell(int id)
        {
            var (hk, hx, hy) = ExtCell(id);
            if (!baseSheets.TryGetValue(hk, out var s))
            {
                var t = common.Textures.FirstOrDefault(t => t.Name == $"MENU_Icon_{hk:D5}");
                if (t == null) return null;
                baseSheets[hk] = s = Dds.Read(t.Bytes).DecodeTop();
            }
            if (s.Height < hy + Cell) return null;
            var c = new Image(Cell, Cell);
            for (int y = 0; y < Cell; y++) for (int x = 0; x < Cell; x++) c[x, y] = s[hx + x, hy + y];
            return c;
        }
        string knowledgeBase = Program.Paths.TryGetValue("knowledge-base", out var kb) ? kb
            : Path.Combine(Path.GetDirectoryName(Program.Paths.GetValueOrDefault("common-base", "")) ?? "", "knowledge");
        string Hash(Image im) => Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(im.Pixels.SelectMany(p => new[] { p.R, p.G, p.B, p.A }).ToArray()));
        // moved items first, by installed id; a "share" rule's item (a near-identical picture) after the others, on its partner's cell
        var handled = new bool[jobs.Count];
        foreach (int k in moved.Keys.OrderBy(k => shares.ContainsKey(moved[k]) ? 1 : 0).ThenBy(k => moved[k]).ThenBy(k => k))
        {
            var j = jobs[k]; int oldId = moved[k], src = shares.GetValueOrDefault(oldId, oldId);
            var pic = InstalledCell(src);
            string oldKnow = Path.Combine(knowledgeBase, $"menu_knowledge_{src:D5}.tpf.dcx");
            if (pic == null || !File.Exists(oldKnow)) continue;   // left to the loop below (picture from the source)
            handled[k] = true;
            string key = Hash(pic);
            if (seen.TryGetValue(key, out int shared))
            {
                ids[k] = shared; SetIcon(j, shared);
                log[k] = $"{j.Source}\t{j.SrcId}\t{j.Ds3}\t{shared}\t{j.Name}\tok (shares an identical picture; moved from {oldId})";
                continue;
            }
            int id = NextCell();
            if (id < 0) { log[k] = $"{j.Source}\t{j.SrcId}\t{j.Ds3}\t-\t{j.Name}\tno free icon cell left (spare cells and strips full): moved from {oldId}, NO ICON"; continue; }
            seen[key] = id; ids[k] = id; cells[k] = pic; extUsed++;
            var old = TPF.Read(DCX.Decompress(File.ReadAllBytes(oldKnow), out var oldComp).ToArray());
            foreach (var t in old.Textures) t.Name = $"MENU_Knowledge_{id:D5}";
            File.WriteAllBytes(Path.Combine(outDir, "menu", "knowledge", $"menu_knowledge_{id:D5}.tpf.dcx"), DCX.Compress(old.Write(), oldComp));
            SetIcon(j, id);
            log[k] = $"{j.Source}\t{j.SrcId}\t{j.Ds3}\t{id}\t{j.Name}\tok ({(IsStrip(id) ? "strip" : "spare cell")}; moved from {oldId}, installed picture kept)";
        }
        for (int k = 0; k < jobs.Count; k++)
        {
            var j = jobs[k];
            if (kept[k] || handled[k]) continue;
            bool hasRow = RowOf(j) != null;
            if (!hasRow) { log[k] = $"{j.Source}\t{j.SrcId}\t{j.Ds3}\t-\t{j.Name}\tno DS3 row"; continue; }
            var img = Source(j, out var why);
            if (img == null) { log[k] = $"{j.Source}\t{j.SrcId}\t{j.Ds3}\t-\t{j.Name}\t{why}: template's kept"; continue; }
            // a vanilla DS3 picture is used as made: its stock grid cell and its stock 512 px detail picture
            var fitted = j.Source == "ds3" ? VanillaCell(overrides[(OvKey(j), j.SrcId)])! : Fit(img, Cell);
            // the same picture twice (DS2 / DS1 reuse one icon file, or two rows of one item) shares one cell
            string key = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(fitted.Pixels.SelectMany(p => new[] { p.R, p.G, p.B, p.A }).ToArray()));
            if (seen.TryGetValue(key, out int shared))
            {
                ids[k] = shared;
                SetIcon(j, shared);
                log[k] = $"{j.Source}\t{j.SrcId}\t{j.Ds3}\t{shared}\t{j.Name}\tok (shares an identical picture)";
                continue;
            }
            if (n < freeIds.Count) ids[k] = freeIds[n++];
            else if (NextCell() is int nc && nc >= 0) { ids[k] = nc; extUsed++; }
            else { log[k] = $"{j.Source}\t{j.SrcId}\t{j.Ds3}\t-\t{j.Name}\tno free icon cell left (spare cells and strips full): template's kept"; continue; }
            seen[key] = ids[k];
            cells[k] = fitted;
            var know = j.Source == "ds3" && img.Width == 512 && img.Height == 512 ? img : Fit(img, 512);
            var tpf = new TPF { Platform = shell.Platform, Encoding = shell.Encoding, Flag2 = shell.Flag2 };
            tpf.Textures.Add(new TPF.Texture($"MENU_Knowledge_{ids[k]:D5}", 102, shell.Textures[0].Flags1, Dds.Encode(know, BcFormat.BC7, mipmaps: false), shell.Platform) { Type = shell.Textures[0].Type, Mipmaps = 1 });
            File.WriteAllBytes(Path.Combine(outDir, "menu", "knowledge", $"menu_knowledge_{ids[k]:D5}.tpf.dcx"), DCX.Compress(tpf.Write(), shellComp));
            SetIcon(j, ids[k]);
            log[k] = $"{j.Source}\t{j.SrcId}\t{j.Ds3}\t{ids[k]}\t{j.Name}\tok{(IsStrip(ids[k]) ? " (strip)" : spareSet.Contains(ids[k]) ? " (spare cell)" : "")}";
        }

        // ---- every stock sheet taller than 2048 (an earlier run's extension rows) is cut to 2048: its first 512 BC7 block rows
        // (rows 0-11 of 160 px cells and the 128 px below) are kept byte for byte, in place in the binder
        foreach (var t in common.Textures.Where(t => t.Name.StartsWith("MENU_Icon_") && BitConverter.ToInt32(t.Bytes, 12) > 2048).ToList())
        {
            int h0 = BitConverter.ToInt32(t.Bytes, 12), w0 = BitConverter.ToInt32(t.Bytes, 16), hdr = BcHeader(t.Bytes, w0, h0);
            if (hdr == 0) throw new InvalidDataException($"{t.Name}: not one BC7 level, cannot cut");
            long keep = (long)(w0 / 4) * (2048 / 4) * 16;
            var nb = new byte[hdr + keep];
            Buffer.BlockCopy(t.Bytes, 0, nb, 0, (int)(hdr + keep));
            BitConverter.GetBytes(2048).CopyTo(nb, 12); BitConverter.GetBytes((int)keep).CopyTo(nb, 20);
            t.Bytes = nb;
            Console.WriteLine($"sheet cut: {t.Name} {w0}x{h0} -> {w0}x2048");
        }
        // ---- the cells, drawn into the vanilla sheets (a short sheet is extended downwards, its vanilla rows unchanged)
        var bySheet = Enumerable.Range(0, jobs.Count).Where(k => cells[k] != null && ids[k] < 10000 && !spareSet.Contains(ids[k])).GroupBy(k => (ids[k] / 1000) * 1000 + (ids[k] % 1000) / PerSheet);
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
            byte[] encS = Dds.Encode(sheet, BcFormat.BC7, mipmaps: false);
            // every block outside the new cells keeps the base texture's BC7 bytes (no lossy re-encode of existing icons)
            var newRects = g.Select(k => { int c = (ids[k] % 1000) % PerSheet; return ((c % Cols) * Cell, (c / Cols) * Cell); }).ToList();
            var baseBytesS = common.Textures.First(t => t.Name == name).Bytes;
            int copiedS = SpliceBlocks(encS, 2048, height, baseBytesS, vanilla.Width, vanilla.Height, newRects);
            var backS = Dds.Read(encS).DecodeTop(); long diffS = 0;
            for (int y = 0; y < vanilla.Height; y++) for (int x = 0; x < Math.Min(2048, vanilla.Width); x++)
            {
                if (newRects.Any(c => x >= c.Item1 && x < c.Item1 + Cell && y >= c.Item2 && y < c.Item2 + Cell)) continue;
                var p = backS[x, y]; var q = vanilla[x, y]; if (p.R != q.R || p.G != q.G || p.B != q.B || p.A != q.A) diffS++;
            }
            Console.WriteLine($"stock cells: {name} {g.Count()} new cells, {copiedS} base blocks kept byte for byte, {diffS} pixels outside them differ");
            common.Textures.RemoveAll(t => t.Name == name);
            common.Textures.Add(new TPF.Texture(name, 102, t0.Flags1, encS, common.Platform) { Type = t0.Type, Mipmaps = 1 });
            sheets++;
        }
        // ---- spare cells (2048-tall stock sheets, in place): only their BC7 blocks are re-encoded, every other block is kept
        var extLog = new List<string>();
        foreach (var g in Enumerable.Range(0, jobs.Count).Where(k => cells[k] != null && spareSet.Contains(ids[k])).OrderBy(k => ids[k])
                     .GroupBy(k => ids[k] / 1000 * 1000 + ids[k] % 1000 / PerSheet))
        {
            var t = common.Textures.First(t => t.Name == $"MENU_Icon_{g.Key:D5}");
            var img = Dds.Read(t.Bytes).DecodeTop();
            var rects = new List<(int, int)>();
            foreach (int k in g)
            {
                int c = ids[k] % 1000 % PerSheet, ox = c % Cols * Cell, oy = c / Cols * Cell; rects.Add((ox, oy));
                for (int y = 0; y < Cell; y++) for (int x = 0; x < Cell; x++) img[ox + x, oy + y] = cells[k]![x, y];
            }
            byte[] enc = Dds.Encode(img, BcFormat.BC7, mipmaps: false);
            SpliceBlocks(enc, img.Width, img.Height, t.Bytes, img.Width, img.Height, rects);
            t.Bytes = enc;
            extLog.Add($"MENU_Icon_{g.Key:D5}\t{img.Width}x{img.Height}\t{g.Count()} spare cells");
            Console.WriteLine($"spare cells: {extLog[^1]}"); sheets++;
        }
        // ---- strips: MENU_Icon_08000 / 09000 (vanilla 2048 x 32, the 26 px status strip) become 2048 x 2048: the strip's BC7
        // blocks stay byte for byte in rows 0-31, ported icons fill rows 1-11 (a later run keeps the cells already there)
        foreach (int skey in StripKeys)
        {
            var t = common.Textures.First(t => t.Name == $"MENU_Icon_{skey:D5}");
            var ks = Enumerable.Range(0, jobs.Count).Where(k => cells[k] != null && IsStrip(ids[k]) && StripCell(ids[k]).Key == skey).ToList();
            if (ks.Count == 0) continue;
            var baseImg = Dds.Read(t.Bytes).DecodeTop();
            var img = new Image(2048, 2048);
            for (int y = 0; y < baseImg.Height; y++) for (int x = 0; x < 2048; x++) img[x, y] = baseImg[x, y];
            var rects = new List<(int, int)>();
            foreach (int k in ks)
            {
                var (_, ox, oy) = StripCell(ids[k]); rects.Add((ox, oy));
                for (int y = 0; y < Cell; y++) for (int x = 0; x < Cell; x++) img[ox + x, oy + y] = cells[k]![x, y];
            }
            byte[] enc = Dds.Encode(img, BcFormat.BC7, mipmaps: false);
            SpliceBlocks(enc, 2048, 2048, t.Bytes, baseImg.Width, baseImg.Height, rects);
            t.Bytes = enc;
            extLog.Add($"MENU_Icon_{skey:D5}\t{baseImg.Width}x{baseImg.Height} -> 2048x2048\t{ks.Count} strip cells");
            Console.WriteLine($"strip: {extLog[^1]}"); sheets++;
        }
        File.WriteAllBytes(Path.Combine(outDir, "menu", "01_common.tpf.dcx"), DCX.Compress(common.Write(), commonComp));
        if (extLog.Count > 0) File.WriteAllLines(Path.Combine(outDir, "ds3-icons-ext.tsv"), new[] { "sheet\tsize\tcells" }.Concat(extLog));
        // the strip sheets draw only with their menu gfx import records at 160 x 160 (vanilla 32 x 32): OUT\menu\*.gfx (30 movies)
        if (common.Textures.Any(t => t.Name == "MENU_Icon_08000" && BitConverter.ToInt32(t.Bytes, 12) == 2048))
        {
            string? had = Program.Paths.GetValueOrDefault("out-stage");
            Program.Paths["out-stage"] = outDir;
            int rc = Ds3GfxIconSize.Run([]);
            if (had == null) Program.Paths.Remove("out-stage"); else Program.Paths["out-stage"] = had;
            if (rc != 0) return rc;
        }

        reg.Save("EquipParamWeapon"); reg.Save("EquipParamProtector"); reg.Save("EquipParamGoods"); reg.Save("EquipParamAccessory");
        File.WriteAllLines(Path.Combine(outDir, "ds3-icons.tsv"), new[] { "source\tsrcItem\tds3Row\ticonId\tname\tresult" }.Concat(log.Where(l => l != null).Select(l => l!)));
        int ok = log.Count(l => l != null && l.Contains("\tok")), sharedN = log.Count(l => l != null && l.Contains("identical picture"));
        Console.WriteLine($"spare / strip cells: {extUsed} new, {keptStrip.Count} strip kept, {moved.Count} moved from extension ids; {kept.Count(x => x)} items kept their installed icon");
        Console.WriteLine($"DS3 icons: {ok} of {jobs.Count} items ({jobs.Count(j => j.Source == "ds2")} DS2, {jobs.Count(j => j.Source == "dsr")} DS1), {sheets} grid sheets changed, {sharedN} sharing an identical picture, {n} of {freeIds.Count} free cells used ({free.Count(x => x.Rank < 2)} inside the sheets' current heights) -> {outDir}");
        return 0;
    }
}


