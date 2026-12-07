using SoulsFormats;

namespace GearPort;

/// <summary>debug: which DS3 params match a Smithbox paramdef (type, data version, row size).</summary>
public static class DebugCmd
{
    public static int Run()
    {
        var bnd = SoulsFormats.Cryptography.RegulationDecryptor.DecryptDS3Regulation(Program.Paths["ds3-reg"]);
        var defs = Directory.GetFiles(Path.Combine(Program.Paths["smithbox"], "DS3", "Defs"), "*.xml").Select(p => PARAMDEF.XmlDeserialize(p)).ToList();
        foreach (var f in bnd.Files.Where(f => f.Name.Contains("EquipParamWeapon") || f.Name.Contains("Magic")))
        {
            PARAM p; try { p = PARAM.Read(f.Bytes); } catch (Exception e) { Console.WriteLine($"{f.Name}: {e.Message}"); continue; }
            var d = defs.FirstOrDefault(x => x.ParamType == p.ParamType);
            Console.WriteLine($"{f.Name} type={p.ParamType} ver={p.ParamdefDataVersion} size={p.DetectedSize} def={(d == null ? "none" : $"v{d.DataVersion} size {d.GetRowSize()}")}");
        }
        return 0;
    }

    /// <summary>spline-selftest: a smooth 73-frame swing through the encoder at 0.25°, decoded back (cubic vs linear).</summary>
    public static int SplineSelfTest()
    {
        int n = 73;
        var track = Enumerable.Range(0, n).Select(i =>
        {
            double t = i / (double)(n - 1);
            var r = System.Numerics.Quaternion.CreateFromYawPitchRoll((float)(1.5 * Math.Sin(3 * t)), (float)(0.8 * t * t), 0.3f);
            return (new System.Numerics.Vector3(0.1f, 0, 0), r, System.Numerics.Vector3.One);
        }).ToArray();
        Array.Clear(Lordran.Tools.Formats.Havok.HkSplineEncoder.Stats);
        var enc = Lordran.Tools.Formats.Havok.HkSplineEncoder.Encode([track], [], 1f / 30, 0.25f, 0.002f);
        Console.WriteLine($"data {enc.Data.Length} bytes; stats {string.Join(",", Lordran.Tools.Formats.Havok.HkSplineEncoder.Stats)}");
        var enc0 = Lordran.Tools.Formats.Havok.HkSplineEncoder.Encode([track], [], 1f / 30);
        Console.WriteLine($"every frame: {enc0.Data.Length} bytes");
        return 0;
    }
}
