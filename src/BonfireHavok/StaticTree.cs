using System.Numerics;
using HKX2;

namespace BonfireHavok;

/// <summary>
/// hkcdStaticTree decoding (the BVH over a compressed mesh's sections, 5-byte nodes, and the BVH inside each section
/// over its primitives, 4-byte nodes). Nodes are stored depth-first: the left child follows its parent; the right
/// child's offset is in the node data. Each node's box is quantized against its parent's box per axis with a nibble
/// pair (min from the high nibble, max from the low nibble) on a squared scale. The exact rules here are hypotheses
/// checked by <see cref="Check"/> against data the file already proves (section leafIndex and section domains).
/// </summary>
public static class StaticTree
{
    public readonly record struct Node(Vector3 Min, Vector3 Max, bool Leaf, int Value);

    public static Vector3 V3(Vector4 v) => new(v.X, v.Y, v.Z);

    /// <summary>Decodes a 5-byte-node tree depth-first. Returns node boxes by node index.</summary>
    public static Node[] Decode5(List<hkcdStaticTreeCodec3Axis5> nodes, hkAabb domain)
    {
        var result = new Node[nodes.Count];
        if (nodes.Count == 0) return result;
        Walk(0, V3(domain.m_min), V3(domain.m_max));
        return result;

        void Walk(int i, Vector3 pmin, Vector3 pmax)
        {
            var n = nodes[i];
            var (min, max) = Unpack(n.m_xyz_0, n.m_xyz_1, n.m_xyz_2, pmin, pmax);
            int data = (n.m_hiData & 0x7F) << 8 | n.m_loData;
            bool leaf = (n.m_hiData & 0x80) == 0;
            result[i] = new Node(min, max, leaf, data);
            if (leaf) return;
            if (i + 2 * data >= nodes.Count) throw new InvalidDataException($"tree5 node {i}: right child {i + 2 * data} of {nodes.Count}");
            Walk(i + 1, min, max);
            Walk(i + 2 * data, min, max);
        }
    }

    public static Node[] Decode4(List<hkcdStaticTreeCodec3Axis4> nodes, hkAabb domain)
    {
        var result = new Node[nodes.Count];
        if (nodes.Count == 0) return result;
        Walk(0, V3(domain.m_min), V3(domain.m_max));
        return result;

        void Walk(int i, Vector3 pmin, Vector3 pmax)
        {
            var n = nodes[i];
            var (min, max) = Unpack(n.m_xyz_0, n.m_xyz_1, n.m_xyz_2, pmin, pmax);
            // 4-byte nodes: even data = leaf (primitive index = data >> 1); odd data = internal with data = (left subtree
            // node count) + 2, so the right child is at i + data - 1.
            bool leaf = (n.m_data & 1) == 0;
            int data = leaf ? n.m_data >> 1 : n.m_data;
            result[i] = new Node(min, max, leaf, data);
            if (leaf) return;
            if (i + data - 1 >= nodes.Count) throw new InvalidDataException($"tree4 node {i}: data {n.m_data:x2} right child {i + data - 1} of {nodes.Count}");
            Walk(i + 1, min, max);
            Walk(i + data - 1, min, max);
        }
    }

    public static (Vector3, Vector3) Unpack(byte x, byte y, byte z, Vector3 pmin, Vector3 pmax)
    {
        var ext = pmax - pmin;
        Vector3 lo = new(x >> 4, y >> 4, z >> 4), hi = new(x & 15, y & 15, z & 15);
        const float k = 1f / 226f;
        return (pmin + lo * lo * ext * k, pmax - hi * hi * ext * k);
    }

    /// <summary>
    /// Verifies the decoding on one mesh: every section's leafIndex must be a leaf whose box contains the section's own
    /// domain, and every section tree's leaves must contain their primitive's triangles. Returns problem counts.
    /// </summary>
    public static (int Sections, int LeafBad, int BoxBad, int PrimLeaves, int PrimBad) Check(hknpCompressedMeshShapeData data, List<CompressedMesh.Tri> tris)
    {
        var tree = data.m_meshTree;
        var nodes = Decode5(tree.m_nodes, tree.m_domain);
        int leafBad = 0, boxBad = 0, primLeaves = 0, primBad = 0;
        const float eps = 0.05f;
        var bySection = tris.GroupBy(t => t.Section).ToDictionary(g => g.Key, g => g.ToList());
        for (int s = 0; s < tree.m_sections.Count; s++)
        {
            var sec = tree.m_sections[s];
            var n = sec.m_leafIndex < nodes.Length ? nodes[sec.m_leafIndex] : default;
            if (!n.Leaf || n.Value != s) leafBad++;
            if (!Contains(n.Min, n.Max, V3(sec.m_domain.m_min), V3(sec.m_domain.m_max), eps)) boxBad++;

            var snodes = Decode4(sec.m_nodes, sec.m_domain);
            if (!bySection.TryGetValue(s, out var stris)) continue;
            foreach (var sn in snodes.Where(x => x.Leaf))
            {
                primLeaves++;
                foreach (var t in stris.Where(t => t.Primitive == sn.Value))
                    if (!Contains(sn.Min, sn.Max, Vector3.Min(t.A, Vector3.Min(t.B, t.C)), Vector3.Max(t.A, Vector3.Max(t.B, t.C)), eps)) { primBad++; break; }
            }
        }
        return (tree.m_sections.Count, leafBad, boxBad, primLeaves, primBad);
    }

    static bool Contains(Vector3 omin, Vector3 omax, Vector3 imin, Vector3 imax, float eps) =>
        imin.X >= omin.X - eps && imin.Y >= omin.Y - eps && imin.Z >= omin.Z - eps &&
        imax.X <= omax.X + eps && imax.Y <= omax.Y + eps && imax.Z <= omax.Z + eps;
}
