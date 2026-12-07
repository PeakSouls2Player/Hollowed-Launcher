using SoulsFormats;

namespace BonfireCollection.Commands;

/// <summary>tex-mips TPFBHD: per texture in a map texture archive, size, format and mip count; reports textures whose
/// mip chain is incomplete (DS3 picks lower mips with distance: a texture with only its top mip shimmers far away and
/// costs full memory near; streaming drops to the low mips first).</summary>
public static class TexMips
{
    public static int Run(string[] args)
    {
        var bxf = BXF4.Read(args[1], Path.ChangeExtension(args[1], ".tpfbdt"));
        int total = 0, partial = 0;
        var formats = new Dictionary<string, int>();
        foreach (var f in bxf.Files)
            foreach (var t in TPF.Read(DCX.Is(f.Bytes) ? DCX.Decompress(f.Bytes).ToArray() : f.Bytes).Textures)
            {
                total++;
                int h = BitConverter.ToInt32(t.Bytes, 12), w = BitConverter.ToInt32(t.Bytes, 16), mips = Math.Max(1, BitConverter.ToInt32(t.Bytes, 28));
                int full = (int)Math.Log2(Math.Max(w, h)) + 1;
                formats[$"tpf format {t.Format}"] = formats.GetValueOrDefault($"tpf format {t.Format}") + 1;
                if (mips < full - 2) { partial++; if (partial <= 15) Console.WriteLine($"  {t.Name}: {w}x{h} format {t.Format} mips {mips} of {full}"); }
            }
        Console.WriteLine($"{Path.GetFileName(args[1])}: {total} textures, {partial} with incomplete mips; " + string.Join(", ", formats.Select(x => $"{x.Key}: {x.Value}")));
        return 0;
    }
}
