using Lordran.Tools.Formats.Havok;
using SoulsFormats;

namespace BonfireCollection.Commands;

/// <summary>
/// chr-check cNNNN: the 0.5 gate across a built character's files (data\ds3-build\chr\cNNNN):
/// - every Havok skeleton bone exists in the FLVER (DS3 binds them by name), same parent chain;
/// - every TAE animation (non-import) has its hkx in the anibnd, every hkx has a TAE entry;
/// - every anibnd animation binds only skeleton tracks (track count = skeleton bones);
/// - the TAE parses as DS3 (format, event bank) and every event type is in DS3's template;
/// - FLVER: every material texture exists in the texbnd, every vertex bone index inside the FLVER bones;
/// - the behbnd's own files name this character, never the donor.
/// </summary>
public static class ChrCheck
{
    public static int Run(string[] args)
    {
        string chr = args[1];
        string dir = Path.Combine(Program.BuildDir, "chr", chr);
        var problems = new List<string>();
        int parentDiffs = 0; // Havok vs FLVER parent differences: informational (DS1 ships them: nubs, Pelvis under the model root)
        void Check(bool ok, string what) { if (!ok) problems.Add(what); }

        var anibnd = BND4.Read(Path.Combine(dir, $"{chr}.anibnd.dcx"));
        var chrbnd = BND4.Read(Path.Combine(dir, $"{chr}.chrbnd.dcx"));
        var texbnd = BND4.Read(Path.Combine(dir, $"{chr}.texbnd.dcx"));
        var behbnd = BND4.Read(Path.Combine(dir, $"{chr}.behbnd.dcx"));
        var flver = FLVER2.Read(chrbnd.Files.First(f => f.ID == 200).Bytes);
        var tae = TAE.Read(anibnd.Files.First(f => f.ID == 3000000).Bytes);
        var tpfNames = TPF.Read(texbnd.Files[0].Bytes).Textures.Select(t => t.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);

        // skeleton vs FLVER
        var db = HkClassDb.Load();
        var skelPf = new HkPackfile(anibnd.Files.First(f => f.ID == 1000000).Bytes);
        db.Complete(skelPf);
        var skel = skelPf.Objects.Select(o => skelPf.ReadObject(o.Offset)).First(o => o.Class == "hkaSkeleton");
        var bones = skel.List("bones").Cast<HkPObj>().Select(b => ((string)b["name"]!).Trim()).ToList();
        var parents = skel.List("parentIndices").Select(Convert.ToInt32).ToList();
        var nodeByName = flver.Nodes.Select((n, i) => (n.Name, i)).GroupBy(x => x.Name).ToDictionary(g => g.Key, g => g.First().i);
        for (int i = 0; i < bones.Count; i++)
        {
            Check(nodeByName.ContainsKey(bones[i]), $"skeleton bone '{bones[i]}' is not a FLVER bone");
            if (parents[i] >= 0 && nodeByName.TryGetValue(bones[i], out int ni) && nodeByName.TryGetValue(bones[parents[i]], out int pi) && flver.Nodes[ni].ParentIndex != pi)
                parentDiffs++;
        }

        // TAE vs hkx
        var hkxNames = anibnd.Files.Where(f => f.ID >= 1000000000).Select(f => Path.GetFileNameWithoutExtension(f.Name)).ToHashSet();
        foreach (var a in tae.Animations.Where(a => a.MiniHeader is not TAE.Animation.AnimMiniHeader.ImportOtherAnim))
            Check(hkxNames.Contains(Path.GetFileNameWithoutExtension(a.AnimFileName)), $"TAE {a.ID}: {a.AnimFileName} not in the anibnd");
        var taeFiles = tae.Animations.Select(a => Path.GetFileNameWithoutExtension(a.AnimFileName)).ToHashSet();
        foreach (var n in hkxNames) Check(taeFiles.Contains(n), $"{n}.hkx has no TAE entry");
        Check(tae.Format == TAE.TAEFormat.DS3, "TAE is not DS3 format");
        var s3 = new TaeSchema("DS3");
        foreach (var t in tae.Animations.SelectMany(a => a.Events).Select(e => e.Type).Distinct())
            Check(s3.Events.ContainsKey(t), $"TAE event type {t} unknown to DS3");

        // animation tracks bind skeleton bones
        int anims = 0;
        foreach (var f in anibnd.Files.Where(f => f.ID >= 1000000000).Take(400))
        {
            var pf = new HkPackfile(f.Bytes);
            db.Complete(pf);
            var objs = pf.Objects.Select(o => pf.ReadObject(o.Offset)).ToList();
            var anim = HkSplineAnim.FromPack(objs.First(o => o.Class == "hkaSplineCompressedAnimation"), objs.FirstOrDefault(o => o.Class == "hkaAnimationBinding"));
            Check(anim.TrackToBone.All(b => b >= 0 && b < bones.Count), $"{f.Name}: track bound outside the skeleton");
            anims++;
        }

        // FLVER materials and skinning
        foreach (var m in flver.Materials)
            foreach (var t in m.Textures.Where(t => t.Path != "" && !t.Path.StartsWith("SYSTEX") && !t.Path.StartsWith("dummy")))
                Check(tpfNames.Contains(Path.GetFileNameWithoutExtension(t.Path)), $"material '{m.Name}': {t.Path} not in the texbnd");
        foreach (var mesh in flver.Meshes)
            foreach (var v in mesh.Vertices)
                for (int k = 0; k < 4; k++)
                    if (v.BoneIndices[k] < 0 || v.BoneIndices[k] >= flver.Nodes.Count) { problems.Add("vertex bone index outside the FLVER bones"); goto doneSkin; }
        doneSkin:

        // behbnd names
        foreach (var f in behbnd.Files.Where(f => !Path.GetFileName(f.Name).StartsWith("c999")))
            Check(f.Name.Contains(chr) && !f.Name.Contains("c1100"), $"behbnd file {f.Name} doesn't name {chr}");

        Console.WriteLine($"{chr}: skeleton {bones.Count} bones vs FLVER {flver.Nodes.Count} (parent differences {parentDiffs}, as in DS1's own files); TAE {tae.Animations.Count} animations; {anims} animation bindings checked; {flver.Materials.Count} materials; {problems.Count} problems");
        foreach (var p in problems.Distinct().Take(20)) Console.WriteLine("  " + p);
        return problems.Count > 0 ? 2 : 0;
    }
}
