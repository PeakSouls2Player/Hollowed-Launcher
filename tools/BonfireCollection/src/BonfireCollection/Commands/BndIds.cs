using SoulsFormats;
namespace BonfireCollection.Commands;
/// <summary>bnd-ids PATH: binder header fields and the ID/name scheme of its files (first/last few).</summary>
public static class BndIds
{
    public static int Run(string[] args)
    {
        var b = BND4.Read(args[1]);
        Console.WriteLine($"format {b.Format} bigEndian {b.BigEndian} unicode {b.Unicode} extended {b.Extended} unk04 {b.Unk04} unk05 {b.Unk05} version '{b.Version}' files {b.Files.Count}");
        foreach (var f in b.Files.Take(5).Concat(b.Files.Skip(Math.Max(5, b.Files.Count - 4)))) Console.WriteLine($"  {f.ID} flags {f.Flags} {f.Name} {(DCX.Is(f.Bytes) ? "dcx" : "")}");
        return 0;
    }
}
