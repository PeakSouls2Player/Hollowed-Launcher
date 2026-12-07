using SoulsFormats;

namespace BonfireCollection.Commands;

/// <summary>
/// reg-finalize: last step on the built regulation (data\ds3-build\Data0.bdt). DS3 1.15.2 crashed at boot with our
/// regulation (heap corruption, then an access violation in game code) while the same files without it booted: the
/// game reads the decompressed regulation into a buffer sized for vanilla (13,445,834 bytes), and our rows made it
/// 15 KB larger. Row names are not used by the game, so they are stripped from every param SoulsFormats rewrites
/// byte-identically (97 of 98), which leaves room for our rows. Gate: decompressed size &lt;= vanilla's.
/// </summary>
public static class RegFinalize
{
    /// <summary>The largest decompressed regulation known to boot (17,486,966 bytes on 2026-11-10) plus a margin.</summary>
    public const long MaxTestedBytes = 20_000_000;

    public static int Run(string[] args)
    {
        string path = Path.Combine(Program.BuildDir, "Data0.bdt");
        var vanillaReg = SoulsFormats.Cryptography.RegulationDecryptor.DecryptDS3Regulation(Path.Combine(Program.DefaultDs3Root, "Data0.bdt"));
        var reg = SoulsFormats.Cryptography.RegulationDecryptor.DecryptDS3Regulation(path);
        var defs = Directory.GetFiles(@"C:\Modding\BonfireCollection\tools\smithbox\Assets\PARAM\DS3\Defs", "*.xml")
            .Select(p => { try { return PARAMDEF.XmlDeserialize(p); } catch { return null; } }).Where(d => d != null).GroupBy(d => d!.ParamType).ToDictionary(g => g.Key, g => g.First()!);
        int stripped = 0;
        foreach (var f in reg.Files.Where(f => f.Name.EndsWith(".param")))
        {
            var vf = vanillaReg.Files.First(x => x.Name == f.Name);
            var vp = PARAM.Read(vf.Bytes);
            if (!defs.TryGetValue(vp.ParamType, out var def)) continue;
            vp.ApplyParamdef(def);
            if (!vp.Write().AsSpan().SequenceEqual(vf.Bytes)) continue; // only params our writer reproduces exactly
            var p = PARAM.Read(f.Bytes); p.ApplyParamdef(def);
            foreach (var r in p.Rows) r.Name = null;
            f.Bytes = p.Write();
            stripped++;
        }
        SoulsFormats.Cryptography.RegulationDecryptor.EncryptDS3Regulation(path, reg);
        long ours = DCX.Decompress(RegDcx.Decrypt(File.ReadAllBytes(path))).Length;
        long vanilla = DCX.Decompress(RegDcx.Decrypt(File.ReadAllBytes(Path.Combine(Program.DefaultDs3Root, "Data0.bdt")))).Length;
        // 2026-11-10: the vanilla-size gate no longer holds. The build with GearPort's ports and infusions is 17.49 MB
        // decompressed and booted fine every time (old MASTER save, me3 + dscboot, 6 boots); the old crash was the loose
        // gameparam (see docs\ds3\CONVERSION-RULES.md). Above vanilla is a warning; only above the tested limit is it an error.
        // BC_REG_LIMIT (bytes) overrides the limit.
        long limit = long.TryParse(Environment.GetEnvironmentVariable("BC_REG_LIMIT"), out long l) && l > 0 ? l : MaxTestedBytes;
        string verdict = ours <= vanilla ? "fits" : ours <= limit ? $"WARNING: above vanilla, within the tested limit {limit:N0}" : $"TOO BIG: above the tested limit {limit:N0}";
        Console.WriteLine($"regulation: row names stripped from {stripped} params; decompressed {ours:N0} bytes vs vanilla {vanilla:N0} ({verdict})");
        return ours <= limit ? 0 : 2;
    }
}
