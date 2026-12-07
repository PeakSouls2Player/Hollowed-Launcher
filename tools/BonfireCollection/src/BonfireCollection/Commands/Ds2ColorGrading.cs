using SoulsFormats;

namespace BonfireCollection.Commands;

/// <summary>
/// ds2-color-grading mAA_BB_00_00 [--probe]: DS2's colour grading palette for a map (fltparam カラーグレーディング
/// パレットファイルID, a texture in filter\filterresource.fltbnd) as the slot's DS3 colour grading LUT
/// (map\mTT\mTT_cgrading.tpf.dcx, the texture ColorGrading LutSourceId picks).
/// --probe prints both sides' textures (name, format, size) and the DS2 palette id per zone.
/// </summary>
public static class Ds2ColorGrading
{
    public static int Run(string[] args)
    {
        string map = args[1], data = Ds2Collision.DefaultData;
        bool probe = args.Contains("--probe");
        string target = MapIds.Target("ds2-" + map), area = target[..3];
        var flt = GPARAM.Read(File.ReadAllBytes(Path.Combine(data, "filter", $"filter_{map}.fltparam")));
        var grading = flt.Groups.First(g => g.Name1 == "カラーグレーディング");
        object G(string name, int zone) { var p = grading.Params.First(x => x.Name1 == name); int k = p.ValueIDs.IndexOf(zone); return p.Values[k < 0 ? 0 : k]; }
        var res = BND4.Read(Path.Combine(data, "filter", "filterresource.fltbnd"));
        var ds3Tpf = TPF.Read(Path.Combine(Program.DataDir, "map", area, $"{area}_cgrading.tpf.dcx"));
        if (probe)
        {
            Console.WriteLine($"DS2 {map}: mode {G("変換モード", 0)} palette {G("パレットファイルID", 0)} hue {G("色相", 0)} sat {G("彩度", 0)} value {G("明度", 0)}");
            foreach (var f in res.Files)
            {
                if (!f.Name.EndsWith(".tpf")) continue;
                foreach (var t in TPF.Read(f.Bytes).Textures) Console.WriteLine($"  DS2 {f.Name}: {t.Name} format {t.Format} type {t.Type} {Dims(t.Bytes)}");
            }
            foreach (var t in ds3Tpf.Textures) Console.WriteLine($"  DS3 {area}_cgrading: {t.Name} format {t.Format} type {t.Type} {Dims(t.Bytes)}");
            // layouts: sample pixels of DS2's neutral palette (100000) and DS3's first LUT
            void Px(string label, byte[] dds)
            {
                var (w, h, px) = Pixels(dds);
                Console.WriteLine($"  {label} masks R {BitConverter.ToUInt32(dds, 92):X8} G {BitConverter.ToUInt32(dds, 96):X8} B {BitConverter.ToUInt32(dds, 100):X8}");
                foreach (var (x, y) in new[] { (0, 0), (1, 0), (15, 0), (0, 1), (0, 15), (16, 0), (17, 0), (0, 16), (15, 15), (w - 1, h - 1), (31, 0), (0, 17) })
                    if (x < w && y < h) { var c = px[y * w + x]; Console.WriteLine($"    {label} ({x},{y}) = rgb({c.R},{c.G},{c.B})"); }
            }
            Px("DS2 f100000", TPF.Read(res.Files.First(f => f.Name == "f100000.tpf").Bytes).Textures[0].Bytes);
            Px("DS2 f005036", TPF.Read(res.Files.First(f => f.Name == "f005036.tpf").Bytes).Textures[0].Bytes);
            Px("DS3 " + ds3Tpf.Textures[0].Name, ds3Tpf.Textures[0].Bytes);
            return 0;
        }

        // Layouts (probe of DS2's neutral palette 100000 and DS3's m53 LUT): both are 16x16x16 tables.
        // DS2: 64x64 BGRA, 4x4 tiles of 16x16; in a tile x = red, y = green; tile = blue (tileX + 4 * tileY).
        // DS3: 16x256 RGBA (format 105), x = red, y % 16 = green, y / 16 = blue.
        // Grading off (mode 0 / palette 100000) leaves the DS3 file as it is.
        int mode = Convert.ToInt32(G("変換モード", 0)), palette = Convert.ToInt32(G("パレットファイルID", 0));
        if (mode == 0 || palette == 100000) { Console.WriteLine($"{map}: DS2 grading off (mode {mode}, palette {palette}), DS3 LUT unchanged"); return 0; }
        var src = res.Files.FirstOrDefault(f => f.Name == $"f{palette:000000}.tpf") ?? throw new FileNotFoundException($"DS2 palette f{palette:000000}.tpf");
        var (w2, _, px2) = Pixels(TPF.Read(src.Bytes).Textures[0].Bytes);
        foreach (var t in ds3Tpf.Textures)
        {
            var b = t.Bytes;
            bool dx10 = System.Text.Encoding.ASCII.GetString(b, 84, 4) == "DX10";
            int start = dx10 ? 148 : 128, w = BitConverter.ToInt32(b, 16), h = BitConverter.ToInt32(b, 12);
            if (w != 16 || h != 256) throw new InvalidDataException($"{t.Name}: {w}x{h}, expected a 16x256 LUT");
            uint rm = dx10 ? 0xFF : BitConverter.ToUInt32(b, 92), gm = dx10 ? 0xFF00 : BitConverter.ToUInt32(b, 96), bm = dx10 ? 0xFF0000 : BitConverter.ToUInt32(b, 100);
            int S(uint m) => System.Numerics.BitOperations.TrailingZeroCount(m);
            for (int y = 0; y < 256; y++)
                for (int x = 0; x < 16; x++)
                {
                    int g = y % 16, bl = y / 16;
                    var c = px2[(bl / 4 * 16 + g) * w2 + bl % 4 * 16 + x];
                    uint v = BitConverter.ToUInt32(b, start + (y * 16 + x) * 4) & ~(rm | gm | bm);   // keep alpha
                    v |= (uint)c.R << S(rm) | (uint)c.G << S(gm) | (uint)c.B << S(bm);
                    BitConverter.TryWriteBytes(b.AsSpan(start + (y * 16 + x) * 4), v);
                }
        }
        string outDir = Path.Combine(Program.BuildDir, "map", area); Directory.CreateDirectory(outDir);
        string outPath = Path.Combine(outDir, $"{area}_cgrading.tpf.dcx");
        ds3Tpf.Write(outPath, new DCX.DcxDfltCompressionInfo(DCX.DfltCompressionPreset.DCX_DFLT_10000_24_9));
        Console.WriteLine($"{map}: DS2 colour grading palette {palette} -> {ds3Tpf.Textures.Count} DS3 LUTs in {outPath}");
        return 0;
    }

    /// <summary>An uncompressed 32-bit DDS's top mip as RGBA pixels (channel masks from the header; DX10 header =
    /// R8G8B8A8).</summary>
    public static (int W, int H, (byte R, byte G, byte B, byte A)[] Px) Pixels(byte[] dds)
    {
        int h = BitConverter.ToInt32(dds, 12), w = BitConverter.ToInt32(dds, 16);
        bool dx10 = System.Text.Encoding.ASCII.GetString(dds, 84, 4) == "DX10";
        int start = dx10 ? 148 : 128;
        uint rm = dx10 ? 0xFF : BitConverter.ToUInt32(dds, 92), gm = dx10 ? 0xFF00 : BitConverter.ToUInt32(dds, 96), bm = dx10 ? 0xFF0000 : BitConverter.ToUInt32(dds, 100);
        int Shift(uint m) => System.Numerics.BitOperations.TrailingZeroCount(m);
        var px = new (byte, byte, byte, byte)[w * h];
        for (int i = 0; i < w * h; i++)
        {
            uint v = BitConverter.ToUInt32(dds, start + i * 4);
            px[i] = ((byte)((v & rm) >> Shift(rm)), (byte)((v & gm) >> Shift(gm)), (byte)((v & bm) >> Shift(bm)), (byte)(v >> 24));
        }
        return (w, h, px);
    }

    /// <summary>DDS header: width x height x depth, mip count and fourCC / DXGI format.</summary>
    public static string Dims(byte[] dds)
    {
        if (dds.Length < 128 || BitConverter.ToUInt32(dds, 0) != 0x20534444) return "(not DDS)";
        int h = BitConverter.ToInt32(dds, 12), w = BitConverter.ToInt32(dds, 16), d = BitConverter.ToInt32(dds, 24), mips = BitConverter.ToInt32(dds, 28);
        string four = System.Text.Encoding.ASCII.GetString(dds, 84, 4);
        string dxgi = four == "DX10" ? " dxgi " + BitConverter.ToInt32(dds, 128) : "";
        int bits = BitConverter.ToInt32(dds, 88);
        return $"{w}x{h}x{d} mips {mips} fourcc '{four.Trim('\0')}'{dxgi} bits {bits}";
    }
}
