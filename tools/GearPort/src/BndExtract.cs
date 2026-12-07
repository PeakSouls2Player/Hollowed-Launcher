using SoulsFormats;

namespace GearPort;

/// <summary>bnd-extract FILE OUTDIR [SUBSTRING] (2026-11-16, spell-look): the files of a BND3 / BND4 (DCX or plain) whose
/// name contains SUBSTRING (all when omitted) written to OUTDIR by their leaf names. Read-only on FILE.</summary>
public static class BndExtract
{
    public static int Run(string[] args)
    {
        var pos = Program.WithoutOptions(args);
        var bytes = File.ReadAllBytes(pos[1]);
        if (DCX.Is(bytes)) bytes = DCX.Decompress(bytes).ToArray();
        IEnumerable<BinderFile> files = BND4.Is(bytes) ? BND4.Read(bytes).Files : BND3.Read(bytes).Files;
        Directory.CreateDirectory(pos[2]);
        int n = 0;
        foreach (var f in files.Where(f => pos.Length < 4 || f.Name.Contains(pos[3], StringComparison.OrdinalIgnoreCase)))
        { File.WriteAllBytes(Path.Combine(pos[2], Path.GetFileName(f.Name.Replace(Path.DirectorySeparatorChar == '/' ? '\\' : '\\', '/'))), f.Bytes); n++; }
        Console.WriteLine($"bnd-extract: {n} file(s) -> {pos[2]}");
        return 0;
    }
}
