using System.Numerics;
using SoulsFormats;

namespace GearPort.Ds1ToDs3;

/// <summary>
/// DS1's player rig (DSR chr\c0000.chrbnd FLVER) → DS3's (DS3 c0000.chrbnd FLVER): Echoes of Lordran's PlayerRig
/// (DS1 → DS2) and Bonfire's DS2 → DS3 rig, with DS1 as the source and DS3 as the target.
/// <para>Rule: a vertex skinned to DS1 bone b moves rigidly with b from DS1's bind pose into DS3's,
/// p' = Σ wᵢ · p · W1[bᵢ]⁻¹ · W3[m(bᵢ)] (W = bind-pose world matrices, row vectors; m = the name map), normals and
/// tangents by the same matrices' rotation. A DS1 bone DS3 lacks moves with its nearest DS1 ancestor DS3 has (its own
/// frame against an unrelated DS3 frame would turn it). Twist bones: DS1 names them like DS2 (L_ForeTwist,
/// LUpArmTwist, LCalfTwist); they carry with their limb bone and weight to DS3's L_ForeArmTwist / L_UpArmTwist /
/// L_CalfTwist (Bonfire's DS2 → DS3 aliases).</para>
/// <para>Checks (probe-ds3-from-ds1 rig): every DS1 bone's mapping, and the frame check (angle between DS1's
/// bone→child direction carried by W1⁻¹·W3 and DS3's own; large angles would mean a frame-convention difference, small
/// ones are pose differences).</para>
/// </summary>
public sealed class Rig
{
    readonly FLVER2 src, dst;
    readonly Matrix4x4[] w1, w3;
    readonly Dictionary<string, int> by1, by3;
    public FLVER2 Target => dst;
    public Matrix4x4[] TargetWorld => w3;

    public Rig(FLVER2 ds1Skeleton, FLVER2 ds3Skeleton)
    {
        src = ds1Skeleton; dst = ds3Skeleton;
        w1 = World(src); w3 = World(dst);
        by1 = src.Nodes.Select((n, i) => (N: Norm(n.Name), i)).GroupBy(x => x.N).ToDictionary(g => g.Key, g => g.First().i);
        by3 = dst.Nodes.Select((n, i) => (N: Norm(n.Name), i)).GroupBy(x => x.N).ToDictionary(g => g.Key, g => g.First().i);
    }

    public static Rig Load()
    {
        static FLVER2 Chr(IBinder b) => FLVER2.Read(b.Files.First(f => f.Name.EndsWith(".flver", StringComparison.OrdinalIgnoreCase)).Bytes);
        return new Rig(Chr(BND3.Read(Path.Combine(Ds3From1.Dsr, "chr", "c0000.chrbnd.dcx"))), Chr(BND4.Read(Program.Data("ds3", "c0000.chrbnd.dcx"))));
    }

    public static string Norm(string name) => name.Trim().Replace(' ', '_').ToLowerInvariant();

    /// <summary>Bind-pose world matrices (row vectors), local = S · Rx · Rz · Ry · T as in GearPort's other rigs.</summary>
    public static Matrix4x4[] World(FLVER2 f)
    {
        var w = new Matrix4x4[f.Nodes.Count]; var done = new bool[f.Nodes.Count];
        Matrix4x4 Get(int i)
        {
            if (done[i]) return w[i];
            var n = f.Nodes[i];
            var local = Matrix4x4.CreateScale(n.Scale) * Matrix4x4.CreateRotationX(n.Rotation.X) * Matrix4x4.CreateRotationZ(n.Rotation.Z)
                * Matrix4x4.CreateRotationY(n.Rotation.Y) * Matrix4x4.CreateTranslation(n.Translation);
            w[i] = n.ParentIndex >= 0 ? local * Get(n.ParentIndex) : local; done[i] = true;
            return w[i];
        }
        for (int i = 0; i < f.Nodes.Count; i++) Get(i);
        return w;
    }

    /// <summary>DS1 bone → (DS3 bone it is weighted to, DS1 bone whose frame carries it).</summary>
    static readonly Dictionary<string, (string Ds3, string Carry)> Alias = new()
    {
        ["l_foretwist"] = ("l_forearmtwist", "l_forearm"), ["r_foretwist"] = ("r_forearmtwist", "r_forearm"),
        ["luparmtwist"] = ("l_uparmtwist", "l_upperarm"), ["ruparmtwist"] = ("r_uparmtwist", "r_upperarm"),
        ["lcalftwist"] = ("l_calftwist", "l_calf"), ["rcalftwist"] = ("r_calftwist", "r_calf"),
        ["lthightwist"] = ("l_thightwist", "l_thigh"), ["rthightwist"] = ("r_thightwist", "r_thigh"),
        // DS1's two root helpers sit where DS3's Pelvis / Spine are (0.970 / 1.059 vs 1.063 m); by the name rule they would
        // fall back to Master, which DS1 binds at pelvis height and DS3 at the origin
        ["lower_root"] = ("pelvis", "pelvis"), ["upper_root"] = ("spine", "spine"),
    };

    (int Src, int Dst) Anchor(string bone)
    {
        string n = Norm(bone);
        bool has = by1.TryGetValue(n, out int b);
        // DS1 Spine1 (1.22 m, parent of Neck and the clavicles) is DS3 Spine2 (1.24 m); DS3 Spine1 is mid-back (1.15 m)
        if (has && n == "spine1" && by3.TryGetValue("spine2", out int s2)) return (b, s2);
        if (by3.TryGetValue(n, out int direct)) return (has ? b : -1, direct);
        if (has)
            for (int x = src.Nodes[b].ParentIndex; x >= 0; x = src.Nodes[x].ParentIndex)
                if (by3.TryGetValue(Norm(src.Nodes[x].Name), out int m)) return (x, m);
        return (by1.GetValueOrDefault("pelvis", -1), by3["pelvis"]);
    }

    /// <summary>The DS3 skeleton node a DS1 bone's weight goes to.</summary>
    public int Map(string bone) => Alias.TryGetValue(Norm(bone), out var a) && by3.TryGetValue(a.Ds3, out int t) ? t : Anchor(bone).Dst;

    /// <summary>W1[a]⁻¹ · W3[m(a)] of the bone's anchor (identity for a name the DS1 rig doesn't know: part model nodes).</summary>
    public Matrix4x4 Rebind(string bone)
    {
        if (Alias.TryGetValue(Norm(bone), out var al)) bone = al.Carry;
        var (a, m) = Anchor(bone);
        if (a < 0) return Matrix4x4.Identity;
        Matrix4x4.Invert(w1[a], out var inv);
        return inv * w3[m];
    }

    public bool Knows(string bone) => by1.ContainsKey(Norm(bone));

    public (int Bones, double MaxDeg, string Worst, List<string> Lines) FrameCheck()
    {
        var lines = new List<string>();
        double max = 0; string worst = ""; int n = 0;
        for (int b = 0; b < src.Nodes.Count; b++)
        {
            if (!by3.TryGetValue(Norm(src.Nodes[b].Name), out int m)) continue;
            int c = src.Nodes[b].FirstChildIndex;
            if (c < 0 || !by3.TryGetValue(Norm(src.Nodes[c].Name), out int mc)) continue;
            var d1 = w1[c].Translation - w1[b].Translation; var d3 = w3[mc].Translation - w3[m].Translation;
            if (d1.Length() < 1e-4f || d3.Length() < 1e-4f) continue;
            var carried = Vector3.TransformNormal(d1, Rebind(src.Nodes[b].Name));
            double deg = Math.Acos(Math.Clamp(Vector3.Dot(Vector3.Normalize(carried), Vector3.Normalize(d3)), -1, 1)) * 180 / Math.PI;
            n++; lines.Add($"{src.Nodes[b].Name}→{src.Nodes[c].Name}\t{deg:0.00}°");
            if (deg > max) { max = deg; worst = $"{src.Nodes[b].Name}→{src.Nodes[c].Name}"; }
        }
        return (n, max, worst, lines);
    }

    public List<string> Report()
    {
        var l = new List<string> { $"DS1 c0000 {src.Nodes.Count} nodes, DS3 c0000 {dst.Nodes.Count} nodes" };
        foreach (var n in src.Nodes)
        {
            int m = Map(n.Name); var (a, _) = Anchor(n.Name);
            string via = Alias.ContainsKey(Norm(n.Name)) ? " (twist alias)" : a >= 0 && Norm(src.Nodes[a].Name) != Norm(n.Name) ? $" (with {src.Nodes[a].Name})" : "";
            l.Add($"{n.Name}\t→ {dst.Nodes[m].Name}{via}\tDS1 {w1[by1[Norm(n.Name)]].Translation:0.000}\tDS3 {w3[m].Translation:0.000}");
        }
        var fc = FrameCheck();
        l.Add($"frame check: {fc.Bones} bones, worst {fc.Worst} {fc.MaxDeg:0.00}°");
        l.AddRange(fc.Lines);
        return l;
    }
}
