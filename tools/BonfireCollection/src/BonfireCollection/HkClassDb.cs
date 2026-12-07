using Lordran.Tools.Formats.Havok;
using SoulsFormats;

namespace BonfireCollection;

/// <summary>
/// Havok 2014 class reflection gathered from every packfile that ships a non-empty __types__ section (DS3 first, then
/// DS2 SotFS, same SDK hk_2014.1.0-r1). Most DS3 files ship without reflection, so they borrow class layouts from
/// donors whose class signature (from __classnames__) matches exactly; a signature mismatch is never borrowed.
/// The index (data\ds3\survey\hk-classdb.tsv: class, signature, donor) is built once and reloaded.
/// </summary>
public sealed class HkClassDb
{
    public static readonly string IndexPath = Path.Combine(Program.DataDir, "survey", "hk-classdb.tsv");
    const string Ds2Data = @"C:\Modding\BonfireCollection\data\ds2";

    readonly Dictionary<(string Name, uint Sig), string> donorOf = new();
    readonly Dictionary<string, HkPackfile> donorCache = new();

    public int Count => donorOf.Count;

    public static HkClassDb Load(bool rebuild = false)
    {
        var db = new HkClassDb();
        if (!rebuild && File.Exists(IndexPath))
        {
            foreach (string line in File.ReadLines(IndexPath).Skip(1))
            {
                var c = line.Split('\t');
                db.donorOf[(c[0], Convert.ToUInt32(c[1], 16))] = c[2];
            }
            return db;
        }
        db.Build();
        return db;
    }

    /// <summary>Donor references are "file" or "bndfile|innerName".</summary>
    void Build()
    {
        Console.WriteLine("building Havok class index ...");
        foreach (var (reference, bytes) in Candidates())
        {
            HkPackfile pf;
            try { pf = new HkPackfile(Unwrap(bytes)); } catch { continue; }
            foreach (var (name, _) in pf.Classes)
                if (pf.ClassSignatures.TryGetValue(name, out uint sig))
                    donorOf.TryAdd((name, sig), reference);
        }
        Directory.CreateDirectory(Path.GetDirectoryName(IndexPath)!);
        using var w = new StreamWriter(IndexPath);
        w.WriteLine("class\tsignature\tdonor");
        foreach (var ((name, sig), reference) in donorOf.OrderBy(d => d.Key.Name))
            w.WriteLine($"{name}\t{sig:x8}\t{reference}");
        Console.WriteLine($"  {donorOf.Count} classes with reflection");
    }

    static IEnumerable<(string Reference, byte[] Bytes)> Candidates()
    {
        foreach (string root in new[] { Program.DataDir, Ds2Data })
        {
            if (!Directory.Exists(root)) continue;
            foreach (string path in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
            {
                if (path.Contains(@"\survey\") || path.Contains(@"\keys\")) continue;
                string lower = path.ToLowerInvariant();
                if (lower.EndsWith(".hkx") || lower.EndsWith(".hkx.dcx"))
                    yield return (path, File.ReadAllBytes(path));
                else if (lower.Contains("bnd") && !lower.EndsWith(".tsv"))
                {
                    List<BinderFile> files;
                    try
                    {
                        byte[] b = File.ReadAllBytes(path);
                        if (BND4.IsRead(b, out BND4 b4)) files = b4.Files;
                        else if (BND3.IsRead(b, out BND3 b3)) files = b3.Files;
                        else continue;
                    }
                    catch { continue; }
                    foreach (var f in files.Where(f => f.Name.Contains(".hkx", StringComparison.OrdinalIgnoreCase)))
                        yield return ($"{path}|{f.Name}", f.Bytes);
                }
            }
        }
    }

    static byte[] Unwrap(byte[] b) => DCX.Is(b) ? DCX.Decompress(b) : b;

    HkPackfile Donor(string reference)
    {
        if (donorCache.TryGetValue(reference, out var pf)) return pf;
        byte[] bytes;
        int bar = reference.IndexOf('|');
        if (bar < 0) bytes = File.ReadAllBytes(reference);
        else
        {
            string inner = reference[(bar + 1)..];
            byte[] outer = File.ReadAllBytes(reference[..bar]);
            var files = BND4.IsRead(outer, out BND4 b4) ? b4.Files : BND3.Read(outer).Files;
            bytes = files.First(f => f.Name == inner).Bytes;
        }
        return donorCache[reference] = new HkPackfile(Unwrap(bytes));
    }

    /// <summary>Gives <paramref name="pf"/> reflection for every class it names but lacks. Returns the classes still missing.</summary>
    public List<string> Complete(HkPackfile pf)
    {
        var missing = new List<string>();
        foreach (var (name, sig) in pf.ClassSignatures)
        {
            if (pf.Classes.ContainsKey(name) || name.StartsWith("hkClass")) continue; // hkClass* describe __types__ itself
            if (donorOf.TryGetValue((name, sig), out string? reference)) pf.AdoptTypes(Donor(reference));
            if (!pf.Classes.ContainsKey(name)) missing.Add($"{name}:{sig:x8}");
        }
        return missing;
    }
}
