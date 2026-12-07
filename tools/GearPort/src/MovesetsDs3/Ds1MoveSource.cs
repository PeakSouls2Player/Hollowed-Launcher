using System.Numerics;
using Lordran.Tools.Build.Chr;
using Lordran.Tools.Formats.Havok;
using SoulsFormats;

namespace GearPort.MovesetsDs3;

/// <summary>
/// DS1 Remastered player animations (DSR chr\c0000.anibnd.dcx: TAEs tae\aNN.tae with 4-digit local ids, Skeleton.hkx;
/// clips aNN_LLLL.hkx as hk2015 tagfiles in c0000_a0x..a9x, a00_*, dlc). Full ids are TAE·10⁴ + local (import
/// 233030 = a23 3030). Lookup like DS3 (ds3-target-movesets.md S2, INFERRED from the data: DS1 override TAEs such as a120
/// only hold the heavies): the weapon's spAtkCategory TAE, then its wepmotionCategory TAE.
/// </summary>
public sealed class Ds1MoveSource
{
    readonly Dictionary<int, TAE> taes = [];
    readonly Dictionary<string, byte[]> clips = new(StringComparer.OrdinalIgnoreCase);
    public Ds1AnimBridge.Ds1Skeleton Skeleton { get; }
    public Ds3Retarget.Skel Skel { get; }

    Ds1MoveSource(Ds1AnimBridge.Ds1Skeleton sk) { Skeleton = sk; Skel = Ds3Retarget.Skel.From(sk); }

    public static Ds1MoveSource Open(string chrDir)
    {
        static IBinder Bnd(string p) { var b = DCX.Decompress(File.ReadAllBytes(p)); return BND4.Is(b) ? BND4.Read(b) : BND3.Read(b); }
        var main = Bnd(Path.Combine(chrDir, "c0000.anibnd.dcx"));
        var sk = Ds1AnimBridge.ReadSkeleton(new HkTagfile(main.Files.First(f => f.Name.EndsWith("Skeleton.hkx", StringComparison.OrdinalIgnoreCase)).Bytes));
        var src = new Ds1MoveSource(sk);
        foreach (var f in main.Files)
        {
            string n = Path.GetFileName(f.Name.Replace('\\', '/'));
            if (n.EndsWith(".tae", StringComparison.OrdinalIgnoreCase) && f.Bytes.Length > 0 && int.TryParse(n[1..^4], out int k)) src.taes[k] = TAE.Read(f.Bytes);
        }
        foreach (var p in Directory.GetFiles(chrDir, "c0000_*.anibnd.dcx").Order())
            foreach (var f in Bnd(p).Files)
                if (f.Name.EndsWith(".hkx", StringComparison.OrdinalIgnoreCase)) src.clips.TryAdd(Path.GetFileName(f.Name.Replace('\\', '/')), f.Bytes);
        if (src.clips.Count == 0) throw new FileNotFoundException($"no DS1 clips (c0000_a*.anibnd.dcx) in {chrDir}");
        return src;
    }

    public int ClipCount => clips.Count;
    public static string ClipName(int full) => $"a{full / 10000:D2}_{full % 10000:D4}.hkx";
    public bool HasClip(int full) => clips.ContainsKey(ClipName(full));

    /// <summary>A resolved DS1 animation: events of the entry that applies, the clip played (full id) and how.</summary>
    public sealed record Resolved(int Local, int Tae, TAE.Animation Entry, int ClipId, string How);

    public Resolved? Resolve(int spAtk, int motion, int local)
    {
        foreach (int t in spAtk > 0 && spAtk != motion ? new[] { spAtk, motion } : [motion])
            if (taes.TryGetValue(t, out var tae) && tae.Animations.FirstOrDefault(a => a.ID == local) is { } e)
                if (Entry(t, e, motion, 0) is { } r) return r;
        return null;
    }

    Resolved? Entry(int t, TAE.Animation e, int motion, int depth)
    {
        if (depth > 4) return null;
        switch (e.MiniHeader)
        {
            case TAE.Animation.AnimMiniHeader.ImportOtherAnim imp:
                {
                    int tt = imp.ImportFromAnimID / 10000, ll = imp.ImportFromAnimID % 10000;
                    if (!taes.TryGetValue(tt, out var tae) || tae.Animations.FirstOrDefault(a => a.ID == ll) is not { } e2) return null;
                    var r = Entry(tt, e2, motion, depth + 1);
                    return r == null ? null : r with { Local = (int)e.ID, How = $"a{t} import {imp.ImportFromAnimID} → {r.How}" };
                }
            case TAE.Animation.AnimMiniHeader.Standard std when std.ImportsHKX && std.ImportHKXSourceAnimID > 0:
                return HasClip(std.ImportHKXSourceAnimID) ? new((int)e.ID, t, e, std.ImportHKXSourceAnimID, $"a{t} own events, clip of {std.ImportHKXSourceAnimID}") : null;
            default:
                {
                    int own = t * 10000 + (int)e.ID;
                    if (HasClip(own)) return new((int)e.ID, t, e, own, $"a{t} own clip");
                    int cls = motion * 10000 + (int)e.ID;
                    if (t != motion && HasClip(cls)) return new((int)e.ID, t, e, cls, $"a{t} own events, class clip a{motion}");
                    return null;
                }
        }
    }

    /// <summary>Decoded clip as retarget input: local (T, R) per bone per frame (bind pose where a bone has no track),
    /// root motion (x, y, z, yaw) per frame.</summary>
    public Ds1AnimBridge.Ds1Samples Samples(int clipId) => Ds1AnimBridge.Sample(Skeleton, new HkTagfile(clips[ClipName(clipId)]));

    public Ds3Retarget.Source Load(int clipId)
    {
        var tag = new HkTagfile(clips[ClipName(clipId)]);
        var s = Ds1AnimBridge.Sample(Skeleton, tag);
        return ToSource(s, Skel);
    }

    public static Ds3Retarget.Source ToSource(Ds1AnimBridge.Ds1Samples s, Ds3Retarget.Skel skel)
    {
        int n = skel.Names.Count;
        var src = new Ds3Retarget.Source { Skeleton = skel, Frames = s.Frames, FrameDuration = s.Frames > 1 ? s.Duration / (s.Frames - 1) : 1 / 30f };
        for (int f = 0; f < s.Frames; f++)
        {
            var t = new Vector3[n]; var r = new Quaternion[n];
            for (int b = 0; b < n; b++)
            {
                if (s.Tracks.TryGetValue(b, out var tr)) { t[b] = new(tr[f].T[0], tr[f].T[1], tr[f].T[2]); r[b] = Quaternion.Normalize(new(tr[f].R[0], tr[f].R[1], tr[f].R[2], tr[f].R[3])); }
                else { t[b] = skel.RefT[b]; r[b] = skel.RefR[b]; }
            }
            src.T.Add(t); src.R.Add(r);
            src.Root.Add(RootAt(s, f));
        }
        return src;
    }

    static float[] RootAt(Ds1AnimBridge.Ds1Samples s, int f)
    {
        var rf = s.RefFrame;
        if (rf == null || rf.Count == 0) return [0, 0, 0, 0];
        if (rf.Count == s.Frames) return [.. rf[f]];
        if (rf.Count == 1) return [.. rf[0]];
        double time = s.Frames > 1 ? f * (double)s.Duration / (s.Frames - 1) : 0;
        double u = s.RefFrameDuration > 0 ? time / s.RefFrameDuration * (rf.Count - 1) : 0;
        int i = Math.Clamp((int)Math.Floor(u), 0, rf.Count - 2);
        double fr = Math.Clamp(u - i, 0, 1);
        return Enumerable.Range(0, 4).Select(k => (float)(rf[i][k] + (rf[i + 1][k] - rf[i][k]) * fr)).ToArray();
    }

    /// <summary>Clip duration in seconds (tagfile's hkaAnimation duration).</summary>
    public float Duration(int clipId) => new HkSplineAnim(new HkTagfile(clips[ClipName(clipId)])).Duration;
}
