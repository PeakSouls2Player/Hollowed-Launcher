using SoulsFormats;
namespace BonfireCollection.Commands;
/// <summary>reg-check OURS: compares our regulation with vanilla: file list, per param header fields, row counts,
/// and whether SoulsFormats re-writes each vanilla param byte-identically (is the writer safe?).</summary>
public static class RegCheck
{
    public static int Run(string[] args)
    {
        var v = SoulsFormats.Cryptography.RegulationDecryptor.DecryptDS3Regulation(Path.Combine(Program.DefaultDs3Root, "Data0.bdt"));
        var o = SoulsFormats.Cryptography.RegulationDecryptor.DecryptDS3Regulation(args[1]);
        Console.WriteLine($"vanilla bnd: files {v.Files.Count} fmt {v.Format} ver {v.Version} ext {v.Extended} unicode {v.Unicode}; ours: files {o.Files.Count} fmt {o.Format} ver {o.Version} ext {o.Extended} unicode {o.Unicode}");
        var defs = Directory.GetFiles(@"C:\Modding\BonfireCollection\tools\smithbox\Assets\PARAM\DS3\Defs", "*.xml")
            .Select(p => { try { return PARAMDEF.XmlDeserialize(p); } catch { return null; } }).Where(d => d != null).GroupBy(d => d!.ParamType).ToDictionary(g => g.Key, g => g.First()!);
        int sameRewrite = 0, diffRewrite = 0;
        foreach (var vf in v.Files)
        {
            var of = o.Files.FirstOrDefault(f => f.Name == vf.Name && f.ID == vf.ID);
            if (of == null) { Console.WriteLine($"MISSING {vf.Name}"); continue; }
            if (!vf.Name.EndsWith(".param")) { if (!of.Bytes.AsSpan().SequenceEqual(vf.Bytes)) Console.WriteLine($"changed non-param {vf.Name}"); continue; }
            var vp = PARAM.Read(vf.Bytes);
            if (!defs.TryGetValue(vp.ParamType, out var def)) { Console.WriteLine($"no def for {vp.ParamType}"); continue; }
            vp.ApplyParamdef(def);
            byte[] rw = vp.Write();
            if (rw.AsSpan().SequenceEqual(vf.Bytes)) sameRewrite++; else { diffRewrite++; if (diffRewrite <= 5) Console.WriteLine($"rewrite differs: {vf.Name} {vf.Bytes.Length} -> {rw.Length}"); }
            if (!of.Bytes.AsSpan().SequenceEqual(vf.Bytes))
            {
                var op = PARAM.Read(of.Bytes);
                Console.WriteLine($"changed {Path.GetFileName(vf.Name)}: rows {vp.Rows.Count}->{op.Rows.Count}, type {vp.ParamType}/{op.ParamType}, fmt2D {vp.Format2D}/{op.Format2D}, fmt2E {vp.Format2E}/{op.Format2E}, paramdefFmt {vp.ParamdefFormatVersion}/{op.ParamdefFormatVersion}, unk06 {vp.Unk06}/{op.Unk06}, dataVer {vp.ParamdefDataVersion}/{op.ParamdefDataVersion}, rowSize {(vp.Rows.Count > 1 ? (vf.Bytes.Length) : 0)}");
            }
        }
        Console.WriteLine($"vanilla params rewritten identically: {sameRewrite}, differently: {diffRewrite}");
        return 0;
    }
}
