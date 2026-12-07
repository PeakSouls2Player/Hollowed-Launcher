using System.Numerics;
using System.Text.RegularExpressions;
using GearPort.Movesets;
using Lordran.Tools.Formats;
using Lordran.Tools.Formats.Morpheme;
using SoulsFormats;

namespace GearPort.MovesetsDs3;

/// <summary>
/// DS2 (SotFS v1.0.3.0) player attacks, read the way the game plays them (research ds3-target-movesets.md D1-D7):
/// WeaponParam.weaponActionCategoryId → WeaponActionCategoryParam slot (atkIdSingle1HandNormal1st, ...) →
/// WeaponAttackMotionParam.attackAnim = CC·10⁶ + HH·10⁴ + NNNN → c0001.anibnd NMB attack state machine 1610: the state
/// entered with AttackID_Number = attackAnim % 10⁶ → the leaf (node type 104) whose clip file name is the weapon class's
/// aCC_HH_NNNN_* (else the nearest class's) → its NSA clip (binder file id = clip index), channel map and event tracks
/// (TimeAct = the c000100_pl.tae animation with the 2200 hit events; CancelControl_*; AttackSpeedControl 150/151).
/// The clip is brought to Havok space by the reflection (x, y, z) → (x, z, y), q (w, x, y, z) → (w, -x, -z, -y)
/// (rule D3: the DS2 bind pose then matches DS3's c0000 bind bone for bone: world rotations within 2.3° for arms, legs,
/// spine, hands and weapon bones), and played through WeaponAttackMotionParam's startPlaySpeed / endPlaySpeed (D5).
/// </summary>
public sealed class Ds2MoveSource
{
    public const int AttackSm = Ds2MovesetPorter.AttackSm;
    public GameParams Params { get; }
    public Ds3Retarget.Skel Skel { get; }
    public string AnibndPath { get; }
    readonly BND4 bnd;
    readonly NmbFile nmb;
    readonly NmbNetwork net;
    readonly NmbFileNamesFull names;
    readonly SortedDictionary<int, List<(int State, int Transition, int Src)>> numbers;
    readonly Ds2TaeFile pl;
    readonly NmbRig rig;
    readonly Dictionary<uint, NmbChannelMap> maps;
    static readonly Regex LeafRe = new(@"^a(\d\d)_(\d\d)_(\d\d\d\d)_", RegexOptions.IgnoreCase);

    Ds2MoveSource(GameParams p, string anibnd, BND4 b, NmbFile n, Ds2TaeFile tae)
    {
        Params = p; AnibndPath = anibnd; bnd = b; nmb = n; pl = tae;
        var x = nmb.Bundles[nmb.IndexOf(10)].Data;
        net = new NmbNetwork(x);
        names = NmbFileNamesFull.Read(nmb.Bundles[nmb.IndexOf(13)].Data);
        numbers = Ds2MovesetPorter.Numbers(x);
        rig = NmbRig.Read(nmb.Bundles[nmb.IndexOf(1)].Data);
        maps = nmb.Bundles.Where(q => q.Type == 2).ToDictionary(q => q.AssetId, q => NmbChannelMap.Read(q.Data));
        var sk = new Ds3Retarget.Skel { Names = [.. rig.Names], Parents = [.. rig.Parents] };
        for (int i = 0; i < rig.Names.Count; i++)
        {
            var (t, r) = ToHavok(rig.BindPos[i][0], rig.BindPos[i][1], rig.BindPos[i][2], rig.BindRot[i][3], rig.BindRot[i][0], rig.BindRot[i][1], rig.BindRot[i][2]);
            sk.RefT.Add(t); sk.RefR.Add(r);
        }
        Skel = sk;
    }

    /// <summary>D3: Morpheme (Z up, forward -Y) → Havok (Y up, forward -Z), a reflection: t (x, y, z) → (x, z, y),
    /// q (w, x, y, z) → (w, -x, -z, -y).</summary>
    public static (Vector3 T, Quaternion R) ToHavok(double x, double y, double z, double qw, double qx, double qy, double qz) =>
        (new Vector3((float)x, (float)z, (float)y), Quaternion.Normalize(new Quaternion((float)-qx, (float)-qz, (float)-qy, (float)qw)));

    /// <summary>DS2 data folder (morpheme4\chr\c0001.anibnd.dcx, timeact\chr\c000100_pl.tae) and DS2 regulation.</summary>
    public static Ds2MoveSource Open(string ds2Data, string ds2Reg)
    {
        string ani = Path.Combine(ds2Data, "morpheme4", "chr", "c0001.anibnd.dcx"), tae = Path.Combine(ds2Data, "timeact", "chr", "c000100_pl.tae");
        foreach (var f in new[] { ani, tae, ds2Reg }) if (!File.Exists(f)) throw new FileNotFoundException($"DS2 input missing: {f}");
        var raw = File.ReadAllBytes(ani);
        if (DCX.Is(raw)) raw = DCX.Decompress(raw);
        var b = BND4.Read(raw);
        var n = NmbFile.Read(b.Files.First(f => f.Name.EndsWith(".nmb", StringComparison.OrdinalIgnoreCase)).Bytes);
        return new Ds2MoveSource(GameParams.LoadDs2(ds2Reg, Program.Paths["smithbox"]), ani, b, n, Ds2TaeFile.Read(File.ReadAllBytes(tae)));
    }

    /// <summary><paramref name="From"/>-<paramref name="To"/>: the played part of the clip (fractions; event tracks and the
    /// TAE count from its start, rule D6).</summary>
    public sealed record Leaf(int AttackAnim, int Node, int Clip, string ClipName, uint MapId, float NetDuration, long TimeAct, string How, float From = 0, float To = 1);

    /// <summary>The leaf the game plays for <paramref name="attackAnim"/> (null with the reason when the chain breaks).</summary>
    public Leaf? Resolve(int attackAnim, out string why)
    {
        why = "";
        int number = attackAnim % 1_000_000, cc = attackAnim / 1_000_000, hh = number / 10_000, nnnn = number % 10_000;
        if (!numbers.TryGetValue(number, out var routes)) { why = $"AttackID_Number {number} has no state in SM {AttackSm}"; return null; }
        var cands = new List<(int Leaf, int Cc, int Clip, int State)>();
        foreach (int st in routes.Select(r => r.State).Distinct())
            foreach (int n in Owned(st))
            {
                var node = net.GetNode(n);
                if (node.Type != 104 || NmbNetwork.Find(node, 21) is not { } sa) continue;
                int ci = net.ClipIndex(sa);
                var m = ci < names.Files.Count ? LeafRe.Match(names.Files[ci]) : Match.Empty;
                if (m.Success && int.Parse(m.Groups[2].Value) == hh && int.Parse(m.Groups[3].Value) == nnnn) cands.Add((n, int.Parse(m.Groups[1].Value), ci, st));
            }
        if (cands.Count == 0) { why = $"state(s) {string.Join(",", routes.Select(r => r.State).Distinct())} of number {number} have no aCC_{hh:D2}_{nnnn:D4} leaf"; return null; }
        var pick = cands.OrderBy(c => Math.Abs(c.Cc - cc)).ThenBy(c => c.Cc).ThenBy(c => c.State).ThenBy(c => c.Leaf).First();
        var psa = NmbNetwork.Find(net.GetNode(pick.Leaf), 21)!;
        var (fs, fe) = net.ClipFractions(psa);
        if (!(fe > fs)) { why = $"leaf {pick.Leaf} plays an empty clip range {fs:0.###}-{fe:0.###}"; return null; }
        long ta = TimeActOf(pick.Leaf);
        string how = $"state {pick.State} leaf {pick.Leaf} {names.Files[pick.Clip]}{(pick.Cc != cc ? $" (class a{pick.Cc:D2} for a{cc:D2})" : "")}";
        return new Leaf(attackAnim, pick.Leaf, pick.Clip, names.Files[pick.Clip], net.U32(psa.Offset + 0x78), net.ClipDuration(psa), ta, how + (fs != 0 || fe != 1 ? $" [clip {fs:0.###}-{fe:0.###}]" : ""), fs, fe);
    }

    /// <summary>2026-12-03 (--ds2-leaf ANIM=CLIP@NODE): the leaf <paramref name="node"/> that plays the clip whose file name
    /// starts with <paramref name="clipPrefix"/>, for an attack outside the attack state machine (DS2's bow shots live in the
    /// MoveAttack network: nmb-where shows e.g. AttackID_Number 230010 + AttackID_Category 41 → leaf 5162,
    /// a41_24_0010_LargeBowShoot2Han).</summary>
    public Leaf? ResolveLeaf(int attackAnim, string clipPrefix, int node, out string why)
    {
        why = "";
        var n = net.GetNode(node);
        if (n.Type != 104 || NmbNetwork.Find(n, 21) is not { } sa) { why = $"node {node} is not a clip leaf"; return null; }
        int ci = net.ClipIndex(sa);
        if (ci >= names.Files.Count || !names.Files[ci].StartsWith(clipPrefix, StringComparison.OrdinalIgnoreCase)) { why = $"leaf {node} plays {(ci < names.Files.Count ? names.Files[ci] : "?")}, not {clipPrefix}"; return null; }
        var (fs, fe) = net.ClipFractions(sa);
        if (!(fe > fs)) { why = $"leaf {node} plays an empty clip range"; return null; }
        return new Leaf(attackAnim, node, ci, names.Files[ci], net.U32(sa.Offset + 0x78), net.ClipDuration(sa), TimeActOf(node), $"leaf {node} {names.Files[ci]} (--ds2-leaf)" + (fs != 0 || fe != 1 ? $" [clip {fs:0.###}-{fe:0.###}]" : ""), fs, fe);
    }

    List<int> Owned(int root)
    {
        var o = new List<int>(); var st = new Stack<int>(); st.Push(root);
        while (st.Count > 0)
        {
            int i = st.Pop(); o.Add(i);
            foreach (int c in net.GetNode(i).Children) if (c != 0xFFFF && net.GetNode(c).Parent == i) st.Push(c);
        }
        return o;
    }

    /// <summary>The leaf's event tracks by (trimmed) name.</summary>
    public List<(string Name, List<(float Start, float Duration, int Value)> Events)> Tracks(int leaf)
    {
        var o = new List<(string, List<(float, float, int)>)>();
        var seen = new HashSet<uint>();
        foreach (var et in net.GetNode(leaf).Attribs.Where(a => a.Type == 23))
            foreach (var (_, tid, _) in net.Tracks(et))
            {
                if (!seen.Add(tid)) continue;
                var bb = nmb.Bundles.First(x => x.AssetId == tid && x.Type is 3 or 4 or 5);
                var tr = NmbEventTrack.Read(bb.Data, bb.Type);
                o.Add((tr.Name.Trim(), tr.Events));
            }
        return o;
    }

    long TimeActOf(int leaf) => Tracks(leaf).FirstOrDefault(t => t.Name == "TimeAct" && t.Events.Count > 0) is { Events: { } ev } ? ev[0].Value : -1;

    /// <summary>c000100_pl hit windows (event 2200, seconds of clip time) of a TAE animation.</summary>
    public List<(float Start, float End)> Hits(long taeId) =>
        pl.Find(taeId) is { } a ? Ds2TaeFile.Events(a).Where(e => e.Type == 2200).OrderBy(e => e.Start).Select(e => (e.Start, e.End)).ToList() : [];

    public bool HasTae(long taeId) => pl.Find(taeId) != null;

    public NsaAnim Decode(int clip) => NsaCodec.Decode(NsaFile.Parse(bnd.Files.First(f => f.ID == clip).Bytes));

    // ------------------------------------------------------------------ time (D5)

    /// <summary>Clip time → game time under WeaponAttackMotionParam's speeds: inside AttackSpeedControl value-150 windows the
    /// clip plays at startPlaySpeed, inside value-151 windows at endPlaySpeed, elsewhere at 1 (rule D5, inferred).</summary>
    public sealed class TimeMap
    {
        readonly List<(double T, double G)> pts = [(0, 0)];
        public double ClipDuration => pts[^1].T;
        public double GameDuration => pts[^1].G;
        public string Note = "";
        public TimeMap(double clipDur, IEnumerable<(double S, double E, double Speed)> windows)
        {
            var w = windows.Where(x => x.E > x.S && Math.Abs(x.Speed - 1) > 1e-6 && x.Speed > 0.05)
                .Select(x => (S: Math.Clamp(x.S, 0, clipDur), E: Math.Clamp(x.E, 0, clipDur), x.Speed)).OrderBy(x => x.S).ToList();
            double t = 0, g = 0;
            foreach (var (s, e, sp) in w)
            {
                if (s < t) continue;   // overlapping windows: the first wins
                g += s - t; pts.Add((s, g));
                g += (e - s) / sp; pts.Add((e, g));
                t = e;
            }
            g += clipDur - t; pts.Add((clipDur, g));
        }
        public double G(double t)
        {
            if (t <= 0) return t;
            for (int i = 1; i < pts.Count; i++)
                if (t <= pts[i].T)
                {
                    double d = pts[i].T - pts[i - 1].T;
                    return d <= 0 ? pts[i].G : pts[i - 1].G + (t - pts[i - 1].T) / d * (pts[i].G - pts[i - 1].G);
                }
            return pts[^1].G + (t - pts[^1].T);
        }
        public double T(double g)
        {
            if (g <= 0) return g;
            for (int i = 1; i < pts.Count; i++)
                if (g <= pts[i].G)
                {
                    double d = pts[i].G - pts[i - 1].G;
                    return d <= 0 ? pts[i].T : pts[i - 1].T + (g - pts[i - 1].G) / d * (pts[i].T - pts[i - 1].T);
                }
            return pts[^1].T + (g - pts[^1].G);
        }
    }

    public TimeMap Time(int leaf, double clipDur, float startSpeed, float endSpeed)
    {
        var w = new List<(double, double, double)>();
        foreach (var (name, evs) in Tracks(leaf).Where(t => t.Name == "AttackSpeedControl"))
            foreach (var (s, d, v) in evs)
                if (v is 150 or 151) w.Add((s * clipDur, (s + d) * clipDur, v == 150 ? startSpeed : endSpeed));
        var m = new TimeMap(clipDur, w);
        if (Math.Abs(m.GameDuration - clipDur) > 1e-4) m.Note = $"speed {startSpeed:0.##}/{endSpeed:0.##}: {clipDur:0.###} s → {m.GameDuration:0.###} s";
        return m;
    }

    // ------------------------------------------------------------------ clip (D3, D6)

    /// <summary>The leaf's clip on DS2's rig in Havok space, resampled at 30 fps of game time through <paramref name="tm"/>.
    /// Root motion: the NSA trajectory relative to its first frame, (x, y, z, yaw about +Y).</summary>
    public Ds3Retarget.Source Load(Leaf leaf, TimeMap tm, out NsaAnim anim)
    {
        anim = Decode(leaf.Clip);
        var a = anim;
        if (!maps.TryGetValue(leaf.MapId, out var map)) throw new InvalidDataException($"channel map {leaf.MapId:X8} missing");
        int n = rig.Names.Count, nf = a.Frames;
        if (nf < 2) throw new InvalidDataException($"clip {leaf.ClipName}: {nf} frame(s)");
        var chOf = Enumerable.Repeat(-1, n).ToArray();
        for (int c = 0; c < Math.Min(map.AnimToRig.Count, a.ChannelCount); c++) if (map.AnimToRig[c] is int b && b >= 3 && b < n) chOf[b] = c;
        // per source frame, Havok local poses
        var T = new Vector3[nf][]; var R = new Quaternion[nf][]; var root = new float[nf][];
        var (p0, q0) = ToHavok(a.RootPos[0].X, a.RootPos[0].Y, a.RootPos[0].Z, a.RootRot[0].W, a.RootRot[0].X, a.RootRot[0].Y, a.RootRot[0].Z);
        var inv0 = Quaternion.Inverse(q0);
        float yaw0 = Yaw(q0);
        for (int f = 0; f < nf; f++)
        {
            T[f] = new Vector3[n]; R[f] = new Quaternion[n];
            for (int b = 0; b < n; b++)
            {
                int c = chOf[b];
                if (c < 0) { T[f][b] = Skel.RefT[b]; R[f][b] = Skel.RefR[b]; continue; }
                var (t, r) = ToHavok(a.Pos[c][f].X, a.Pos[c][f].Y, a.Pos[c][f].Z, a.Rot[c][f].W, a.Rot[c][f].X, a.Rot[c][f].Y, a.Rot[c][f].Z);
                T[f][b] = t; R[f][b] = r;
            }
            var (pt, qt) = ToHavok(a.RootPos[f].X, a.RootPos[f].Y, a.RootPos[f].Z, a.RootRot[f].W, a.RootRot[f].X, a.RootRot[f].Y, a.RootRot[f].Z);
            var rel = Vector3.Transform(pt - p0, inv0);
            root[f] = [rel.X, rel.Y, rel.Z, Wrap(Yaw(qt) - yaw0)];
        }
        double clipDur = a.Duration ?? (nf - 1) / a.Fps;
        double gameDur = tm.GameDuration;   // of the played part (PlayedDuration)
        int outN = Math.Max(2, (int)Math.Round(gameDur * 30) + 1);
        var src = new Ds3Retarget.Source { Skeleton = Skel, Frames = outN, FrameDuration = (float)(gameDur / (outN - 1)) };
        for (int k = 0; k < outN; k++)
        {
            double g = gameDur * k / (outN - 1);
            double u = Math.Clamp((leaf.From * clipDur + tm.T(g)) / clipDur, 0, 1) * (nf - 1);
            int i = Math.Min((int)Math.Floor(u), nf - 2); float w = (float)(u - i);
            var t = new Vector3[n]; var r = new Quaternion[n];
            for (int b = 0; b < n; b++)
            {
                t[b] = Vector3.Lerp(T[i][b], T[i + 1][b], w);
                r[b] = Quaternion.Normalize(Quaternion.Slerp(R[i][b], R[i + 1][b], w));
            }
            src.T.Add(t); src.R.Add(r);
            src.Root.Add([.. Enumerable.Range(0, 4).Select(j => root[i][j] + (root[i + 1][j] - root[i][j]) * w)]);
        }
        return src;
    }

    /// <summary>Seconds of the leaf's played part.</summary>
    public static double PlayedDuration(Leaf l, NsaAnim a) => (l.To - l.From) * (a.Duration ?? (a.Frames - 1) / a.Fps);

    static float Yaw(Quaternion q) => 2 * MathF.Atan2(q.Y, q.W);
    static float Wrap(float a) { while (a > MathF.PI) a -= 2 * MathF.PI; while (a < -MathF.PI) a += 2 * MathF.PI; return a; }
}
