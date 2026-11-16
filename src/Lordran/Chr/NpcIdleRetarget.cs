// Vendored EXCERPT from Echoes of Lordran: src/Lordran.Tools/Build/Chr/NpcIdle.cs, the "retarget (I4)" section (lines 175-401:
// Check, MapBones, Retarget, CompareFor/Compare), unchanged. The rest of NpcIdle (NPC idle pack integration) is not needed by GearPort.
using System.Buffers.Binary;
using System.Globalization;
using System.Runtime.CompilerServices;
using Lordran.Tools.Formats.Morpheme;
using SoulsFormats;
using static Lordran.Tools.Formats.Morpheme.MorphemeMath;

namespace Lordran.Tools.Build.Chr;

public static partial class NpcIdle
{
    // ------------------------------------------------------------------ retarget (I4)

    public sealed class Check
    {
        public double Scale, FaceYawDeg;
        public int Mapped, Ds2Bones;
        public List<string> Ds1Unmapped = [], Ds2Unmapped = [];
        /// <summary>Per checked joint: largest distance (cm) between DS1's world position × scale and ours (decoded NSA).</summary>
        public Dictionary<string, double> JointCm = [];
        /// <summary>Largest per-bone world rotation difference between DS1 and ours, after the bind swing (degrees).</summary>
        public Dictionary<string, double> RotDeg = [];
        public double SeamDs1Deg, SeamOursDeg, EncodeMaxDeg;
        public (V3 Pelvis, V3 Head, V3 LFoot, V3 RFoot, V3 LHand, V3 RHand) Frame0;
        public V3 Ds1PelvisFrame0;
    }

    /// <summary>DS1 bone name (DS2-style after Ds1RigAnims.Ds2BoneName) for a DS2 c0001 rig bone, null = DS1 has none.
    /// The DS2 Root carries the pelvis (Pelvis local translation 0): its DS1 counterpart is DS1 Pelvis's parent.</summary>
    static int[] MapBones(List<string> ds2Names, List<string> ds1Names, List<int> ds1Parents)
    {
        var map = new int[ds2Names.Count];
        int pelvis1 = ds1Names.IndexOf("Pelvis");
        for (int m = 0; m < ds2Names.Count; m++)
        {
            string n = ds2Names[m];
            map[m] = n switch
            {
                "CharacterWorldSpaceTM" or "Character" or "Master" => -1,
                "Root" => pelvis1 >= 0 ? ds1Parents[pelvis1] : -1,
                _ => ds1Names.IndexOf(n),
            };
            if (map[m] >= 0 && map[m] < 3) map[m] = -1; // DS1 bridge bones (CharacterWorldSpaceTM, Character, Trajectory)
        }
        return map;
    }

    static int ChildRank(string child) => child switch
    {
        "Spine1" or "Neck" or "Head" or "Pelvis" or "Spine" => 0,
        "L_Finger2" or "R_Finger2" => 0,
        _ when child.Contains("Twist") || child.Contains("Weapon") || child.Contains("Clavicle") || child.Contains("Thigh") => 2,
        _ => 1,
    };

    static Q4 Arc(V3 a, V3 b)
    {
        double d = a.X * b.X + a.Y * b.Y + a.Z * b.Z;
        if (d > 0.999999) return Q4.Identity;
        if (d < -0.999999)
        {
            var ax = Cross(new V3(1, 0, 0), a);
            if (Len(ax) < 1e-3) ax = Cross(new V3(0, 1, 0), a);
            ax = Unit(ax);
            return new Q4(0, ax.X, ax.Y, ax.Z);
        }
        var c = Cross(a, b);
        return Normalize(new Q4(1 + d, c.X, c.Y, c.Z));
    }

    static V3 Cross(V3 a, V3 b) => new(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);
    static double Len(V3 a) => Math.Sqrt(a.X * a.X + a.Y * a.Y + a.Z * a.Z);
    static V3 Unit(V3 a) { double l = Len(a); return new V3(a.X / l, a.Y / l, a.Z / l); }
    static V3 Sub(V3 a, V3 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    static V3 Add(V3 a, V3 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    static V3 Mul(V3 a, double s) => new(a.X * s, a.Y * s, a.Z * s);

    static (V3 T, Q4 R)[] BindWorld(IReadOnlyList<int> parents, IReadOnlyList<V3> t, IReadOnlyList<Q4> r)
    {
        var w = new (V3 T, Q4 R)[parents.Count];
        for (int i = 0; i < parents.Count; i++)
        {
            int p = parents[i];
            w[i] = p < 0 ? (t[i], r[i]) : (Add(w[p].T, Rotate(w[p].R, t[i])), MorphemeMath.Mul(w[p].R, r[i]));
        }
        return w;
    }

    /// <summary>
    /// I4: a DS1 c0000 clip (bridged into Morpheme space by Ds1AnimBridge: Z up, forward -Y) on DS2's c0001 network rig.
    /// The cutscene track's R3 rule, in Morpheme space: per DS2 bone with a DS1 namesake, world rotation = DS1's world
    /// rotation relative to its bind, applied to the DS2 bind after the swing that turns DS2's bind bone direction onto
    /// DS1's (DS1 binds in a T-pose, DS2 in an A-pose); the pelvis carrier (DS2 Root) takes DS1's pelvis position × the
    /// leg-length ratio; every other bone keeps DS2's bone lengths; bones DS1 lacks keep DS2's bind (local). Channels per
    /// the clip slot's channel map; trajectory = DS1's root motion.
    /// </summary>
    public static NsaAnim Retarget(Ds1AnimBridge.Result src, NmbRig rig2, NmbChannelMap map2, out Check check)
    {
        var s1 = Ds1RigAnims.WithDs2Names(src.Skeleton);
        var a1 = src.Anim;
        var pose1 = MorphemePose.From(s1);
        int n1 = s1.Names.Count, n2 = rig2.Names.Count, nf = a1.Frames;
        check = new Check { Ds2Bones = n2 };

        var t1 = s1.BindPos.Select(p => new V3(p[0], p[1], p[2])).ToList();
        var r1 = s1.BindRot.Select(q => new Q4(q[3], q[0], q[1], q[2])).ToList();
        var bind1 = BindWorld(s1.Parents, t1, r1);
        var t2 = rig2.BindPos.Take(n2).Select(p => new V3(p[0], p[1], p[2])).ToList();
        var q2 = rig2.BindRot.Take(n2).Select(q => Normalize(new Q4(q[3], q[0], q[1], q[2]))).ToList();
        var bind2 = BindWorld(rig2.Parents, t2, q2);
        var map = MapBones(rig2.Names, s1.Names, s1.Parents);
        int I1(string n) => s1.Names.IndexOf(n);
        int I2(string n) => rig2.Names.IndexOf(n);
        check.Mapped = map.Count(x => x >= 0);
        check.Ds2Unmapped = Enumerable.Range(3, n2 - 3).Where(m => map[m] < 0).Select(m => rig2.Names[m]).ToList();
        check.Ds1Unmapped = Enumerable.Range(3, n1 - 3).Where(b => !map.Contains(b)).Select(b => s1.Names[b]).ToList();

        // facing: yaw about Z turning DS1's left vector (L_Thigh - R_Thigh) onto DS2's
        var left1 = Sub(bind1[I1("L_Thigh")].T, bind1[I1("R_Thigh")].T);
        var left2 = Sub(bind2[I2("L_Thigh")].T, bind2[I2("R_Thigh")].T);
        double yaw = Math.Atan2(left2.Y, left2.X) - Math.Atan2(left1.Y, left1.X);
        if (Math.Abs(yaw) < 0.02) yaw = 0;
        check.FaceYawDeg = yaw * 180 / Math.PI;
        var face = new Q4(Math.Cos(yaw / 2), 0, 0, Math.Sin(yaw / 2));
        var faceI = Conj(face);
        V3 F(V3 v) => yaw == 0 ? v : Rotate(face, v);
        Q4 FQ(Q4 q) => yaw == 0 ? q : MorphemeMath.Mul(MorphemeMath.Mul(face, q), faceI);

        // leg-length ratio (hip to foot, bind poses)
        double h1 = Math.Abs(bind1[I1("Pelvis")].T.Z - bind1[I1("L_Foot")].T.Z), h2 = Math.Abs(bind2[I2("Pelvis")].T.Z - bind2[I2("L_Foot")].T.Z);
        double scale = h2 / Math.Max(0.01, h1);
        check.Scale = scale;

        // bind swings: DS1 bind direction (bone → main mapped child) onto DS2's
        var swing = new Q4[n2];
        for (int m = 0; m < n2; m++)
        {
            swing[m] = m >= 3 && rig2.Parents[m] >= 0 ? swing[rig2.Parents[m]] : Q4.Identity;
            if (map[m] < 0) continue;
            var kids = Enumerable.Range(0, n2).Where(c => rig2.Parents[c] == m && map[c] >= 0).OrderBy(c => ChildRank(rig2.Names[c])).ToList();
            foreach (int child in kids)
            {
                var d1 = F(Sub(bind1[map[child]].T, bind1[map[m]].T));
                var d2 = Sub(bind2[child].T, bind2[m].T);
                if (Len(d1) < 1e-4 || Len(d2) < 1e-4) continue;
                swing[m] = Arc(Unit(d1), Unit(d2));
                break;
            }
        }

        int nch = map2.AnimToRig.Count;
        var anim = new NsaAnim
        {
            Fps = a1.Fps, Duration = a1.Duration, ChannelCount = nch,
            Pos = new V3[nch][], Rot = new Q4[nch][], RootPos = new V3[nf], RootRot = new Q4[nf],
        };
        for (int c = 0; c < nch; c++) { anim.Pos[c] = new V3[nf]; anim.Rot[c] = new Q4[nf]; }
        var w2 = new (V3 T, Q4 R)[n2];
        var local = new (V3 T, Q4 R)[n2];
        var prev = new Q4[n2];
        for (int f = 0; f < nf; f++)
        {
            var (wp1, wq1) = pose1.World(a1, f, false);
            for (int m = 0; m < n2; m++)
            {
                int p = rig2.Parents[m];
                (V3 T, Q4 R) parent = p >= 0 ? w2[p] : (new V3(0, 0, 0), Q4.Identity);
                (V3 T, Q4 R) world;
                if (map[m] >= 0)
                {
                    int b = map[m];
                    var rot = Normalize(MorphemeMath.Mul(MorphemeMath.Mul(MorphemeMath.Mul(FQ(wq1[b]), Conj(FQ(bind1[b].R))), Conj(swing[m])), bind2[m].R));
                    var pos = rig2.Names[m] == "Root" ? Mul(F(wp1[I1("Pelvis")]), scale) : Add(parent.T, Rotate(parent.R, t2[m]));
                    world = (pos, rot);
                }
                else world = m < 3 ? (t2[m], q2[m]) : (Add(parent.T, Rotate(parent.R, t2[m])), MorphemeMath.Mul(parent.R, q2[m]));
                w2[m] = world;
                var inv = Conj(parent.R);
                var lq = Normalize(MorphemeMath.Mul(inv, world.R));
                if (f > 0 && Dot(lq, prev[m]) < 0) lq = lq.Neg();   // hemisphere continuity
                prev[m] = lq;
                local[m] = (Rotate(inv, Sub(world.T, parent.T)), lq);
            }
            for (int c = 0; c < nch; c++)
            {
                int bone = map2.AnimToRig[c];
                var (lt, lr) = bone < 3 ? (new V3(0, 0, 0), Q4.Identity) : local[bone];
                anim.Pos[c][f] = new V3(F32(lt.X), F32(lt.Y), F32(lt.Z));
                anim.Rot[c][f] = lr;
            }
            anim.RootPos[f] = F(a1.RootPos[f]);
            anim.RootRot[f] = FQ(a1.RootRot[f]);
        }
        return anim;
    }

    /// <summary>Compares the encoded clip (decoded back, FK on DS2's rig) with DS1's motion: joint positions (DS1 × scale)
    /// and world rotations relative to the binds; the loop seam (last frame vs first) of both.</summary>
    public static void CompareFor(Ds1AnimBridge.Result src, NsaAnim back, NmbRig rig2, NmbChannelMap map2, Check check) => Compare(src, back, rig2, map2, check);

    static void Compare(Ds1AnimBridge.Result src, NsaAnim back, NmbRig rig2, NmbChannelMap map2, Check check)
    {
        var s1 = Ds1RigAnims.WithDs2Names(src.Skeleton);
        var pose1 = MorphemePose.From(s1);
        var pose2 = MorphemePose.From(rig2, map2);
        int nf = Math.Min(src.Anim.Frames, back.Frames);
        string[] joints = ["Pelvis", "Spine1", "Head", "L_Hand", "R_Hand", "L_Foot", "R_Foot", "L_Calf", "R_Calf"];
        var yaw = check.FaceYawDeg * Math.PI / 180;
        var face = new Q4(Math.Cos(yaw / 2), 0, 0, Math.Sin(yaw / 2));
        foreach (var j in joints) { check.JointCm[j] = 0; check.RotDeg[j] = 0; }
        for (int f = 0; f < nf; f++)
        {
            var (p1, _) = pose1.World(src.Anim, f, false);
            var (p2, _) = pose2.World(back, f, false);
            foreach (var j in joints)
            {
                int a = pose1.Index(j), b = pose2.Index(j);
                if (a < 0 || b < 0) continue;
                var v1 = Mul(yaw == 0 ? p1[a] : Rotate(face, p1[a]), check.Scale);
                check.JointCm[j] = Math.Max(check.JointCm[j], 100 * MorphemePose.Dist(v1, p2[b]));
            }
            if (f == 0)
            {
                V3 P(string n) => p2[pose2.Index(n)];
                check.Frame0 = (P("Pelvis"), P("Head"), P("L_Foot"), P("R_Foot"), P("L_Hand"), P("R_Hand"));
                check.Ds1PelvisFrame0 = p1[pose1.Index("Pelvis")];
            }
        }
        double Seam(NsaAnim a)
        {
            double m = 0;
            for (int c = 0; c < a.ChannelCount; c++) m = Math.Max(m, AngleDeg(a.Rot[c][0], a.Rot[c][a.Frames - 1]));
            return m;
        }
        check.SeamDs1Deg = Seam(src.Anim);
        check.SeamOursDeg = Seam(back);
    }

}
