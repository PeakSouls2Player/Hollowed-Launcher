using SoulsFormats;
namespace BonfireCollection.Commands;
/// <summary>tex-channels TEXBND NAME: decodes one texture (Pfim) and prints per-channel min/mean/max, plus how well
/// B matches sqrt(1 - x^2 - y^2) from R and G (is it a reconstructable-Z normal map?).</summary>
public static class TexChannels
{
    public static int Run(string[] args)
    {
        // a texbnd (BND4 of .tpf) or a map texture archive (*.tpfbhd + .tpfbdt, one .tpf.dcx per texture: DS2/DS3 maps)
        var files = args[1].EndsWith(".tpfbhd") ? BXF4.Read(args[1], Path.ChangeExtension(args[1], ".tpfbdt")).Files : BND4.Read(args[1]).Files;
        var tex = files.Where(f => f.Name.Contains(".tpf")).SelectMany(f => TPF.Read(DCX.Is(f.Bytes) ? DCX.Decompress(f.Bytes) : f.Bytes).Textures).First(t => t.Name.Equals(args[2], StringComparison.OrdinalIgnoreCase));
        Console.WriteLine($"TPF format {tex.Format}");
        using var img = Pfim.Pfimage.FromStream(new MemoryStream(tex.Bytes));
        int bpp = img.BitsPerPixel / 8, n = img.Width * img.Height;
        var sum = new double[4]; var min = new int[] { 255, 255, 255, 255 }; var max = new int[4];
        double zErr = 0;
        for (int i = 0; i < n; i++)
        {
            int o = (i / img.Width) * img.Stride + (i % img.Width) * bpp;
            int[] c = { img.Data[o + 2], img.Data[o + 1], img.Data[o], bpp > 3 ? img.Data[o + 3] : 255 }; // BGRA -> RGBA
            for (int k = 0; k < 4; k++) { sum[k] += c[k]; min[k] = Math.Min(min[k], c[k]); max[k] = Math.Max(max[k], c[k]); }
            double x = c[0] / 127.5 - 1, y = c[1] / 127.5 - 1, z = Math.Sqrt(Math.Max(0, 1 - x * x - y * y));
            zErr += Math.Abs((z + 1) * 127.5 - c[2]);
        }
        Console.WriteLine($"{args[2]} {img.Width}x{img.Height} {img.Format}: " + string.Join("  ", "RGBA".Select((ch, k) => $"{ch} {min[k]}/{sum[k] / n:F0}/{max[k]}")) + $"  |B - z(R,G)| mean {zErr / n:F1}");
        return 0;
    }
}
