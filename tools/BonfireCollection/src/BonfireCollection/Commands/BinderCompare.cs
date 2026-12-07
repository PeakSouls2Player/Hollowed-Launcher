using SoulsFormats;

namespace BonfireCollection.Commands;

/// <summary>binder-compare FILE...: header fields, compression, file count, first names/IDs/flags of each BND4/BXF4
/// (bhd+bdt) or DCX file, to diff a built container against its vanilla counterpart.</summary>
public static class BinderCompare
{
    public static int Run(string[] args)
    {
        foreach (string path in args.Skip(1))
        {
            Console.WriteLine($"== {path}");
            if (path.EndsWith("bhd"))
            {
                var b = BXF4.Read(path, Path.ChangeExtension(path, path.EndsWith("hkxbhd") ? ".hkxbdt" : ".tpfbdt"));
                Console.WriteLine($"BXF4 format {b.Format} unicode {b.Unicode} ext {b.Extended} unk04 {b.Unk04} unk05 {b.Unk05} ver '{b.Version}' bitBE {b.BitBigEndian} files {b.Files.Count}");
                Files(b.Files);
            }
            else
            {
                byte[] raw = File.ReadAllBytes(path);
                byte[] data = DCX.Is(raw) ? DCX.Decompress(raw, out var type) : raw;
                Console.WriteLine($"dcx {(DCX.Is(raw) ? DCX.Decompress(raw, out var t2).Length + " " + t2 : "none")} magic {System.Text.Encoding.ASCII.GetString(data, 0, 4)}");
                if (BND4.Is(data))
                {
                    var b = BND4.Read(data);
                    Console.WriteLine($"BND4 format {b.Format} unicode {b.Unicode} ext {b.Extended} unk04 {b.Unk04} unk05 {b.Unk05} ver '{b.Version}' bitBE {b.BitBigEndian} files {b.Files.Count}");
                    Files(b.Files);
                }
            }
        }
        return 0;
    }

    static void Files(List<BinderFile> files)
    {
        foreach (var f in files.Take(3))
        {
            string inner = DCX.Is(f.Bytes) ? $"dcx({DCX.Decompress(f.Bytes, out var t).Length} {t})" : System.Text.Encoding.ASCII.GetString(f.Bytes, 0, Math.Min(8, f.Bytes.Length)).Replace('\0', '.');
            Console.WriteLine($"  {f.ID} {f.Flags} {f.Name} {f.Bytes.Length} {inner}");
        }
    }
}
