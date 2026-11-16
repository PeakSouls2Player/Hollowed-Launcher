using System.Numerics;
using Lordran.Tools.Formats.Havok;
using SoulsFormats;

namespace BonfireCollection.Commands;

/// <summary>
/// chr-havok cNNNN [--out DIR]
/// Phase 0.5: a DS1 character's Havok data (DSR 2015 tagfiles) as DS3 Havok 2014 packfiles: the animation skeleton and
/// every animation. Templates are DS3's own files: a vanilla DS3 animation for the __classnames__ section (so class
/// signatures are DS3's) completed with reflection from the class index (DS3 cutscene files carry it). Every converted
/// animation is checked by sampling DS1's and ours at every frame on every track (max translation and rotation error).
/// Output: data\ds3-build\chr\cNNNN\hkx\*.hkx (DS3 names: a000_003000.hkx, skeleton.hkx).
/// </summary>
public static class ChrHavok
{
    const string DsrChr = @"C:\Program Files (x86)\Steam\steamapps\common\DARK SOULS REMASTERED\chr";

    public static int Run(string[] args)
    {
        if (args.Length < 2) { Console.Error.WriteLine("usage: chr-havok cNNNN [--out DIR]"); return 1; }
        string chr = args[1];
        string outDir = Path.Combine(Program.BuildDir, "chr", chr, "hkx");
        for (int i = 2; i < args.Length; i++)
            if (args[i] == "--out") outDir = args[++i];
        Directory.CreateDirectory(outDir);

        var db = HkClassDb.Load();
        // template: a DS3 enemy animation with root motion (its __classnames__ list the 5 classes an animation uses)
        var ds3Anibnd = BND4.Read(Path.Combine(Program.DataDir, "chr", "c1100.anibnd.dcx"));
        byte[] Unwrap(byte[] b) => DCX.Is(b) ? DCX.Decompress(b) : b;
        HkPackfile Template(Func<BinderFile, bool> pick)
        {
            var pf = new HkPackfile(Unwrap(ds3Anibnd.Files.First(pick).Bytes));
            var missing = db.Complete(pf);
            if (missing.Count > 0) throw new InvalidDataException("template classes without reflection: " + string.Join(", ", missing));
            return pf;
        }
        var animTemplate = Template(f => Path.GetFileName(f.Name).StartsWith("a") &&
            new HkPackfile(Unwrap(f.Bytes)).ClassSignatures.ContainsKey("hkaDefaultAnimatedReferenceFrame"));
        var skelTemplate = Template(f => Path.GetFileName(f.Name).Equals("skeleton.hkx", StringComparison.OrdinalIgnoreCase));

        var ds1 = BND3.Read(Path.Combine(DsrChr, chr + ".anibnd.dcx"));
        int anims = 0, skeletons = 0, failed = 0;
        float worstPos = 0, worstRot = 0;
        string worstAnim = "";
        var problems = new List<string>();

        foreach (var f in ds1.Files.Where(f => f.Name.EndsWith(".hkx", StringComparison.OrdinalIgnoreCase)))
        {
            string name = Path.GetFileNameWithoutExtension(f.Name);
            try
            {
                if (name.Equals("skeleton", StringComparison.OrdinalIgnoreCase))
                {
                    byte[] skel = HkTagToPack.Convert(f.Bytes, skelTemplate);
                    File.WriteAllBytes(Path.Combine(outDir, "skeleton.hkx"), skel);
                    skeletons++;
                    continue;
                }
                byte[] pack = HkTagToPack.Convert(f.Bytes, animTemplate);
                string ds3Name = Ds3AnimName(name);
                File.WriteAllBytes(Path.Combine(outDir, ds3Name + ".hkx"), pack);
                anims++;

                // check: DS1 sampled vs ours sampled, every frame, every track
                var src = new HkSplineAnim(new HkTagfile(f.Bytes));
                var back = new HkPackfile(pack);
                db.Complete(back);
                var objs = back.Objects.Select(o => back.ReadObject(o.Offset)).ToList();
                var ours = HkSplineAnim.FromPack(objs.First(o => o.Class == "hkaSplineCompressedAnimation"), objs.FirstOrDefault(o => o.Class == "hkaAnimationBinding"));
                if (ours.TrackCount != src.TrackCount || ours.NumFrames != src.NumFrames)
                    throw new InvalidDataException($"tracks {ours.TrackCount}/{src.TrackCount}, frames {ours.NumFrames}/{src.NumFrames}");
                for (int fr = 0; fr < src.NumFrames; fr++)
                    for (int t = 0; t < src.TrackCount; t++)
                    {
                        var a = src.Sample(t, fr); var b = ours.Sample(t, fr);
                        float dp = Vector3.Distance(a.T, b.T);
                        // angle of the difference rotation from its vector part (acos near 1 is float noise)
                        var q = a.R * Quaternion.Conjugate(b.R);
                        float dr = 2 * MathF.Asin(Math.Min(1, new Vector3(q.X, q.Y, q.Z).Length())) * 180 / MathF.PI;
                        if (dp > worstPos || dr > worstRot) worstAnim = name;
                        worstPos = MathF.Max(worstPos, dp); worstRot = MathF.Max(worstRot, dr);
                    }
            }
            catch (Exception e)
            {
                failed++;
                if (problems.Count < 8) problems.Add($"{name}: {e.GetType().Name}: {e.Message}");
            }
        }
        Console.WriteLine($"{chr}: {anims} animations, {skeletons} skeleton, {failed} failed -> {outDir}");
        Console.WriteLine($"pose check, every frame and track: max translation error {worstPos * 1000:F3} mm, max rotation error {worstRot:F4} deg (worst {worstAnim})");
        foreach (var p in problems) Console.WriteLine("  " + p);
        return failed > 0 || worstPos > 1e-4f || worstRot > 0.01f ? 2 : 0;
    }

    /// <summary>DS1 aXX_YYYY (XX*10000+YYYY) to DS3 aXXX_YYYYYY (XXX*1000000+YYYYYY): category and number kept.</summary>
    public static string Ds3AnimName(string ds1) =>
        ds1.Length == 8 && ds1[0] == 'a' && ds1[3] == '_' ? $"a{int.Parse(ds1[1..3]):000}_{int.Parse(ds1[4..]):000000}" : ds1;
}
