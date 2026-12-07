using System.Numerics;
using Lordran.Tools.Build.Chr;
using Lordran.Tools.Formats.Morpheme;

namespace GearPort.MovesetsDsr;

/// <summary>A source skeleton in Havok space (Y up, bone-local bind transforms).</summary>
public sealed class SrcSkeleton
{
    public List<string> Names = [];
    public int[] Parents = [];
    public Vector3[] BindT = [];
    public Quaternion[] BindR = [];
    public int IndexOf(string n) => Names.IndexOf(n);

    public static SrcSkeleton FromDs1(Ds1AnimBridge.Ds1Skeleton s) => new()
    {
        Names = [.. s.Names], Parents = [.. s.Parents],
        BindT = s.RefPos.Select(p => new Vector3(p[0], p[1], p[2])).ToArray(),
        BindR = s.RefRot.Select(q => Quaternion.Normalize(new Quaternion(q[0], q[1], q[2], q[3]))).ToArray(),
    };

    /// <summary>A Morpheme rig (Z up) converted to Havok space: t (x, z, y), q (w, −x, −z, −y) — a reflection swapping Y and Z,
    /// applied to every transform, so composition is preserved (checked: DS2 L_Thigh lands at +X and the feet point +Z like
    /// DS3's and DSR's bind poses).</summary>
    public static SrcSkeleton FromMorpheme(NmbRig r) => new()
    {
        Names = [.. r.Names], Parents = [.. r.Parents],
        BindT = r.BindPos.Select(p => MT(p[0], p[1], p[2])).ToArray(),
        BindR = r.BindRot.Select(q => MQ(q[3], q[0], q[1], q[2])).ToArray(),
    };

    public static Vector3 MT(double x, double y, double z) => new((float)x, (float)z, (float)y);
    public static Quaternion MQ(double w, double x, double y, double z) => Quaternion.Normalize(new Quaternion((float)-x, (float)-z, (float)-y, (float)w));
}

/// <summary>A decoded source clip: bone-local transforms per frame (missing bones use the bind pose) and root motion
/// samples (x, y, z, yaw about +Y) spread evenly over <see cref="RootDuration"/>.</summary>
public sealed class SrcClip
{
    public SrcSkeleton Sk = null!;
    public int Frames;
    public float FrameDuration;
    public Vector3[][] T = [];      // [frame][bone]
    public Quaternion[][] R = [];
    public List<float[]> Root = [];
    public float RootDuration;
    public float Duration => (Frames - 1) * FrameDuration;

    public static SrcClip FromDs1(Ds1AnimBridge.Ds1Samples s, SrcSkeleton sk)
    {
        var c = new SrcClip { Sk = sk, Frames = s.Frames, FrameDuration = s.Frames > 1 ? s.Duration / (s.Frames - 1) : 1 / 30f };
        int n = sk.Names.Count;
        c.T = new Vector3[s.Frames][]; c.R = new Quaternion[s.Frames][];
        for (int f = 0; f < s.Frames; f++)
        {
            c.T[f] = (Vector3[])sk.BindT.Clone(); c.R[f] = (Quaternion[])sk.BindR.Clone();
            foreach (var (b, fr) in s.Tracks)
            {
                if (b < 0 || b >= n || f >= fr.Count) continue;
                var (t, r) = fr[f];
                c.T[f][b] = new Vector3(t[0], t[1], t[2]);
                c.R[f][b] = Quaternion.Normalize(new Quaternion(r[0], r[1], r[2], r[3]));
            }
        }
        if (s.RefFrame is { Count: > 0 } rf) { c.Root = rf.Select(x => new[] { x[0], x[1], x[2], x.Length > 3 ? x[3] : 0 }).ToList(); c.RootDuration = s.RefFrameDuration > 0 ? s.RefFrameDuration : s.Duration; }
        else { c.Root = [[0, 0, 0, 0]]; c.RootDuration = s.Duration; }
        return c;
    }

    /// <summary>A DS2 NSA clip on c0001's rig: channel c drives rig bone <paramref name="animToRig"/>[c]; the trajectory
    /// (absolute from the clip start, Morpheme space) becomes the root motion, yaw = −2·atan2(q.z, q.w).</summary>
    public static SrcClip FromNsa(NsaAnim a, SrcSkeleton sk, IReadOnlyList<int> animToRig)
    {
        int frames = a.Frames, n = sk.Names.Count;
        var c = new SrcClip { Sk = sk, Frames = frames, FrameDuration = (float)(1.0 / a.Fps) };
        c.T = new Vector3[frames][]; c.R = new Quaternion[frames][];
        for (int f = 0; f < frames; f++)
        {
            c.T[f] = (Vector3[])sk.BindT.Clone(); c.R[f] = (Quaternion[])sk.BindR.Clone();
            for (int ch = 0; ch < a.ChannelCount && ch < animToRig.Count; ch++)
            {
                int b = animToRig[ch];
                if (b < 0 || b >= n) continue;
                if (a.Pos.Length > ch && a.Pos[ch] is { Length: > 0 } P) { var p = P[Math.Min(f, P.Length - 1)]; c.T[f][b] = SrcSkeleton.MT(p.X, p.Y, p.Z); }
                if (a.Rot.Length > ch && a.Rot[ch] is { Length: > 0 } Q) { var q = Q[Math.Min(f, Q.Length - 1)]; c.R[f][b] = SrcSkeleton.MQ(q.W, q.X, q.Y, q.Z); }
            }
        }
        double prevYaw = 0;
        for (int f = 0; f < frames; f++)
        {
            var p = a.RootPos[f]; var q = a.RootRot[f];
            double yaw = -2 * Math.Atan2(q.Z, q.W);
            while (yaw - prevYaw > Math.PI) yaw -= 2 * Math.PI;
            while (yaw - prevYaw < -Math.PI) yaw += 2 * Math.PI;
            prevYaw = yaw;
            var t = SrcSkeleton.MT(p.X, p.Y, p.Z);
            c.Root.Add([t.X, t.Y, t.Z, (float)yaw]);
        }
        c.RootDuration = c.Duration;
        return c;
    }

    /// <summary>The bone-local pose at time <paramref name="t"/> (lerp / nlerp-slerp between frames).</summary>
    public (Vector3[] T, Quaternion[] R) PoseAt(double t)
    {
        double x = Math.Clamp(t / FrameDuration, 0, Frames - 1);
        int f0 = (int)Math.Floor(x), f1 = Math.Min(f0 + 1, Frames - 1);
        float u = (float)(x - f0);
        int n = Sk.Names.Count;
        var T = new Vector3[n]; var R = new Quaternion[n];
        for (int b = 0; b < n; b++)
        {
            T[b] = Vector3.Lerp(this.T[f0][b], this.T[f1][b], u);
            R[b] = Quaternion.Slerp(this.R[f0][b], this.R[f1][b], u);
        }
        return (T, R);
    }

    public float[] RootAt(double t)
    {
        if (Root.Count == 1 || RootDuration <= 0) return [.. Root[0]];
        double x = Math.Clamp(t / RootDuration * (Root.Count - 1), 0, Root.Count - 1);
        int i0 = (int)Math.Floor(x), i1 = Math.Min(i0 + 1, Root.Count - 1);
        float u = (float)(x - i0);
        var r = new float[4];
        for (int k = 0; k < 4; k++) r[k] = Root[i0][k] + (Root[i1][k] - Root[i0][k]) * u;
        return r;
    }
}

/// <summary>
/// Havok-space retarget of a source clip onto DSR's c0000 skeleton (61 bones), the NpcIdle R3 rule restated for Havok:
/// a mapped DSR bone d with source bone s gets the world rotation W_src(s) · conj(B_src(s)) · S(d) · B_dsr(d), where B are
/// bind world rotations and S(d) the shortest-arc swing that turns DSR's bind bone direction (d → its chain child) onto the
/// source's, so a pose difference of the bind poses (DS3's A-pose upper arm, −45°) does not leak into the animation; unmapped
/// bones keep their bind local rotation. Translations are DSR's bind translations except Master, which carries the pelvis in
/// DSR: Master = bind + (source pelvis − source pelvis bind) × leg scale. Root motion is copied unscaled.
/// </summary>
public sealed class DsrRetarget
{
    public readonly SrcSkeleton Dsr;
    readonly Vector3[] dsrWP; readonly Quaternion[] dsrWR;
    public const int Fps = 30;

    /// <summary>DSR bone → source candidates (first found wins); a bone not listed maps by its own name.</summary>
    public static readonly Dictionary<string, string[]> Alias = new()
    {
        ["Master"] = [],
        ["Lower_Root"] = ["RootPos", "Root"],
        ["Upper_Root"] = ["RootRotXZ", "RootRotY", "RootPos", "Root"],
        ["Spine1"] = ["@clavparent"],
        ["LCalfTwist"] = ["L_CalfTwist", "L_Calf"], ["RCalfTwist"] = ["R_CalfTwist", "R_Calf"],
        ["L_ForeTwist"] = ["L_ForeArmTwist", "L_Forearm"], ["R_ForeTwist"] = ["R_ForeArmTwist", "R_Forearm"],
        ["LUpArmTwist"] = ["L_UpArmTwist", "L_UpperArm"], ["RUpArmTwist"] = ["R_UpArmTwist", "R_UpperArm"],
        ["L_Shoulderpad"] = [], ["R_Shoulderpad"] = [],
    };

    /// <summary>Chain child used for the swing of a bone (DSR name → DSR child name; the source child is mapped the same way).</summary>
    public static readonly Dictionary<string, string> ChainChild = new()
    {
        ["L_Thigh"] = "L_Calf", ["L_Calf"] = "L_Foot", ["L_Foot"] = "L_Toe0", ["R_Thigh"] = "R_Calf", ["R_Calf"] = "R_Foot", ["R_Foot"] = "R_Toe0",
        ["L_Clavicle"] = "L_UpperArm", ["L_UpperArm"] = "L_Forearm", ["L_Forearm"] = "L_Hand",
        ["R_Clavicle"] = "R_UpperArm", ["R_UpperArm"] = "R_Forearm", ["R_Forearm"] = "R_Hand",
        ["Spine"] = "Spine1", ["Spine1"] = "Neck", ["Neck"] = "Head",
    };

    public DsrRetarget(SrcSkeleton dsr)
    {
        Dsr = dsr;
        (dsrWP, dsrWR) = World(dsr, dsr.BindT, dsr.BindR);
    }

    public static (Vector3[] P, Quaternion[] R) World(SrcSkeleton sk, Vector3[] T, Quaternion[] R)
    {
        int n = sk.Names.Count;
        var wp = new Vector3[n]; var wr = new Quaternion[n];
        for (int i = 0; i < n; i++)
        {
            int p = sk.Parents[i];
            if (p < 0) { wp[i] = T[i]; wr[i] = R[i]; }
            else { wr[i] = Quaternion.Normalize(wr[p] * R[i]); wp[i] = wp[p] + Vector3.Transform(T[i], wr[p]); }
        }
        return (wp, wr);
    }

    static Quaternion FromTo(Vector3 a, Vector3 b)
    {
        a = Vector3.Normalize(a); b = Vector3.Normalize(b);
        float d = Vector3.Dot(a, b);
        if (d > 0.999999f) return Quaternion.Identity;
        if (d < -0.999999f)
        {
            var ax = Vector3.Cross(a, Vector3.UnitX);
            if (ax.LengthSquared() < 1e-6f) ax = Vector3.Cross(a, Vector3.UnitY);
            return Quaternion.CreateFromAxisAngle(Vector3.Normalize(ax), MathF.PI);
        }
        var c = Vector3.Cross(a, b);
        return Quaternion.Normalize(new Quaternion(c, 1 + d));
    }

    /// <summary>The per-skeleton mapping (bone map, offsets) for a source skeleton.</summary>
    public sealed class Map
    {
        public int[] Src = [];               // DSR bone → source bone or −1
        public Quaternion[] Offset = [];     // conj(B_src) · S · B_dsr
        public int SrcPelvis;
        public Vector3 SrcPelvisBind;
        public float Scale;
        public List<string> Unmapped = [];
    }

    public Map MapFor(SrcSkeleton src)
    {
        var (sp, sr) = World(src, src.BindT, src.BindR);
        int n = Dsr.Names.Count;
        var m = new Map { Src = new int[n], Offset = new Quaternion[n] };
        int clav = src.IndexOf("L_Clavicle");
        int Resolve(string dsrName)
        {
            // the bone's own name first (DSR → DSR maps onto itself), except Spine1: DS3 has a mid-spine "Spine1" while DSR's
            // Spine1 holds the clavicles and neck (DS3 Spine2); Master is never mapped (DS2's Master is the trajectory bone)
            string[] cands = dsrName == "Master" ? [] : dsrName == "Spine1" ? ["@clavparent", "Spine1"]
                : Alias.TryGetValue(dsrName, out var a) ? [dsrName, .. a] : [dsrName];
            foreach (var c in cands)
            {
                if (c == "@clavparent") { if (clav >= 0 && src.Parents[clav] >= 0) return src.Parents[clav]; continue; }
                int i = src.IndexOf(c);
                if (i >= 0) return i;
            }
            return -1;
        }
        for (int d = 0; d < n; d++)
        {
            int s = Resolve(Dsr.Names[d]);
            m.Src[d] = s;
            if (s < 0) { m.Unmapped.Add(Dsr.Names[d]); m.Offset[d] = Quaternion.Identity; continue; }
            var swing = Quaternion.Identity;
            if (ChainChild.TryGetValue(Dsr.Names[d], out var ch) && Dsr.IndexOf(ch) is int dc and >= 0 && Resolve(ch) is int sc and >= 0)
            {
                var dd = dsrWP[dc] - dsrWP[d]; var ds = sp[sc] - sp[s];
                if (dd.LengthSquared() > 1e-8f && ds.LengthSquared() > 1e-8f) swing = FromTo(dd, ds);
            }
            m.Offset[d] = Quaternion.Normalize(Quaternion.Conjugate(sr[s]) * swing * dsrWR[d]);
        }
        m.SrcPelvis = src.IndexOf("Pelvis");
        m.SrcPelvisBind = m.SrcPelvis >= 0 ? sp[m.SrcPelvis] : Vector3.Zero;
        int dp = Dsr.IndexOf("Pelvis");
        m.Scale = m.SrcPelvis >= 0 && m.SrcPelvisBind.Y > 0.1f ? dsrWP[dp].Y / m.SrcPelvisBind.Y : 1;
        return m;
    }

    public sealed class Output
    {
        public int Frames;
        public float Duration;
        public List<(Vector3 T, Quaternion R, Vector3 S)[]> Tracks = [];   // [DSR bone][frame]
        public List<float[]> Root = [];
        public double JointCm, MaxStepDeg;
        public string MaxStepBone = "";
    }

    static readonly string[] Joints = ["L_Hand", "R_Hand", "L_Foot", "R_Foot", "Head"];

    /// <summary>Retargets <paramref name="c"/> onto DSR at 30 fps; <paramref name="srcTime"/> maps output seconds to source
    /// seconds (identity, or a baked play-speed curve) over <paramref name="outDuration"/>.</summary>
    public Output Run(SrcClip c, Map m, Func<double, double> srcTime, double outDuration)
    {
        int n = Dsr.Names.Count;
        int frames = Math.Max(2, (int)Math.Round(outDuration * Fps) + 1);
        var o = new Output { Frames = frames, Duration = (frames - 1) / (float)Fps };
        for (int d = 0; d < n; d++) o.Tracks.Add(new (Vector3, Quaternion, Vector3)[frames]);
        int master = Dsr.IndexOf("Master"), dsrPelvis = Dsr.IndexOf("Pelvis");
        var jd = Joints.Select(Dsr.IndexOf).ToArray();
        var js = Joints.Select(c.Sk.IndexOf).ToArray();
        int sPelvis = m.SrcPelvis;
        var prev = new Quaternion[n];
        for (int f = 0; f < frames; f++)
        {
            double ts = srcTime(Math.Min(f / (double)Fps, outDuration));
            var (lt, lr) = c.PoseAt(ts);
            var (wp, wr) = World(c.Sk, lt, lr);
            var W = new Quaternion[n]; var L = new Quaternion[n]; var T = new Vector3[n];
            for (int d = 0; d < n; d++)
            {
                int p = Dsr.Parents[d];
                var pw = p >= 0 ? W[p] : Quaternion.Identity;
                W[d] = m.Src[d] >= 0 ? Quaternion.Normalize(wr[m.Src[d]] * m.Offset[d]) : Quaternion.Normalize(pw * Dsr.BindR[d]);
                L[d] = m.Src[d] >= 0 ? Quaternion.Normalize(Quaternion.Conjugate(pw) * W[d]) : Dsr.BindR[d];
                if (f > 0 && Quaternion.Dot(L[d], prev[d]) < 0) L[d] = -L[d];
                if (f > 0)
                {
                    double step = 2 * Math.Acos(Math.Min(1, Math.Abs(Quaternion.Dot(L[d], prev[d])))) * 180 / Math.PI;
                    if (step > o.MaxStepDeg) { o.MaxStepDeg = step; o.MaxStepBone = Dsr.Names[d]; }
                }
                prev[d] = L[d];
                T[d] = Dsr.BindT[d];
            }
            if (sPelvis >= 0) T[master] = Dsr.BindT[master] + (wp[sPelvis] - m.SrcPelvisBind) * m.Scale;
            for (int d = 0; d < n; d++) o.Tracks[d][f] = (T[d], L[d], Vector3.One);
            var r = c.RootAt(ts);
            o.Root.Add([r[0], r[1], r[2], r[3]]);
            // check: joint positions relative to the pelvis, DSR vs source
            if (sPelvis >= 0)
            {
                var (dp, _) = World(Dsr, T, L);
                for (int j = 0; j < Joints.Length; j++)
                    if (jd[j] >= 0 && js[j] >= 0)
                        o.JointCm = Math.Max(o.JointCm, 100 * ((dp[jd[j]] - dp[dsrPelvis]) - (wp[js[j]] - wp[sPelvis])).Length());
            }
        }
        // root motion relative to the first sample (both games start their reference frames at the origin)
        var r0 = o.Root[0];
        if (r0.Any(v => Math.Abs(v) > 1e-6f)) foreach (var r in o.Root) for (int k = 0; k < 4; k++) r[k] -= r0[k];
        return o;
    }
}
