using Lordran.Tools.Textures;
using SoulsFormats;
using static GearPort.Cells;

namespace GearPort;

/// <summary>
/// port-dsr-icons (run 22, 2026-11-15, Michael: every ported item should look right in the inventory): GearPort's DS3 and DS2
/// gear in DSR carried their DSR template's iconId, so the menus showed the template's picture. Each now gets its own icon,
/// from its source game: the DS3 detail picture (data\ds3\menu\knowledge\menu_knowledge_NNNNN.tpf.dcx of the DS3 row's
/// iconId) or the DS2 icon (data\ds2\menu\tex\icon\ic_NNNNNNNNNN.tpf of the DS2 item id).
/// <para>How DSR draws an icon (OBSERVED on the 1.03.1 menu.drb): the param's iconId N names the sprite "EquIcon_NNNN" of
/// menu.drb's "Icon" dialog; the sprite holds a texture index (the DRB's texture list, by name) and the texel rectangle.
/// Vanilla cells are 160 x 180 on a 164 x 185 pitch from (1, 1), 12 x 11 = 132 on a 2048 x 2048 DXT5 atlas (Icon00, Icon01,
/// ... in menu_0 / menu_3.tpf.dcx, 16 x 16 stand-ins of each in menu.tpf.dcx). The ports get new atlases IconGP00.. at the
/// same cell size and pitch (no downscaling), added to menu_5.tpf.dcx (stand-ins to menu.tpf.dcx), and new sprites cloned
/// from a vanilla EquIcon sprite with their own ids (4 digits, none a vanilla sprite or param already uses).</para>
/// Writes out\dsr\menu\menu.drb.dcx, menu_5.tpf.dcx, menu.tpf.dcx (from the install's stock files), a copy of the DRB as
/// out\dsr\menu-base\menu.drb.dcx (the difficulty banner writer's base), the iconIds into out\dsr GameParam, and
/// out\dsr\icons.tsv. Identical pictures share one sprite. Reruns start from the stock menu files and give the same ids.
/// <para>2026-11-17 (Michael: "some icons are showing as black boxes when equipped", in a real launch with menu.drb,
/// menu.tpf and menu_5 all mounted and current): with 10 atlases (DRB textures up to index 62) ported weapons drew in the HUD
/// and the equipment screen (boots di1-di4, 2026-11-15); the rings and goods ports then made it 12, and every ported ring
/// and goods icon sits on the two new ones (indices 63 and 64), which the inventory list still draws (gdr4) - so the
/// equipped-slot / HUD path is taken to stop short of them (inferred, not traced in the exe). Black is what DSR draws there
/// for a sprite whose texture index has no texture behind it (old dsc without the menu.tpf mount: ported weapon black in
/// the HUD, dc01). So the atlases are now 4096 x 2048 (the size of
/// stock SYSTEX_MOVIE / Logo_02; 24 x 11 = 264 cells), which puts all 1,499 pictures on 6 textures (indices 53..58), and
/// the step refuses to go past index 62. The TPF entries also keep the stock bytes: SoulsFormats rewrites each entry's
/// mip byte from the DDS (stock menu.tpf's 0s became 5s); stock entries get their own byte back and the new atlases and
/// stand-ins get 0, as stock full-mip-chain textures (Icon01, Icon20, ...) have.</para>
/// </summary>
public static class DsrIcons
{
    const int CellW = 160, CellH = 180, PitchX = 164, PitchY = 185, AtlasW = 4096, AtlasH = 2048;
    const int Cols = (AtlasW - 1) / PitchX, Rows = (AtlasH - 1) / PitchY;   // 24 x 11
    /// <summary>The highest DRB texture index seen working in the equipped slots and the HUD (10 atlases, 2026-11-15).</summary>
    const int MaxTextureIndex = 62;
    public const string AtlasPrefix = "IconGP";

    sealed record Job(string Source, int SrcId, int DsrId, string Kind, string Name);

    public static int Run()
    {
        string data = Program.Paths["data"];
        string knowledge = Path.Combine(data, "ds3", "menu", "knowledge"), ds2Icons = Path.Combine(data, "ds2", "menu", "tex", "icon");
        string stockMenu = DsrWeapons.DsrData("menu");
        foreach (var need in new[] { Path.Combine(stockMenu, "menu.drb.dcx"), Path.Combine(stockMenu, "menu_5.tpf.dcx"), Path.Combine(stockMenu, "menu.tpf.dcx") })
            if (!File.Exists(need)) { Console.Error.WriteLine($"port-dsr-icons: {need} not found"); return 1; }

        // ---- the jobs, in a stable order (the tables' order)
        var jobs = new List<Job>();
        void Table(string file, string source, string idCol, string kind)
        {
            string path = DsrWeapons.OutDsr(file);
            if (!File.Exists(path)) return;
            var lines = File.ReadAllLines(path).Select(l => l.Split('\t')).ToList();
            int C(string n) => Array.IndexOf(lines[0], n);
            foreach (var c in lines.Skip(1))
                if (c.Length > C("result") && c[C("result")] == "ok" && int.TryParse(c[C(idCol)], out int src) && int.TryParse(c[C("dsrId")], out int dsrId))
                    jobs.Add(new(source, src, dsrId, kind, c[C("name")]));
        }
        Table("weapons.tsv", "ds3", "ds3Id", "weapon");
        Table("armor.tsv", "ds3", "ds3Id", "armor");
        Table("spells.tsv", "ds3", "ds3Id", "spell");
        Table("ds2-weapons.tsv", "ds2", "ds2Item", "weapon");
        Table("ds2-armor.tsv", "ds2", "ds2Item", "armor");
        Table("ds2-spells.tsv", "ds2", "ds2Id", "spell");
        // run 22 rings (every ring in every game): GearPort port-rings' log out\ring-ports.tsv, the rows written into DSR
        string ringLog = Path.Combine(Program.Paths["out"], "ring-ports.tsv");
        if (File.Exists(ringLog))
        {
            var rl = File.ReadAllLines(ringLog).Select(l => l.Split('\t')).ToList();
            int R(string n) => Array.IndexOf(rl[0], n);
            foreach (var c in rl.Skip(1))
                if (c.Length > R("result") && c[R("to")] == "dsr" && c[R("result")] == "ok" && c[R("from")] is "ds3" or "ds2"
                    && int.TryParse(c[R("fromId")], out int src) && int.TryParse(c[R("toId")], out int dsrId))
                    jobs.Add(new(c[R("from")], src, dsrId, "ring", c[R("name")]));
        }

        // 2026-11-16 goods (every consumable in every game): port-goods' log out\goods-ports.tsv, the rows written into DSR
        string goodsLog = Path.Combine(Program.Paths["out"], "goods-ports.tsv");
        if (File.Exists(goodsLog))
        {
            var gl = File.ReadAllLines(goodsLog).Select(l => l.Split('\t')).ToList();
            int G(string n) => Array.IndexOf(gl[0], n);
            foreach (var c in gl.Skip(1))
                if (c.Length > G("result") && c[G("to")] == "dsr" && c[G("result")] == "ok" && c[G("from")] is "ds3" or "ds2"
                    && int.TryParse(c[G("fromId")], out int src) && int.TryParse(c[G("toId")], out int dsrId))
                    jobs.Add(new(c[G("from")], src, dsrId, "goods", c[G("name")]));
        }

        var ds3 = GameParams.LoadDs3(Program.Paths["ds3-reg"], Program.Paths["smithbox"]);
        SoulsFormats.PARAM? ds2Items = null;
        Image? Source(Job j, out string why)
        {
            why = "";
            if (j.Source == "ds2")
            {
                string src = Path.Combine(ds2Icons, $"ic_{j.SrcId:D10}.tpf");
                if (!File.Exists(src) && j.Kind == "weapon") src = Path.Combine(ds2Icons, $"ic_{j.SrcId - j.SrcId % 10000:D10}.tpf");
                // a DS2 ring's +1 / +2 rows (Second Dragon Ring 40040001, Ring of Giants+2 40290002) use the base ring's icon file
                if (!File.Exists(src) && j.Kind == "ring") src = Path.Combine(ds2Icons, $"ic_{j.SrcId - j.SrcId % 1000:D10}.tpf");
                // DS2 goods whose picture is another id's (boss souls share icon files): the ItemParam iconId names the file
                if (!File.Exists(src) && j.Kind == "goods")
                {
                    ds2Items ??= GameParams.LoadDs2(Program.Paths["ds2-reg"], Program.Paths["smithbox"])["ItemParam"];
                    if (ds2Items[j.SrcId] is { } it) src = Path.Combine(ds2Icons, $"ic_{I(it, "iconId"):D10}.tpf");
                }
                if (!File.Exists(src)) { why = "no DS2 icon"; return null; }
                return Dds.Read(TPF.Read(src).Textures[0].Bytes).DecodeTop();
            }
            var row = (j.Kind switch { "weapon" => ds3["EquipParamWeapon"], "armor" => ds3["EquipParamProtector"], "ring" => ds3["EquipParamAccessory"], _ => ds3["EquipParamGoods"] })[j.SrcId];
            int id = row == null ? -1 : j.Kind == "armor" ? (I(row, "iconIdM") > 0 ? I(row, "iconIdM") : I(row, "iconIdF")) : I(row, "iconId");
            string k = Path.Combine(knowledge, $"menu_knowledge_{id:D5}.tpf.dcx");
            if (id <= 0 || !File.Exists(k)) { why = $"no DS3 picture (iconId {id})"; return null; }
            return Dds.Read(TPF.Read(DCX.Decompress(File.ReadAllBytes(k)).ToArray()).Textures[0].Bytes).DecodeTop();
        }

        // ---- the DSR side: stock DRB, params
        var drb = DRB.Read(DCX.Decompress(File.ReadAllBytes(Path.Combine(stockMenu, "menu.drb.dcx")), out var drbDcx).ToArray(), DRB.DRBVersion.DarkSoulsRemastered);
        // a Collection session hard-links out\dsr\menu into the install: its menu files are then GearPort's own (2026-11-17,
        // a staged run read them and stacked a second set of atlases on the first). Point --dsr at stock copies then.
        if (drb.Textures.Any(t => t.Name.StartsWith(AtlasPrefix)))
        {
            Console.Error.WriteLine($"port-dsr-icons: {stockMenu}\\menu.drb.dcx already has {AtlasPrefix} textures (the install is mounted): "
                + "pass --dsr DIR with the stock menu files (the mount parks them in <install>\\_dsc-mount\\parked)");
            return 1;
        }
        var iconDlg = drb.Dlgs.First(d => d.Name == "Icon");
        var vanillaSprites = iconDlg.Dlgos.Where(e => e.Name.StartsWith("EquIcon_")).ToList();
        var sampleDlgo = vanillaSprites.First(e => e.Shape is DRB.Shape.Sprite s && s.TexRightEdge - s.TexLeftEdge == CellW && s.TexBottomEdge - s.TexTopEdge == CellH);
        string paramPath = DsrWeapons.OutDsr("param", "GameParam", "GameParam.parambnd.dcx");
        var paramBnd = BND3.Read(paramPath);
        var dsr = GameParams.LoadDsr(paramPath, Program.Paths["smithbox"]);
        var used = new HashSet<int>(vanillaSprites.Select(e => int.TryParse(e.Name[8..], out int v) ? v : -1));
        // 2026-11-17: the ports' own rows don't count: they hold this step's ids from the last run, which moved every id up
        // by a run's worth on each rerun (and with it the launcher's EquIcon_NNNN picture cache). Their templates' ids are
        // named by the templates' own rows.
        bool Ours(string pn, int id) => pn switch
        {
            "EquipParamWeapon" => jobs.Any(j => j.Kind == "weapon" && id >= j.DsrId && id < j.DsrId + 1000),
            "EquipParamProtector" => jobs.Any(j => j.Kind == "armor" && id >= j.DsrId && id < j.DsrId + 1000),
            "EquipParamAccessory" => jobs.Any(j => j.Kind == "ring" && j.DsrId == id),
            "EquipParamGoods" => jobs.Any(j => j.Kind is "goods" or "spell" && j.DsrId == id),
            "Magic" => jobs.Any(j => j.Kind == "spell" && j.DsrId == id),
            _ => false,
        };
        foreach (var pn in dsr.Params.Keys)
        {
            var p = dsr[pn];
            var f = p.AppliedParamdef.Fields.Select((d, i) => (d, i)).Where(x => x.d.InternalName.Contains("icon", StringComparison.OrdinalIgnoreCase)).Select(x => x.i).ToList();
            if (f.Count == 0) continue;
            foreach (var r in p.Rows) if (!Ours(pn, r.ID)) foreach (int i in f) if (r.Cells[i].Value is IConvertible v && v is not float && v is not double && v is not string) used.Add(Convert.ToInt32(v));
        }
        // and each item keeps the id the last run gave it (out\dsr\icons.tsv, or --prev's) when that id is still free
        var prevId = new Dictionary<(string, int, string), int>();
        string prevLog = DsrWeapons.PrevDsr("icons.tsv");
        if (File.Exists(prevLog))
            foreach (var c in File.ReadAllLines(prevLog).Skip(1).Select(l => l.Split('\t')))
                if (c.Length > 6 && c[6] == "ok" && int.TryParse(c[1], out int ps) && int.TryParse(c[4], out int pi)) prevId[(c[0], ps, c[3])] = pi;
        // ids: 4 digits (the sprite name is EquIcon_%04d), from 2000 up, skipping every id a vanilla sprite or any param names
        // (a port's current iconId is its template's, so that one counts as used too)
        var freeIds = Enumerable.Range(2000, 8000).Where(i => !used.Contains(i)).ToList();
        var taken = new HashSet<int>(); var cellIds = new List<int>(); int nextFree = 0;
        int NewId(Job j)
        {
            if (prevId.TryGetValue((j.Source, j.SrcId, j.Kind), out int p) && p >= 2000 && p < 10000 && !used.Contains(p) && taken.Add(p)) return p;
            while (nextFree < freeIds.Count && (taken.Contains(freeIds[nextFree]) || prevId.ContainsValue(freeIds[nextFree]))) nextFree++;
            if (nextFree >= freeIds.Count) return -1;
            taken.Add(freeIds[nextFree]);
            return freeIds[nextFree++];
        }

        // ---- pictures -> cells
        var cells = new List<Image>(); var log = new List<string> { "source\tsrcId\tdsrId\tkind\ticonId\tname\tresult" };
        var seen = new Dictionary<string, int>(); var idOf = new Dictionary<int, int>();   // job index -> icon id
        for (int k = 0; k < jobs.Count; k++)
        {
            var j = jobs[k];
            var img = Source(j, out var why);
            if (img == null) { log.Add($"{j.Source}\t{j.SrcId}\t{j.DsrId}\t{j.Kind}\t-\t{j.Name}\t{why}: template's kept"); continue; }
            var cell = Fit(img, CellW, CellH);
            string key = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(cell.Pixels.SelectMany(p => new[] { p.R, p.G, p.B, p.A }).ToArray()));
            if (!seen.TryGetValue(key, out int icon))
            {
                icon = NewId(j);
                if (icon < 0) { log.Add($"{j.Source}\t{j.SrcId}\t{j.DsrId}\t{j.Kind}\t-\t{j.Name}\tno free icon id: template's kept"); continue; }
                cells.Add(cell); cellIds.Add(icon);
                seen[key] = icon;
            }
            idOf[k] = icon;
            log.Add($"{j.Source}\t{j.SrcId}\t{j.DsrId}\t{j.Kind}\t{icon}\t{j.Name}\tok");
        }

        // ---- atlases + sprites
        var raw5 = DCX.Decompress(File.ReadAllBytes(Path.Combine(stockMenu, "menu_5.tpf.dcx")), out var comp5).ToArray();
        var rawMenu = DCX.Decompress(File.ReadAllBytes(Path.Combine(stockMenu, "menu.tpf.dcx")), out var compMenu).ToArray();
        var stock5 = TPF.Read(raw5);
        var stockMenuTpf = TPF.Read(rawMenu);
        var stockMain = TPF.Read(DCX.Decompress(File.ReadAllBytes(Path.Combine(stockMenu, "menu_0.tpf.dcx"))).ToArray()).Textures.First(t => t.Name == "Icon01");
        var stub = stockMenuTpf.Textures.First(t => t.Name == "Icon01");
        string pathPattern = drb.Textures.First(t => t.Name == "Icon01").Path;
        int perAtlas = Cols * Rows, atlasCount = (cells.Count + perAtlas - 1) / perAtlas;
        if (drb.Textures.Count + atlasCount - 1 > MaxTextureIndex)
        {
            Console.Error.WriteLine($"port-dsr-icons: {cells.Count} pictures need {atlasCount} atlases, DRB texture indices up to "
                + $"{drb.Textures.Count + atlasCount - 1}; past {MaxTextureIndex} the equipped slots and the HUD draw black boxes. Nothing written.");
            return 1;
        }
        int stock5Count = stock5.Textures.Count, stockMenuCount = stockMenuTpf.Textures.Count;
        for (int a = 0; a < atlasCount; a++)
        {
            string name = $"{AtlasPrefix}{a:D2}";
            var atlas = new Image(AtlasW, AtlasH);
            int texIndex = drb.Textures.Count;
            drb.Textures.Add(new DRB.Texture(name, pathPattern.Replace("Icon01", name)));
            for (int c = 0; c < perAtlas && a * perAtlas + c < cells.Count; c++)
            {
                int n = a * perAtlas + c, x0 = 1 + (c % Cols) * PitchX, y0 = 1 + (c / Cols) * PitchY;
                var cell = cells[n];
                for (int y = 0; y < CellH; y++) for (int x = 0; x < CellW; x++) atlas[x0 + x, y0 + y] = cell[x, y];
                var d = (DRB.Dlgo)MemberwiseClone(sampleDlgo);
                var s = (DRB.Shape.Sprite)MemberwiseClone(sampleDlgo.Shape);
                d.Control = (DRB.Control)MemberwiseClone(sampleDlgo.Control);
                d.Name = $"EquIcon_{cellIds[n]:D4}";
                s.TextureIndex = (short)texIndex;
                s.TexLeftEdge = (short)x0; s.TexTopEdge = (short)y0; s.TexRightEdge = (short)(x0 + CellW); s.TexBottomEdge = (short)(y0 + CellH);
                d.Shape = s;
                iconDlg.Dlgos.Add(d);
            }
            // full mip chain, as vanilla Icon01 has (the menus draw the icons at several sizes)
            stock5.Textures.Add(new TPF.Texture(name, stockMain.Format, stockMain.Flags1, Dds.Encode(atlas, BcFormat.BC3), stock5.Platform) { Type = stockMain.Type });
            var small = atlas.ResizeArea(16, 16);
            stockMenuTpf.Textures.Add(new TPF.Texture(name, stub.Format, stub.Flags1, Dds.Encode(small, BcFormat.BC3), stockMenuTpf.Platform) { Type = stub.Type });
        }

        // ---- params: every row of a ported item (weapons: levels and infusion paths, ids base .. base + 999; armour: levels)
        int rowsSet = 0;
        for (int k = 0; k < jobs.Count; k++)
        {
            if (!idOf.TryGetValue(k, out int icon)) continue;
            var j = jobs[k];
            if (j.Kind == "ring")
            {
                if (dsr["EquipParamAccessory"][j.DsrId] is { } rr) { Set(rr, "iconId", icon); rowsSet++; }
                continue;
            }
            if (j.Kind == "goods")
            {
                if (dsr["EquipParamGoods"][j.DsrId] is { } gr) { Set(gr, "iconId", icon); rowsSet++; }
                continue;
            }
            if (j.Kind == "spell")
            {
                foreach (var pn in new[] { "EquipParamGoods", "Magic" })
                    if (dsr.Params.ContainsKey(pn) && dsr[pn][j.DsrId] is { } r && Has(r, "iconId")) { Set(r, "iconId", icon); rowsSet++; }
                continue;
            }
            var p = j.Kind == "weapon" ? dsr["EquipParamWeapon"] : dsr["EquipParamProtector"];
            foreach (var r in p.Rows.Where(r => r.ID >= j.DsrId && r.ID < j.DsrId + 1000))
            {
                if (j.Kind == "weapon") Set(r, "iconId", icon);
                else { Set(r, "iconIdM", icon); Set(r, "iconIdF", icon); }
                rowsSet++;
            }
        }
        foreach (var f in paramBnd.Files)
        {
            string n = Path.GetFileNameWithoutExtension(f.Name.Replace('\\', '/'));
            if (n is "EquipParamWeapon" or "EquipParamProtector" or "EquipParamGoods" or "Magic" or "EquipParamAccessory") f.Bytes = dsr[n].Write();
        }
        AtomicFile.Save(paramPath, t => paramBnd.Write(t));

        string outMenu = DsrWeapons.OutDsr("menu"), outBase = DsrWeapons.OutDsr("menu-base");
        Directory.CreateDirectory(outMenu); Directory.CreateDirectory(outBase);
        var drbBytes = DCX.Compress(drb.Write(), drbDcx);
        File.WriteAllBytes(Path.Combine(outBase, "menu.drb.dcx"), drbBytes);
        File.WriteAllBytes(Path.Combine(outMenu, "menu.drb.dcx"), drbBytes);
        File.WriteAllBytes(Path.Combine(outMenu, "menu_5.tpf.dcx"), DCX.Compress(WriteKeepingMipBytes(stock5, raw5, stock5Count), comp5));
        File.WriteAllBytes(Path.Combine(outMenu, "menu.tpf.dcx"), DCX.Compress(WriteKeepingMipBytes(stockMenuTpf, rawMenu, stockMenuCount), compMenu));
        File.WriteAllLines(DsrWeapons.OutDsr("icons.tsv"), log);
        int ok = log.Count(l => l.EndsWith("\tok"));
        Console.WriteLine($"DSR icons: {ok} of {jobs.Count} items, {cells.Count} pictures on {atlasCount} atlases ({AtlasPrefix}00..), {rowsSet} param rows -> {outMenu}");
        return 0;
    }

    /// <summary>The TPF written by SoulsFormats with each entry's mip byte put back as the stock file has it (the first
    /// <paramref name="stockCount"/> entries, by name) and 0 for the added ones, as stock full-chain textures have.
    /// PC TPF: 16-byte header (count at 8), then 20-byte entries (offset, size, format, type, mips, flags, name offset, unk).</summary>
    static byte[] WriteKeepingMipBytes(TPF tpf, byte[] stockRaw, int stockCount)
    {
        var bytes = tpf.Write();
        static (int count, Func<int, int> mipAt) Entries(byte[] b)
        {
            if (b.Length < 16 || b[0] != 'T' || b[1] != 'P' || b[2] != 'F' || b[12] != 0) throw new InvalidDataException("not a PC TPF");
            return (BitConverter.ToInt32(b, 8), i => 16 + i * 20 + 10);
        }
        var (count, mipAt) = Entries(bytes);
        var (stockN, stockMipAt) = Entries(stockRaw);
        if (stockN != stockCount || count < stockCount) throw new InvalidDataException("TPF entry count changed under the stock entries");
        for (int i = 0; i < count; i++) bytes[mipAt(i)] = i < stockCount ? stockRaw[stockMipAt(i)] : (byte)0;
        // the patched file must still read back as the same textures
        var back = TPF.Read(bytes);
        if (back.Textures.Count != tpf.Textures.Count || back.Textures.Where((t, i) => t.Name != tpf.Textures[i].Name || t.Bytes.Length != tpf.Textures[i].Bytes.Length).Any())
            throw new InvalidDataException("TPF mip-byte patch broke the file");
        return bytes;
    }

    static object MemberwiseClone(object o) =>
        typeof(object).GetMethod("MemberwiseClone", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(o, null)!;

    /// <summary>The picture trimmed of its transparent margin and scaled (area filter) to fill 92% of the cell, centred,
    /// aspect kept (as Ds3Icons does for DS3).</summary>
    static Image Fit(Image img0, int w, int h)
    {
        int x0 = img0.Width, y0 = img0.Height, x1 = -1, y1 = -1;
        for (int y = 0; y < img0.Height; y++) for (int x = 0; x < img0.Width; x++)
            if (img0[x, y].A > 16) { if (x < x0) x0 = x; if (x > x1) x1 = x; if (y < y0) y0 = y; if (y > y1) y1 = y; }
        var img = img0;
        if (x1 >= x0 && y1 >= y0 && (x1 - x0 + 1 < img0.Width || y1 - y0 + 1 < img0.Height))
        {
            img = new Image(x1 - x0 + 1, y1 - y0 + 1);
            for (int y = 0; y < img.Height; y++) for (int x = 0; x < img.Width; x++) img[x, y] = img0[x0 + x, y0 + y];
        }
        double s = Math.Min(w * 0.92 / img.Width, h * 0.92 / img.Height);
        int tw = Math.Max(1, (int)Math.Round(img.Width * s)), th = Math.Max(1, (int)Math.Round(img.Height * s));
        return img.ResizeArea(tw, th).PadTo(w, h);
    }
}
