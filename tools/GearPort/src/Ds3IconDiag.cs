using Lordran.Tools.Textures;
using SoulsFormats;

namespace GearPort;

/// <summary>
/// ds3-icon-diag --common IN.tpf.dcx --out OUT.tpf.dcx (2026-11-16, spell-look DS3 icon RE): IN with MENU_Icon_08000 / 09000
/// replaced by 2048 x 2048 DIAGNOSTIC sheets, to see in game which rectangle the item-icon path samples for icon ids 8xxx /
/// 9xxx (the status path cuts these strips in 32 px cells, the other 15 sheets are 12 x 12 grids of 160 px).
/// <list type="bullet">
/// <item>Row 0 (y 0-31): the vanilla strip, so status icons stay as they are.</item>
/// <item>Every other 32 px block: its block column / row in a pixel font (bx on top, by below), on a colour that encodes
/// them (red = bx x 4, green = by x 4, blue 0x60 for 08000, 0xE0 for 09000).</item>
/// <item>The 160 px grid: white 2 px borders, and the cell number c (0-143, row-major in 12 columns) large in the middle on
/// black, so a 160 px cut reads as "c".</item>
/// </list>
/// IN is only read.
/// </summary>
public static class Ds3IconDiag
{
    // 3 x 5 digits
    static readonly string[] Font = ["111101101101111", "010110010010111", "111001111100111", "111001111001111", "101101111001001", "111100111001111", "111100111101111", "111001001001001", "111101111101111", "111101111001111"];

    static void Digits(Image img, int x, int y, string s, int scale, Rgba c)
    {
        for (int k = 0; k < s.Length; k++)
        {
            string g = Font[s[k] - '0'];
            for (int r = 0; r < 5; r++) for (int q = 0; q < 3; q++)
                if (g[r * 3 + q] == '1')
                    for (int a = 0; a < scale; a++) for (int b = 0; b < scale; b++)
                    {
                        int px = x + (k * 4 + q) * scale + a, py = y + r * scale + b;
                        if (px >= 0 && py >= 0 && px < img.Width && py < img.Height) img[px, py] = c;
                    }
        }
    }

    public static Image Sheet(Image vanilla, bool second)
    {
        var img = new Image(2048, 2048);
        var white = new Rgba { R = 255, G = 255, B = 255, A = 255 }; var black = new Rgba { R = 0, G = 0, B = 0, A = 255 }; var yellow = new Rgba { R = 255, G = 230, B = 0, A = 255 };
        for (int by = 0; by < 64; by++) for (int bx = 0; bx < 64; bx++)
        {
            var bg = new Rgba { R = (byte)(bx * 4), G = (byte)(by * 4), B = (byte)(second ? 0xE0 : 0x60), A = 255 };
            for (int y = 0; y < 32; y++) for (int x = 0; x < 32; x++) img[bx * 32 + x, by * 32 + y] = bg;
            Digits(img, bx * 32 + 2, by * 32 + 2, bx.ToString("D2"), 2, white);
            Digits(img, bx * 32 + 2, by * 32 + 18, by.ToString("D2"), 2, yellow);
        }
        for (int y = 0; y < Math.Min(32, vanilla.Height); y++) for (int x = 0; x < Math.Min(2048, vanilla.Width); x++) img[x, y] = vanilla[x, y];
        for (int c = 0; c < 144; c++)
        {
            int ox = (c % 12) * 160, oy = (c / 12) * 160;
            if (oy == 0) continue;   // keep the vanilla strip readable
            for (int y = oy + 50; y < oy + 110; y++) for (int x = ox + 35; x < ox + 125; x++) img[x, y] = black;
            Digits(img, ox + 40, oy + 55, c.ToString("D3"), 7, white);
            for (int t = 0; t < 160; t++) for (int w = 0; w < 2; w++)
            {
                img[ox + t, oy + w] = white; img[ox + t, oy + 158 + w] = white; img[ox + w, oy + t] = white; img[ox + 158 + w, oy + t] = white;
            }
        }
        return img;
    }

    /// <summary>The 32 px grid at FACTOR x (2048·f wide, rows of 32·f): row 0 = the vanilla strip resized, every other cell k
    /// (64 per row) its number large, so a normalized cut shows "k" and a 32 px pixel cut shows a piece of the strip.</summary>
    public static Image SheetWide(Image vanilla, int f)
    {
        int cell = 32 * f, w = 2048 * f, h = 1; while (h < 3 * cell) h *= 2;
        var img = new Image(w, h);
        var white = new Rgba { R = 255, G = 255, B = 255, A = 255 }; var black = new Rgba { R = 0, G = 0, B = 0, A = 255 };
        var strip = vanilla.Crop(0, 0, Math.Min(2048, vanilla.Width), Math.Min(32, vanilla.Height)).Resize(w, cell);
        for (int y = 0; y < cell; y++) for (int x = 0; x < w; x++) img[x, y] = strip[x, y];
        for (int k = 64; k < 64 * (h / cell); k++)
        {
            int ox = (k % 64) * cell, oy = (k / 64) * cell;
            var bg = new Rgba { R = (byte)((k * 37) & 0xFF), G = (byte)((k * 91) & 0x7F), B = 0x90, A = 255 };
            for (int y = 0; y < cell; y++) for (int x = 0; x < cell; x++) img[ox + x, oy + y] = (x < 3 || y < 3 || x >= cell - 3 || y >= cell - 3) ? white : bg;
            for (int y = oy + 40; y < oy + 120; y++) for (int x = ox + 20; x < ox + 140; x++) img[x, y] = black;
            Digits(img, ox + 28, oy + 48, k.ToString("D3"), 9, white);
        }
        return img;
    }

    public static int Run()
    {
        if (int.TryParse(Program.Paths.GetValueOrDefault("wide"), out int wide) && wide > 1)
        {
            string i2 = Program.Paths["common"], o2 = Program.Paths["out-file"];
            var plain2 = DCX.Decompress(File.ReadAllBytes(i2), out var comp2).ToArray();
            var tpf2 = TPF.Read(plain2);
            var t02 = tpf2.Textures.First(t => t.Name == "MENU_Icon_01000");
            var old2 = tpf2.Textures.First(t => t.Name == "MENU_Icon_08000");
            var sheet2 = SheetWide(Dds.Read(old2.Bytes).DecodeTop(), wide);
            tpf2.Textures.Remove(old2);
            tpf2.Textures.Add(new TPF.Texture("MENU_Icon_08000", 102, t02.Flags1, Dds.Encode(sheet2, BcFormat.BC7, mipmaps: false), tpf2.Platform) { Type = t02.Type, Mipmaps = 1 });
            Png.Save(sheet2.Resize(sheet2.Width / 4, sheet2.Height / 4), Path.ChangeExtension(o2, null) + ".MENU_Icon_08000-wide.png");
            File.WriteAllBytes(o2, DCX.Compress(tpf2.Write(), comp2));
            Console.WriteLine($"ds3-icon-diag: 08000 = {sheet2.Width} x {sheet2.Height} (x{wide}) -> {o2}");
            return 0;
        }
        string inPath = Program.Paths.GetValueOrDefault("common") ?? "", outPath = Program.Paths.GetValueOrDefault("out-file") ?? "";
        if (inPath.Length == 0 || outPath.Length == 0) { Console.Error.WriteLine("ds3-icon-diag needs --common IN.tpf.dcx --out-file OUT.tpf.dcx"); return 1; }
        var raw = File.ReadAllBytes(inPath);
        var plain = DCX.Decompress(raw, out var comp).ToArray();
        var tpf = TPF.Read(plain);
        var t0 = tpf.Textures.First(t => t.Name == "MENU_Icon_01000");
        foreach (var (name, second) in new[] { ("MENU_Icon_08000", false), ("MENU_Icon_09000", true) })
        {
            var old = tpf.Textures.First(t => t.Name == name);
            var sheet = Sheet(Dds.Read(old.Bytes).DecodeTop(), second);
            tpf.Textures.Remove(old);
            tpf.Textures.Add(new TPF.Texture(name, 102, t0.Flags1, Dds.Encode(sheet, BcFormat.BC7, mipmaps: false), tpf.Platform) { Type = t0.Type, Mipmaps = 1 });
            Png.Save(sheet, Path.ChangeExtension(outPath, null) + $".{name}.png");
        }
        File.WriteAllBytes(outPath, DCX.Compress(tpf.Write(), comp));
        Console.WriteLine($"ds3-icon-diag: 08000 / 09000 diagnostic sheets -> {outPath}");
        return 0;
    }
}
