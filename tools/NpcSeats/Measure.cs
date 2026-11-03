using System.Globalization;
using System.Numerics;
using SoulsFormats;

/// <summary>
/// How a sampled pose sits: the hips' height over the root and the thighs' slope. A seated body has its hips lowered
/// from standing and its thighs near level; standing keeps them vertical, kneeling drops the knees below the hips.
/// </summary>
static class Measure
{
    /// <param name="PelvisAt">The posed hips in the NPC's root space (FromSoftware axes).</param>
    /// <param name="FeetY">The lower posed foot's height in root space.</param>
    public sealed record Sitting(float BindHips, float Hips, float ThighLevel, float KneeOverFeet, Vector3 PelvisAt, float FeetY)
    {
        /// <summary>Not standing: the hips lowered by a tenth or more with the thighs off vertical, or the thighs near level.</summary>
        public bool Bent => (Hips < BindHips * 0.9f && ThighLevel > 0.4f) || ThighLevel > 0.7f;
        /// <summary>Sitting on the floor: the hips down near the feet, the thighs off vertical (not kneeling upright).</summary>
        public bool OnGround => Hips < BindHips * 0.35f && ThighLevel > 0.5f;
        public override string ToString() => FormattableString.Invariant($"hips {Hips:0.00}/{BindHips:0.00} thighs {ThighLevel:0.00} knees {KneeOverFeet:0.00}");
    }

    public static FLVER2 Flver(string chrbnd, string chr)
    {
        IBinder bnd = BND4.Is(chrbnd) ? BND4.Read(chrbnd) : BND3.Read(chrbnd);
        var f = bnd.Files.FirstOrDefault(x => Path.GetFileName(x.Name.Replace('\\', '/')).Equals(chr + ".flver", StringComparison.OrdinalIgnoreCase))
                ?? bnd.Files.First(x => x.Name.EndsWith(".flver", StringComparison.OrdinalIgnoreCase) || x.Name.EndsWith(".flv", StringComparison.OrdinalIgnoreCase));
        return FLVER2.Read(f.Bytes);
    }

    public static Dictionary<string, Matrix4x4> ReadPose(string tsv)
    {
        var d = new Dictionary<string, Matrix4x4>();
        foreach (var line in File.ReadLines(tsv))
        {
            if (line.Length == 0 || line.StartsWith('#')) continue;
            var c = line.Split('\t');
            var f = c[1].Split(' ').Select(x => float.Parse(x, CultureInfo.InvariantCulture)).ToArray();
            d[c[0]] = new Matrix4x4(f[0], f[1], f[2], 0, f[3], f[4], f[5], 0, f[6], f[7], f[8], 0, f[9], f[10], f[11], 1);
        }
        return d;
    }

    public static Sitting? Of(FLVER2 flver, Dictionary<string, Matrix4x4> pose)
    {
        var world = new Dictionary<string, Vector3>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < flver.Nodes.Count; i++)
        {
            var m = Matrix4x4.Identity;
            for (int j = i, d = 0; j >= 0 && d < 256; j = flver.Nodes[j].ParentIndex, d++) m *= flver.Nodes[j].ComputeLocalTransform();
            world.TryAdd(flver.Nodes[i].Name.Trim(), m.Translation);
        }
        Vector3? Bind(string b) => world.TryGetValue(b, out var v) ? v : null;
        Vector3? Posed(string b) => world.TryGetValue(b, out var v) ? Vector3.Transform(v, pose.TryGetValue(b, out var m) ? m : Matrix4x4.Identity) : null;
        if (Bind("Pelvis") is not { } pelvis || Posed("Pelvis") is not { } hips) return null;
        float level = 0, knees = 0; int n = 0;
        string sep = Bind("L_Thigh") != null ? "_" : " ";
        foreach (var s in new[] { "L" + sep, "R" + sep })
            if (Posed(s + "Thigh") is { } t && Posed(s + "Calf") is { } c && Posed(s + "Foot") is { } f)
            {
                var dir = Vector3.Normalize(c - t);
                level += 1 - MathF.Abs(dir.Y);
                knees += c.Y - f.Y;
                n++;
            }
        if (n == 0) return null;
        // Heights over the lowest point of the feet (the floor, or the dangling feet of a seated body).
        float floor = Math.Min(Posed($"L{sep}Foot")?.Y ?? 0, Posed($"R{sep}Foot")?.Y ?? 0);
        float bindFloor = Math.Min(Bind($"L{sep}Foot")?.Y ?? 0, Bind($"R{sep}Foot")?.Y ?? 0);
        return new Sitting(pelvis.Y - bindFloor, hips.Y - floor, level / n, knees / n, hips, floor);
    }
}
