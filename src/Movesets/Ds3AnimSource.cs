using Lordran.Tools.Build.Chr;
using Lordran.Tools.Formats.Havok;
using SoulsFormats;

namespace GearPort.Movesets;

/// <summary>
/// DS3 player (c0000) animation input for the moveset porter: TAEs (c0000.anibnd.dcx, tae\aNN.tae), the Havok animation
/// skeleton (c0000.anibnd.dcx file 4000000 Skeleton.HKX), and the clips (aCCC_LLLLLL.hkx in the split anibnds
/// c0000_a0x..a9x, dlc1, dlc2). Research: /home/user/research/ds3-movesets.md (O1-O6, I1-I2) and ds2-movesets.md (Q4).
/// <list type="bullet">
/// <item><b>Lookup</b> (ds3-movesets I1, inferred from the data): a weapon's local animation id L resolves in its
/// override TAE a{spAtkCategory} first, then its class TAE a{wepmotionCategory}. A Standard entry plays its own clip
/// aTTT_LLLLLL.hkx when that file exists (else, I2, the class TAE's clip: an event-only override) or its ImportsHKX source;
/// an ImportOtherAnim entry is the imported animation, events included.</item>
/// <item><b>Clips</b>: hk_2014.1.0-r1 x64 packfiles with an empty <c>__types__</c> section (O E22), so
/// <see cref="HkPackfile.ReadRoot"/> cannot read them; <see cref="ReadClip"/> reads hkaSplineCompressedAnimation,
/// hkaAnimationBinding and hkaDefaultAnimatedReferenceFrame at the fixed hk2014 x64 offsets the research prototype checked
/// on 347/347 a3x clips (research/scratch/P/HkManual.cs) and decodes with Echoes' <see cref="HkSplineAnim.FromPack"/>; the
/// few hkaInterleavedUncompressedAnimation clips (e.g. a137_036400) are read as raw hkQsTransforms.</item>
/// <item><b>Skeleton</b>: Skeleton.HKX also lacks reflection; the ragdoll c0000.HKX of c0000.chrbnd.dcx carries hkaSkeleton's
/// and is adopted as the type donor (<see cref="HkPackfile.AdoptTypes"/>; research E24, 110 bones).</item>
/// </list>
/// The output is Echoes' DS1 input type (<see cref="Ds1AnimBridge.Ds1Samples"/>): Havok Y-up bone-local samples plus root
/// motion (x, y, z, yaw), which <see cref="Ds1AnimBridge.Bridge"/> and <see cref="NpcIdle.Retarget"/> take unchanged.
/// </summary>
public sealed class Ds3AnimSource : IMoveSource
{
    public string Game => "DS3";
    public Ds1AnimBridge.Ds1Samples Samples(int clipId) => Samples(clipId, out _);
    public string ClipTag(int id) => $"Ds3a{id / 1_000_000:D3}{id % 1_000_000:D6}";
    readonly string chrDir;
    readonly Dictionary<int, TAE> taes = [];
    readonly Dictionary<string, Dictionary<string, byte[]>> archives = [];
    public Ds1AnimBridge.Ds1Skeleton Skeleton { get; }

    Ds3AnimSource(string chrDir, Ds1AnimBridge.Ds1Skeleton sk) { this.chrDir = chrDir; Skeleton = sk; }

    /// <summary>Opens the DS3 chr folder (c0000.anibnd.dcx, c0000.chrbnd.dcx, c0000_aNx.anibnd.dcx).</summary>
    public static Ds3AnimSource Open(string chrDir)
    {
        var ani = BND4.Read(DCX.Decompress(File.ReadAllBytes(Path.Combine(chrDir, "c0000.anibnd.dcx"))));
        var chr = BND4.Read(DCX.Decompress(File.ReadAllBytes(Path.Combine(chrDir, "c0000.chrbnd.dcx"))));
        var donor = new HkPackfile(chr.Files.First(f => f.Name.EndsWith("c0000.hkx", StringComparison.OrdinalIgnoreCase)).Bytes);
        var skel = new HkPackfile(ani.Files.First(f => f.Name.EndsWith("Skeleton.HKX", StringComparison.OrdinalIgnoreCase)).Bytes);
        skel.AdoptTypes(donor);
        var src = new Ds3AnimSource(chrDir, ReadSkeleton(skel));
        foreach (var f in ani.Files)
        {
            string n = Path.GetFileName(f.Name.Replace('\\', '/'));
            if (!n.EndsWith(".tae", StringComparison.OrdinalIgnoreCase) || f.Bytes.Length == 0) continue;
            if (int.TryParse(n[1..^4], out int k)) src.taes[k] = TAE.Read(f.Bytes);
        }
        return src;
    }

    static Ds1AnimBridge.Ds1Skeleton ReadSkeleton(HkPackfile pf)
    {
        var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
        IEnumerable<HkPObj> Walk(object? o)
        {
            if (o is HkPObj p) { if (!seen.Add(p)) yield break; yield return p; foreach (var v in p.Fields.Values) foreach (var q in Walk(v)) yield return q; }
            else if (o is List<object> l) foreach (var v in l) foreach (var q in Walk(v)) yield return q;
        }
        var s = Walk(pf.ReadRoot()).First(o => o.Class == "hkaSkeleton");
        var sk = new Ds1AnimBridge.Ds1Skeleton
        {
            Names = ((List<object>)s["bones"]!).Select(b => ((string)((HkPObj)b)["name"]!).Trim()).ToList(),
            Parents = ((System.Collections.IEnumerable)s["parentIndices"]!).Cast<object>().Select(Convert.ToInt32).ToList(),
        };
        // hkQsTransform: the reader returns 12 floats (translation xyzw, rotation xyzw, scale xyzw)
        foreach (var t in (System.Collections.IEnumerable)s["referencePose"]!)
        {
            float[] q = t is HkPObj o ? [.. Floats(o["translation"])[..4], .. Floats(o["rotation"])[..4]] : Floats(t);
            sk.RefPos.Add(q[..3]);
            sk.RefRot.Add(q[4..8]);
        }
        if (sk.Names.Count != sk.Parents.Count || sk.Names.Count != sk.RefPos.Count) throw new InvalidDataException("DS3 Skeleton.HKX: bone, parent and pose counts differ");
        return sk;
    }

    static float[] Floats(object? v) => v switch
    {
        System.Numerics.Vector4 q => [q.X, q.Y, q.Z, q.W],
        System.Numerics.Quaternion q => [q.X, q.Y, q.Z, q.W],
        System.Numerics.Vector3 q => [q.X, q.Y, q.Z, 0],
        System.Collections.IEnumerable e => e.Cast<object>().Select(Convert.ToSingle).ToArray(),
        _ => throw new InvalidDataException($"DS3 skeleton: unexpected value {v?.GetType().Name}"),
    };

    public TAE? Tae(int n) => taes.GetValueOrDefault(n);

    /// <summary>A resolved DS3 animation: the TAE entry whose events apply, the clip (full id CCC·10⁶ + L) and how.</summary>
    public sealed record Resolved(int Local, int TaeNumber, TAE.Animation Entry, int ClipId, string How);

    /// <summary>Local id <paramref name="local"/> for a weapon: override TAE <paramref name="spAtk"/> (0 = none), then class
    /// TAE <paramref name="motion"/> (rule I1); null when neither has it. A broken override entry (an import of an animation
    /// that does not exist, e.g. a177 030900 → 67030900) falls back to the class TAE's entry (INFERRED: the engine finds no
    /// animation in the override either); the How text says so.</summary>
    public Resolved? Resolve(int spAtk, int motion, int local)
    {
        string? broken = null;
        foreach (int t in spAtk != 0 && spAtk != motion ? new[] { spAtk, motion } : [motion])
            if (taes.TryGetValue(t, out var tae) && tae.Animations.FirstOrDefault(a => a.ID == local) is { } e)
            {
                try
                {
                    var r = ResolveEntry(t, e, motion, 0);
                    return broken == null ? r : r with { How = $"{r.How} (a{spAtk} entry broken: {broken})" };
                }
                catch (InvalidDataException ex) when (t != motion) { broken = ex.Message; }
            }
        if (broken != null) throw new InvalidDataException(broken);
        return null;
    }

    Resolved ResolveEntry(int t, TAE.Animation e, int motion, int depth)
    {
        if (depth > 4) throw new InvalidDataException($"DS3 a{t} {e.ID}: import chain too deep");
        switch (e.MiniHeader)
        {
            case TAE.Animation.AnimMiniHeader.ImportOtherAnim imp:
                {
                    int tt = imp.ImportFromAnimID / 1_000_000, ll = imp.ImportFromAnimID % 1_000_000;
                    var tae = taes.GetValueOrDefault(tt) ?? throw new InvalidDataException($"DS3 a{t} {e.ID} imports {imp.ImportFromAnimID}: no TAE a{tt}");
                    var e2 = tae.Animations.FirstOrDefault(a => a.ID == ll) ?? throw new InvalidDataException($"DS3 a{t} {e.ID} imports {imp.ImportFromAnimID}: no such animation");
                    var r = ResolveEntry(tt, e2, motion, depth + 1);
                    return r with { Local = (int)e.ID, How = $"a{t} import {imp.ImportFromAnimID} → {r.How}" };
                }
            case TAE.Animation.AnimMiniHeader.Standard std when std.ImportsHKX && std.ImportHKXSourceAnimID > 0:
                return new((int)e.ID, t, e, std.ImportHKXSourceAnimID, $"a{t} own events, clip of {std.ImportHKXSourceAnimID}");
            default:
                {
                    int own = t * 1_000_000 + (int)e.ID;
                    if (ClipBytes(own) != null) return new((int)e.ID, t, e, own, $"a{t} own clip");
                    int cls = motion * 1_000_000 + (int)e.ID;
                    if (t != motion && ClipBytes(cls) != null) return new((int)e.ID, t, e, cls, $"a{t} own events, class clip a{motion:D3} (no a{t:D3}_{e.ID:D6}.hkx: I2)");
                    throw new InvalidDataException($"DS3 a{t} {e.ID}: no clip a{t:D3}_{e.ID:D6}.hkx in {chrDir}");
                }
        }
    }

    /// <summary>The split anibnd that holds category <paramref name="c"/> (ds3-movesets O4).</summary>
    public static string ArchiveOf(int c) => c switch
    {
        0 => "c0000_a00_hi",   // a000 (spell casts 060xxx; OBSERVED a000_060370.hkx there, spell-look 11-16)
        >= 2 and <= 3 => "c0000_a0x", >= 10 and <= 16 => "c0000_a1x", >= 20 and <= 29 => "c0000_a2x", >= 30 and <= 38 => "c0000_a3x",
        (>= 40 and <= 49) or 999 => "c0000_a4x", >= 50 and <= 59 => "c0000_a5x", >= 63 and <= 69 => "c0000_a6x", >= 70 and <= 75 => "c0000_a7x",
        >= 80 and <= 89 => "c0000_a8x", (>= 90 and <= 219) or (>= 300 and <= 316) => "c0000_a9x", >= 232 and <= 249 => "c0000_dlc1",
        >= 250 and <= 265 => "c0000_dlc2", _ => "",
    };

    /// <summary>The clip file of full id <paramref name="id"/> (CCC·10⁶ + L), null when its archive has none.</summary>
    public byte[]? ClipBytes(int id)
    {
        string arc = ArchiveOf(id / 1_000_000);
        if (arc == "") return null;
        if (!archives.TryGetValue(arc, out var files))
        {
            string p = Path.Combine(chrDir, arc + ".anibnd.dcx");
            files = File.Exists(p)
                ? BND4.Read(DCX.Decompress(File.ReadAllBytes(p))).Files.GroupBy(f => Path.GetFileName(f.Name.Replace('\\', '/')).ToLowerInvariant()).ToDictionary(g => g.Key, g => g.First().Bytes)
                : throw new FileNotFoundException($"DS3 clip archive missing: {p} (Michael's PC: C:\\Modding\\BonfireCollection\\data\\ds3\\chr\\{arc}.anibnd.dcx)");
            archives[arc] = files;
        }
        return files.GetValueOrDefault($"a{id / 1_000_000:D3}_{id % 1_000_000:D6}.hkx");
    }

    /// <summary>A decoded DS3 clip: the spline animation, its track → bone map and the root motion samples (x, y, z, yaw).</summary>
    public sealed record Clip(HkSplineAnim? Anim, int[] TrackToBone, List<float[]> RefFrame, float RefDuration, float[] Up)
    {
        public int NumFrames, TrackCount, MaxFramesPerBlock;
        public float Duration;
        public Func<int, int, (System.Numerics.Vector3 T, System.Numerics.Quaternion R)> Sample = null!;
        /// <summary>"spline" (hkaSplineCompressedAnimation) or "interleaved" (hkaInterleavedUncompressedAnimation).</summary>
        public string Kind = "";
    }

    /// <summary>Fixed-offset hk2014 x64 reader (research/scratch/P/HkManual.cs + HkRef, checked on 347/347 clips):
    /// hkaSplineCompressedAnimation +0x14 duration, +0x18/+0x1C track counts, +0x38 frames, +0x3C blocks, +0x40 frames per
    /// block, +0x50 frame duration, hkArrays +0x58 block offsets, +0x68 float block offsets, +0x98 data;
    /// hkaAnimationBinding +0x20 transformTrackToBoneIndices; hkaDefaultAnimatedReferenceFrame +0x20 up, +0x40 duration,
    /// +0x48 samples (4 floats each). An hkArray is {ptr (local fixup), i32 size, i32 capacity|flags}.</summary>
    public static Clip ReadClip(byte[] b)
    {
        var pf = new HkPackfile(b);
        var ds = pf.Sections.First(s => s.Name == "__data__");
        int S = ds.Start;
        int I(int o) => BitConverter.ToInt32(b, S + o);
        float F(int o) => BitConverter.ToSingle(b, S + o);
        List<object> Arr(int o, int elem, Func<int, object> rd)
        {
            int n = I(o + 8); var l = new List<object>(n);
            if (n == 0) return l;
            int p = ds.Local[o];
            for (int k = 0; k < n; k++) l.Add(rd(p + k * elem));
            return l;
        }
        int bo = pf.Objects.First(x => x.Class == "hkaAnimationBinding").Offset;
        var map = Arr(bo + 0x20, 2, p => (int)BitConverter.ToInt16(b, S + p));
        var rf = new List<float[]>(); float rd = 0; float[] up = [0, 1, 0, 0];
        var ro = pf.Objects.FirstOrDefault(x => x.Class == "hkaDefaultAnimatedReferenceFrame");
        if (ro.Class != null)
        {
            int o = ro.Offset;
            up = [F(o + 0x20), F(o + 0x24), F(o + 0x28), F(o + 0x2C)];
            rd = F(o + 0x40);
            foreach (var s in Arr(o + 0x48, 16, p => new[] { F(p), F(p + 4), F(p + 8), F(p + 12) })) rf.Add((float[])s);
        }
        var trackMap = map.Select(x => (int)x).ToArray();
        // hkaInterleavedUncompressedAnimation (a few DS3 clips, e.g. a137_036400): hkaAnimation base (+0x14 duration, +0x18
        // transform tracks), +0x38 hkArray<hkQsTransform> transforms, frame-major (frame · tracks + track), 48 bytes each
        // (translation xyzw, rotation xyzw, scale xyzw).
        if (pf.Objects.FirstOrDefault(x => x.Class == "hkaInterleavedUncompressedAnimation") is { Class: not null } io && !pf.Objects.Any(x => x.Class == "hkaSplineCompressedAnimation"))
        {
            int o = io.Offset, nt = I(o + 0x18), n = I(o + 0x38 + 8);
            if (nt <= 0 || n % nt != 0) throw new InvalidDataException($"interleaved animation: {n} transforms for {nt} tracks");
            int pTr = n > 0 ? ds.Local[o + 0x38] : 0;
            var c = new Clip(null, trackMap, rf, rd, up) { NumFrames = n / nt, TrackCount = nt, Duration = F(o + 0x14), MaxFramesPerBlock = n / nt, Kind = "interleaved" };
            c.Sample = (t, f) =>
            {
                int q = pTr + 48 * (f * nt + t);
                return (new System.Numerics.Vector3(F(q), F(q + 4), F(q + 8)), new System.Numerics.Quaternion(F(q + 16), F(q + 20), F(q + 24), F(q + 28)));
            };
            return c;
        }
        if (!pf.Objects.Any(x => x.Class == "hkaSplineCompressedAnimation"))
            throw new NotSupportedException($"no hkaSplineCompressedAnimation (objects: {string.Join(", ", pf.Objects.Select(x => x.Class).Distinct())})");
        int ao = pf.Objects.First(x => x.Class == "hkaSplineCompressedAnimation").Offset;
        var anim = new HkPObj("hkaSplineCompressedAnimation")
        {
            ["duration"] = F(ao + 0x14), ["numberOfTransformTracks"] = I(ao + 0x18), ["numberOfFloatTracks"] = I(ao + 0x1C),
            ["numFrames"] = I(ao + 0x38), ["numBlocks"] = I(ao + 0x3C), ["maxFramesPerBlock"] = I(ao + 0x40), ["frameDuration"] = F(ao + 0x50),
            ["blockOffsets"] = Arr(ao + 0x58, 4, p => I(p)), ["floatBlockOffsets"] = Arr(ao + 0x68, 4, p => I(p)), ["data"] = Arr(ao + 0x98, 1, p => b[S + p]),
        };
        var bind = new HkPObj("hkaAnimationBinding") { ["transformTrackToBoneIndices"] = map };
        var a = HkSplineAnim.FromPack(anim, bind);
        var sc = new Clip(a, trackMap, rf, rd, up) { NumFrames = a.NumFrames, TrackCount = a.TrackCount, Duration = a.Duration, MaxFramesPerBlock = a.MaxFramesPerBlock, Kind = "spline" };
        sc.Sample = (t, f) => { var (T, R, _) = a.Sample(t, f); return (T, R); };
        return sc;
    }

    /// <summary>Clip <paramref name="id"/> as Echoes' bridge input: per bone per frame (t, r) in Havok space, root motion.</summary>
    public Ds1AnimBridge.Ds1Samples Samples(int id, out Clip clip)
    {
        clip = ReadClip(ClipBytes(id) ?? throw new FileNotFoundException($"DS3 clip a{id / 1_000_000:D3}_{id % 1_000_000:D6}.hkx not found"));
        var a = clip;
        var s = new Ds1AnimBridge.Ds1Samples { Skeleton = Skeleton, Frames = a.NumFrames, Duration = a.Duration };
        for (int t = 0; t < a.TrackCount; t++)
        {
            int bone = t < clip.TrackToBone.Length ? clip.TrackToBone[t] : t;
            if (bone < 0 || bone >= Skeleton.Names.Count) continue;
            var frames = new List<(float[] T, float[] R)>(a.NumFrames);
            for (int f = 0; f < a.NumFrames; f++)
            {
                var (T, R) = a.Sample(t, f);
                frames.Add(([T.X, T.Y, T.Z], [R.X, R.Y, R.Z, R.W]));
            }
            s.Tracks[bone] = frames;
        }
        if (clip.RefFrame.Count > 0)
        {
            s.RefFrame = clip.RefFrame; s.RefFrameDuration = clip.RefDuration; s.RefFrameUp = clip.Up;
            if (clip.Up[0] != 0 || clip.Up[1] != 1 || clip.Up[2] != 0) throw new NotSupportedException($"DS3 clip {id}: reference frame up ({string.Join(", ", clip.Up)}) is not +Y");
        }
        return s;
    }
}
