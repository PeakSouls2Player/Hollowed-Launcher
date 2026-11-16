using SoulsFormats;
using Lordran.Tools.Textures;
using static GearPort.Cells;

namespace GearPort;

/// <summary>
/// spell-icon-proto OUTDIR ITEM:GAME:ICON[:BEFOREICON] ... (2026-11-15, spell-look phase 1, offline prototype): a DS2 spell
/// item's icon from its source game. GAME ds3: data\ds3\menu\knowledge\menu_knowledge_ICON.tpf.dcx; GAME dsr: the DSR sprite
/// EquIcon_ICON of menu.drb's "Icon" dialog cut from its atlas (as port-ds3-icons does). The picture is fitted onto the
/// canvas of DS2's own spell icon (data\ds2\menu\tex\icon\ic_0031010000.tpf, Soul Arrow; same size and placement as
/// port-ds2-icons) and written as OUTDIR\menu\tex\icon\ic_ITEM.tpf (BC3, the icon id = the item id). Also writes
/// OUTDIR\png\ITEM-1before.png (the DS2 icon BEFOREICON the game shows today), -2source.png, -3after.png for a contact sheet.
/// Nothing outside OUTDIR is written.
/// </summary>
public static class SpellIconProto
{
    public static int Run(string[] args)
    {
        var pos = Program.WithoutOptions(args);
        string outDir = pos[1], data = Program.Paths["data"];
        string ds2Icons = Path.Combine(data, "ds2", "menu", "tex", "icon"), knowledge = Path.Combine(data, "ds3", "menu", "knowledge");
        string pack = Path.Combine(Program.Paths.GetValueOrDefault("ds2-pack", @"C:\Modding\Ds2Collection\pack"), "gamedata", "menu", "tex", "icon");
        string iconOut = Path.Combine(outDir, "menu", "tex", "icon"), pngOut = Path.Combine(outDir, "png");
        Directory.CreateDirectory(iconOut); Directory.CreateDirectory(pngOut);
        var canvasTpf = Path.Combine(ds2Icons, "ic_0031010000.tpf");
        // DSR sprites, read once
        string dsr = Program.Paths.GetValueOrDefault("dsr", "");
        DRB? drb = null; var sprites = new Dictionary<string, DRB.Shape.Sprite>(); var atlases = new Dictionary<string, Image>();
        if (File.Exists(Path.Combine(dsr, "menu", "menu.drb.dcx")))
        {
            drb = DRB.Read(DCX.Decompress(File.ReadAllBytes(Path.Combine(dsr, "menu", "menu.drb.dcx"))).ToArray(), DRB.DRBVersion.DarkSoulsRemastered);
            sprites = drb.Dlgs.First(d => d.Name == "Icon").Dlgos.Where(e => e.Shape is DRB.Shape.Sprite).ToDictionary(e => e.Name, e => (DRB.Shape.Sprite)e.Shape!);
            foreach (var f in Directory.GetFiles(Path.Combine(dsr, "menu"), "menu_*.tpf.dcx"))
                foreach (var t in TPF.Read(DCX.Decompress(File.ReadAllBytes(f)).ToArray()).Textures.Where(t => t.Name.StartsWith("Icon")))
                    atlases[t.Name] = Dds.Read(t.Bytes).DecodeTop();
        }
        int ok = 0;
        foreach (var spec in pos.Skip(2))
        {
            var p = spec.Split(':'); int item = int.Parse(p[0]), icon = int.Parse(p[2]); string game = p[1];
            Image? src = null;
            if (game == "ds3")
            {
                string f = Path.Combine(knowledge, $"menu_knowledge_{icon:D5}.tpf.dcx");
                if (File.Exists(f)) src = Dds.Read(TPF.Read(f).Textures[0].Bytes).DecodeTop();
            }
            else if (game == "dsr" && drb != null && (sprites.TryGetValue($"EquIcon_{icon:D4}", out var sp) || sprites.TryGetValue($"EquIcon_{icon}", out sp))
                     && sp.TextureIndex >= 0 && atlases.TryGetValue(drb.Textures[sp.TextureIndex].Name, out var atlas))
            {
                int cw = sp.TexRightEdge - sp.TexLeftEdge, ch = sp.TexBottomEdge - sp.TexTopEdge;
                src = new Image(cw, ch);
                for (int y = 0; y < ch; y++) for (int x = 0; x < cw; x++) src[x, y] = atlas[sp.TexLeftEdge + x, sp.TexTopEdge + y];
            }
            if (src == null) { Console.WriteLine($"{item}: no {game} icon {icon}"); continue; }
            var tpf = TPF.Read(canvasTpf); var tex = tpf.Textures[0]; var size = Dds.Read(tex.Bytes);
            int width = size.Width, height = (int)Math.Round(src.Height * (double)size.Width / src.Width);
            if (height > size.Height) (width, height) = ((int)Math.Round(src.Width * (double)size.Height / src.Height), size.Height);
            var canvas = src.ResizeArea(width, height).PadTo(size.Width, size.Height);
            tex.Name = tex.Name.Replace("0031010000", $"{item:D10}");
            tex.Bytes = Dds.Encode(canvas, BcFormat.BC3, mipmaps: false); tex.Format = 5; tex.Mipmaps = 1;
            File.WriteAllBytes(Path.Combine(iconOut, $"ic_{item:D10}.tpf"), tpf.Write());
            if (p.Length > 3)
            {
                string bf = Path.Combine(pack, $"ic_{int.Parse(p[3]):D10}.tpf");
                if (!File.Exists(bf)) bf = Path.Combine(ds2Icons, $"ic_{int.Parse(p[3]):D10}.tpf");
                if (File.Exists(bf)) Png.Save(Dds.Read(TPF.Read(bf).Textures[0].Bytes).DecodeTop(), Path.Combine(pngOut, $"{item}-1before.png"));
            }
            Png.Save(src, Path.Combine(pngOut, $"{item}-2source.png"));
            Png.Save(Dds.Read(TPF.Read(Path.Combine(iconOut, $"ic_{item:D10}.tpf")).Textures[0].Bytes).DecodeTop(), Path.Combine(pngOut, $"{item}-3after.png"));
            ok++;
        }
        Console.WriteLine($"spell-icon-proto: {ok} icons -> {iconOut}");
        return 0;
    }
}
