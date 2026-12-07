using SoulsFormats;
using Lordran.Tools.Textures;

namespace GearPort;

/// <summary>icon-png OUTDIR FILE.tpf[.dcx] [LABEL=FILE ...] (2026-11-15, spell-look audit): the first texture of each TPF
/// (menu icons: DS2 menu\tex\icon\ic_*.tpf, DS3 menu\knowledge\*.tpf.dcx) decoded to OUTDIR\LABEL.png (LABEL = the file name
/// without extensions when not given), for contact sheets. DSR / DS3 atlas icons (sub-rectangles) are not cut here.</summary>
public static class IconPng
{
    /// <summary>tpf-list FILE.tpf[.dcx] [REGEX] [OUTDIR]: the textures (name, DDS size, format) of a TPF; with OUTDIR the matching
    /// ones decoded to PNG there (2026-11-16, DS3 icon sheets).</summary>
    public static int List(string[] args)
    {
        var pos = Program.WithoutOptions(args);
        var tpf = TPF.Read(pos[1]);
        var re = pos.Length > 2 ? new System.Text.RegularExpressions.Regex(pos[2], System.Text.RegularExpressions.RegexOptions.IgnoreCase) : null;
        string? outDir = pos.Length > 3 ? pos[3] : null;
        if (outDir != null) Directory.CreateDirectory(outDir);
        foreach (var t in tpf.Textures.Where(t => re == null || re.IsMatch(t.Name)))
        {
            var dds = Dds.Read(t.Bytes);
            string dims = "";
            try { var img = dds.DecodeTop(); dims = $"{img.Width}x{img.Height}"; if (outDir != null) Png.Save(img, Path.Combine(outDir, t.Name + ".png")); }
            catch (Exception e) { dims = $"decode failed: {e.Message}"; }
            Console.WriteLine($"{t.Name}\t{dims}\tformat {t.Format}\t{t.Bytes.Length} bytes");
        }
        return 0;
    }

    public static int Run(string[] args)
    {
        var pos = Program.WithoutOptions(args);
        string outDir = pos[1]; Directory.CreateDirectory(outDir);
        int ok = 0, bad = 0;
        foreach (var a in pos.Skip(2))
        {
            int eq = a.IndexOf('=');
            string label = eq > 0 && !a.Contains(":\\", StringComparison.Ordinal) || (eq > 0 && eq < a.IndexOf(":\\", StringComparison.Ordinal)) ? a[..eq] : "";
            string file = label.Length > 0 ? a[(eq + 1)..] : a;
            if (label.Length == 0) label = Path.GetFileName(file).Split('.')[0];
            try
            {
                var tpf = TPF.Read(file);
                var img = Dds.Read(tpf.Textures[0].Bytes).DecodeTop();
                Png.Save(img, Path.Combine(outDir, label + ".png"));
                ok++;
            }
            catch (Exception e) { Console.WriteLine($"{label}: {e.Message}"); bad++; }
        }
        Console.WriteLine($"icon-png: {ok} written, {bad} failed -> {outDir}");
        return bad == 0 ? 0 : 1;
    }
}
