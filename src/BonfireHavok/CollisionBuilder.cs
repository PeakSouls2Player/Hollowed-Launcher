using System.Numerics;
using HKX2;

namespace BonfireHavok;

/// <summary>
/// Builds a DS3 collision mesh (fsnpCustomParamCompressedMeshShape over hknpCompressedMeshShapeData) from triangles.
/// Layout rules, all taken from vanilla files (see CompressedMesh / StaticTree):
/// - sections of at most 127 primitives and 16 m; a section whose box is too big for 2.5 mm packed precision puts
///   all its vertices on the shared grid instead, (one triangle each, idx2 == idx3) and at most 255 vertex slots;
/// - a vertex used by more than one section is "shared" (21/21/22 bits in the tree domain) so neighbouring sections
///   decode it to the identical position (no cracks); other vertices are "packed" (11/11/10 bits in the section box);
/// - section tree (4-byte nodes) and mesh tree (5-byte nodes) are median-split BVHs stored in preorder, every child
///   box quantized conservatively (rounded outward) against its parent;
/// - one primitive data run per section with value 0xFFFF (vanilla DS3 keeps materials in the fsnp table instead);
/// - fsnp triangle table: one entry per source triangle, mapped to its shape key (0xFFFFFFFF for dropped
///   degenerate triangles).
/// </summary>
public static class CollisionBuilder
{
    public readonly record struct SourceTri(Vector3 A, Vector3 B, Vector3 C, int Material);

    const int MaxPrims = 127, MaxSlots = 250;

    /// <summary>Packed-vertex quantization step limit (m): sections are split until 11/11/10 bits give this precision.</summary>
    const float MaxStep = 0.0025f;

    /// <summary>Sections are also split down to this size (m), close to vanilla's typical section size.</summary>
    const float MaxSection = 16f;

    public static fsnpCustomParamCompressedMeshShape Build(IReadOnlyList<SourceTri> source)
    {
        // very large meshes can run out of the 65536 shared vertices: retry with smaller sections (more packed vertices)
        for (float size = MaxSection; ; size /= 2)
        {
            try { return Build(source, size); }
            catch (SharedOverflow) when (size > 2f) { }
        }
    }

    /// <summary>
    /// Builds one shape, or several when one can't hold the mesh (more than 65536 shared vertices even with 1 m
    /// sections; only the biggest vanilla meshes, e.g. all of m37 Irithyll in one body): the triangles are halved
    /// along the longest axis until every part fits, and each part becomes its own body.
    /// </summary>
    public static List<fsnpCustomParamCompressedMeshShape> BuildParts(IReadOnlyList<SourceTri> source)
    {
        try { return new() { Build(source) }; }
        catch (SharedOverflow)
        {
            var (lo, hi) = Bounds(source.SelectMany(t => new[] { t.A, t.B, t.C }));
            var ext = hi - lo;
            int axis = ext.X >= ext.Y && ext.X >= ext.Z ? 0 : ext.Y >= ext.Z ? 1 : 2;
            var sorted = source.OrderBy(t => (t.A + t.B + t.C)[axis]).ToList();
            int mid = sorted.Count / 2;
            return BuildParts(sorted.GetRange(0, mid)).Concat(BuildParts(sorted.GetRange(mid, sorted.Count - mid))).ToList();
        }
    }

    sealed class SharedOverflow : Exception { }

    static hkcdSimdTreeNode EmptySimdNode()
    {
        var lo = new Vector4(float.MaxValue); var hi = new Vector4(-float.MaxValue);
        return new hkcdSimdTreeNode { m_lx = lo, m_hx = hi, m_ly = lo, m_hy = hi, m_lz = lo, m_hz = hi };
    }

    static fsnpCustomParamCompressedMeshShape Build(IReadOnlyList<SourceTri> source, float maxSection)
    {
        // 1. weld exact-duplicate vertices; drop degenerate triangles (they keep key 0xFFFFFFFF)
        var verts = new List<Vector3>();
        var index = new Dictionary<Vector3, int>();
        int V(Vector3 p) { if (!index.TryGetValue(p, out int i)) { index[p] = i = verts.Count; verts.Add(p); } return i; }
        var tris = new List<(int A, int B, int C, int Source)>();
        for (int i = 0; i < source.Count; i++)
        {
            var t = source[i];
            int a = V(t.A), b = V(t.B), c = V(t.C);
            if (a == b || b == c || a == c || Vector3.Cross(t.B - t.A, t.C - t.A).LengthSquared() < 1e-12f) continue;
            tris.Add((a, b, c, i));
        }

        // 2. sections: recursive median split until each fits the primitive and vertex-slot limits
        var sections = new List<List<int>>();
        Split(Enumerable.Range(0, tris.Count).ToList());
        void Split(List<int> ids)
        {
            int slots = ids.SelectMany(i => new[] { tris[i].A, tris[i].B, tris[i].C }).Distinct().Count();
            var (lo, hi) = Bounds(ids.SelectMany(i => new[] { verts[tris[i].A], verts[tris[i].B], verts[tris[i].C] }));
            var ext = hi - lo;
            bool small = ext.X <= maxSection && ext.Y <= maxSection && ext.Z <= maxSection;
            if (ids.Count == 1 || (ids.Count <= MaxPrims && slots <= MaxSlots && small)) { sections.Add(ids); return; }
            int axis = ext.X >= ext.Y && ext.X >= ext.Z ? 0 : ext.Y >= ext.Z ? 1 : 2;
            ids.Sort((x, y) => Centroid(x)[axis].CompareTo(Centroid(y)[axis]));
            int mid = ids.Count / 2;
            Split(ids.GetRange(0, mid));
            Split(ids.GetRange(mid, ids.Count - mid));
        }
        Vector3 Centroid(int i) => (verts[tris[i].A] + verts[tris[i].B] + verts[tris[i].C]) / 3;

        // 3. shared vertices = used by more than one section; tree domain = all vertices
        var users = new Dictionary<int, HashSet<int>>();
        for (int s = 0; s < sections.Count; s++)
            foreach (int ti in sections[s])
                foreach (int v in new[] { tris[ti].A, tris[ti].B, tris[ti].C })
                    (users.TryGetValue(v, out var set) ? set : users[v] = new HashSet<int>()).Add(s);
        var (dmin, dmax) = Bounds(verts);
        var dext = Vector3.Max(dmax - dmin, new Vector3(1e-4f));

        var tree = new hknpCompressedMeshShapeTree
        {
            m_domain = Aabb(dmin, dmax),
            m_nodes = new(), m_sections = new(), m_primitives = new(), m_sharedVerticesIndex = new(),
            m_packedVertices = new(), m_sharedVertices = new(), m_primitiveDataRuns = new(),
        };
        var sharedSlot = new Dictionary<int, int>();
        ulong PackShared(Vector3 p)
        {
            var q = (p - dmin) / dext;
            ulong x = (ulong)Math.Clamp(MathF.Round(q.X * 0x1FFFFF), 0, 0x1FFFFF);
            ulong y = (ulong)Math.Clamp(MathF.Round(q.Y * 0x1FFFFF), 0, 0x1FFFFF);
            ulong z = (ulong)Math.Clamp(MathF.Round(q.Z * 0x3FFFFF), 0, 0x3FFFFF);
            return x | y << 21 | z << 42;
        }
        Vector3 UnpackShared(ulong v) => dmin + dext * new Vector3(
            (v & 0x1FFFFF) / (float)0x1FFFFF, ((v >> 21) & 0x1FFFFF) / (float)0x1FFFFF, ((v >> 42) & 0x3FFFFF) / (float)0x3FFFFF);

        var keyOfSource = new uint[source.Count];
        Array.Fill(keyOfSource, uint.MaxValue);
        var sectionBoxes = new List<(Vector3 Min, Vector3 Max)>();
        int bits = 0;
        while (((sections.Count - 1) << 8 | 0xFF) >= 1 << bits) bits++;

        for (int s = 0; s < sections.Count; s++)
        {
            var ids = sections[s];
            var used = ids.SelectMany(i => new[] { tris[i].A, tris[i].B, tris[i].C }).Distinct().ToList();
            // packed vertices only when the section box gives MaxStep precision; otherwise all go to the shared grid
            var (umin, umax) = Bounds(used.Select(v => verts[v]));
            var uext = umax - umin;
            bool precise = uext.X <= MaxStep * 2047 && uext.Y <= MaxStep * 2047 && uext.Z <= MaxStep * 1023;
            var packed = used.Where(v => precise && users[v].Count == 1).ToList();
            var shared = used.Where(v => !precise || users[v].Count > 1).ToList();

            // packed codec box = bounds of this section's own vertices
            var (pmin, pmax) = packed.Count > 0 ? Bounds(packed.Select(v => verts[v])) : (Vector3.Zero, Vector3.Zero);
            var scale = Vector3.Max(pmax - pmin, new Vector3(1e-6f)) / new Vector3(2047, 2047, 1023);
            var slot = new Dictionary<int, int>();
            var decoded = new List<Vector3>();
            uint firstPacked = (uint)tree.m_packedVertices.Count;
            foreach (int v in packed)
            {
                var q = (verts[v] - pmin) / scale;
                uint x = (uint)Math.Clamp(MathF.Round(q.X), 0, 2047), y = (uint)Math.Clamp(MathF.Round(q.Y), 0, 2047), z = (uint)Math.Clamp(MathF.Round(q.Z), 0, 1023);
                slot[v] = slot.Count;
                tree.m_packedVertices.Add(x | y << 11 | z << 22);
                decoded.Add(pmin + scale * new Vector3(x, y, z));
            }
            int firstSharedIndex = tree.m_sharedVerticesIndex.Count;
            foreach (int v in shared)
            {
                if (!sharedSlot.TryGetValue(v, out int g))
                {
                    if (tree.m_sharedVertices.Count == 0x10000) throw new SharedOverflow();
                    sharedSlot[v] = g = tree.m_sharedVertices.Count;
                    tree.m_sharedVertices.Add(PackShared(verts[v]));
                }
                slot[v] = slot.Count;
                tree.m_sharedVerticesIndex.Add((ushort)g);
                decoded.Add(UnpackShared(tree.m_sharedVertices[g]));
            }

            int firstPrim = tree.m_primitives.Count;
            var primBoxes = new List<(Vector3 Min, Vector3 Max)>();
            for (int p = 0; p < ids.Count; p++)
            {
                var t = tris[ids[p]];
                byte a = (byte)slot[t.A], b = (byte)slot[t.B], c = (byte)slot[t.C];
                tree.m_primitives.Add(new hkcdStaticMeshTreeBasePrimitive { m_indices_0 = a, m_indices_1 = b, m_indices_2 = c, m_indices_3 = c });
                primBoxes.Add(Bounds(new[] { decoded[a], decoded[b], decoded[c] }));
                keyOfSource[t.Source] = (uint)((s << 8 | p << 1) << (32 - bits)) | ((1u << (32 - bits)) - 1);
            }
            var (smin, smax) = Bounds(primBoxes.SelectMany(x => new[] { x.Min, x.Max }));
            sectionBoxes.Add((smin, smax));

            int run = tree.m_primitiveDataRuns.Count;
            tree.m_primitiveDataRuns.Add(new hknpCompressedMeshShapeTreeDataRun
            {
                m_value = new hknpCompressedMeshShapeTreeDataRunData { m_data = 0xFFFF }, m_index = 0, m_count = (byte)ids.Count,
            });
            var sec = new hkcdStaticMeshTreeBaseSection
            {
                m_domain = Aabb(smin, smax),
                m_nodes = BuildTree4(primBoxes, smin, smax),
                m_codecParms_0 = pmin.X, m_codecParms_1 = pmin.Y, m_codecParms_2 = pmin.Z,
                m_codecParms_3 = scale.X, m_codecParms_4 = scale.Y, m_codecParms_5 = scale.Z,
                m_firstPackedVertex = firstPacked,
                m_sharedVertices = new hkcdStaticMeshTreeBaseSectionSharedVertices { m_data = (uint)(firstSharedIndex << 8 | packed.Count) },
                m_primitives = new hkcdStaticMeshTreeBaseSectionPrimitives { m_data = (uint)(firstPrim << 8 | ids.Count) },
                m_dataRuns = new hkcdStaticMeshTreeBaseSectionDataRuns { m_data = (uint)(run << 8 | 1) },
                m_numPackedVertices = (byte)packed.Count,
                m_numSharedIndices = (byte)shared.Count,
            };
            tree.m_sections.Add(sec);
        }

        // 4. mesh tree over sections; each section records its leaf node
        var leafOf = new int[sections.Count];
        tree.m_nodes = BuildTree5(sectionBoxes, dmin, dmax, leafOf);
        for (int s = 0; s < sections.Count; s++) tree.m_sections[s].m_leafIndex = (ushort)leafOf[s];
        tree.m_bitsPerKey = bits;
        tree.m_numPrimitiveKeys = tris.Count;
        tree.m_maxKeyValue = (uint)((sections.Count - 1) << 8 | (sections[^1].Count - 1) << 1);

        // 5. fsnp material table: one group per material, its triangles in source order
        var groups = source.Select((t, i) => (t, i)).GroupBy(x => x.t.Material).OrderBy(g => g.Key).ToList();
        var param = new fsnpCustomMeshParameter
        {
            m_triangleDataArray = new(), m_primitiveDataArray = new(), m_vertexDataStride = 1, m_triangleDataStride = 0, m_version = 1048576,
        };
        var triData = new fsnpCustomMeshParameterTriangleData[source.Count];
        for (int g = 0; g < groups.Count; g++)
        {
            var local = new Dictionary<Vector3, uint>();
            uint L(Vector3 p) { if (!local.TryGetValue(p, out uint i)) local[p] = i = (uint)local.Count; return i; }
            uint n = 0;
            foreach (var (t, i) in groups[g])
                triData[i] = new fsnpCustomMeshParameterTriangleData
                {
                    m_primitiveDataIndex = (uint)g, m_triangleDataIndex = n++, m_vertexIndexA = L(t.A), m_vertexIndexB = L(t.B), m_vertexIndexC = L(t.C),
                };
            param.m_primitiveDataArray.Add(new fsnpCustomMeshParameterPrimitiveData
            {
                m_vertexData = new List<byte>(new byte[local.Count]), m_triangleData = new(), m_primitiveData = new(), m_materialNameData = (uint)groups[g].Key,
            });
        }
        param.m_triangleDataArray.AddRange(triData);

        int maxKey = (int)tree.m_maxKeyValue;
        return new fsnpCustomParamCompressedMeshShape
        {
            m_flags = 0x204, m_numShapeKeyBits = (byte)bits, m_dispatchType = default, m_convexRadius = 0.01f, m_userData = 0,
            m_edgeWeldingMap = new hknpSparseCompactMapunsignedshort { m_secondaryKeyMask = 0xFFFFFFFF, m_sencondaryKeyBits = 0, m_primaryKeyToIndex = new(), m_valueAndSecondaryKeys = new() },
            m_shapeTagCodecInfo = 0xFFFFFFFF,
            // every vanilla DS3 compressed mesh has a simdTree of exactly 2 empty nodes (inverted max-float boxes, data 0)
            m_data = new hknpCompressedMeshShapeData { m_meshTree = tree, m_simdTree = new hkcdSimdTree { m_nodes = new() { EmptySimdNode(), EmptySimdNode() } } },
            m_quadIsFlat = BitField((maxKey >> 1) + 1),
            m_triangleIsInterior = BitField(maxKey + 1),
            m_pParam = param,
            m_triangleIndexToShapeKey = keyOfSource.ToList(),
        };
    }

    static hkBitField BitField(int bits) => new()
    {
        m_storage = new hkBitFieldStoragehkArrayunsignedinthkContainerHeapAllocator { m_words = new List<uint>(new uint[(bits + 31) / 32]), m_numBits = bits },
    };

    // ---- trees -----------------------------------------------------------------------------------------------------

    sealed class BvhNode { public Vector3 Min, Max; public int Leaf = -1; public BvhNode? L, R; }

    static BvhNode Bvh(List<int> ids, IReadOnlyList<(Vector3 Min, Vector3 Max)> boxes)
    {
        var (min, max) = Bounds(ids.SelectMany(i => new[] { boxes[i].Min, boxes[i].Max }));
        if (ids.Count == 1) return new BvhNode { Min = min, Max = max, Leaf = ids[0] };
        var ext = max - min;
        int axis = ext.X >= ext.Y && ext.X >= ext.Z ? 0 : ext.Y >= ext.Z ? 1 : 2;
        ids.Sort((a, b) => ((boxes[a].Min + boxes[a].Max)[axis]).CompareTo((boxes[b].Min + boxes[b].Max)[axis]));
        int mid = ids.Count / 2;
        return new BvhNode { Min = min, Max = max, L = Bvh(ids.GetRange(0, mid), boxes), R = Bvh(ids.GetRange(mid, ids.Count - mid), boxes) };
    }

    static int Count(BvhNode n) => n.Leaf >= 0 ? 1 : 1 + Count(n.L!) + Count(n.R!);

    /// <summary>Child box nibbles against the parent box, rounded so the decoded box always contains the child.</summary>
    internal static (byte X, byte Y, byte Z, Vector3 Min, Vector3 Max) Quantize(Vector3 cmin, Vector3 cmax, Vector3 pmin, Vector3 pmax)
    {
        var ext = pmax - pmin;
        var b = new byte[3];
        Vector3 omin = default, omax = default;
        for (int a = 0; a < 3; a++)
        {
            float e = ext[a];
            int lo = 0, hi = 0;
            if (e > 0)
            {
                lo = Math.Clamp((int)MathF.Floor(MathF.Sqrt(Math.Max(0, cmin[a] - pmin[a]) / e * 226f)), 0, 15);
                hi = Math.Clamp((int)MathF.Floor(MathF.Sqrt(Math.Max(0, pmax[a] - cmax[a]) / e * 226f)), 0, 15);
                // float rounding: step back until the decoded box really contains the child
                while (lo > 0 && pmin[a] + lo * lo * e / 226f > cmin[a]) lo--;
                while (hi > 0 && pmax[a] - hi * hi * e / 226f < cmax[a]) hi--;
            }
            b[a] = (byte)(lo << 4 | hi);
            omin[a] = pmin[a] + lo * lo * e / 226f;
            omax[a] = pmax[a] - hi * hi * e / 226f;
        }
        return (b[0], b[1], b[2], omin, omax);
    }

    static List<hkcdStaticTreeCodec3Axis4> BuildTree4(List<(Vector3 Min, Vector3 Max)> prims, Vector3 dmin, Vector3 dmax)
    {
        var nodes = new List<hkcdStaticTreeCodec3Axis4>();
        if (prims.Count == 0) return nodes;
        Emit(Bvh(Enumerable.Range(0, prims.Count).ToList(), prims), dmin, dmax);
        return nodes;

        void Emit(BvhNode n, Vector3 pmin, Vector3 pmax)
        {
            var q = Quantize(n.Min, n.Max, pmin, pmax);
            var node = new hkcdStaticTreeCodec3Axis4 { m_xyz_0 = q.X, m_xyz_1 = q.Y, m_xyz_2 = q.Z };
            nodes.Add(node);
            if (n.Leaf >= 0) { node.m_data = (byte)(n.Leaf << 1); return; }
            node.m_data = (byte)(Count(n.L!) + 2);
            Emit(n.L!, q.Min, q.Max);
            Emit(n.R!, q.Min, q.Max);
        }
    }

    static List<hkcdStaticTreeCodec3Axis5> BuildTree5(List<(Vector3 Min, Vector3 Max)> sections, Vector3 dmin, Vector3 dmax, int[] leafOf)
    {
        var nodes = new List<hkcdStaticTreeCodec3Axis5>();
        Emit(Bvh(Enumerable.Range(0, sections.Count).ToList(), sections), dmin, dmax);
        return nodes;

        void Emit(BvhNode n, Vector3 pmin, Vector3 pmax)
        {
            var q = Quantize(n.Min, n.Max, pmin, pmax);
            var node = new hkcdStaticTreeCodec3Axis5 { m_xyz_0 = q.X, m_xyz_1 = q.Y, m_xyz_2 = q.Z };
            int at = nodes.Count;
            nodes.Add(node);
            int data;
            if (n.Leaf >= 0) { data = n.Leaf; leafOf[n.Leaf] = at; }
            else data = 0x8000 | (Count(n.L!) + 1) / 2; // internal: leaves in the left subtree; right child at i + 2*that
            node.m_hiData = (byte)(data >> 8);
            node.m_loData = (byte)data;
            if (n.Leaf >= 0) return;
            Emit(n.L!, q.Min, q.Max);
            Emit(n.R!, q.Min, q.Max);
        }
    }

    // ---- helpers ---------------------------------------------------------------------------------------------------

    static (Vector3 Min, Vector3 Max) Bounds(IEnumerable<Vector3> points)
    {
        Vector3 min = new(float.MaxValue), max = new(float.MinValue);
        foreach (var p in points) { min = Vector3.Min(min, p); max = Vector3.Max(max, p); }
        return (min, max);
    }

    static hkAabb Aabb(Vector3 min, Vector3 max) => new() { m_min = new Vector4(min, 0), m_max = new Vector4(max, 0) };
}
