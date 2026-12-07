using Lordran.Tools.Textures;
using SoulsFormats;

namespace GearPort.Ds1ToDs3;

/// <summary>
/// fix-ds3-gloss [--parts DIR]: the DS1 → DS3 parts (every name in out\ds3\parts: armour 16xx, weapons) re-get their
/// normal maps' B channel = <see cref="Ds3Tex.EquipGloss"/>. DS3's part shaders read shininess from the normal map's B
/// (P_WP[ARSN] binds g_ShininessTexture and g_BumpmapTexture to one slot; SAT_Equip armour has no shininess map at all;
/// no vanilla part ships an _s texture); vanilla equipment averages B ≈ 80 (shields 62-94, armour 81) where the port
/// wrote 128, so DS1 gear read glossier than DS3's. DSR's _s maps are packed (R ~140-190, G ~80-210, B ~0) on no
/// scale we could calibrate against DS3 (no DS1/DS3 model pairs), so B is DS3's average, not a per-pixel mapping.
/// Only the _n textures change (X/Y kept, re-encoded BC7 with mips); --parts defaults to out\ds3\parts. Rerunnable.
/// </summary>
public static class Gloss
{
    static readonly DCX.DcxDfltCompressionInfo Dcx = new(DCX.DfltCompressionPreset.DCX_DFLT_10000_44_9);

    public static int Run()
    {
        string dir = Program.Paths.GetValueOrDefault("parts", WeaponModels.PartsDir);
        var names = Directory.GetFiles(WeaponModels.PartsDir, "*.partsbnd.dcx").Select(Path.GetFileName).ToList();
        int ok = 0, failed = 0, normals = 0;
        var problems = new System.Collections.Concurrent.ConcurrentBag<string>();
        Parallel.ForEach(names, n =>
        {
            string p = Path.Combine(dir, n);
            if (!File.Exists(p)) return;
            try
            {
                var bnd = BND4.Read(p);
                var tf = bnd.Files.First(f => f.ID == 100);
                var tpf = TPF.Read(tf.Bytes);
                int k = 0;
                foreach (var t in tpf.Textures.Where(t => t.Name.EndsWith("_n", StringComparison.OrdinalIgnoreCase)))
                {
                    var img = Dds.Read(t.Bytes).DecodeTop();
                    for (int i = 0; i < img.Pixels.Length; i++) { img.Pixels[i].B = Ds3Tex.EquipGloss; img.Pixels[i].A = 255; }
                    var mips = img.MipChain().Select(Bc7.Encode).ToList();
                    t.Bytes = Ds3Tex.WriteDx10(img.Width, img.Height, mips, Ds3Tex.BC7_UNORM);
                    t.Format = Ds3Tex.TpfFormat(t.Bytes); t.Mipmaps = (byte)mips.Count;
                    k++;
                }
                if (k == 0) return;
                tf.Bytes = tpf.Write();
                bnd.Write(p, Dcx);
                Interlocked.Add(ref normals, k); Interlocked.Increment(ref ok);
            }
            catch (Exception e) { problems.Add($"{n}: {e.GetType().Name} {e.Message}"); Interlocked.Increment(ref failed); }
        });
        Console.WriteLine($"DS1 → DS3 gloss: {ok} parts, {normals} normal maps B = {Ds3Tex.EquipGloss}, {failed} failed -> {dir}");
        foreach (var x in problems.Take(20)) Console.WriteLine("  " + x);
        return failed > 0 ? 2 : 0;
    }
}
