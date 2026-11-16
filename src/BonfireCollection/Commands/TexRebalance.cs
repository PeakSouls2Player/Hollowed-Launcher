using SoulsFormats;

namespace BonfireCollection.Commands;

/// <summary>
/// tex-rebalance AREA [MAXSIDE]: the area's map textures sized and split like vanilla. ds2-map-pieces writes every texture
/// of the merged DS2 maps into one archive, mAA_0000.tpfbhd: 988 textures, 805 MB once the DS2 props joined, where a
/// vanilla area keeps four archives (mAA_0000..0003) of at most ~150 MB. Past that, DS3 stopped loading map textures
/// (Majula's sky, foliage and backdrops untextured, Heide's Tower bare: Michael 2026-10-28; the 558 MB build before the
/// props still drew). Rules: every texture larger than MAXSIDE (default 1024) loses top mip levels until it fits (DS2 ships
/// 2048/4096 albedo and normals; the mips below are the same image), then the TPFs are dealt into four archives of about
/// equal size, mAA_0000..0003. The engine loads all four for the area, so which archive holds a texture doesn't matter.
/// </summary>
public static class TexRebalance
{
    public static int Run(string[] args)
    {
        string area = args[1];
        int maxSide = args.Length > 2 ? int.Parse(args[2]) : 1024;
        string dir = Path.Combine(Program.BuildDir, "map", area);
        string src = Path.Combine(dir, $"{area}_0000.tpfbhd");
        var bxf = BXF4.Read(src, Path.ChangeExtension(src, ".tpfbdt"));
        // the other archives are ours too after a first run: gather everything back
        for (int n = 1; n < 4; n++)
        {
            string p = Path.Combine(dir, $"{area}_{n:0000}.tpfbhd");
            if (File.Exists(p)) bxf.Files.AddRange(BXF4.Read(p, Path.ChangeExtension(p, ".tpfbdt")).Files);
        }
        long before = 0, after = 0; int shrunk = 0, mipFixed = 0;
        foreach (var f in bxf.Files)
        {
            bool dcx = DCX.Is(f.Bytes);
            var tpf = TPF.Read(f.Bytes);
            bool changed = false;
            foreach (var t in tpf.Textures)
            {
                before += t.Bytes.Length;
                while (Side(t.Bytes) > maxSide && DropTopMip(t.Bytes) is byte[] smaller) { t.Bytes = smaller; changed = true; }
                // check: the header's mip chain accounts for every byte
                if (changed && Expected(t.Bytes) != t.Bytes.Length) Console.WriteLine($"  {t.Name}: {t.Bytes.Length} bytes, header says {Expected(t.Bytes)}");
                // the TPF entry keeps its own mip count next to the DDS's: they must agree (cutting mips without it made
                // every cut texture fail to load: flat cream cliffs and the lighthouse in Majula, Michael 2026-10-28)
                byte ddsMips = (byte)Math.Max(1, BitConverter.ToInt32(t.Bytes, 28));
                if (t.Mipmaps != ddsMips) { t.Mipmaps = ddsMips; changed = true; mipFixed++; }
                if (changed) shrunk++;
                after += t.Bytes.Length;
            }
            if (changed) f.Bytes = tpf.Write();
            _ = dcx;
        }
        // deal into four archives by size (largest first, into the lightest)
        var bins = Enumerable.Range(0, 4).Select(_ => new List<BinderFile>()).ToArray();
        var load = new long[4];
        foreach (var f in bxf.Files.OrderByDescending(f => f.Bytes.Length))
        {
            int b = Array.IndexOf(load, load.Min());
            bins[b].Add(f); load[b] += f.Bytes.Length;
        }
        for (int n = 0; n < 4; n++)
        {
            var o = new BXF4
            {
                BigEndian = bxf.BigEndian, BitBigEndian = bxf.BitBigEndian, Unicode = bxf.Unicode, Format = bxf.Format, Extended = bxf.Extended,
                Unk04 = bxf.Unk04, Unk05 = bxf.Unk05, Version = bxf.Version, Files = bins[n].OrderBy(f => f.ID).ToList(),
            };
            string p = Path.Combine(dir, $"{area}_{n:0000}.tpfbhd");
            o.Write(p, Path.ChangeExtension(p, ".tpfbdt"));
        }
        Console.WriteLine($"{area}: {bxf.Files.Count} texture files, {shrunk} textures cut to {maxSide}px, {mipFixed} TPF mip counts set to the DDS's; {before / 1048576.0:0} MB -> {after / 1048576.0:0} MB; archives {string.Join(" / ", load.Select(l => $"{l / 1048576.0:0} MB"))}");
        return 0;
    }

    static long Expected(byte[] dds)
    {
        int h = BitConverter.ToInt32(dds, 12), w = BitConverter.ToInt32(dds, 16), mips = Math.Max(1, BitConverter.ToInt32(dds, 28));
        bool dx10 = BitConverter.ToUInt32(dds, 84) == 0x30315844;
        int block = dx10 ? (BitConverter.ToInt32(dds, 128) is >= 70 and <= 72 or >= 79 and <= 81 ? 8 : 16) : BitConverter.ToUInt32(dds, 84) == 0x31545844 ? 8 : 16;
        long size = 128 + (dx10 ? 20 : 0);
        for (int m = 0; m < mips; m++) { size += (long)Math.Max(1, (w + 3) / 4) * Math.Max(1, (h + 3) / 4) * block; w = Math.Max(1, w / 2); h = Math.Max(1, h / 2); }
        return size;
    }

    static int Side(byte[] dds) => Math.Max(BitConverter.ToInt32(dds, 12), BitConverter.ToInt32(dds, 16));

    /// <summary>A block-compressed DDS without its largest mip level (null when it has only one level).</summary>
    public static byte[]? DropTopMip(byte[] dds)
    {
        int height = BitConverter.ToInt32(dds, 12), width = BitConverter.ToInt32(dds, 16), mips = Math.Max(1, BitConverter.ToInt32(dds, 28));
        if (mips < 2 || width < 8 || height < 8) return null;
        uint fourcc = BitConverter.ToUInt32(dds, 84);
        bool dx10 = fourcc == 0x30315844;   // "DX10"
        int headerSize = 128 + (dx10 ? 20 : 0);
        int blockBytes;
        if (dx10)
        {
            int dxgi = BitConverter.ToInt32(dds, 128);
            blockBytes = dxgi is >= 70 and <= 72 or >= 79 and <= 81 ? 8 : 16;   // BC1, BC4: 8 bytes a block; BC2/3/5/6/7: 16
        }
        else blockBytes = fourcc == 0x31545844 ? 8 : 16;   // "DXT1"
        // cubemaps / arrays: leave alone
        if (dx10 && (BitConverter.ToInt32(dds, 140) != 1 || (BitConverter.ToUInt32(dds, 136) & 4) != 0)) return null;
        if ((BitConverter.ToUInt32(dds, 112) & 0x200) != 0) return null;   // caps2 cubemap
        long top = (long)Math.Max(1, (width + 3) / 4) * Math.Max(1, (height + 3) / 4) * blockBytes;
        if (headerSize + top >= dds.Length) return null;
        var o = new byte[dds.Length - top];
        Array.Copy(dds, 0, o, 0, headerSize);
        Array.Copy(dds, headerSize + top, o, headerSize, dds.Length - headerSize - top);
        int w2 = Math.Max(1, width / 2), h2 = Math.Max(1, height / 2);
        BitConverter.TryWriteBytes(o.AsSpan(12), h2);
        BitConverter.TryWriteBytes(o.AsSpan(16), w2);
        BitConverter.TryWriteBytes(o.AsSpan(20), Math.Max(1, (w2 + 3) / 4) * Math.Max(1, (h2 + 3) / 4) * blockBytes);   // linear size
        BitConverter.TryWriteBytes(o.AsSpan(28), mips - 1);
        return o;
    }
}
