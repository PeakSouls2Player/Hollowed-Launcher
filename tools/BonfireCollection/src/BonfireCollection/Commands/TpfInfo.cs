using SoulsFormats;
namespace BonfireCollection.Commands;
/// <summary>tpf-info BND: the TPF(s) inside a binder: platform, encoding, flag2 and each texture's format/size.</summary>
public static class TpfInfo
{
    public static int Run(string[] args)
    {
        IBinder bnd = BND4.Is(DCX.Decompress(args[1])) ? BND4.Read(args[1]) : BND3.Read(args[1]);
        foreach (var f in bnd.Files.Where(x => x.Name.EndsWith(".tpf", StringComparison.OrdinalIgnoreCase)))
        {
            var tpf = TPF.Read(f.Bytes);
            Console.WriteLine($"{Path.GetFileName(f.Name)}: platform {tpf.Platform} encoding {tpf.Encoding} flag2 {tpf.Flag2} textures {tpf.Textures.Count}");
            foreach (var t in tpf.Textures)
            {
                var dds = new DDS(t.Bytes);
                string fourcc = dds.ddspf.dwFourCC;
                Console.WriteLine($"  {t.Name} format {t.Format} type {t.Type} mips {t.Mipmaps} flags1 {t.Flags1} {dds.dwWidth}x{dds.dwHeight} dds {fourcc} dxgi {dds.header10?.dxgiFormat}");
            }
        }
        return 0;
    }
}
