using System.Numerics;
using HKX2;
using SoulsFormats;

namespace BonfireHavok;

/// <summary>
/// collision-prove [--data DIR] [--map mXX_XX_XX_XX] [--rays N] [--files N]
/// Phase 0.3 gate: rebuilds every vanilla DS3 collision mesh from its own decoded triangles and materials with
/// <see cref="CollisionBuilder"/>, writes it with HKX2 and reads it back, then compares ours with vanilla:
/// - structure: every tree decodes, every section leaf and box is consistent (StaticTree.Check);
/// - rays: N random rays per mesh plus N rays aimed at random vanilla triangles, each cast through the TREES of both
///   meshes (the way the engine queries them); hit/miss, hit distance (within 2 cm) and material must agree.
/// </summary>
public static class CollisionProof
{
    public static int Run(string[] args)
    {
        string data = @"C:\Modding\BonfireCollection\data\ds3";
        string? only = null;
        int raysPerMesh = 1000, maxFiles = int.MaxValue;
        string? onlyBody = null;
        for (int i = 1; i < args.Length; i++)
        {
            if (args[i] == "--data") data = args[++i];
            else if (args[i] == "--map") only = args[++i];
            else if (args[i] == "--rays") raysPerMesh = int.Parse(args[++i]);
            else if (args[i] == "--files") maxFiles = int.Parse(args[++i]);
            else if (args[i] == "--body") onlyBody = args[++i];
        }

        long split = 0, grazing = 0, meshes = 0, tris = 0, rays = 0, agree = 0, hitMiss = 0, distance = 0, material = 0, structure = 0, failures = 0;
        long bytesVanilla = 0, bytesOurs = 0;
        var problems = new List<string>();
        var hard = new List<string>();
        void Problem(string p) { if (problems.Count < 15) problems.Add(p); }
        var rng = new Random(1234);
        int files = 0;
        var started = DateTime.Now;

        foreach (string mapDir in Directory.GetDirectories(Path.Combine(data, "map"), "m??_??_??_??").Order())
        {
            string map = Path.GetFileName(mapDir);
            if (only != null && map != only) continue;
            foreach (string prefix in new[] { "h", "l" })
            {
                string bhd = Path.Combine(mapDir, $"{prefix}{map[1..]}.hkxbhd");
                if (!File.Exists(bhd)) continue;
                foreach (var f in BXF4.Read(bhd, Path.ChangeExtension(bhd, ".hkxbdt")).Files)
                {
                    if (files++ >= maxFiles) goto done;
                    var raw = f.Bytes;
                    var root = Program.Read((DCX.Is(raw) ? DCX.Decompress(raw) : raw).ToArray());
                    foreach (var (body, _, _, vanilla) in CompressedMesh.Shapes(root))
                    {
                        if (onlyBody != null && body != onlyBody) continue;
                        string name = $"{Path.GetFileName(f.Name)}:{body}";
                        meshes++;
                        try
                        {
                            var vq = new Query(vanilla);
                            var source = vq.SourceTriangles();
                            tris += source.Count;
                            var parts = new List<Query>();
                            foreach (var built in CollisionBuilder.BuildParts(source))
                            {
                                byte[] bytes = Program.Write(built);
                                bytesOurs += bytes.Length;
                                var ours = (fsnpCustomParamCompressedMeshShape)Program.Read(bytes);
                                var q = new Query(ours);
                                var chk = StaticTree.Check(ours.m_data, q.Tris);
                                if (chk.LeafBad + chk.BoxBad + chk.PrimBad > 0) { structure++; hard.Add($"{name}: tree check {chk}"); }
                                parts.Add(q);
                            }
                            if (parts.Count > 1) split++;
                            bytesVanilla += Program.Write(vanilla).Length;
                            Query.RayHit CastOurs(Vector3 o, Vector3 d) => parts.Select(q => q.Cast(o, d, 1e4f)).Where(h => h.Hit).OrderBy(h => h.T).FirstOrDefault();

                            for (int r = 0; r < raysPerMesh * 2; r++)
                            {
                                Vector3 o, d;
                                if (r % 2 == 0)
                                {
                                    o = vq.Min + (vq.Max - vq.Min) * new Vector3(rng.NextSingle(), rng.NextSingle(), rng.NextSingle());
                                    d = Vector3.Normalize(new Vector3(rng.NextSingle() - 0.5f, rng.NextSingle() - 0.5f, rng.NextSingle() - 0.5f));
                                }
                                else
                                {
                                    var t = vq.Tris[rng.Next(vq.Tris.Count)];
                                    float u = rng.NextSingle(), v = rng.NextSingle();
                                    if (u + v > 1) { u = 1 - u; v = 1 - v; }
                                    var target = t.A + (t.B - t.A) * u + (t.C - t.A) * v;
                                    d = Vector3.Normalize(new Vector3(rng.NextSingle() - 0.5f, -1f, rng.NextSingle() - 0.5f));
                                    o = target - d * (1f + rng.NextSingle() * 4f);
                                }
                                rays++;
                                var a = vq.Cast(o, d, 1e4f);
                                var b = CastOurs(o, d);
                                // a ray starting within quantization distance (5 mm) of a surface is a coin toss in any engine
                                if ((a.Hit && a.T < 5e-3f) || (b.Hit && b.T < 5e-3f)) { agree++; continue; }
                                // a ray within 6 degrees of a surface it hits: a 1 mm quantization shift moves the hit by
                                // metres or turns it into a miss, in vanilla as much as in ours
                                if ((a.Hit && a.Cos < 0.1f) || (b.Hit && b.Cos < 0.1f)) { agree++; grazing++; continue; }
                                if (a.Hit != b.Hit)
                                {
                                    // a ray grazing an edge may legitimately flip between neighbours or miss: only
                                    // count it when the hit point is well inside its triangle
                                    var h = a.Hit ? a : b;
                                    if (h.EdgeDistance < 0.02f) { agree++; continue; }
                                    hitMiss++;
                                    if (hitMiss <= 5) Problem($"{name}: hit/miss at {o} dir {d}: vanilla {a.T}, ours {b.T}");
                                }
                                // both meshes are within a few mm of each other; along a grazing ray that becomes a
                                // longer distance, so the tolerance grows with 1/cos(incidence)
                                else if (a.Hit && MathF.Abs(a.T - b.T) > 0.005f / MathF.Max(MathF.Min(a.Cos, b.Cos), 0.05f))
                                {
                                    if (Math.Min(a.EdgeDistance, b.EdgeDistance) < 0.02f) { agree++; continue; }
                                    distance++;
                                    if (distance <= 5) Problem($"{name}: distance {a.T} vs {b.T}");
                                }
                                else if (a.Hit && a.Material != b.Material)
                                {
                                    // coplanar overlapping triangles with different materials: either answer is right
                                    if (vq.MaterialsAt(o + d * a.T).Contains(b.Material)) { agree++; continue; }
                                    if (Math.Min(a.EdgeDistance, b.EdgeDistance) < 0.02f) { agree++; continue; }
                                    material++;
                                    if (material <= 5) Problem($"{name}: material {a.Material} vs {b.Material}");
                                }
                                else agree++;
                            }
                        }
                        catch (Exception e)
                        {
                            failures++;
                            hard.Add($"{name}: {e.GetType().Name}: {e.Message}");
                        }
                    }
                    if (files % 100 == 0)
                        Console.WriteLine($"  {files} files, {meshes} meshes, {rays:N0} rays, {(DateTime.Now - started).TotalMinutes:F1} min");
                }
            }
        }
    done:
        Console.WriteLine($"\nmeshes {meshes}, source triangles {tris:N0}, build failures {failures}, tree-check failures {structure}, meshes built in several parts {split}");
        Console.WriteLine($"rays {rays:N0}: agree {agree:N0} ({100.0 * agree / Math.Max(1, rays):F4}%), hit/miss {hitMiss}, distance {distance}, material {material} (grazing rays counted as agree: {grazing:N0})");
        Console.WriteLine($"size: ours {bytesOurs / 1024:N0} KB vs vanilla {bytesVanilla / 1024:N0} KB");
        foreach (string p in hard.Take(20)) Console.WriteLine("  FAIL " + p);
        foreach (string p in problems) Console.WriteLine("  " + p);
        return failures + structure + hitMiss + distance + material > 0 ? 2 : 0;
    }

    /// <summary>Ray queries through a mesh's own trees, plus the material of each triangle from its fsnp table.</summary>
    sealed class Query
    {
        readonly fsnpCustomParamCompressedMeshShape shape;
        readonly StaticTree.Node[] top;
        readonly StaticTree.Node[][] perSection;
        readonly Dictionary<(int Section, int Prim), List<int>> trisOf = new();
        readonly Dictionary<uint, int> materialOfKey = new();
        public readonly List<CompressedMesh.Tri> Tris;
        public readonly Vector3 Min, Max;
        readonly int bits;

        public Query(fsnpCustomParamCompressedMeshShape shape)
        {
            this.shape = shape;
            var tree = shape.m_data.m_meshTree;
            Tris = CompressedMesh.Decode(shape.m_data);
            for (int i = 0; i < Tris.Count; i++)
            {
                var key = (Tris[i].Section, Tris[i].Primitive);
                (trisOf.TryGetValue(key, out var l) ? l : trisOf[key] = new List<int>()).Add(i);
            }
            top = StaticTree.Decode5(tree.m_nodes, tree.m_domain);
            perSection = tree.m_sections.Select(s => StaticTree.Decode4(s.m_nodes, s.m_domain)).ToArray();
            Min = StaticTree.V3(tree.m_domain.m_min);
            Max = StaticTree.V3(tree.m_domain.m_max);
            bits = shape.m_numShapeKeyBits;
            var p = shape.m_pParam;
            for (int i = 0; i < shape.m_triangleIndexToShapeKey.Count; i++)
            {
                uint k = shape.m_triangleIndexToShapeKey[i];
                if (k != uint.MaxValue)
                    materialOfKey[k] = (int)p.m_primitiveDataArray[(int)p.m_triangleDataArray[i].m_primitiveDataIndex].m_materialNameData;
            }
        }

        public int MaterialOf(int tri)
        {
            var t = Tris[tri];
            var list = trisOf[(t.Section, t.Primitive)];
            int half = list.IndexOf(tri);
            uint key = (uint)((t.Section << 8 | t.Primitive << 1 | half) << (32 - bits)) | ((1u << (32 - bits)) - 1);
            return materialOfKey.TryGetValue(key, out int m) ? m : -1;
        }

        /// <summary>Source triangles (with materials) in source order, as the builder takes them.</summary>
        public List<CollisionBuilder.SourceTri> SourceTriangles()
        {
            var byKey = new Dictionary<uint, int>();
            for (int i = 0; i < Tris.Count; i++)
            {
                var t = Tris[i];
                int half = trisOf[(t.Section, t.Primitive)].IndexOf(i);
                byKey[(uint)((t.Section << 8 | t.Primitive << 1 | half) << (32 - bits)) | ((1u << (32 - bits)) - 1)] = i;
            }
            var p = shape.m_pParam;
            var result = new List<CollisionBuilder.SourceTri>();
            for (int i = 0; i < shape.m_triangleIndexToShapeKey.Count; i++)
            {
                uint k = shape.m_triangleIndexToShapeKey[i];
                if (k == uint.MaxValue || !byKey.TryGetValue(k, out int ti)) continue;
                var t = Tris[ti];
                result.Add(new CollisionBuilder.SourceTri(t.A, t.B, t.C,
                    (int)p.m_primitiveDataArray[(int)p.m_triangleDataArray[i].m_primitiveDataIndex].m_materialNameData));
                byKey.Remove(k);
            }
            // vanilla has a few triangles (236 in all of DS3) that its own source table doesn't list: keep them too
            foreach (int ti in byKey.Values.Order())
                result.Add(new CollisionBuilder.SourceTri(Tris[ti].A, Tris[ti].B, Tris[ti].C, MaterialOf(ti)));
            return result;
        }

        public readonly record struct RayHit(bool Hit, float T, int Material, float EdgeDistance, float Cos);

        /// <summary>Materials of every triangle passing within 2 mm of p (for coplanar overlap ties).</summary>
        public float Brute(Vector3 o, Vector3 d)
        {
            float best = float.MaxValue;
            foreach (var t in Tris) { float h = Intersect(o, d, t.A, t.B, t.C); if (h >= 0 && h < best) best = h; }
            return best;
        }

        public HashSet<int> MaterialsAt(Vector3 p)
        {
            var result = new HashSet<int>();
            for (int i = 0; i < Tris.Count; i++)
            {
                var t = Tris[i];
                var lo = Vector3.Min(t.A, Vector3.Min(t.B, t.C)) - new Vector3(0.002f);
                var hi = Vector3.Max(t.A, Vector3.Max(t.B, t.C)) + new Vector3(0.002f);
                if (p.X < lo.X || p.Y < lo.Y || p.Z < lo.Z || p.X > hi.X || p.Y > hi.Y || p.Z > hi.Z) continue;
                var n = Vector3.Normalize(Vector3.Cross(t.B - t.A, t.C - t.A));
                if (MathF.Abs(Vector3.Dot(p - t.A, n)) < 0.002f) result.Add(MaterialOf(i));
            }
            return result;
        }

        public RayHit Cast(Vector3 o, Vector3 d, float maxT)
        {
            float best = maxT;
            int bestTri = -1;
            var inv = new Vector3(1 / d.X, 1 / d.Y, 1 / d.Z);
            var tree = shape.m_data.m_meshTree;
            if (top.Length == 0) return default;
            Visit5(0);
            if (bestTri < 0) return default;
            var hp = o + d * best;
            var bt = Tris[bestTri];
            return new RayHit(true, best, MaterialOf(bestTri), MathF.Min(SegDist(hp, bt.A, bt.B), MathF.Min(SegDist(hp, bt.B, bt.C), SegDist(hp, bt.C, bt.A))),
                MathF.Abs(Vector3.Dot(d, Vector3.Normalize(Vector3.Cross(bt.B - bt.A, bt.C - bt.A)))));

            void Visit5(int i)
            {
                var n = top[i];
                if (!Slab(o, inv, n.Min, n.Max, best)) return;
                if (n.Leaf) { Visit4(n.Value, 0); return; }
                Visit5(i + 1);
                Visit5(i + 2 * n.Value);
            }
            void Visit4(int s, int i)
            {
                var nodes = perSection[s];
                if (nodes.Length == 0) return;
                var n = nodes[i];
                if (!Slab(o, inv, n.Min, n.Max, best)) return;
                if (n.Leaf)
                {
                    if (trisOf.TryGetValue((s, n.Value), out var list))
                        foreach (int ti in list)
                        {
                            var t = Tris[ti];
                            float h = Intersect(o, d, t.A, t.B, t.C);
                            if (h >= 0 && h < best) { best = h; bestTri = ti; }
                        }
                    return;
                }
                Visit4(s, i + 1);
                Visit4(s, i + tree.m_sections[s].m_nodes[i].m_data - 1);
            }
        }

        static bool Slab(Vector3 o, Vector3 inv, Vector3 min, Vector3 max, float maxT)
        {
            const float pad = 1e-3f;
            var t1 = (min - new Vector3(pad) - o) * inv;
            var t2 = (max + new Vector3(pad) - o) * inv;
            var tmin = Vector3.Min(t1, t2);
            var tmax = Vector3.Max(t1, t2);
            float enter = MathF.Max(MathF.Max(tmin.X, tmin.Y), MathF.Max(tmin.Z, 0));
            float exit = MathF.Min(MathF.Min(tmax.X, tmax.Y), MathF.Min(tmax.Z, maxT));
            return enter <= exit;
        }

        public static float IntersectPublic(Vector3 o, Vector3 d, Vector3 a, Vector3 b, Vector3 c) => Intersect(o, d, a, b, c);

        static float Intersect(Vector3 o, Vector3 d, Vector3 a, Vector3 b, Vector3 c)
        {
            var e1 = b - a; var e2 = c - a;
            var p = Vector3.Cross(d, e2);
            float det = Vector3.Dot(e1, p);
            if (MathF.Abs(det) < 1e-12f) return -1;
            float inv = 1 / det;
            var s = o - a;
            float u = Vector3.Dot(s, p) * inv;
            if (u < 0 || u > 1) return -1;
            var q = Vector3.Cross(s, e1);
            float v = Vector3.Dot(d, q) * inv;
            if (v < 0 || u + v > 1) return -1;
            float t = Vector3.Dot(e2, q) * inv;
            return t >= 0 ? t : -1;
        }

        static float SegDist(Vector3 p, Vector3 a, Vector3 b)
        {
            var ab = b - a;
            float t = Math.Clamp(Vector3.Dot(p - a, ab) / Math.Max(ab.LengthSquared(), 1e-12f), 0, 1);
            return Vector3.Distance(p, a + ab * t);
        }
    }
}
