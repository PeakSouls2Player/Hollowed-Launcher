using System.Text;

namespace GearPort.Fx;

/// <summary>
/// DXT1 / DXT5 (legacy DDS) → BC7 (DX10 DDS, DXGI 98 BC7_UNORM), every mip level, for port-ds3-fx-from-ds2 --bc7: DS3's own
/// effect textures are BC7 or DXT1 (DS3 TPF format byte 102 / 0); DS2's are DXT5, which DS3 has as DX10 BC3 only (fx-test3:
/// the DXT5 flame drew almost nothing). The encoder is the simplest BC7: mode 6 (one subset, RGBA 7.7.7.7 endpoints with a
/// p-bit each, 4-bit indices), endpoints from the block's per-channel bounds. No tool or package is needed.
/// </summary>
public static class Bc7
{
    public const int DxgiBc7Unorm = 98;

    /// <summary>A legacy DXT1/DXT5 DDS re-encoded as a DX10 BC7 DDS (same size and mip count), or null if not DXT1/DXT5.</summary>
    public static byte[]? FromDxt(byte[] dds)
    {
        if (dds.Length < 128 || Encoding.ASCII.GetString(dds, 0, 4) != "DDS ") return null;
        string four = Encoding.ASCII.GetString(dds, 84, 4);
        bool dxt5 = four == "DXT5", dxt1 = four == "DXT1";
        if (!dxt5 && !dxt1) return null;
        int h = BitConverter.ToInt32(dds, 12), w = BitConverter.ToInt32(dds, 16);
        int mips = Math.Max(1, BitConverter.ToInt32(dds, 28));
        int blockIn = dxt5 ? 16 : 8;
        var body = new List<byte>();
        int pos = 128;
        for (int m = 0; m < mips; m++)
        {
            int mw = Math.Max(1, w >> m), mh = Math.Max(1, h >> m);
            int bw = (mw + 3) / 4, bh = (mh + 3) / 4;
            if (pos + bw * bh * blockIn > dds.Length) { mips = m; break; }
            for (int by = 0; by < bh; by++)
                for (int bx = 0; bx < bw; bx++)
                {
                    var px = new byte[64];
                    DecodeBlock(dds, pos, dxt5, px);
                    pos += blockIn;
                    body.AddRange(EncodeMode6(px));
                }
        }
        return [.. Header(w, h, mips), .. body];
    }

    static byte[] Header(int w, int h, int mips)
    {
        var b = new byte[148];
        Encoding.ASCII.GetBytes("DDS ").CopyTo(b, 0);
        void I(int at, int v) => BitConverter.GetBytes(v).CopyTo(b, at);
        I(4, 124);
        I(8, 0x1 | 0x2 | 0x4 | 0x1000 | 0x80000 | (mips > 1 ? 0x20000 : 0));    // caps, height, width, pixelformat, linearsize, mipmaps
        I(12, h); I(16, w);
        I(20, Math.Max(1, (w + 3) / 4) * Math.Max(1, (h + 3) / 4) * 16);
        I(28, mips);
        I(76, 32); I(80, 0x4); Encoding.ASCII.GetBytes("DX10").CopyTo(b, 84);   // pixel format: FourCC DX10
        I(108, 0x1000 | (mips > 1 ? 0x400008 : 0));                               // caps: texture (+ mipmap, complex)
        I(128, DxgiBc7Unorm); I(132, 3); I(136, 0); I(140, 1); I(144, 0);         // DX10: format, TEXTURE2D, misc, array 1
        return b;
    }

    // ---- decode (RGBA8, 16 pixels)

    static void DecodeBlock(byte[] d, int at, bool dxt5, byte[] px)
    {
        int c = dxt5 ? at + 8 : at;
        ushort c0 = BitConverter.ToUInt16(d, c), c1 = BitConverter.ToUInt16(d, c + 2);
        var pal = new int[4][];
        pal[0] = Rgb565(c0); pal[1] = Rgb565(c1);
        bool four = dxt5 || c0 > c1;
        pal[2] = four ? Mix(pal[0], pal[1], 2, 1, 3) : Mix(pal[0], pal[1], 1, 1, 2);
        pal[3] = four ? Mix(pal[0], pal[1], 1, 2, 3) : [0, 0, 0];
        uint idx = BitConverter.ToUInt32(d, c + 4);
        for (int i = 0; i < 16; i++)
        {
            int k = (int)(idx >> (2 * i)) & 3;
            px[i * 4] = (byte)pal[k][0]; px[i * 4 + 1] = (byte)pal[k][1]; px[i * 4 + 2] = (byte)pal[k][2];
            px[i * 4 + 3] = (byte)(!dxt5 && !four && k == 3 ? 0 : 255);
        }
        if (!dxt5) return;
        int a0 = d[at], a1 = d[at + 1];
        var ap = new int[8];
        ap[0] = a0; ap[1] = a1;
        if (a0 > a1) for (int i = 1; i < 7; i++) ap[i + 1] = ((7 - i) * a0 + i * a1) / 7;
        else { for (int i = 1; i < 5; i++) ap[i + 1] = ((5 - i) * a0 + i * a1) / 5; ap[6] = 0; ap[7] = 255; }
        ulong bits = 0;
        for (int i = 0; i < 6; i++) bits |= (ulong)d[at + 2 + i] << (8 * i);
        for (int i = 0; i < 16; i++) px[i * 4 + 3] = (byte)ap[(int)(bits >> (3 * i)) & 7];
    }

    static int[] Rgb565(ushort v) => [((v >> 11) & 31) * 255 / 31, ((v >> 5) & 63) * 255 / 63, (v & 31) * 255 / 31];
    static int[] Mix(int[] a, int[] b, int wa, int wb, int div) => [(a[0] * wa + b[0] * wb) / div, (a[1] * wa + b[1] * wb) / div, (a[2] * wa + b[2] * wb) / div];

    // ---- encode BC7 mode 6

    static readonly int[] W4 = [0, 4, 9, 13, 17, 21, 26, 30, 34, 38, 43, 47, 51, 55, 60, 64];

    public static byte[] EncodeMode6(byte[] px)
    {
        // endpoints: per-channel min / max, quantised to 7 bits + a shared p-bit per endpoint (the better of the two)
        int[] lo = [255, 255, 255, 255], hi = [0, 0, 0, 0];
        for (int i = 0; i < 16; i++)
            for (int ch = 0; ch < 4; ch++) { lo[ch] = Math.Min(lo[ch], px[i * 4 + ch]); hi[ch] = Math.Max(hi[ch], px[i * 4 + ch]); }
        var (e0, p0) = Quantise(lo);
        var (e1, p1) = Quantise(hi);
        int[] Full(int[] e, int p) => [.. e.Select(c => (c << 1) | p)];
        int[] f0 = Full(e0, p0), f1 = Full(e1, p1);
        var idx = new int[16];
        for (int i = 0; i < 16; i++)
        {
            long best = long.MaxValue;
            for (int k = 0; k < 16; k++)
            {
                long err = 0;
                for (int ch = 0; ch < 4; ch++)
                {
                    int v = ((64 - W4[k]) * f0[ch] + W4[k] * f1[ch] + 32) >> 6;
                    int dlt = v - px[i * 4 + ch];
                    err += dlt * dlt;
                }
                if (err < best) { best = err; idx[i] = k; }
            }
        }
        if (idx[0] >= 8)   // the anchor index's top bit is implied 0: swap the endpoints
        {
            (e0, e1) = (e1, e0); (p0, p1) = (p1, p0);
            for (int i = 0; i < 16; i++) idx[i] = 15 - idx[i];
        }
        var bw = new BitWriter();
        bw.Put(1 << 6, 7);                                    // mode 6: six 0 bits, then 1 (LSB first)
        for (int ch = 0; ch < 4; ch++) { bw.Put(e0[ch], 7); bw.Put(e1[ch], 7); }
        bw.Put(p0, 1); bw.Put(p1, 1);
        for (int i = 0; i < 16; i++) bw.Put(idx[i], i == 0 ? 3 : 4);
        return bw.Bytes;
    }

    static (int[] E, int P) Quantise(int[] v)
    {
        (int[], int, int) Try(int p)
        {
            var e = v.Select(c => Math.Clamp((c - p + 1) >> 1, 0, 127)).ToArray();
            int err = v.Select((c, i) => Math.Abs(((e[i] << 1) | p) - c)).Sum();
            return (e, p, err);
        }
        var a = Try(0); var b = Try(1);
        return a.Item3 <= b.Item3 ? (a.Item1, a.Item2) : (b.Item1, b.Item2);
    }

    sealed class BitWriter
    {
        readonly byte[] _b = new byte[16];
        int _n;
        public void Put(int v, int bits)
        {
            for (int i = 0; i < bits; i++, _n++)
                if (((v >> i) & 1) != 0) _b[_n >> 3] |= (byte)(1 << (_n & 7));
        }
        public byte[] Bytes => _b;
    }

    // ---- check: decode one BC7 mode 6 block (for the validation in the report)

    public static byte[] DecodeMode6(byte[] blk)
    {
        int n = 0;
        int Get(int bits) { int v = 0; for (int i = 0; i < bits; i++, n++) v |= ((blk[n >> 3] >> (n & 7)) & 1) << i; return v; }
        if (Get(7) != 1 << 6) throw new InvalidDataException("not a mode 6 block");
        int[] e0 = new int[4], e1 = new int[4];
        for (int ch = 0; ch < 4; ch++) { e0[ch] = Get(7); e1[ch] = Get(7); }
        int p0 = Get(1), p1 = Get(1);
        var px = new byte[64];
        for (int i = 0; i < 16; i++)
        {
            int k = Get(i == 0 ? 3 : 4);
            for (int ch = 0; ch < 4; ch++)
                px[i * 4 + ch] = (byte)(((64 - W4[k]) * ((e0[ch] << 1) | p0) + W4[k] * ((e1[ch] << 1) | p1) + 32) >> 6);
        }
        return px;
    }

    /// <summary>Mean absolute error per channel between a DXT DDS and its BC7 re-encoding (first mip), for the report.</summary>
    public static double Error(byte[] dxt, byte[] bc7)
    {
        bool dxt5 = Encoding.ASCII.GetString(dxt, 84, 4) == "DXT5";
        int h = BitConverter.ToInt32(dxt, 12), w = BitConverter.ToInt32(dxt, 16);
        int blocks = Math.Max(1, (w + 3) / 4) * Math.Max(1, (h + 3) / 4);
        long sum = 0;
        for (int b = 0; b < blocks; b++)
        {
            var a = new byte[64];
            DecodeBlock(dxt, 128 + b * (dxt5 ? 16 : 8), dxt5, a);
            var c = DecodeMode6(bc7.AsSpan(148 + b * 16, 16).ToArray());
            for (int i = 0; i < 64; i++) sum += Math.Abs(a[i] - c[i]);
        }
        return sum / (blocks * 64.0);
    }

    /// <summary>First-mip texel statistics of a DXT DDS for the report: mean alpha, mean RGB (0-255) over all texels and over
    /// the texels with alpha above one half. A dark colour under a strong alpha draws as dark smoke with normal blending.</summary>
    public static (double Alpha, double Rgb, double RgbWhereOpaque, double OpaqueShare) Stats(byte[] dxt)
    {
        bool dxt5 = Encoding.ASCII.GetString(dxt, 84, 4) == "DXT5";
        int h = BitConverter.ToInt32(dxt, 12), w = BitConverter.ToInt32(dxt, 16);
        int blocks = Math.Max(1, (w + 3) / 4) * Math.Max(1, (h + 3) / 4);
        double a = 0, rgb = 0, rgbOpaque = 0; long n = 0, opaque = 0;
        for (int b = 0; b < blocks; b++)
        {
            var px = new byte[64];
            DecodeBlock(dxt, 128 + b * (dxt5 ? 16 : 8), dxt5, px);
            for (int i = 0; i < 16; i++)
            {
                double c = (px[i * 4] + px[i * 4 + 1] + px[i * 4 + 2]) / 3.0;
                a += px[i * 4 + 3]; rgb += c; n++;
                if (px[i * 4 + 3] > 128) { rgbOpaque += c; opaque++; }
            }
        }
        return (a / n, rgb / n, opaque > 0 ? rgbOpaque / opaque : 0, opaque / (double)n);
    }

    /// <summary>The BC7 file decoded by Pfim (a port of DirectXTex's decoder, independent of this encoder) against the DXT
    /// source decoded by Lordran.Tools' BCn decoder, first mip: mean absolute error per RGB channel and for alpha (0-255).</summary>
    public static (double Rgb, double Alpha) PfimError(byte[] dxt, byte[] bc7)
    {
        var a = Lordran.Tools.Textures.Dds.Read(dxt).DecodeTop();
        var b = Lordran.Tools.Textures.Dds.Read(bc7).DecodeTop();
        if (a.Width != b.Width || a.Height != b.Height) return (double.NaN, double.NaN);
        double rgb = 0, al = 0;
        for (int i = 0; i < a.Pixels.Length; i++)
        {
            rgb += Math.Abs(a.Pixels[i].R - b.Pixels[i].R) + Math.Abs(a.Pixels[i].G - b.Pixels[i].G) + Math.Abs(a.Pixels[i].B - b.Pixels[i].B);
            al += Math.Abs(a.Pixels[i].A - b.Pixels[i].A);
        }
        return (rgb / (3.0 * a.Pixels.Length), al / a.Pixels.Length);
    }
}
