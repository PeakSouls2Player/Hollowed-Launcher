using System.Buffers.Binary;
using System.Globalization;
using Lordran.Tools.Build.Chr;
using Lordran.Tools.Formats;
using Lordran.Tools.Formats.Morpheme;
using SoulsFormats;
using static GearPort.Cells;
using static Lordran.Tools.Formats.Morpheme.MorphemeMath;


namespace GearPort.Movesets;

public static partial class Ds2MovesetPorter
{
    /// <summary>Largest frame-to-frame WORLD rotation change of a DS2 bone in the decoded clip, and the DS3 source's change of
    /// the same-named bone at that frame: equal values = DS3's own motion (a fast swing), not a retarget flip.</summary>
    static void WorldSteps(ClipResult p, Ds1AnimBridge.Result src, NmbRig rig, NmbChannelMap map2)
    {
        var pose2 = MorphemePose.From(rig, map2);
        var pose1 = MorphemePose.From(Ds1RigAnims.WithDs2Names(src.Skeleton));
        int nf = Math.Min(p.Back.Frames, src.Anim.Frames);
        Q4[]? prev2 = null, prev1 = null;
        for (int f = 0; f < nf; f++)
        {
            var (_, r2) = pose2.World(p.Back, f, false);
            var (_, r1) = pose1.World(src.Anim, f, false);
            if (prev2 != null)
                for (int m = 3; m < rig.Names.Count; m++)
                {
                    int a = pose2.Index(rig.Names[m]), b = pose1.Index(rig.Names[m]);
                    if (a < 0) continue;
                    double d2 = AngleDeg(prev2[a], r2[a]);
                    if (d2 <= p.MaxStepDeg) continue;
                    p.MaxStepDeg = d2; p.MaxStepBone = $"{rig.Names[m]} f{f}";
                    p.MaxStepSrcDeg = b >= 0 ? AngleDeg(prev1![b], r1[b]) : double.NaN;
                }
            prev2 = r2; prev1 = r1;
        }
    }

    /// <summary>Piecewise-linear monotone map of a clip fraction through the anchors (<paramref name="from"/> → <paramref name="to"/>).</summary>
    public static double Warp(double u, double[] from, double[] to)
    {
        if (u <= from[0]) return to[0] + (u - from[0]);
        for (int i = 1; i < from.Length; i++)
            if (u <= from[i]) return to[i - 1] + (u - from[i - 1]) * (to[i] - to[i - 1]) / (from[i] - from[i - 1]);
        return to[^1] + (u - from[^1]);
    }

    /// <summary>MV4: the new events of one template track (clip fractions).</summary>
    static (List<(float Start, float Duration, int Value)> Events, string Note) TrackEvents(NmbEventTrack tr, Port p)
    {
        float W(double u) => (float)Math.Clamp(Warp(u, p.From, p.To), 0, 1);
        var evs = tr.Events.Select(e => { float s = W(e.Start), en = W(e.Start + e.Duration); return (s, Math.Max(0f, en - s), e.Value); }).ToList();
        string Fmt(IEnumerable<(float S, float D, int V)> l) => string.Join(" ", l.Select(e => $"{F(e.S, "0.00")}+{F(e.D, "0.00")}={e.V}"));
        string name = tr.Name.Trim();   // vanilla c0001 names one track "CancelControl_Attack1L\n"
        if (name == "TimeAct")
        {
            evs = evs.Select(e => (e.s, e.Item2, p.NewAnim)).ToList();
            return (evs, $"value {string.Join(",", tr.Events.Select(e => e.Value))} → {p.NewAnim}");
        }
        string warped = $"{Fmt(tr.Events.Select(e => (e.Start, e.Duration, e.Value)))} → {Fmt(evs)}";
        if (CancelFromDs3.TryGetValue(name, out var rule))
        {
            if (evs.Count != 1) return (evs, $"warped {warped} ({evs.Count} events: DS3 rule not applied)");
            if (!p.Ds3Jt.TryGetValue(rule.Jt, out double jt)) return (evs, $"warped {warped} (DS3 has no JumpTable {rule.Jt})");
            float end = (float)(jt / p.Ds3Duration), s = evs[0].s;
            if (end <= s) return (evs, $"warped {warped} (DS3 JT {rule.Jt} at {F(end, "0.00")} precedes the start)");
            evs[0] = (s, end - s, evs[0].Value);
            return (evs, $"{Fmt(tr.Events.Select(e => (e.Start, e.Duration, e.Value)))} → {Fmt(evs)} (ends at DS3 JT {rule.Jt} {rule.Ds3})");
        }
        return (evs, $"warped {warped}");
    }

    /// <summary>The TimeAct value (TAE animation id) of a leaf's TimeAct track (Echoes Ds1Gestures.TimeActOf).</summary>
    static long TimeActOf(NmbNetClone ed, int leaf)
    {
        var v = ed.View();
        foreach (var et in v.GetNode(leaf).Attribs.Where(a => a.Type == 23))
            foreach (var (_, tid, _) in v.Tracks(et))
            {
                var tr = ed.Track(tid);
                if (tr.Name == "TimeAct" && tr.Events.Count > 0) return tr.Events[0].Value;
            }
        throw new InvalidDataException($"leaf {leaf} has no TimeAct track");
    }

    /// <summary>Echoes Ds1Gestures.PointLeaf: every anim set of the leaf plays the clip (index, trajectory, duration, whole
    /// clip) and its event-track lists are re-pointed through the map (with the new bundle sizes).</summary>
    static void PointLeaf(NmbNetClone ed, int leaf, int clip, NsaAnim back, IReadOnlyDictionary<uint, uint> trackMap)
    {
        var x = ed.X; var net = new NmbNetwork(x);
        var n = net.GetNode(leaf);
        double d = (back.Frames - 1) / back.Fps;
        foreach (var sa in n.Attribs.Where(a => a.Type == 21))
        {
            net.PutU32(sa.Offset + 0x74, (uint)clip);
            net.PatchSourceAnim(sa, back.RootPos[0], back.RootRot[0], back.RootPos[^1], back.RootRot[^1], d);
            net.PutF32(sa.Offset + 0x80, 0f); net.PutF32(sa.Offset + 0x84, 1f);
        }
        foreach (var et in n.Attribs.Where(a => a.Type == 23))
        {
            int e = et.Offset;
            for (int k = 0; k < 3; k++)
            {
                int cnt = (int)net.U32(e + 0x10 + 0x18 * k);
                long pid = (long)net.U64(e + 0x18 + 0x18 * k), psz = (long)net.U64(e + 0x20 + 0x18 * k);
                for (int j = 0; j < cnt; j++)
                {
                    uint old = net.U32(e + (int)pid + 8 * j);
                    if (!trackMap.TryGetValue(old, out uint nw)) continue;
                    net.PutU32(e + (int)pid + 8 * j, nw);
                    if (psz != 0) net.PutU32(e + (int)psz + 4 * j, (uint)ed.Nmb.Bundles.First(bb => bb.AssetId == nw).Data.Length);
                }
            }
        }
        ed.X = x;
    }

    /// <summary>SM 1610's routing: AttackID_Number value → (state node, transition node, source hub record) per transition
    /// whose CPFloatInRange condition on it is a single value.</summary>
    public static SortedDictionary<int, List<(int State, int Transition, int Src)>> Numbers(byte[] x)
    {
        var net = new NmbNetwork(x);
        var names = NmbNetEdit.NodeNames(x);
        int A = net.GetNode(AttackSm).Attribs.First(a => a.Type == 38).Offset;
        var sm = NmbNetEdit.ReadSmDef(x, A);
        long pC = (long)BinaryPrimitives.ReadUInt64LittleEndian(x.AsSpan(A + 0x30));
        var o = new SortedDictionary<int, List<(int, int, int)>>();
        foreach (var st in sm.States.Where(s => net.GetNode(s.Node).Type is 400 or 402 && s.Dst < sm.States.Count))
            foreach (int ci in st.Entry)
            {
                int c = A + (int)(long)BinaryPrimitives.ReadUInt64LittleEndian(x.AsSpan(A + (int)pC + 8 * ci));
                if (BinaryPrimitives.ReadUInt16LittleEndian(x.AsSpan(c)) != 627) continue;
                if (!names.TryGetValue(BinaryPrimitives.ReadUInt16LittleEndian(x.AsSpan(c + 0x48)), out var nm) || nm != "ControlParameters|" + NumberCp) continue;
                float lo = BinaryPrimitives.ReadSingleLittleEndian(x.AsSpan(c + 0x4C)), hi = BinaryPrimitives.ReadSingleLittleEndian(x.AsSpan(c + 0x50));
                if (lo != hi) continue;
                if (!o.TryGetValue((int)lo, out var l)) o[(int)lo] = l = [];
                l.Add((sm.States[st.Dst].Node, st.Node, st.Src));
            }
        return o;
    }

}
