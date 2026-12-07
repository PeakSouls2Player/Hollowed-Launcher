using SoulsFormats;
namespace BonfireCollection.Commands;
/// <summary>msg-check A B: compares two msgbnds (binder header, each FMG's version/flags/entry count).</summary>
public static class MsgCheck
{
    public static int Run(string[] args)
    {
        foreach (var p in args[1..])
        {
            var b = BND4.Read(p); DCX.Decompress(p, out var info);
            Console.WriteLine($"{p}: dcx {info.Type} fmt {b.Format} unicode {b.Unicode} ext {b.Extended} ver {b.Version} files {b.Files.Count}");
            int same = 0, diff = 0;
            foreach (var f in b.Files) { var fm = FMG.Read(f.Bytes); var rw = fm.Write(); if (rw.AsSpan().SequenceEqual(f.Bytes)) same++; else { diff++; Console.WriteLine($"  rewrite differs: {f.ID} {f.Bytes.Length} -> {rw.Length} (version {fm.Version})"); } }
            Console.WriteLine($"  FMG rewrite identical {same}, different {diff}");
            var orig = BND4.Read(p); var rwb = BND4.Read(orig.Write()); Console.WriteLine($"  bnd rewrite: files {rwb.Files.Count}, flags same {orig.Files.Zip(rwb.Files).All(z => z.First.Flags == z.Second.Flags && z.First.ID == z.Second.ID && z.First.Name == z.Second.Name)}");
            foreach (var f in b.Files.Where(f => f.ID == 200)) { var fmg = FMG.Read(f.Bytes); Console.WriteLine($"  200: version {fmg.Version} bigEndian {fmg.BigEndian} entries {fmg.Entries.Count} bytes {f.Bytes.Length}"); }
        }
        return 0;
    }
}
