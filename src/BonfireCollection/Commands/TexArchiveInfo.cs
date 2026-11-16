using SoulsFormats;
namespace BonfireCollection.Commands;
/// <summary>tex-archive-info BHD: a map texture archive (tpfbhd/bdt): binder type, entry names/ids, one TPF's header.</summary>
public static class TexArchiveInfo
{
    public static int Run(string[] args)
    {
        string bhd = args[1], bdt = Path.ChangeExtension(bhd, ".tpfbdt");
        IReadOnlyList<BinderFile> files;
        string kind;
        try { var b4 = BXF4.Read(bhd, bdt); files = b4.Files; kind = $"BXF4 version '{b4.Version}' unicode {b4.Unicode} format {b4.Format} extended {b4.Extended}"; }
        catch { var b3 = BXF3.Read(bhd, bdt); files = b3.Files; kind = $"BXF3 version '{b3.Version}' format {b3.Format}"; }
        Console.WriteLine($"{Path.GetFileName(bhd)}: {kind}, {files.Count} files");
        foreach (var f in files.Take(4))
        {
            var tpf = TPF.Read(f.Bytes);
            Console.WriteLine($"  {f.ID} {f.Name} flags {f.Flags}: tpf platform {tpf.Platform} enc {tpf.Encoding} flag2 {tpf.Flag2}, {tpf.Textures.Count} tex ({string.Join(",", tpf.Textures.Select(t => $"{t.Name} fmt {t.Format}"))})");
        }
        return 0;
    }
}
