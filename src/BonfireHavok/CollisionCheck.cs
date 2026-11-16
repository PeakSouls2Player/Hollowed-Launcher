using System.Numerics;
using SoulsFormats;

namespace BonfireHavok;

/// <summary>
/// collision-check MODELDIR MAP BUILDDIR [--rays N]: gate for a built map's collision against its DS1 source: for every
/// model, N rays (half random, half aimed at random DS1 triangles) cast at the DS1 triangles (brute force) and at our
/// DS3 file's decoded triangles; hit/miss and distance must agree (same tolerances as collision-prove: 5 mm start,
/// grazing &lt; 6 degrees and edges within 2 cm count as agreement).
/// </summary>
public static class CollisionCheck
{
    public static int Run(string[] args)
    {
        string modelDir = args[1], map = args[2], buildDir = args[3];
        int rays = 2000;
        var offset = Vector3.Zero;   // same --offset / --msb as ds3-collision: DS1 triangles are compared where we placed them
        Dictionary<string, List<Vector3>>? placements = null;
        for (int i = 4; i < args.Length; i++)
            if (args[i] == "--rays") rays = int.Parse(args[++i]);
            else if (args[i] == "--offset") offset = new Vector3(float.Parse(args[++i]), float.Parse(args[++i]), float.Parse(args[++i]));
            else if (args[i] == "--msb")
            {
                placements = new();
                foreach (var p in MSB1.Read(args[++i]).Parts.Collisions)
                {
                    var l = placements.TryGetValue(p.ModelName, out var x) ? x : placements[p.ModelName] = new();
                    if (!l.Any(v => Vector3.Distance(v, p.Position) < 1e-3f)) l.Add(p.Position);
                }
            }
        var rng = new Random(7);
        long total = 0, agree = 0, bad = 0;
        var problems = new List<string>();
        foreach (string kind in new[] { "h", "l" })
        {
            string bhd = Path.Combine(buildDir, $"{kind}{map[1..]}.hkxbhd");
            if (!File.Exists(bhd)) continue;
            var built = BXF4.Read(bhd, Path.ChangeExtension(bhd, ".hkxbdt")).Files.ToDictionary(f => f.Name.Split('_')[^1].Split('.')[0], f => f);
            var jobs = new List<(string Tri, string Model, Vector3 At)>();
            foreach (string tri in Directory.GetFiles(Path.Combine(modelDir, "collision", kind), "*.tri").Order())
            {
                string ds1 = Path.GetFileNameWithoutExtension(tri).Split('A')[0];
                string baseModel = Ds3Collision.ModelName(ds1);
                if (placements != null && placements.TryGetValue("h" + ds1[1..], out var at))
                    for (int k = 0; k < at.Count; k++) jobs.Add((tri, Ds3Collision.InstanceName(baseModel, k)[1..], at[k]));
                else jobs.Add((tri, baseModel[1..], offset));
            }
            foreach (var (tri, model, at) in jobs)
            {
                var src = TriFile.Read(tri).Select(t => (A: t.A + at, B: t.B + at, C: t.C + at)).ToList();
                if (src.Count == 0) continue;
                if (!built.TryGetValue(model, out var file)) { problems.Add($"{kind}{model}: not built"); continue; }
                var raw = file.Bytes;
                var root = Program.Read((DCX.Is(raw) ? DCX.Decompress(raw) : raw).ToArray());
                var ours = CompressedMesh.Shapes(root).SelectMany(s => CompressedMesh.Decode(s.Shape.m_data)).Select(t => (t.A, t.B, t.C)).ToList();
                var min = src.Select(t => Vector3.Min(t.A, Vector3.Min(t.B, t.C))).Aggregate(Vector3.Min);
                var max = src.Select(t => Vector3.Max(t.A, Vector3.Max(t.B, t.C))).Aggregate(Vector3.Max);
                for (int r = 0; r < rays; r++)
                {
                    Vector3 o, d;
                    if (r % 2 == 0) { o = min + (max - min) * new Vector3(rng.NextSingle(), rng.NextSingle(), rng.NextSingle()); d = Vector3.Normalize(new Vector3(rng.NextSingle() - .5f, rng.NextSingle() - .5f, rng.NextSingle() - .5f)); }
                    else
                    {
                        var t = src[rng.Next(src.Count)]; float u = rng.NextSingle(), v = rng.NextSingle(); if (u + v > 1) { u = 1 - u; v = 1 - v; }
                        d = Vector3.Normalize(new Vector3(rng.NextSingle() - .5f, -1, rng.NextSingle() - .5f)); o = t.A + (t.B - t.A) * u + (t.C - t.A) * v - d * (1 + rng.NextSingle() * 4);
                    }
                    total++;
                    var a = Cast(src, o, d); var b = Cast(ours, o, d);
                    bool ok = (a.T < 0 && b.T < 0) || (a.T >= 0 && b.T >= 0 && MathF.Abs(a.T - b.T) <= 0.005f / MathF.Max(MathF.Min(a.Cos, b.Cos), 0.05f))
                        || (a.T >= 0 && a.T < 5e-3f) || (b.T >= 0 && b.T < 5e-3f) || (a.T >= 0 && a.Cos < 0.1f) || (b.T >= 0 && b.Cos < 0.1f)
                        || (a.T >= 0 && a.Edge < 0.02f) || (b.T >= 0 && b.Edge < 0.02f);
                    if (ok) agree++; else { bad++; if (problems.Count < 10) problems.Add($"{kind}{model}: DS1 {a.T:F3} vs ours {b.T:F3}"); }
                }
            }
        }
        Console.WriteLine($"{map} collision vs DS1: {total:N0} rays, {agree:N0} agree ({100.0 * agree / Math.Max(1, total):F4}%), {bad} disagree");
        foreach (var p in problems) Console.WriteLine("  " + p);
        return bad > 0 || problems.Any(p => p.Contains("not built")) ? 2 : 0;
    }

    static (float T, float Cos, float Edge) Cast(List<(Vector3 A, Vector3 B, Vector3 C)> tris, Vector3 o, Vector3 d)
    {
        float best = float.MaxValue; int bi = -1;
        for (int i = 0; i < tris.Count; i++)
        {
            var (a, b, c) = tris[i];
            var e1 = b - a; var e2 = c - a; var p = Vector3.Cross(d, e2); float det = Vector3.Dot(e1, p);
            if (MathF.Abs(det) < 1e-12f) continue;
            float inv = 1 / det; var s = o - a; float u = Vector3.Dot(s, p) * inv; if (u < 0 || u > 1) continue;
            var q = Vector3.Cross(s, e1); float v = Vector3.Dot(d, q) * inv; if (v < 0 || u + v > 1) continue;
            float t = Vector3.Dot(e2, q) * inv; if (t >= 0 && t < best) { best = t; bi = i; }
        }
        if (bi < 0) return (-1, 0, 0);
        var tr = tris[bi]; var hp = o + d * best;
        float Seg(Vector3 x, Vector3 y) { var ab = y - x; float k = Math.Clamp(Vector3.Dot(hp - x, ab) / Math.Max(ab.LengthSquared(), 1e-12f), 0, 1); return Vector3.Distance(hp, x + ab * k); }
        float cos = MathF.Abs(Vector3.Dot(d, Vector3.Normalize(Vector3.Cross(tr.B - tr.A, tr.C - tr.A))));
        return (best, cos, MathF.Min(Seg(tr.A, tr.B), MathF.Min(Seg(tr.B, tr.C), Seg(tr.C, tr.A))));
    }
}
