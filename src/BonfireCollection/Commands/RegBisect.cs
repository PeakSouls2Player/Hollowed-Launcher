using SoulsFormats;

namespace BonfireCollection.Commands;

/// <summary>
/// reg-bisect: regulation variants for one boot test each (data\ds3-build\bisect\X\Data0.bdt), to find which change
/// makes DS3 crash at boot: A = vanilla content through our writer and encryption (packaging only); B = vanilla +
/// only BonfireWarpParam (travel rows); C = vanilla + only the enemy/object rows (NpcParam, NpcThinkParam,
/// BehaviorParam, AtkParam_Npc, ObjActParam). Our built regulation is the union of B and C.
/// </summary>
public static class RegBisect
{
    public static int Run(string[] args)
    {
        var ours = SoulsFormats.Cryptography.RegulationDecryptor.DecryptDS3Regulation(Path.Combine(Program.BuildDir, "Data0.bdt"));
        var variants = new Dictionary<string, string[]>
        {
            ["A"] = Array.Empty<string>(),
            ["B"] = new[] { "BonfireWarpParam" },
            ["C"] = new[] { "NpcParam", "NpcThinkParam", "BehaviorParam", "AtkParam_Npc", "ObjActParam" },
        };
        foreach (var (name, take) in variants)
        {
            var reg = SoulsFormats.Cryptography.RegulationDecryptor.DecryptDS3Regulation(Path.Combine(Program.DefaultDs3Root, "Data0.bdt"));
            foreach (var f in reg.Files.Where(f => take.Contains(Path.GetFileNameWithoutExtension(f.Name))))
                f.Bytes = ours.Files.First(o => o.Name == f.Name).Bytes;
            string dir = Path.Combine(Program.BuildDir, "bisect", name); Directory.CreateDirectory(dir);
            SoulsFormats.Cryptography.RegulationDecryptor.EncryptDS3Regulation(Path.Combine(dir, "Data0.bdt"), reg);
            long size = DCX.Decompress(RegDcx.Decrypt(File.ReadAllBytes(Path.Combine(dir, "Data0.bdt")))).Length;
            Console.WriteLine($"{name}: {(take.Length == 0 ? "vanilla content" : string.Join(",", take))}, decompressed {size:N0}");
        }
        return 0;
    }
}
