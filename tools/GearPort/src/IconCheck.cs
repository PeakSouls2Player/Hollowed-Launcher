using Lordran.Tools.Formats;
using Lordran.Tools.Textures;
using SoulsFormats;
using static GearPort.Cells;

namespace GearPort;

/// <summary>
/// <c>icon-check --out DIR</c> (anim-survey queue 2026-12-03, cross-game sweep): whether every PORTED weapon / shield / catalyst /
/// armour row draws an inventory icon of its own in each game. Read-only on every input; writes DIR\icon-check.tsv and a summary.
/// <list type="bullet">
/// <item>DS3 (live BonfireCollection\data\ds3-build): ports = EquipParamWeapon base rows (id % 10000 == 0) and EquipParamProtector
/// rows that Data0.before-equipment.bdt lacks. iconId (weapon) / iconIdM (armour): 0-9999 = the stock grid cell
/// MENU_Icon_{cat:00}{sheet:000} (cat = id / 1000, sheet = id % 1000 / 144, 12 x 12 cells of 160 px) of menu\01_common.tpf.dcx,
/// checked drawn (alpha) and not a vanilla row's icon (= the template's picture); 20000-22339 = an extension cell
/// (<see cref="Ds3Icons.ExtCell"/>), drawn ONLY with dscboot's [ds3_icons] hook (listed as such); else no grid icon. Also the
/// detail picture menu\knowledge\menu_knowledge_{id:00000}.tpf.dcx (ds3-build, then the vanilla data\ds3).</item>
/// <item>DS2 (live Ds2Collection pack): ports = ItemParam rows the vanilla regulation (Paths ds2-reg) lacks, weapon / armour
/// ranges; the icon file menu\tex\icon\ic_{iconId:D10}.tpf loose in the pack (else "game archive" when iconId is a vanilla
/// row's, i.e. the template's picture).</item>
/// <item>DSR (live GearPort out\dsr): ports = out\dsr\icons.tsv rows; the row's iconId in GameParam, the sprite EquIcon_{iconId:0000}
/// in out\dsr\menu\menu.drb.dcx's "Icon" dialog, its DRB texture index (&lt;= 62 draws in the HUD / equipped slots, 2026-11-17)
/// and that texture's presence in out\dsr\menu\menu_5.tpf.dcx / menu.tpf.dcx or the install's menu_N.tpf.dcx.</item>
/// </list>
/// </summary>
public static class IconCheck
{
    public static int Run()
    {
        string outDir = Program.Paths["out"];
        Directory.CreateDirectory(outDir);
        var rows = new List<string> { "game\tid\tname\tkind\ticonId\tresult\tdetail" };
        var hook = new List<string> { "id\tname\tkind\ticonId\thostSheet\tx\ty" };
        Ds3(rows, hook); Ds2(rows); Dsr(rows);
        File.WriteAllLines(Path.Combine(outDir, "icon-check.tsv"), rows);
        File.WriteAllLines(Path.Combine(outDir, "ds3-icons-hook-items.tsv"), hook);
        var sum = rows.Skip(1).Select(l => l.Split('\t')).GroupBy(c => (c[0], c[5])).OrderBy(g => g.Key.Item1).ThenBy(g => g.Key.Item2)
            .Select(g => $"{g.Key.Item1}\t{g.Key.Item2}\t{g.Count()}").ToList();
        File.WriteAllLines(Path.Combine(outDir, "icon-check-summary.tsv"), sum);
        foreach (var s in sum) Console.WriteLine(s);
        Console.WriteLine($"DS3 items on the [ds3_icons] extension cells: {hook.Count - 1} (ds3-icons-hook-items.tsv)");
        return 0;
    }

    static string Row(string game, int id, string name, string kind, int icon, string result, string detail = "") =>
        $"{game}\t{id}\t{name}\t{kind}\t{icon}\t{result}\t{detail}";

    static bool Drawn(Lordran.Tools.Textures.Image img, int x0, int y0, int w, int h)
    {
        int n = 0;
        for (int y = y0; y < Math.Min(y0 + h, img.Height); y += 2)
            for (int x = x0; x < Math.Min(x0 + w, img.Width); x += 2)
                if (img[x, y].A > 16) n++;
        return n > w * h / 4 / 50;   // more than ~2 % of the cell
    }

    static void Ds3(List<string> rows, List<string> hook)
    {
        string build = Program.Paths.GetValueOrDefault("ds3-build", @"C:\Modding\BonfireCollection\data\ds3-build")!, vanillaData = @"C:\Modding\BonfireCollection\data\ds3";
        var live = new Ds1ToDs3.Ds3Regulation(Path.Combine(build, "Data0.bdt"));
        var before = new Ds1ToDs3.Ds3Regulation(@"C:\Modding\BonfireCollection\data\ds3-build\Data0.before-equipment.bdt");
        var common = TPF.Read(DCX.Decompress(File.ReadAllBytes(Path.Combine(build, "menu", "01_common.tpf.dcx"))).ToArray());
        var sheets = new Dictionary<string, Lordran.Tools.Textures.Image?>();
        Lordran.Tools.Textures.Image? Sheet(string n)
        {
            if (sheets.TryGetValue(n, out var s)) return s;
            var t = common.Textures.FirstOrDefault(x => x.Name == n);
            return sheets[n] = t == null ? null : Dds.Read(t.Bytes).DecodeTop();
        }
        var vanillaIcons = new HashSet<int>(before["EquipParamWeapon"].Rows.Select(r => I(r, "iconId"))
            .Concat(before["EquipParamProtector"].Rows.Select(r => I(r, "iconIdM")))
            .Concat(before["EquipParamGoods"].Rows.Select(r => I(r, "iconId")))
            .Concat(before["EquipParamAccessory"].Rows.Select(r => I(r, "iconId"))));
        // 2026-12-06: the spare cells port-ds3-icons repaints (vanilla placeholder art only cut rows name): a port there is ok
        var spareCells = new HashSet<int>(File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Rules", "ds3-icon-strips.tsv"))
            .Select(l => l.Split('\t')).Where(c => c[0] == "spare").Select(c => int.Parse(c[1])));
        // every icon sheet exactly 2048 tall (a taller stock sheet draws its own cells squashed in the menus, boot isf1b)
        foreach (var t in common.Textures.Where(t => t.Name.StartsWith("MENU_Icon_")))
            if (Sheet(t.Name) is { } si && si.Height > 2048)
                rows.Add(Row("ds3", 0, t.Name, "sheet", 0, "SHEET TALLER THAN 2048", $"{si.Width}x{si.Height}: its stock cells draw squashed in the menus"));
        foreach (var (param, field, kind) in new[] { ("EquipParamWeapon", "iconId", "weapon"), ("EquipParamProtector", "iconIdM", "armour"),
                                                     ("EquipParamGoods", "iconId", "goods"), ("EquipParamAccessory", "iconId", "ring") })
        {
            var old = new HashSet<int>(before[param].Rows.Select(r => r.ID));
            foreach (var r in live[param].Rows.Where(r => !old.Contains(r.ID) && (kind != "weapon" || r.ID % 10000 == 0)))
            {
                int icon = I(r, field); string name = r.Name ?? "";
                string know = File.Exists(Path.Combine(build, "menu", "knowledge", $"menu_knowledge_{icon:00000}.tpf.dcx")) ? "picture ds3-build"
                    : File.Exists(Path.Combine(vanillaData, "menu", "knowledge", $"menu_knowledge_{icon:00000}.tpf.dcx")) ? "picture vanilla" : "NO detail picture";
                if (Ds3Icons.IsStrip(icon))
                {
                    var (key, x, y) = Ds3Icons.StripCell(icon);
                    string sheetName = $"MENU_Icon_{key:00000}";
                    var img = Sheet(sheetName);
                    bool ok = img != null && img.Height >= y + 160 && Drawn(img, x, y, 160, 160);
                    rows.Add(Row("ds3", r.ID, name, kind, icon, ok ? "ok (strip; needs [ds3_icons] strips)" : "EMPTY strip cell", $"{sheetName} {x},{y}; {know}"));
                    hook.Add($"{r.ID}\t{name}\t{kind}\t{icon}\t{sheetName}\t{x}\t{y}");
                }
                else if (icon >= Ds3Icons.ExtBase && icon < Ds3Icons.ExtBase + Ds3Icons.ExtCount)
                {
                    var (key, x, y) = Ds3Icons.ExtCell(icon);
                    string sheetName = $"MENU_Icon_{key:00000}";
                    var img = Sheet(sheetName);
                    bool ok = img != null && img.Height > y && Drawn(img, x, y, 160, 160);
                    rows.Add(Row("ds3", r.ID, name, kind, icon, ok ? "EXTENSION id (retired: needs a sheet taller than 2048)" : "EMPTY extension cell", $"{sheetName} {x},{y}; {know}"));
                    hook.Add($"{r.ID}\t{name}\t{kind}\t{icon}\t{sheetName}\t{x}\t{y}");
                }
                else if (icon is >= 0 and < 10000)
                {
                    int cat = icon / 1000, sheet = icon % 1000 / 144, cell = icon % 1000 % 144;
                    string sheetName = $"MENU_Icon_{cat:00}{sheet:000}";
                    var img = Sheet(sheetName);
                    int x = cell % 12 * 160, y = cell / 12 * 160;
                    if (img == null) rows.Add(Row("ds3", r.ID, name, kind, icon, "NO sheet", $"{sheetName} missing; {know}"));
                    else if (!Drawn(img, x, y, 160, 160)) rows.Add(Row("ds3", r.ID, name, kind, icon, "EMPTY cell", $"{sheetName} {x},{y}; {know}"));
                    else rows.Add(Row("ds3", r.ID, name, kind, icon, spareCells.Contains(icon) ? "ok (spare cell)" : vanillaIcons.Contains(icon) ? "template icon" : "ok", $"{sheetName} {x},{y}; {know}"));
                }
                else rows.Add(Row("ds3", r.ID, name, kind, icon, "NO grid icon", $"id outside 0-9999 and the extension range; {know}"));
            }
        }
    }

    static void Ds2(List<string> rows)
    {
        string pack = @"C:\Modding\Ds2Collection\pack";
        var reg = BND4.Read(Ds2RegulationCipher.Decrypt(File.ReadAllBytes(Path.Combine(pack, "title", "enc_regulation.bnd.dcx"))));
        var live = GameParams.LoadDs2(reg, Program.Paths["smithbox"]);
        var vanilla = GameParams.LoadDs2(Program.Paths["ds2-reg"], Program.Paths["smithbox"]);
        var old = new HashSet<int>(vanilla["ItemParam"].Rows.Select(r => r.ID));
        var vanillaIcons = new HashSet<int>(vanilla["ItemParam"].Rows.Select(r => I(r, "iconId")));
        string dir = Path.Combine(pack, "gamedata", "menu", "tex", "icon");
        // weapons / shields / catalysts (1,000,000 - 19,999,999) and armour (11,000,000 - 29,999,999 as ArmorParam + 10,000,000)
        foreach (var r in live["ItemParam"].Rows.Where(r => !old.Contains(r.ID) && r.ID >= 1_000_000 && r.ID < 30_000_000))
        {
            int icon = I(r, "iconId");
            string kind = r.ID >= 20_000_000 ? "armour" : "weapon";
            bool loose = File.Exists(Path.Combine(dir, $"ic_{icon:D10}.tpf"));
            rows.Add(Row("ds2", r.ID, "", kind, icon, loose ? (vanillaIcons.Contains(icon) ? "template icon (loose copy)" : "ok") :
                vanillaIcons.Contains(icon) ? "template icon" : "NO icon file", $"ic_{icon:D10}.tpf"));
        }
    }

    static void Dsr(List<string> rows)
    {
        string outDsr = @"C:\Modding\GearPort\out\dsr", install = @"C:\Program Files (x86)\Steam\steamapps\common\DARK SOULS REMASTERED";
        var gp = GameParams.LoadDsr(Path.Combine(outDsr, "param", "GameParam", "GameParam.parambnd.dcx"), Program.Paths["smithbox"]);
        var drb = DRB.Read(DCX.Decompress(File.ReadAllBytes(Path.Combine(outDsr, "menu", "menu.drb.dcx"))).ToArray(), DRB.DRBVersion.DarkSoulsRemastered);
        var dlg = drb.Dlgs.First(d => d.Name == "Icon");
        var sprites = dlg.Dlgos.Where(e => e.Name.StartsWith("EquIcon_")).ToDictionary(e => e.Name, e => e);
        var texNames = new HashSet<string>(); var texBytes = new Dictionary<string, byte[]>(); var atlas = new Dictionary<string, Lordran.Tools.Textures.Image?>();
        foreach (var f in new[] { Path.Combine(outDsr, "menu", "menu_5.tpf.dcx"), Path.Combine(outDsr, "menu", "menu.tpf.dcx") }
                     .Concat(Enumerable.Range(0, 6).Select(i => Path.Combine(install, "menu", $"menu_{i}.tpf.dcx"))))
            if (File.Exists(f)) foreach (var t in TPF.Read(DCX.Decompress(File.ReadAllBytes(f)).ToArray()).Textures) { if (texNames.Add(t.Name) && t.Name.StartsWith("Icon")) texBytes[t.Name] = t.Bytes; }
        var tsv = File.ReadLines(Path.Combine(outDsr, "icons.tsv")).Skip(1).Select(l => l.Split('\t')).Where(c => c.Length >= 7).ToList();
        foreach (var c in tsv)
        {
            int dsrId = int.Parse(c[2]); string kind = c[3], name = c[5];
            string param = kind switch { "weapon" => "EquipParamWeapon", "armor" or "armour" => "EquipParamProtector", "ring" => "EquipParamAccessory", "goods" => "EquipParamGoods", "spell" => "Magic", _ => "EquipParamWeapon" };
            var row = gp[param]?.Rows.FirstOrDefault(r => r.ID == dsrId);
            if (row == null) { rows.Add(Row("dsr", dsrId, name, kind, -1, "NO param row", param)); continue; }
            int icon = param == "EquipParamProtector" ? (I(row, "iconIdM") > 0 ? I(row, "iconIdM") : I(row, "iconIdF")) : I(row, "iconId");
            if (!sprites.TryGetValue($"EquIcon_{icon:0000}", out var sp)) { rows.Add(Row("dsr", dsrId, name, kind, icon, "NO sprite", $"EquIcon_{icon:0000}")); continue; }
            int ti = sp.Shape is DRB.Shape.SpriteBase sb ? sb.TextureIndex : -1;
            string tex = ti >= 0 && ti < drb.Textures.Count ? drb.Textures[ti].Name : "?";
            bool blank = false;
            if (texBytes.TryGetValue(tex, out var tb) && sp.Shape is DRB.Shape.Sprite ss)
            {
                if (!atlas.TryGetValue(tex, out var img)) atlas[tex] = img = Dds.Read(tb).DecodeTop();
                if (img != null) blank = !Drawn(img, ss.TexLeftEdge, ss.TexTopEdge, ss.TexRightEdge - ss.TexLeftEdge, ss.TexBottomEdge - ss.TexTopEdge);
            }
            string res = !texNames.Contains(tex) ? "NO texture" : ti > 62 ? "texture index > 62 (black in HUD)" : blank ? "BLANK sprite" : c[6] == "ok" ? "ok" : "template icon";
            rows.Add(Row("dsr", dsrId, name, kind, icon, res, $"EquIcon_{icon:0000} tex {ti} {tex}; icons.tsv {c[6]}"));
        }
    }
}

/// <summary><c>dsr-drb-find REGEX [DRB]</c> (queue 2026-12-03): every dialog / sprite of a DSR menu.drb (default GearPort out\dsr's)
/// whose name matches REGEX, with its texture index, texture name and texel rectangle. Read-only.</summary>
public static class DsrDrbFind
{
    public static int Run(string[] args)
    {
        var a = Program.WithoutOptions(args);
        var rx = new System.Text.RegularExpressions.Regex(a[1]);
        string path = a.Length > 2 ? a[2] : @"C:\Modding\GearPort\out\dsr\menu\menu.drb.dcx";
        var drb = DRB.Read(DCX.Decompress(File.ReadAllBytes(path)).ToArray(), DRB.DRBVersion.DarkSoulsRemastered);
        foreach (var d in drb.Dlgs)
            foreach (var e in d.Dlgos.Where(e => rx.IsMatch(e.Name)))
            {
                string extra = e.Shape is DRB.Shape.SpriteBase sb && e.Shape is DRB.Shape.Sprite s
                    ? $"tex {sb.TextureIndex} {(sb.TextureIndex >= 0 && sb.TextureIndex < drb.Textures.Count ? drb.Textures[sb.TextureIndex].Name : "?")} ({s.TexLeftEdge},{s.TexTopEdge})-({s.TexRightEdge},{s.TexBottomEdge})" : e.Shape?.GetType().Name ?? "";
                Console.WriteLine($"{d.Name}\t{e.Name}\t{extra}");
            }
        return 0;
    }
}