namespace DSCollection.Core.Difficulty;

/// <summary>
/// BC3 (DXT5) blocks to and from RGBA8, for redrawing DSR's menu textures (<see cref="DsrMapNameBanner"/>). The encoder
/// is a plain bounding-box fit: good for UI text on transparency, not meant for photographs.
/// </summary>
public static class Bc3
{
    public static int Size(int width, int height) => Math.Max(1, (width + 3) / 4) * Math.Max(1, (height + 3) / 4) * 16;

    /// <summary>RGBA8, row by row.</summary>
    public static byte[] Decode(ReadOnlySpan<byte> blocks, int width, int height)
    {
        var rgba = new byte[width * height * 4];
        int bw = Math.Max(1, (width + 3) / 4), bh = Math.Max(1, (height + 3) / 4);
        Span<byte> a = stackalloc byte[8];
        Span<int> c = stackalloc int[16];
        for (int by = 0; by < bh; by++)
        for (int bx = 0; bx < bw; bx++)
        {
            var b = blocks.Slice((by * bw + bx) * 16, 16);
            a[0] = b[0]; a[1] = b[1];
            if (a[0] > a[1]) for (int i = 1; i < 7; i++) a[i + 1] = (byte)(((7 - i) * a[0] + i * a[1]) / 7);
            else { for (int i = 1; i < 5; i++) a[i + 1] = (byte)(((5 - i) * a[0] + i * a[1]) / 5); a[6] = 0; a[7] = 255; }
            ulong abits = 0;
            for (int i = 0; i < 6; i++) abits |= (ulong)b[2 + i] << (8 * i);
            int c0 = b[8] | b[9] << 8, c1 = b[10] | b[11] << 8;
            var p = Palette(c0, c1);
            uint cbits = (uint)(b[12] | b[13] << 8 | b[14] << 16 | b[15] << 24);
            for (int i = 0; i < 16; i++)
            {
                int x = bx * 4 + (i & 3), y = by * 4 + (i >> 2);
                if (x >= width || y >= height) continue;
                int o = (y * width + x) * 4, ci = (int)(cbits >> (2 * i) & 3);
                rgba[o] = p[ci * 3]; rgba[o + 1] = p[ci * 3 + 1]; rgba[o + 2] = p[ci * 3 + 2];
                rgba[o + 3] = a[(int)(abits >> (3 * i) & 7)];
            }
        }
        return rgba;
    }

    static byte[] Palette(int c0, int c1)
    {
        var p = new byte[12];
        Unpack(c0, p, 0); Unpack(c1, p, 3);
        // BC3 colour is always four-colour, whatever the endpoint order.
        for (int k = 0; k < 3; k++)
        {
            p[6 + k] = (byte)((2 * p[k] + p[3 + k]) / 3);
            p[9 + k] = (byte)((p[k] + 2 * p[3 + k]) / 3);
        }
        return p;
    }

    static void Unpack(int c, byte[] p, int o)
    {
        int r = c >> 11 & 31, g = c >> 5 & 63, b = c & 31;
        p[o] = (byte)(r << 3 | r >> 2); p[o + 1] = (byte)(g << 2 | g >> 4); p[o + 2] = (byte)(b << 3 | b >> 2);
    }

    static int Pack(int r, int g, int b) => (r * 31 + 127) / 255 << 11 | (g * 63 + 127) / 255 << 5 | (b * 31 + 127) / 255;

    public static byte[] Encode(ReadOnlySpan<byte> rgba, int width, int height)
    {
        int bw = Math.Max(1, (width + 3) / 4), bh = Math.Max(1, (height + 3) / 4);
        var output = new byte[bw * bh * 16];
        Span<byte> px = stackalloc byte[64];
        for (int by = 0; by < bh; by++)
        for (int bx = 0; bx < bw; bx++)
        {
            for (int i = 0; i < 16; i++)
            {
                int x = Math.Min(bx * 4 + (i & 3), width - 1), y = Math.Min(by * 4 + (i >> 2), height - 1);
                rgba.Slice((y * width + x) * 4, 4).CopyTo(px.Slice(i * 4, 4));
            }
            EncodeBlock(px, output.AsSpan((by * bw + bx) * 16, 16));
        }
        return output;
    }

    static void EncodeBlock(ReadOnlySpan<byte> px, Span<byte> dst)
    {
        // Alpha: the 8-value ramp between the block's min and max (a0 > a1).
        int amin = 255, amax = 0;
        for (int i = 0; i < 16; i++) { int a = px[i * 4 + 3]; amin = Math.Min(amin, a); amax = Math.Max(amax, a); }
        dst[0] = (byte)amax; dst[1] = (byte)amin;
        ulong abits = 0;
        if (amax > amin)
        {
            Span<int> ramp = stackalloc int[8];
            ramp[0] = amax; ramp[1] = amin;
            for (int i = 1; i < 7; i++) ramp[i + 1] = ((7 - i) * amax + i * amin) / 7;
            for (int i = 0; i < 16; i++)
            {
                int a = px[i * 4 + 3], best = 0, bestD = int.MaxValue;
                for (int k = 0; k < 8; k++) { int d = Math.Abs(ramp[k] - a); if (d < bestD) { bestD = d; best = k; } }
                abits |= (ulong)best << (3 * i);
            }
        }
        for (int i = 0; i < 6; i++) dst[2 + i] = (byte)(abits >> (8 * i));

        // Colour: the bounding box of the visible pixels, endpoints inset a little; invisible pixels don't count.
        int[] lo = [255, 255, 255], hi = [0, 0, 0];
        bool any = false;
        for (int i = 0; i < 16; i++)
        {
            if (px[i * 4 + 3] < 8) continue;
            any = true;
            for (int k = 0; k < 3; k++) { lo[k] = Math.Min(lo[k], px[i * 4 + k]); hi[k] = Math.Max(hi[k], px[i * 4 + k]); }
        }
        if (!any) { lo = [0, 0, 0]; hi = [0, 0, 0]; }
        for (int k = 0; k < 3; k++) { int inset = (hi[k] - lo[k]) / 16; lo[k] += inset; hi[k] -= inset; }
        int c0 = Pack(hi[0], hi[1], hi[2]), c1 = Pack(lo[0], lo[1], lo[2]);
        uint cbits = 0;
        if (c0 != c1)
        {
            if (c0 < c1) (c0, c1) = (c1, c0);
            var p = Palette(c0, c1);
            for (int i = 0; i < 16; i++)
            {
                int best = 0, bestD = int.MaxValue;
                for (int k = 0; k < 4; k++)
                {
                    int dr = p[k * 3] - px[i * 4], dg = p[k * 3 + 1] - px[i * 4 + 1], db = p[k * 3 + 2] - px[i * 4 + 2];
                    int d = dr * dr + dg * dg + db * db;
                    if (d < bestD) { bestD = d; best = k; }
                }
                cbits |= (uint)best << (2 * i);
            }
        }
        dst[8] = (byte)c0; dst[9] = (byte)(c0 >> 8); dst[10] = (byte)c1; dst[11] = (byte)(c1 >> 8);
        dst[12] = (byte)cbits; dst[13] = (byte)(cbits >> 8); dst[14] = (byte)(cbits >> 16); dst[15] = (byte)(cbits >> 24);
    }

    /// <summary>The next mip level: a 2x2 box filter weighted by alpha, so transparent texels add no colour.</summary>
    public static (byte[] Rgba, int Width, int Height) Half(ReadOnlySpan<byte> rgba, int width, int height)
    {
        int w = Math.Max(1, width / 2), h = Math.Max(1, height / 2);
        var o = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            int r = 0, g = 0, b = 0, a = 0;
            for (int dy = 0; dy < 2; dy++)
            for (int dx = 0; dx < 2; dx++)
            {
                int sx = Math.Min(x * 2 + dx, width - 1), sy = Math.Min(y * 2 + dy, height - 1), s = (sy * width + sx) * 4;
                int al = rgba[s + 3];
                r += rgba[s] * al; g += rgba[s + 1] * al; b += rgba[s + 2] * al; a += al;
            }
            int d = (y * w + x) * 4;
            if (a > 0) { o[d] = (byte)(r / a); o[d + 1] = (byte)(g / a); o[d + 2] = (byte)(b / a); }
            o[d + 3] = (byte)((a + 2) / 4);
        }
        return (o, w, h);
    }
}
