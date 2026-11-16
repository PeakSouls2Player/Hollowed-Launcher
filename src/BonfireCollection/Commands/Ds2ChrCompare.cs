using Lordran.Tools.Formats.Morpheme;
using SoulsFormats;

namespace BonfireCollection.Commands;

/// <summary>ds2-chr-compare cNNNN [--data DIR]: the DS2 character's FLVER bones vs its Morpheme rig (skeleton.json): for
/// the first bones present in both, the FLVER node's local translation/rotation (Euler) next to the rig's bind pose, to
/// see whether the rig and the model share one space or need an axis change.</summary>
public static class Ds2ChrCompare
{
    public static int Run(string[] args)
    {
        string chr = args[1], data = Ds2Collision.DefaultData;
        for (int i = 2; i < args.Length; i++) if (args[i] == "--data") data = args[++i];
        var skel = MorphemeSkeleton.Load(Path.Combine(Ds1Collision.ModelDir, "ds2-chr", chr, "skeleton.json"));
        var bnd = BND4.Read(File.ReadAllBytes(Path.Combine(data, "model", "chr", $"{chr}.bnd")));
        var fl = FLVER2.Read(bnd.Files.First(f => f.Name.EndsWith(".flv", StringComparison.OrdinalIgnoreCase) || f.Name.EndsWith(".flver", StringComparison.OrdinalIgnoreCase)).Bytes);
        Console.WriteLine($"{chr}: FLVER {fl.Nodes.Count} bones, {fl.Meshes.Count} meshes, header bbox {fl.Header.BoundingBoxMin}..{fl.Header.BoundingBoxMax}; files {string.Join(" ", bnd.Files.Select(f => Path.GetFileName(f.Name)))}");
        foreach (string name in new[] { "Master", "Root", "Pelvis", "Spine", "Spine1", "Neck", "Head", "L_UpperArm", "L_Thigh" })
        {
            var n = fl.Nodes.FirstOrDefault(x => x.Name == name);
            int r = skel.Names.IndexOf(name);
            string rig = r < 0 ? "-" : $"pos ({string.Join(",", skel.BindPos[r].Select(v => v.ToString("0.###")))}) rot ({string.Join(",", skel.BindRot[r].Select(v => v.ToString("0.###")))})";
            Console.WriteLine($"  {name}: flver {(n == null ? "-" : $"parent {(n.ParentIndex >= 0 ? fl.Nodes[n.ParentIndex].Name : "-")} T {n.Translation} R {n.Rotation}")}  |  rig {rig}");
        }
        return 0;
    }
}
