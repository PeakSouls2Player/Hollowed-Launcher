using Lordran.Tools.Textures;
namespace BonfireCollection.Commands;
/// <summary>bc7-test: encodes test images with our BC7 encoder, decodes with Pfim, prints per-channel mean/max error.</summary>
public static class Bc7Test
{
    public static int Run(string[] args)
    {
        foreach (var (name, f) in new (string, Func<int, int, Rgba>)[]
        {
            ("solid", (x, y) => new Rgba(200, 50, 128, 255)),
            ("gradient", (x, y) => new Rgba((byte)(x * 4), (byte)(y * 4), 128, 255)),
            ("noise", (x, y) => new Rgba((byte)((x * 37 + y * 91) % 256), (byte)((x * 13 ^ y * 7) % 256), 128, 255)),
        })
        {
            var img = new Image(64, 64);
            for (int y = 0; y < 64; y++) for (int x = 0; x < 64; x++) img[x, y] = f(x, y);
            var dds = Textures.WriteDx10(64, 64, new List<byte[]> { Bc7.Encode(img) }, Textures.BC7_UNORM);
            var back = Dds.Read(dds).DecodeTop();
            double[] sum = new double[4]; int[] max = new int[4];
            for (int i = 0; i < img.Pixels.Length; i++)
            {
                var a = img.Pixels[i]; var b = back.Pixels[i];
                int[] d = { Math.Abs(a.R - b.R), Math.Abs(a.G - b.G), Math.Abs(a.B - b.B), Math.Abs(a.A - b.A) };
                for (int k = 0; k < 4; k++) { sum[k] += d[k]; max[k] = Math.Max(max[k], d[k]); }
            }
            Console.WriteLine($"{name}: mean " + string.Join(" ", sum.Select(s => (s / img.Pixels.Length).ToString("F2"))) + "  max " + string.Join(" ", max) + $"  first pixel in {img.Pixels[0].R},{img.Pixels[0].G},{img.Pixels[0].B},{img.Pixels[0].A} out {back.Pixels[0].R},{back.Pixels[0].G},{back.Pixels[0].B},{back.Pixels[0].A}");
        }
        return 0;
    }
}
