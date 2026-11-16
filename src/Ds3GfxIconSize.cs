namespace GearPort;

/// <summary>
/// ds3-gfx-icon-size --menu IN --out-stage DIR (2026-11-16, spell-look): DS3's menu .gfx files import each icon sheet as an
/// external image (SWF DefineExternalImage2, tag 1009) "MENU_DummyIcon_NNNNN.tga" with a declared size: 160 x 160 (one icon
/// cell) for every sheet but MENU_DummyIcon_08000 / 09000, which declare 32 x 32 (OBSERVED in all 30 gfx that import them).
/// That is INFERRED to be why cells of MENU_Icon_08000 / 09000 drew as an empty pedestal (run 22). This writes copies of the
/// gfx files with those two records' size set to 160 x 160 (four bytes each, nothing else; the files are uncompressed "GFX")
/// into DIR\menu, and DIR\ds3-gfx-icon-size.tsv. IN is only read.
/// </summary>
public static class Ds3GfxIconSize
{
    public static int Run(string[] args)
    {
        string inDir = Program.Paths.GetValueOrDefault("menu") ?? Path.Combine(Program.Paths["data"], "ds3", "menu");
        string outDir = Program.Paths.GetValueOrDefault("out-stage") ?? "";
        if (outDir.Length == 0) { Console.Error.WriteLine("ds3-gfx-icon-size needs --out-stage DIR"); return 1; }
        Directory.CreateDirectory(Path.Combine(outDir, "menu"));
        var log = new List<string> { "file\tsheet\toffset\tbefore\tafter" };
        int files = 0, recs = 0;
        foreach (var path in Directory.GetFiles(inDir, "*.gfx").OrderBy(p => p))
        {
            var b = File.ReadAllBytes(path);
            if (b.Length < 3 || b[0] != (byte)'G' || b[1] != (byte)'F' || b[2] != (byte)'X') continue;   // compressed CFX: not handled
            string text = System.Text.Encoding.Latin1.GetString(b);
            bool any = false;
            foreach (var sheet in new[] { "08000", "09000" })
            {
                string name = $"MENU_DummyIcon_{sheet}.tga";
                for (int i = text.IndexOf(name, StringComparison.Ordinal); i >= 0; i = text.IndexOf(name, i + 1, StringComparison.Ordinal))
                {
                    // record: ... u16 width, u16 height, u8 len(20) "MENU_DummyIcon_NNNNN", u8 len(24) "MENU_DummyIcon_NNNNN.tga"
                    int nameStart = i - 21, w = nameStart - 5;   // [u16 w][u16 h][0x14]["MENU_DummyIcon_NNNNN"][0x18][".tga" name]
                    if (w < 0 || b[nameStart - 1] != 0x14 || text.Substring(nameStart, 20) != $"MENU_DummyIcon_{sheet}") continue;
                    string before = $"{BitConverter.ToUInt16(b, w)}x{BitConverter.ToUInt16(b, w + 2)}";
                    if (before != "32x32") { log.Add($"{Path.GetFileName(path)}\t{sheet}\t0x{w:X}\t{before}\tleft alone"); continue; }
                    b[w] = 0xA0; b[w + 1] = 0; b[w + 2] = 0xA0; b[w + 3] = 0;
                    log.Add($"{Path.GetFileName(path)}\t{sheet}\t0x{w:X}\t{before}\t160x160"); recs++; any = true;
                }
            }
            if (!any) continue;
            File.WriteAllBytes(Path.Combine(outDir, "menu", Path.GetFileName(path)), b); files++;
        }
        File.WriteAllLines(Path.Combine(outDir, "ds3-gfx-icon-size.tsv"), log);
        Console.WriteLine($"ds3-gfx-icon-size: {recs} import records in {files} gfx set to 160 x 160 -> {Path.Combine(outDir, "menu")}");
        return 0;
    }
}
