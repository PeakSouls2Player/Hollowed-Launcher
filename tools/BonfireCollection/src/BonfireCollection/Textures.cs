using System.Text;
using Lordran.Tools.Textures;

namespace BonfireCollection;

/// <summary>
/// DS1 -> DS3 texture rules. DS3 samples albedo and reflectance as sRGB (BC1_UNORM_SRGB / BC3_UNORM_SRGB, DX10
/// header) and normals as BC7_UNORM with X/Y in R/G (Z rebuilt by the shader; vanilla B is not Z: |B - z(R,G)| = 119
/// on c1100_0201_n, mean B 135, A 255). DS1 stores the same block data under legacy DXT1/DXT5 headers (authored in sRGB,
/// sampled raw by DS1), so albedo/specular only need the DX10 sRGB header (lossless); DS1's BC5 normals are decoded and
/// re-encoded as BC7 (mode 6) with B = 128, A = 255.
/// </summary>
public static class Textures
{
    public const int BC1_UNORM_SRGB = 72, BC3_UNORM_SRGB = 78, BC7_UNORM = 98, BC7_UNORM_SRGB = 99, BC1_UNORM = 71;

    /// <summary>The TPF format byte DS3 files carry for a DDS (vanilla: BC1 0, BC3 5, BC7 107 for character normals).</summary>
    public static byte TpfFormat(byte[] dds)
    {
        int dxgi = Encoding.ASCII.GetString(dds, 84, 4) == "DX10" ? BitConverter.ToInt32(dds, 128) : -1;
        return dxgi switch { 98 or 99 => 107, 77 or 78 => 5, _ => 0 };
    }

    /// <summary>The same compressed data under a DX10 header with the given DXGI format (lossless). A texture shipped
    /// with only its top mip (DS2's distant scenery enkei*, sky, Majula's B_floor_00: 1 of 11-13) gets the rest of its
    /// chain encoded from the top (top mip kept as is): without lower mips it shimmers at distance.</summary>
    public static byte[] Relabel(byte[] dds, int dxgi)
    {
        var d = Dds.Read(dds);
        // A BC7 source (DSR's remastered alpha textures: grass, mist, sky, clouds) stays BC7 sRGB whatever the caller
        // guessed from the TPF format byte: under a BC1 header its 16-byte blocks decoded as rainbow noise (2026-11-05,
        // the ported Firelink). Callers should pass Ds1ColourDxgi; this catches the ones that still guess.
        if (d.Format == BcFormat.BC7) dxgi = BC7_UNORM_SRGB;
        int full = (int)Math.Log2(Math.Max(d.Width, d.Height)) + 1;
        if (d.Mips.Count >= full - 2) return WriteDx10(d.Width, d.Height, d.Mips, dxgi);
        var mips = new List<byte[]> { d.Mips[0] };
        if (dxgi is 98 or 99) mips.AddRange(d.DecodeTop().MipChain().Skip(1).Select(Bc7.Encode));
        else { var fmt = dxgi is BC3_UNORM_SRGB or 77 ? BcFormat.BC3 : BcFormat.BC1; mips.AddRange(d.DecodeTop().MipChain().Skip(1).Select(m => Bcn.Encode(fmt, m))); }
        return WriteDx10(d.Width, d.Height, mips, dxgi);
    }

    /// <summary>A DSR specular map as a DS3 reflectance map. DSR packs its _s maps (R gloss-ish, G metalness, B ~0),
    /// so used as-is DS3 reads them as strongly red/purple reflectance and the whole map comes out tinted. We keep
    /// only metalness: grey F0 from dielectric (56 sRGB, ~0.04) up to 200 for full metal. BC1 sRGB, full mip chain.</summary>
    public static byte[] Ds1Specular(byte[] dds)
    {
        var img = Dds.Read(dds).DecodeTop();
        for (int i = 0; i < img.Pixels.Length; i++) { byte v = (byte)(56 + img.Pixels[i].G * (200 - 56) / 255); img.Pixels[i] = new Rgba(v, v, v, 255); }
        var mips = img.MipChain().Select(m => Bcn.Encode(BcFormat.BC1, m)).ToList();
        return WriteDx10(img.Width, img.Height, mips, BC1_UNORM_SRGB);
    }

    /// <summary>The sRGB DXGI format for a DS1/DSR colour texture, from its own DDS header: DSR ships some albedos as
    /// BC7 (DX10 dxgi 98, e.g. Painted World bushes); labelling those BC1 gives rainbow noise in game.</summary>
    public static int Ds1ColourDxgi(byte[] dds)
    {
        string four = Encoding.ASCII.GetString(dds, 84, 4);
        if (four == "DX10") { int d = BitConverter.ToInt32(dds, 128); return d is 98 or 99 ? 99 : d is 77 or 78 ? BC3_UNORM_SRGB : d is 74 or 75 ? 75 : BC1_UNORM_SRGB; }
        return four is "DXT5" or "DXT4" ? BC3_UNORM_SRGB : four is "DXT3" or "DXT2" ? 75 : BC1_UNORM_SRGB;
    }

    // DS3's part shaders read SHININESS FROM THE NORMAL MAP'S BLUE CHANNEL: P_WP[ARSN].mtd (and the P_* part MTDs) bind
    // g_ShininessTexture and g_BumpmapTexture to the same shader slot (shaderData 2), and no vanilla part ships an _s
    // texture (wp/hd/bd/am/lg TPFs hold only _a/_r/_n). Vanilla shield normals average B 80 (62-94), weapons and armour
    // similar; a B of 128 everywhere made the ported DS2 shields read glossy/icy (2026-11-16, Rampart Golem, Red Rust).
    // DS2 packs its _s maps as R = specular intensity, G = gloss, B ~124 constant (avg R 37, G 67 over the shields), so
    // its G is the gloss to put in B and its R drives the reflectance (Ds2Reflectance).

    /// <summary>Vanilla DS3 equipment gloss (normal-map B mean), for a ported part whose source has no gloss map.</summary>
    public const byte EquipGloss = 80;

    /// <summary>A DS1 normal map (BC5 / any decodable) as a DS3 one: BC7, X/Y kept, B = gloss (128 unless given; from
    /// <paramref name="ds2Spec"/>'s G per pixel when given), A 255, full mip chain.</summary>
    public static byte[] Normal(byte[] dds, byte[] ds2Spec = null, byte gloss = 128)
    {
        var img = Dds.Read(dds).DecodeTop();
        var g = GlossFrom(ds2Spec, img.Width, img.Height);
        for (int i = 0; i < img.Pixels.Length; i++) { img.Pixels[i].B = g?.Pixels[i].G ?? gloss; img.Pixels[i].A = 255; }
        var mips = img.MipChain().Select(Bc7.Encode).ToList();
        return WriteDx10(img.Width, img.Height, mips, BC7_UNORM);
    }

    /// <summary>A DS2 normal map (DXT5nm, TPF format 23: X in alpha, Y in green, R = B = 255) as a DS3 one (BC7, X/Y in
    /// R/G, B = gloss: 128 unless given, or DS2's _s G per pixel when <paramref name="ds2Spec"/> is given; A 255).</summary>
    public static byte[] NormalDxt5nm(byte[] dds, byte[] ds2Spec = null, byte gloss = 128)
    {
        var img = Dds.Read(dds).DecodeTop();
        var g = GlossFrom(ds2Spec, img.Width, img.Height);
        for (int i = 0; i < img.Pixels.Length; i++) { var p = img.Pixels[i]; img.Pixels[i] = new Rgba(p.A, p.G, g?.Pixels[i].G ?? gloss, 255); }
        var mips = img.MipChain().Select(Bc7.Encode).ToList();
        return WriteDx10(img.Width, img.Height, mips, BC7_UNORM);
    }

    static Image GlossFrom(byte[] ds2Spec, int w, int h)
    {
        if (ds2Spec == null) return null;
        var s = Dds.Read(ds2Spec).DecodeTop();
        return s.Width == w && s.Height == h ? s : s.Resize(w, h);
    }

    /// <summary>A DS2 _s map (R specular intensity) as a DS3 reflectance map: grey 40 + R * 160 / 255 (sRGB; DS2's
    /// shield average R 37 -> 63, vanilla DS3 shields average 64; a matte R 9 -> 46, dielectric). BC1 sRGB, full mips.
    /// DS2's B (~124 everywhere) is not colour: used as reflectance it gave the blue/purple sheen.
    /// Capped by the texel's gloss (G, which becomes the normal's B): at most 56 + G * 0.6 (G 16 -> 66, 56 -> 89,
    /// 112 -> 123, 171 -> 158). DS3 never pairs metal-level reflectance with low gloss (vanilla weapons: B 32-63 has
    /// reflectance p50 50 / p90 86, B 160-191 p50 142); DS2 does (strong intensity on a dull lobe), and in DS3 that
    /// renders as a rough mirror, the blurred environment painted flat and bright over the albedo: Malformed Claws'
    /// wrist (R 181, G 56 -> 153 with gloss 56) showed a flat white patch, 2026-11-17. Glossy and ordinary texels
    /// are unchanged (shield average R 37 G 67: 63, cap 96).</summary>
    public static byte[] Ds2Reflectance(byte[] ds2Spec)
    {
        var img = Dds.Read(ds2Spec).DecodeTop();
        for (int i = 0; i < img.Pixels.Length; i++) { var p = img.Pixels[i]; byte v = (byte)Math.Min(40 + p.R * 160 / 255, 56 + p.G * 3 / 5); img.Pixels[i] = new Rgba(v, v, v, 255); }
        var mips = img.MipChain().Select(m => Bcn.Encode(BcFormat.BC1, m)).ToList();
        return WriteDx10(img.Width, img.Height, mips, BC1_UNORM_SRGB);
    }

    /// <summary>A flat 4x4 DS3 normal map (BC7, X = Y = 128, B = gloss, A 255).</summary>
    public static byte[] FlatNormal() => FlatNormal(128);

    public static byte[] FlatNormal(byte gloss)
    {
        var img = new Image(4, 4);
        for (int i = 0; i < 16; i++) img.Pixels[i] = new Rgba(128, 128, gloss, 255);
        return WriteDx10(4, 4, new List<byte[]> { Bc7.Encode(img) }, BC7_UNORM);
    }

    /// <summary>A solid-colour 4x4 BC1 sRGB texture (used where DS3 wants a map DS1 doesn't have).</summary>
    public static byte[] Solid(byte r, byte g, byte b)
    {
        var img = new Image(4, 4);
        for (int i = 0; i < 16; i++) img.Pixels[i] = new Rgba(r, g, b, 255);
        return WriteDx10(4, 4, new List<byte[]> { Bcn.Encode(BcFormat.BC1, img) }, BC1_UNORM_SRGB);
    }

    public static byte[] WriteDx10(int width, int height, IReadOnlyList<byte[]> mips, int dxgi)
    {
        using var ms = new MemoryStream();
        var w = new BinaryWriter(ms);
        w.Write(Encoding.ASCII.GetBytes("DDS "));
        w.Write(124);
        w.Write(0x1 | 0x2 | 0x4 | 0x1000 | 0x80000 | (mips.Count > 1 ? 0x20000 : 0));
        w.Write(height); w.Write(width);
        w.Write(mips[0].Length);
        w.Write(0); w.Write(mips.Count);
        for (int i = 0; i < 11; i++) w.Write(0);
        w.Write(32); w.Write(0x4); w.Write(Encoding.ASCII.GetBytes("DX10"));
        for (int i = 0; i < 5; i++) w.Write(0);
        w.Write(0x1000 | (mips.Count > 1 ? 0x400008 : 0));
        for (int i = 0; i < 4; i++) w.Write(0);
        w.Write(dxgi); w.Write(3); w.Write(0); w.Write(1); w.Write(0); // DX10: format, TEXTURE2D, misc, array size 1, misc2
        foreach (var m in mips) w.Write(m);
        return ms.ToArray();
    }
}

/// <summary>
/// BC7 encoder: mode 6 (one subset, RGBA endpoints 7 bits + a p-bit each, 4-bit indices) and, for opaque blocks,
/// mode 1 (two subsets over all 64 partitions, RGB endpoints 6 bits + a shared p-bit per subset, 3-bit indices), whichever
/// fits the block better. Endpoints from each subset's principal axis extremes, refined by least squares, every p-bit
/// choice tried. Checked by bc7-test (Pfim decodes what we write).
/// </summary>
public static class Bc7
{
    static readonly int[] Weights = { 0, 4, 9, 13, 17, 21, 26, 30, 34, 38, 43, 47, 51, 55, 60, 64 };

    public static byte[] Encode(Image img)
    {
        int bx = Math.Max(1, (img.Width + 3) / 4), by = Math.Max(1, (img.Height + 3) / 4);
        var output = new byte[bx * by * 16];
        var px = new float[16, 4];
        for (int y = 0; y < by; y++)
            for (int x = 0; x < bx; x++)
            {
                for (int i = 0; i < 16; i++)
                {
                    var p = img[Math.Min(x * 4 + i % 4, img.Width - 1), Math.Min(y * 4 + i / 4, img.Height - 1)];
                    px[i, 0] = p.R; px[i, 1] = p.G; px[i, 2] = p.B; px[i, 3] = p.A;
                }
                long e6 = EncodeBlock(px, output.AsSpan((y * bx + x) * 16, 16));
                bool opaque = true;
                for (int i = 0; i < 16; i++) if (px[i, 3] != 255) opaque = false;
                if (opaque)
                {
                    var m1 = new byte[16];
                    if (EncodeMode1(px, m1) < e6) m1.CopyTo(output.AsSpan((y * bx + x) * 16, 16));
                }
            }
        return output;
    }

    static long EncodeBlock(float[,] px, Span<byte> block)
    {
        // principal axis of the block (power iteration on the covariance)
        var mean = new float[4];
        for (int i = 0; i < 16; i++) for (int c = 0; c < 4; c++) mean[c] += px[i, c] / 16;
        var cov = new float[4, 4];
        for (int i = 0; i < 16; i++) for (int a = 0; a < 4; a++) for (int b = 0; b < 4; b++) cov[a, b] += (px[i, a] - mean[a]) * (px[i, b] - mean[b]);
        var axis = new float[] { 1, 1, 1, 1 };
        for (int it = 0; it < 8; it++)
        {
            var n = new float[4];
            for (int a = 0; a < 4; a++) for (int b = 0; b < 4; b++) n[a] += cov[a, b] * axis[b];
            float len = MathF.Sqrt(n.Sum(v => v * v));
            if (len < 1e-6f) break;
            for (int a = 0; a < 4; a++) axis[a] = n[a] / len;
        }
        float tmin = float.MaxValue, tmax = float.MinValue;
        for (int i = 0; i < 16; i++)
        {
            float t = 0; for (int c = 0; c < 4; c++) t += (px[i, c] - mean[c]) * axis[c];
            tmin = Math.Min(tmin, t); tmax = Math.Max(tmax, t);
        }
        var e0 = new float[4]; var e1 = new float[4];
        for (int c = 0; c < 4; c++) { e0[c] = mean[c] + axis[c] * tmin; e1[c] = mean[c] + axis[c] * tmax; }

        byte[]? best = null; long bestErr = long.MaxValue;
        for (int refine = 0; refine < 2; refine++)
        {
            for (int p0 = 0; p0 < 2; p0++)
                for (int p1 = 0; p1 < 2; p1++)
                {
                    var q0 = Quant(e0, p0); var q1 = Quant(e1, p1);
                    var idx = new int[16]; long err = 0;
                    for (int i = 0; i < 16; i++)
                    {
                        long be = long.MaxValue;
                        for (int k = 0; k < 16; k++)
                        {
                            long e = 0;
                            for (int c = 0; c < 4; c++) { int v = (q0[c] * (64 - Weights[k]) + q1[c] * Weights[k] + 32) >> 6; long d = v - (int)px[i, c]; e += d * d; }
                            if (e < be) { be = e; idx[i] = k; }
                        }
                        err += be;
                    }
                    if (err < bestErr) { bestErr = err; best = Pack(q0, q1, p0, p1, idx); }
                    if (refine == 0 && p0 == 0 && p1 == 0) LeastSquares(px, idx, e0, e1);
                }
        }
        best!.CopyTo(block);
        return bestErr;
    }

    // ---- mode 1 --------------------------------------------------------------------------------------------------

    /// <summary>Two-subset partition patterns (bit i = subset of pixel i) and each pattern's anchor pixel of subset 1.</summary>
    static readonly ushort[] Partitions2 =
    {
        0xCCCC, 0x8888, 0xEEEE, 0xECC8, 0xC880, 0xFEEC, 0xFEC8, 0xEC80, 0xC800, 0xFFEC, 0xFE80, 0xE800, 0xFFE8, 0xFF00, 0xFFF0, 0xF000,
        0xF710, 0x008E, 0x7100, 0x08CE, 0x008C, 0x7310, 0x3100, 0x8CCE, 0x088C, 0x3110, 0x6666, 0x366C, 0x17E8, 0x0FF0, 0x718E, 0x399C,
        0xAAAA, 0xF0F0, 0x5A5A, 0x33CC, 0x3C3C, 0x55AA, 0x9696, 0xA55A, 0x73CE, 0x13C8, 0x324C, 0x3BDC, 0x6996, 0xC33C, 0x9966, 0x0660,
        0x0272, 0x04E4, 0x4E40, 0x2720, 0xC936, 0x936C, 0x39C6, 0x639C, 0x9336, 0x9CC6, 0x817E, 0xE718, 0xCCF0, 0x0FCC, 0x7744, 0xEE22,
    };
    static readonly byte[] Anchor2 =
    {
        15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 2, 8, 2, 2, 8, 8, 15, 2, 8, 2, 2, 8, 8, 2, 2,
        15, 15, 6, 8, 2, 8, 15, 15, 2, 8, 2, 2, 2, 15, 15, 6, 6, 2, 6, 8, 15, 15, 2, 2, 15, 15, 15, 15, 15, 2, 2, 15,
    };
    static readonly int[] Weights3 = { 0, 9, 18, 27, 37, 46, 55, 64 };

    static long EncodeMode1(float[,] px, Span<byte> block)
    {
        long bestErr = long.MaxValue;
        byte[]? best = null;
        for (int part = 0; part < 64; part++)
        {
            var q = new int[2][][]; var pb = new int[2]; var idx = new int[16]; long total = 0;
            for (int s = 0; s < 2; s++)
            {
                var members = Enumerable.Range(0, 16).Where(i => ((Partitions2[part] >> i) & 1) == s).ToArray();
                var (e0, e1) = Axis(px, members, 3);
                long subsetBest = long.MaxValue;
                for (int refine = 0; refine < 2; refine++)
                    for (int p = 0; p < 2; p++)
                    {
                        int[] a = Quant6(e0, p), b = Quant6(e1, p);
                        long err = 0; var local = new int[16];
                        foreach (int i in members)
                        {
                            long be = long.MaxValue;
                            for (int k = 0; k < 8; k++)
                            {
                                long e = 0;
                                for (int c = 0; c < 3; c++) { int v = (a[c] * (64 - Weights3[k]) + b[c] * Weights3[k] + 32) >> 6; long d = v - (int)px[i, c]; e += d * d; }
                                if (e < be) { be = e; local[i] = k; }
                            }
                            err += be;
                        }
                        if (err < subsetBest)
                        {
                            subsetBest = err; q[s] = new[] { a, b }; pb[s] = p;
                            foreach (int i in members) idx[i] = local[i];
                        }
                        if (refine == 0 && p == 0) LeastSquares3(px, members, local, e0, e1);
                    }
                total += subsetBest;
            }
            if (total < bestErr) { bestErr = total; best = PackMode1(part, q, pb, idx); }
        }
        best!.CopyTo(block);
        return bestErr;
    }

    static (float[], float[]) Axis(float[,] px, int[] members, int channels)
    {
        var mean = new float[4];
        foreach (int i in members) for (int c = 0; c < channels; c++) mean[c] += px[i, c] / members.Length;
        var cov = new float[4, 4];
        foreach (int i in members) for (int a = 0; a < channels; a++) for (int b = 0; b < channels; b++) cov[a, b] += (px[i, a] - mean[a]) * (px[i, b] - mean[b]);
        var axis = new float[] { 1, 1, 1, 1 };
        for (int it = 0; it < 8; it++)
        {
            var n = new float[4];
            for (int a = 0; a < channels; a++) for (int b = 0; b < channels; b++) n[a] += cov[a, b] * axis[b];
            float len = MathF.Sqrt(n.Sum(v => v * v));
            if (len < 1e-6f) break;
            for (int a = 0; a < 4; a++) axis[a] = n[a] / len;
        }
        float tmin = float.MaxValue, tmax = float.MinValue;
        foreach (int i in members)
        {
            float t = 0; for (int c = 0; c < channels; c++) t += (px[i, c] - mean[c]) * axis[c];
            tmin = Math.Min(tmin, t); tmax = Math.Max(tmax, t);
        }
        var e0 = new float[4]; var e1 = new float[4];
        for (int c = 0; c < channels; c++) { e0[c] = mean[c] + axis[c] * tmin; e1[c] = mean[c] + axis[c] * tmax; }
        return (e0, e1);
    }

    static int[] Quant6(float[] e, int p)
    {
        var q = new int[3];
        for (int c = 0; c < 3; c++)
        {
            // 6-bit value + p-bit -> 7 bits, expanded to 8 by replicating the top bit
            int best = 0, bestD = int.MaxValue;
            for (int v6 = 0; v6 < 64; v6++)
            {
                int v7 = v6 << 1 | p, v8 = v7 << 1 | v7 >> 6;
                int d = Math.Abs(v8 - (int)MathF.Round(Math.Clamp(e[c], 0, 255)));
                if (d < bestD) { bestD = d; best = v8; }
            }
            q[c] = best;
        }
        return q;
    }

    static void LeastSquares3(float[,] px, int[] members, int[] idx, float[] e0, float[] e1)
    {
        float aa = 0, ab = 0, bb = 0;
        var ax = new float[4]; var bxs = new float[4];
        foreach (int i in members)
        {
            float w = Weights3[idx[i]] / 64f, a = 1 - w;
            aa += a * a; ab += a * w; bb += w * w;
            for (int c = 0; c < 3; c++) { ax[c] += a * px[i, c]; bxs[c] += w * px[i, c]; }
        }
        float det = aa * bb - ab * ab;
        if (MathF.Abs(det) < 1e-6f) return;
        for (int c = 0; c < 3; c++) { e0[c] = (bb * ax[c] - ab * bxs[c]) / det; e1[c] = (aa * bxs[c] - ab * ax[c]) / det; }
    }

    static byte[] PackMode1(int part, int[][][] q, int[] pb, int[] idx)
    {
        idx = idx.ToArray();
        int[] anchors = { 0, Anchor2[part] };
        for (int s = 0; s < 2; s++)
            if (idx[anchors[s]] >= 4)
            {
                (q[s][0], q[s][1]) = (q[s][1], q[s][0]);
                for (int i = 0; i < 16; i++) if (((Partitions2[part] >> i) & 1) == s) idx[i] = 7 - idx[i];
            }
        var bits = new BitWriter();
        bits.Write(1 << 1, 2);                                   // mode 1
        bits.Write(part, 6);
        for (int c = 0; c < 3; c++)
            for (int s = 0; s < 2; s++)
                for (int e = 0; e < 2; e++) bits.Write(q[s][e][c] >> 2, 6);
        bits.Write(pb[0], 1); bits.Write(pb[1], 1);
        for (int i = 0; i < 16; i++) bits.Write(idx[i], i == anchors[0] || i == anchors[1] ? 2 : 3);
        return bits.Bytes;
    }

    /// <summary>Endpoint (8-bit per channel) as 7-bit value + shared p-bit: v = q7 &lt;&lt; 1 | p.</summary>
    static int[] Quant(float[] e, int p)
    {
        var q = new int[4];
        for (int c = 0; c < 4; c++)
        {
            int q7 = Math.Clamp((int)MathF.Round((Math.Clamp(e[c], 0, 255) - p) / 2f), 0, 127);
            q[c] = q7 << 1 | p;
        }
        return q;
    }

    static void LeastSquares(float[,] px, int[] idx, float[] e0, float[] e1)
    {
        float aa = 0, ab = 0, bb = 0;
        var ax = new float[4]; var bx = new float[4];
        for (int i = 0; i < 16; i++)
        {
            float w = Weights[idx[i]] / 64f, a = 1 - w;
            aa += a * a; ab += a * w; bb += w * w;
            for (int c = 0; c < 4; c++) { ax[c] += a * px[i, c]; bx[c] += w * px[i, c]; }
        }
        float det = aa * bb - ab * ab;
        if (MathF.Abs(det) < 1e-6f) return;
        for (int c = 0; c < 4; c++)
        {
            e0[c] = (bb * ax[c] - ab * bx[c]) / det;
            e1[c] = (aa * bx[c] - ab * ax[c]) / det;
        }
    }

    static byte[] Pack(int[] q0, int[] q1, int p0, int p1, int[] idx)
    {
        // anchor (pixel 0) index must have its top bit clear: swap endpoints and invert indices if needed
        if (idx[0] >= 8)
        {
            (q0, q1) = (q1, q0); (p0, p1) = (p1, p0);
            for (int i = 0; i < 16; i++) idx[i] = 15 - idx[i];
        }
        var bits = new BitWriter();
        bits.Write(1 << 6, 7);                                   // mode 6
        for (int c = 0; c < 4; c++) { bits.Write(q0[c] >> 1, 7); bits.Write(q1[c] >> 1, 7); }
        bits.Write(p0, 1); bits.Write(p1, 1);
        bits.Write(idx[0], 3);
        for (int i = 1; i < 16; i++) bits.Write(idx[i], 4);
        return bits.Bytes;
    }

    sealed class BitWriter
    {
        public readonly byte[] Bytes = new byte[16];
        int pos;
        public void Write(int value, int count)
        {
            for (int i = 0; i < count; i++, pos++)
                if (((value >> i) & 1) != 0) Bytes[pos >> 3] |= (byte)(1 << (pos & 7));
        }
    }
}
