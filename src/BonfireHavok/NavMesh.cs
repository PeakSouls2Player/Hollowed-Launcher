using System.Numerics;
using HKX2;

namespace BonfireHavok;

/// <summary>
/// DS3 navmesh files (nvmhktbnd entries) hold four root objects: hkaiNavMesh (convex polygon faces over shared
/// vertices; each face owns a run of half-edges with links to the opposite face/edge, 0xFFFFFFFF on a boundary),
/// hkcdStaticAabbTree (a 6-byte-node BVH over the faces, same scheme as the collision mesh tree), and
/// hkaiDirectedGraphExplicitCost (the cluster graph: one node per face cluster, at a position, with edges to
/// neighbouring clusters and half-float costs), optionally hkaiUserEdgeSetupArray.
/// This reads them and checks the invariants a builder has to reproduce.
/// </summary>
public static class NavMesh
{
    public sealed record Parts(hkaiNavMesh Mesh, hkcdStaticAabbTree? Tree, hkaiDirectedGraphExplicitCost? Graph, hkRootLevelContainer Root);

    public static Parts Get(IHavokObject root)
    {
        var rlc = (hkRootLevelContainer)root;
        return new Parts(
            rlc.m_namedVariants.Select(v => v.m_variant).OfType<hkaiNavMesh>().First(),
            rlc.m_namedVariants.Select(v => v.m_variant).OfType<hkcdStaticAabbTree>().FirstOrDefault(),
            rlc.m_namedVariants.Select(v => v.m_variant).OfType<hkaiDirectedGraphExplicitCost>().FirstOrDefault(),
            rlc);
    }

    public static Vector3 V3(Vector4 v) => new(v.X, v.Y, v.Z);

    /// <summary>The polygon (vertex indices, in edge order) of every face.</summary>
    public static List<int[]> Faces(hkaiNavMesh m) =>
        m.m_faces.Select(f => Enumerable.Range(f.m_startEdgeIndex, f.m_numEdges).Select(e => m.m_edges[e].m_a).ToArray()).ToList();

    /// <summary>Decodes the 6-byte-node face tree (internal: hiData bit 7 set, loData = leaves in the left subtree,
    /// right child at i + 2 * that; leaf: (hiData &lt;&lt; 16 | loData) = face index).</summary>
    public static StaticTree.Node[] DecodeTree(hkcdStaticAabbTree t)
    {
        var nodes = t.m_treePtr.m_nodes;
        var result = new StaticTree.Node[nodes.Count];
        if (nodes.Count == 0) return result;
        Walk(0, V3(t.m_treePtr.m_domain.m_min), V3(t.m_treePtr.m_domain.m_max));
        return result;

        void Walk(int i, Vector3 pmin, Vector3 pmax)
        {
            var n = nodes[i];
            var (min, max) = StaticTree.Unpack(n.m_xyz_0, n.m_xyz_1, n.m_xyz_2, pmin, pmax);
            bool leaf = (n.m_hiData & 0x80) == 0;
            int data = (n.m_hiData & 0x7F) << 16 | n.m_loData;
            result[i] = new StaticTree.Node(min, max, leaf, data);
            if (leaf) return;
            if (i + 2 * data >= nodes.Count) throw new InvalidDataException($"tree6 node {i}: right child {i + 2 * data} of {nodes.Count}");
            Walk(i + 1, min, max);
            Walk(i + 2 * data, min, max);
        }
    }

    /// <summary>Invariant check: returns a list of problems (empty when the file is consistent).</summary>
    public static List<string> Check(Parts p)
    {
        var problems = new List<string>();
        var m = p.Mesh;
        int edgeSum = m.m_faces.Sum(f => (int)f.m_numEdges);
        if (edgeSum != m.m_edges.Count) problems.Add($"edges {m.m_edges.Count} != sum of face edges {edgeSum}");
        int boundary = 0, badOpp = 0, nonConvex = 0;
        for (int fi = 0; fi < m.m_faces.Count; fi++)
        {
            var f = m.m_faces[fi];
            for (int k = 0; k < f.m_numEdges; k++)
            {
                var e = m.m_edges[f.m_startEdgeIndex + k];
                var next = m.m_edges[f.m_startEdgeIndex + (k + 1) % f.m_numEdges];
                if (e.m_b != next.m_a) badOpp++;
                if (e.m_oppositeEdge == uint.MaxValue) { boundary++; continue; }
                var o = m.m_edges[(int)e.m_oppositeEdge];
                var of = m.m_faces[(int)e.m_oppositeFace];
                if (o.m_a != e.m_b || o.m_b != e.m_a || o.m_oppositeEdge != (uint)(f.m_startEdgeIndex + k) || o.m_oppositeFace != (uint)fi
                    || e.m_oppositeEdge < of.m_startEdgeIndex || e.m_oppositeEdge >= of.m_startEdgeIndex + of.m_numEdges) badOpp++;
            }
            // convex and wound consistently (counter-clockwise seen from above, Y up)
            var poly = Enumerable.Range(f.m_startEdgeIndex, f.m_numEdges).Select(e => V3(m.m_vertices[m.m_edges[e].m_a])).ToArray();
            var normal = Vector3.Zero;
            for (int k = 0; k < poly.Length; k++) normal += Vector3.Cross(poly[k], poly[(k + 1) % poly.Length]);
            for (int k = 0; k < poly.Length; k++)
            {
                var a = poly[k]; var b = poly[(k + 1) % poly.Length]; var c = poly[(k + 2) % poly.Length];
                if (Vector3.Dot(Vector3.Cross(b - a, c - b), normal) < -1e-4f) { nonConvex++; break; }
            }
        }
        if (badOpp > 0) problems.Add($"{badOpp} edges with broken chain/opposite links");
        if (nonConvex > 0) problems.Add($"{nonConvex} non-convex faces");

        if (p.Tree != null)
        {
            var nodes = DecodeTree(p.Tree);
            var leaves = nodes.Where(n => n.Leaf).ToList();
            if (leaves.Count != m.m_faces.Count || leaves.Select(n => n.Value).Distinct().Count() != m.m_faces.Count)
                problems.Add($"tree has {leaves.Count} leaves for {m.m_faces.Count} faces");
            int boxBad = 0;
            foreach (var n in leaves.Where(n => n.Value < m.m_faces.Count))
            {
                var f = m.m_faces[n.Value];
                foreach (int e in Enumerable.Range(f.m_startEdgeIndex, f.m_numEdges))
                {
                    var v = V3(m.m_vertices[m.m_edges[e].m_a]);
                    if (v.X < n.Min.X - 0.05f || v.Y < n.Min.Y - 0.05f || v.Z < n.Min.Z - 0.05f || v.X > n.Max.X + 0.05f || v.Y > n.Max.Y + 0.05f || v.Z > n.Max.Z + 0.05f) { boxBad++; break; }
                }
            }
            if (boxBad > 0) problems.Add($"{boxBad} tree leaves don't contain their face");
        }

        if (p.Graph != null && m.m_faces.Count > 0)
        {
            int clusters = m.m_faces.Max(f => (int)f.m_clusterIndex) + 1;
            if (p.Graph.m_nodes.Count != clusters) problems.Add($"graph has {p.Graph.m_nodes.Count} nodes for {clusters} clusters");
        }
        return problems;
    }
}
