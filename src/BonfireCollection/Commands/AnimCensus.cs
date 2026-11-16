using System.Numerics;
using Lordran.Tools.Formats.Havok;
using SoulsFormats;

namespace BonfireCollection.Commands;

/// <summary>
/// anim-census cNNNN [cNNNN ...]: one row per DS1 animation (union over the given characters) with the evidence for
/// what it is: how many characters have it, length, root motion (net displacement and turn from the reference frame),
/// and its TAE signature (jump table IDs, attack/bullet behaviors, death state, ragdoll). Written to
/// data\ds3\survey\anim-census-*.tsv; the input for Rules\anim-ids.tsv (DS1 animation ID -> DS3 behavior slot).
/// </summary>
public static class AnimCensus
{
    public static int Run(string[] args)
    {
        var chrs = args[1..].ToList();
        var rows = new SortedDictionary<long, Row>();
        var s1 = new TaeSchema("DS1");
        foreach (string chr in chrs)
        {
            var bnd = BND3.Read(Path.Combine(TaeSurvey.DsrChr, chr + ".anibnd.dcx"));
            var hkx = bnd.Files.Where(f => f.Name.EndsWith(".hkx", StringComparison.OrdinalIgnoreCase))
                .ToDictionary(f => Path.GetFileNameWithoutExtension(f.Name).ToLowerInvariant(), f => f.Bytes);
            Lordran.Tools.Build.Chr.Ds1AnimBridge.Ds1Skeleton? skeleton = null;
            var tae = TAE.Read(bnd.Files.First(f => f.Name.EndsWith(".tae", StringComparison.OrdinalIgnoreCase)).Bytes);
            foreach (var a in tae.Animations)
            {
                if (!rows.TryGetValue(a.ID, out var r)) rows[a.ID] = r = new Row();
                r.Chrs.Add(chr);
                string file = $"a{a.ID / 10000:00}_{a.ID % 10000:0000}";
                if (a.MiniHeader is TAE.Animation.AnimMiniHeader.ImportOtherAnim o) r.Notes.Add($"imports {o.ImportFromAnimID}");
                else if (a.MiniHeader is TAE.Animation.AnimMiniHeader.Standard { IsLoopByDefault: true }) r.Notes.Add("loop");
                if (hkx.TryGetValue(file, out var bytes) && r.Seconds == 0)
                {
                    try
                    {
                        var tag = new HkTagfile(bytes);
                        var anim = new HkSplineAnim(tag);
                        r.Seconds = anim.Duration;
                        var rf = Lordran.Tools.Build.Chr.Ds1AnimBridge.ReadReferenceFrame(tag);
                        if (rf is { } frame && frame.Samples.Count > 1)
                        {
                            var s0 = frame.Samples[0]; var s1n = frame.Samples[^1];
                            r.Move = new Vector3(s1n[0] - s0[0], s1n[1] - s0[1], s1n[2] - s0[2]);
                            r.Turn = (s1n[3] - s0[3]) * 180 / MathF.PI;
                        }
                        skeleton ??= Lordran.Tools.Build.Chr.Ds1AnimBridge.ReadSkeleton(new HkTagfile(bnd.Files.First(f => Path.GetFileName(f.Name).Equals("skeleton.hkx", StringComparison.OrdinalIgnoreCase)).Bytes));
                        r.Lean = HeadLean(skeleton, anim);
                        var binding = Lordran.Tools.Build.Chr.Ds1AnimBridge.Find(tag, "hkaAnimationBinding");
                        if (binding?["blendHint"] is { } hint && Convert.ToInt32(hint) != 0) r.Notes.Add("blendHint " + hint);
                    }
                    catch { r.Notes.Add("hkx unreadable"); }
                }
                foreach (var e in a.Events)
                {
                    var p = e.GetParameterBytes(false);
                    switch (e.Type)
                    {
                        case 0: r.Jumps.Add((int)TaeSchema.Get(p, s1.Events[0]["Jump Table ID"]!)); break;
                        case 1: r.Attacks.Add((int)TaeSchema.Get(p, s1.Events[1]["Behavior Judge ID"]!)); break;
                        case 2: r.Notes.Add("bullet"); break;
                        case 228: r.Notes.Add("ragdoll"); break;
                    }
                }
            }
        }

        string outPath = Path.Combine(Program.DataDir, "survey", $"anim-census-{string.Join("-", chrs.Take(4))}.tsv");
        using var w = new StreamWriter(outPath);
        w.WriteLine("ds1Id\tchrs\tseconds\tmoveFwd\tmoveLeft\tmoveUp\tturnDeg\theadFwd\theadLeft\theadUp\tjumpTables\tattackJudges\tnotes");
        foreach (var (id, r) in rows)
            w.WriteLine($"{id}\t{r.Chrs.Count}\t{r.Seconds:F2}\t{-r.Move.Z:F2}\t{r.Move.X:F2}\t{r.Move.Y:F2}\t{r.Turn:F0}\t{-r.Lean.Z:F2}\t{r.Lean.X:F2}\t{r.Lean.Y:F2}\t{string.Join(",", r.Jumps.Order())}\t{string.Join(",", r.Attacks.Order())}\t{string.Join(",", r.Notes.Distinct())}");
        Console.WriteLine($"{rows.Count} animation IDs -> {outPath}");
        return 0;
    }

    sealed class Row
    {
        public HashSet<string> Chrs = new();
        public float Seconds, Turn;
        public Vector3 Move, Lean;
        public HashSet<int> Jumps = new(), Attacks = new();
        public List<string> Notes = new();
    }

    /// <summary>
    /// Where the head goes: the head bone's model-space offset from its frame-0 position at the frame where it moves
    /// furthest (FLVER space: forward is -Z, left is +X). Hit reactions lean away from the hit.
    /// </summary>
    static Vector3 HeadLean(Lordran.Tools.Build.Chr.Ds1AnimBridge.Ds1Skeleton sk, HkSplineAnim anim)
    {
        int head = sk.Names.FindIndex(n => n.Equals("Head", StringComparison.OrdinalIgnoreCase));
        if (head < 0) head = sk.Names.FindIndex(n => n.Contains("Head", StringComparison.OrdinalIgnoreCase));
        if (head < 0) return Vector3.Zero;
        var trackOf = new Dictionary<int, int>();
        for (int t = 0; t < anim.TrackToBone.Length; t++) trackOf[anim.TrackToBone[t]] = t;
        Vector3 HeadAt(int frame)
        {
            var world = new Matrix4x4[sk.Names.Count];
            for (int b = 0; b < sk.Names.Count; b++)
            {
                Vector3 tr; Quaternion rot;
                if (trackOf.TryGetValue(b, out int t)) { var s = anim.Sample(t, frame); tr = s.T; rot = s.R; }
                else { var p = sk.RefPos[b]; var q = sk.RefRot[b]; tr = new Vector3(p[0], p[1], p[2]); rot = new Quaternion(q[0], q[1], q[2], q[3]); }
                var local = Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(rot)) * Matrix4x4.CreateTranslation(tr);
                world[b] = sk.Parents[b] >= 0 ? local * world[sk.Parents[b]] : local;
            }
            return world[head].Translation;
        }
        var start = HeadAt(0);
        var best = Vector3.Zero;
        for (int f = 1; f < anim.NumFrames; f++) { var d = HeadAt(f) - start; if (d.LengthSquared() > best.LengthSquared()) best = d; }
        return best;
    }

    /// <summary>Net root displacement (first to last reference-frame sample) and yaw change in degrees.</summary>
    static (Vector3 Move, float Turn) RootMotion(HkTagfile tag)
    {
        for (int i = 1; i < tag.Items.Count; i++)
        {
            var it = tag.Items[i];
            if (it.Type?.Name != "hkaDefaultAnimatedReferenceFrame" || !it.IsPtr) continue;
            var obj = tag.ItemObject(i);
            if (obj?["referenceFrameSamples"] is not List<object?> samples || samples.Count < 2) break;
            static Vector4 V(object? o) => o is float[] f && f.Length >= 4 ? new Vector4(f[0], f[1], f[2], f[3]) : default;
            var a = V(samples[0]); var b = V(samples[^1]);
            return (new Vector3(b.X - a.X, b.Y - a.Y, b.Z - a.Z), (b.W - a.W) * 180 / MathF.PI);
        }
        return (Vector3.Zero, 0);
    }
}
