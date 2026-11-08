using Godot;

namespace DSCollection.Launcher.UI.Render;

/// <summary>
/// Uncompressed DDS layouts Godot's loader refuses ("Unrecognized or unsupported color layout"): DXGI B8G8R8A8 /
/// B8G8R8X8 (typeless, UNORM and sRGB), R8G8B8A8, B5G6R5, B5G5R5A1, B4G4R4A4, and legacy headers with 16/24/32-bit
/// channel masks. The top mip is decoded to RGBA8 and fresh mipmaps are made from it.
/// </summary>
public static class DdsFallback
{
    public static Image? Decode(byte[] dds)
    {
        if (DecodeRgba(dds, out int w, out int h) is not { } rgba) return null;
        var image = Image.CreateFromData(w, h, false, Image.Format.Rgba8, rgba);
        image.GenerateMipmaps();
        return image;
    }

    /// <summary>As <see cref="Decode"/>, into an Image that already exists (one made on the main thread): any thread.</summary>
    public static bool DecodeInto(byte[] dds, Image target)
    {
        if (DecodeRgba(dds, out int w, out int h) is not { } rgba) return false;
        target.SetData(w, h, false, Image.Format.Rgba8, rgba);
        target.GenerateMipmaps();
        return true;
    }

    static byte[]? DecodeRgba(byte[] dds, out int width, out int height)
    {
        width = height = 0;
        if (dds.Length < 128 || BitConverter.ToUInt32(dds, 0) != 0x20534444) return null;  // "DDS "
        height = BitConverter.ToInt32(dds, 12); width = BitConverter.ToInt32(dds, 16);
        if (width <= 0 || height <= 0 || width > 16384 || height > 16384) return null;
        uint pfFlags = BitConverter.ToUInt32(dds, 80);
        string fourCc = System.Text.Encoding.ASCII.GetString(dds, 84, 4);
        int offset = 128;
        Func<byte[], int, Color>? read = null;
        int bpp = 0;

        if (fourCc == "DX10")
        {
            offset = 148;
            int dxgi = BitConverter.ToInt32(dds, 128);
            switch (dxgi)
            {
                case 87 or 90 or 91: bpp = 4; read = (b, i) => new Color(b[i + 2] / 255f, b[i + 1] / 255f, b[i] / 255f, b[i + 3] / 255f); break;  // B8G8R8A8
                case 88 or 92 or 93: bpp = 4; read = (b, i) => new Color(b[i + 2] / 255f, b[i + 1] / 255f, b[i] / 255f, 1f); break;            // B8G8R8X8
                case 27 or 28 or 29 or 30: bpp = 4; read = (b, i) => new Color(b[i] / 255f, b[i + 1] / 255f, b[i + 2] / 255f, b[i + 3] / 255f); break; // R8G8B8A8
                case 85: bpp = 2; read = (b, i) => From565(BitConverter.ToUInt16(b, i)); break;
                case 86: bpp = 2; read = (b, i) => From5551(BitConverter.ToUInt16(b, i)); break;
                case 115: bpp = 2; read = (b, i) => From4444(BitConverter.ToUInt16(b, i)); break;
                default: return null;
            }
        }
        else if ((pfFlags & 0x40) != 0)  // DDPF_RGB: channel masks
        {
            int bits = BitConverter.ToInt32(dds, 88);
            uint rm = BitConverter.ToUInt32(dds, 92), gm = BitConverter.ToUInt32(dds, 96), bm = BitConverter.ToUInt32(dds, 100);
            uint am = (pfFlags & 0x1) != 0 ? BitConverter.ToUInt32(dds, 104) : 0;
            if (bits is not (16 or 24 or 32)) return null;
            bpp = bits / 8;
            read = (b, i) =>
            {
                uint v = bpp == 4 ? BitConverter.ToUInt32(b, i) : bpp == 3 ? (uint)(b[i] | b[i + 1] << 8 | b[i + 2] << 16) : BitConverter.ToUInt16(b, i);
                return new Color(Channel(v, rm), Channel(v, gm), Channel(v, bm), am == 0 ? 1f : Channel(v, am));
            };
        }
        else return null;

        if (dds.Length < offset + width * height * bpp) return null;
        var rgba = new byte[width * height * 4];
        for (int p = 0; p < width * height; p++)
        {
            var c = read(dds, offset + p * bpp);
            rgba[p * 4] = (byte)(c.R * 255 + 0.5f);
            rgba[p * 4 + 1] = (byte)(c.G * 255 + 0.5f);
            rgba[p * 4 + 2] = (byte)(c.B * 255 + 0.5f);
            rgba[p * 4 + 3] = (byte)(c.A * 255 + 0.5f);
        }
        return rgba;
    }

    /// <summary>The header's format in a few words, for a warning when neither Godot nor <see cref="Decode"/> reads it.</summary>
    public static string Describe(byte[] dds)
    {
        if (dds.Length < 128) return $"{dds.Length} bytes";
        string fourCc = System.Text.Encoding.ASCII.GetString(dds, 84, 4);
        string size = $"{BitConverter.ToInt32(dds, 16)}x{BitConverter.ToInt32(dds, 12)}";
        if (fourCc == "DX10" && dds.Length >= 148) return $"{size} DXGI {BitConverter.ToInt32(dds, 128)}";
        uint flags = BitConverter.ToUInt32(dds, 80);
        return (flags & 0x4) != 0 ? $"{size} {fourCc.TrimEnd('\0')}" : $"{size} {BitConverter.ToInt32(dds, 88)}-bit flags {flags:X}";
    }

    static float Channel(uint value, uint mask)
    {
        if (mask == 0) return 0;
        int shift = System.Numerics.BitOperations.TrailingZeroCount(mask);
        uint max = mask >> shift;
        return ((value & mask) >> shift) / (float)max;
    }

    static Color From565(ushort v) => new(((v >> 11) & 31) / 31f, ((v >> 5) & 63) / 63f, (v & 31) / 31f, 1f);
    static Color From5551(ushort v) => new(((v >> 10) & 31) / 31f, ((v >> 5) & 31) / 31f, (v & 31) / 31f, (v >> 15) & 1);
    static Color From4444(ushort v) => new(((v >> 8) & 15) / 15f, ((v >> 4) & 15) / 15f, (v & 15) / 15f, ((v >> 12) & 15) / 15f);
}
