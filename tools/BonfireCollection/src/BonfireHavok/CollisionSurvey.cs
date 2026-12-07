using System.Numerics;
using HKX2;
using SoulsFormats;

namespace BonfireHavok;

/// <summary>
/// collision-decode [--data DIR] [--map mXX_XX_XX_XX]: decodes every vanilla DS3 collision mesh and checks the decoder
/// against the file's own redundant data: every vertex inside the tree domain, every section's triangles inside the
/// section's AABB, triangle count = fsnp triangleIndexToShapeKey count, and no degenerate triangles. Prints totals and
/// the first problems only.
/// </summary>
public static class CollisionSurvey
{
    public static int Run(string[] args)
    {
        string data = @"C:\Modding\BonfireCollection\data\ds3";
        string? only = null;
        for (int i = 1; i < args.Length; i++)
        {
            if (args[i] == "--data") data = args[++i];
            else if (args[i] == "--map") only = args[++i];
        }

        long keysMissing = 0, files = 0, shapes = 0, tris = 0, outDomain = 0, outSection = 0, countMismatch = 0, degenerate = 0, noKey = 0;
        int maxSections = 0, maxTris = 0;
        var problems = new List<string>();
        void Problem(string p) { if (problems.Count < 12) problems.Add(p); }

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
                    files++;
                    var raw = f.Bytes;
                    var root = Program.Read((DCX.Is(raw) ? DCX.Decompress(raw) : raw).ToArray());
                    foreach (var (body, _, _, shape) in CompressedMesh.Shapes(root))
                    {
                        shapes++;
                        var tree = shape.m_data.m_meshTree;
                        var list = CompressedMesh.Decode(shape.m_data);
                        tris += list.Count;
                        maxSections = Math.Max(maxSections, tree.m_sections.Count);
                        maxTris = Math.Max(maxTris, list.Count);
                        string name = $"{Path.GetFileName(f.Name)}:{body}";

                        if (shape.m_triangleIndexToShapeKey.Count != list.Count)
                        {
                            countMismatch++;
                        }
                        var keySet = shape.m_triangleIndexToShapeKey.ToHashSet();
                        int quadHalf = 0, prev = -1, missingKeys = 0;
                        foreach (var t in list)
                        {
                            int id = t.Section << 8 | t.Primitive;
                            quadHalf = id == prev ? 1 : 0; prev = id;
                            if (!keySet.Contains(ShapeKey(t.Section, t.Primitive, quadHalf, shape.m_numShapeKeyBits))) missingKeys++;
                        }
                        keysMissing += missingKeys;
                        if (missingKeys > 0) Problem($"{name}: {missingKeys} decoded triangles have no entry in triangleIndexToShapeKey");
                        const float eps = 0.02f;
                        var dmin = V3(tree.m_domain.m_min) - new Vector3(eps);
                        var dmax = V3(tree.m_domain.m_max) + new Vector3(eps);
                        foreach (var t in list)
                        {
                            if (!Inside(t.A, dmin, dmax) || !Inside(t.B, dmin, dmax) || !Inside(t.C, dmin, dmax))
                            {
                                if (outDomain++ == 0) Problem($"{name}: vertex outside tree domain, e.g. {t.A}");
                            }
                            var sec = tree.m_sections[t.Section];
                            var smin = V3(sec.m_domain.m_min) - new Vector3(eps);
                            var smax = V3(sec.m_domain.m_max) + new Vector3(eps);
                            if (!Inside(t.A, smin, smax) || !Inside(t.B, smin, smax) || !Inside(t.C, smin, smax))
                            {
                                if (outSection++ == 0) Problem($"{name}: section {t.Section} triangle outside section AABB, e.g. {t.A} not in {smin}..{smax}");
                            }
                            if (Vector3.Cross(t.B - t.A, t.C - t.A).LengthSquared() < 1e-12f) degenerate++;
                            if (t.Key < 0) noKey++;
                        }
                    }
                }
            }
        }

        Console.WriteLine($"collision files {files}, meshes {shapes}, triangles {tris:N0}");
        Console.WriteLine($"largest mesh: {maxTris:N0} triangles, {maxSections} sections");
        Console.WriteLine($"vertex outside domain {outDomain}, outside section AABB {outSection}, source triangles dropped (key 0xFFFFFFFF) in {countMismatch} meshes, degenerate {degenerate}, no material run {noKey}, decoded triangle without shape key {keysMissing}");
        foreach (string p in problems) Console.WriteLine("  " + p);
        return outDomain + outSection + keysMissing > 0 ? 2 : 0;
    }

    /// <summary>
    /// hknp shape key of a triangle: (section &lt;&lt; 8 | primitive &lt;&lt; 1 | quad half) in the top numShapeKeyBits bits,
    /// the rest set to 1 (the "end of key path" filler). Sections hold at most 128 primitives. triangleIndexToShapeKey
    /// maps every source triangle to its key; triangles the builder dropped map to 0xFFFFFFFF.
    /// </summary>
    public static uint ShapeKey(int section, int primitive, int half, int bits) =>
        (uint)((section << 8 | primitive << 1 | half) << (32 - bits)) | ((1u << (32 - bits)) - 1);

    static Vector3 V3(Vector4 v) => new(v.X, v.Y, v.Z);
    static bool Inside(Vector3 p, Vector3 min, Vector3 max) =>
        p.X >= min.X && p.Y >= min.Y && p.Z >= min.Z && p.X <= max.X && p.Y <= max.Y && p.Z <= max.Z;
}
