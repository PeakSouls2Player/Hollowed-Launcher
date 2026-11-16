using System.Numerics;
using HKX2;

namespace BonfireHavok;

/// <summary>
/// Builds a DS3 navmesh file (hkaiNavMesh + face AABB tree + cluster graph) from convex polygons, following the
/// vanilla layout NavMesh.Check verifies: faces own consecutive half-edges (edge k goes from vertex k to k+1, flag 4),
/// opposite links pair edges with reversed endpoints (0xFFFFFFFF on a boundary), faceData/edgeData stride 1 (zero),
/// the face tree uses 6-byte nodes, and faces are grouped into clusters of connected faces (vanilla averages about
/// 15 faces) whose graph nodes sit at the cluster's vertex average, linked to touching clusters with a cost equal to
/// the straight-line distance (stored as a Havok half: the top 16 bits of a float).
/// </summary>
public static class NavMeshBuilder
{
    public sealed record Polygon(Vector3[] Points, int FaceData = 0);

    const int ClusterSize = 15;

    /// <summary>Polygons given by position: vertices at the same position are welded, so touching faces link up.</summary>
    public static hkRootLevelContainer Build(IReadOnlyList<Polygon> polys)
    {
        var verts = new List<Vector3>();
        var index = new Dictionary<Vector3, int>();
        int V(Vector3 p) { if (!index.TryGetValue(p, out int i)) { index[p] = i = verts.Count; verts.Add(p); } return i; }
        var faceVerts = polys.Select(p => p.Points.Select(V).ToArray()).ToList();
        return Build(verts, faceVerts, polys.Select(p => p.FaceData).ToList());
    }

    /// <summary>
    /// Polygons given by vertex index: only edges over the same two vertex indices link, so a source can keep two
    /// faces apart by giving them separate vertices at the same position (vanilla does this at drops and walls).
    /// </summary>
    /// <param name="opposite">Optional explicit links: for each edge (faces in order, edge k from vertex k), the index of
    /// its opposite edge or -1. When null, edges over the same two vertex indices (reversed) are linked.</param>
    public static hkRootLevelContainer Build(List<Vector3> verts, List<int[]> faceVerts, List<int> faceData, IReadOnlyList<int>? opposite = null)
    {

        var mesh = new hkaiNavMesh
        {
            m_faces = new(), m_edges = new(), m_vertices = new(), m_streamingSets = new(), m_faceData = new(), m_edgeData = new(),
            m_faceDataStriding = 1, m_edgeDataStriding = 1, m_flags = 0, m_erosionRadius = 0, m_userData = 0,
        };
        var edgeAt = new Dictionary<(int A, int B), int>();
        for (int f = 0; f < faceVerts.Count; f++)
        {
            var fv = faceVerts[f];
            mesh.m_faces.Add(new hkaiNavMeshFace
            {
                m_startEdgeIndex = mesh.m_edges.Count, m_startUserEdgeIndex = -1, m_numEdges = (short)fv.Length, m_numUserEdges = 0, m_padding = 0,
            });
            mesh.m_faceData.Add(faceData[f]);
            for (int k = 0; k < fv.Length; k++)
            {
                int a = fv[k], b = fv[(k + 1) % fv.Length];
                edgeAt[(a, b)] = mesh.m_edges.Count;
                mesh.m_edges.Add(new hkaiNavMeshEdge { m_a = a, m_b = b, m_oppositeEdge = uint.MaxValue, m_oppositeFace = uint.MaxValue, m_flags = 4, m_userEdgeCost = 0 });
                mesh.m_edgeData.Add(0);
            }
        }
        var faceOfEdge = new int[mesh.m_edges.Count];
        for (int f = 0; f < mesh.m_faces.Count; f++)
            for (int k = 0; k < mesh.m_faces[f].m_numEdges; k++) faceOfEdge[mesh.m_faces[f].m_startEdgeIndex + k] = f;
        if (opposite != null)
        {
            for (int e = 0; e < mesh.m_edges.Count; e++)
                if (opposite[e] >= 0)
                {
                    mesh.m_edges[e].m_oppositeEdge = (uint)opposite[e];
                    mesh.m_edges[e].m_oppositeFace = (uint)faceOfEdge[opposite[e]];
                }
        }
        else
            foreach (var ((a, b), e) in edgeAt)
                if (edgeAt.TryGetValue((b, a), out int o))
                {
                    mesh.m_edges[e].m_oppositeEdge = (uint)o;
                    mesh.m_edges[e].m_oppositeFace = (uint)faceOfEdge[o];
                }
        mesh.m_vertices.AddRange(verts.Select(v => new Vector4(v, 1)));
        var (min, max) = Bounds(verts);
        mesh.m_aabb = new hkAabb { m_min = new Vector4(min, 0), m_max = new Vector4(max, 0) };

        // clusters: breadth-first growth over face adjacency
        var neighbours = Enumerable.Range(0, mesh.m_faces.Count).Select(f =>
            Enumerable.Range(mesh.m_faces[f].m_startEdgeIndex, mesh.m_faces[f].m_numEdges)
                .Where(e => mesh.m_edges[e].m_oppositeFace != uint.MaxValue).Select(e => (int)mesh.m_edges[e].m_oppositeFace).Distinct().ToArray()).ToArray();
        var cluster = Enumerable.Repeat(-1, mesh.m_faces.Count).ToArray();
        int clusters = 0;
        for (int seed = 0; seed < cluster.Length; seed++)
        {
            if (cluster[seed] >= 0) continue;
            var queue = new Queue<int>();
            queue.Enqueue(seed); cluster[seed] = clusters;
            int size = 1;
            while (queue.Count > 0 && size < ClusterSize)
                foreach (int n in neighbours[queue.Dequeue()])
                    if (cluster[n] < 0 && size < ClusterSize) { cluster[n] = clusters; size++; queue.Enqueue(n); }
            clusters++;
        }
        for (int f = 0; f < cluster.Length; f++) mesh.m_faces[f].m_clusterIndex = (short)cluster[f];

        var graph = new hkaiDirectedGraphExplicitCost
        {
            m_positions = new(), m_nodes = new(), m_edges = new(), m_nodeData = new(), m_edgeData = new(), m_nodeDataStriding = 0, m_edgeDataStriding = 0, m_streamingSets = new(),
        };
        for (int c = 0; c < clusters; c++)
        {
            var pts = Enumerable.Range(0, cluster.Length).Where(f => cluster[f] == c).SelectMany(f => faceVerts[f]).Select(v => verts[v]).ToList();
            graph.m_positions.Add(new Vector4(pts.Aggregate(Vector3.Zero, (a, b) => a + b) / pts.Count, 1));
        }
        for (int c = 0; c < clusters; c++)
        {
            var targets = Enumerable.Range(0, cluster.Length).Where(f => cluster[f] == c)
                .SelectMany(f => neighbours[f]).Select(n => cluster[n]).Where(t => t != c).Distinct().Order().ToList();
            graph.m_nodes.Add(new hkaiDirectedGraphExplicitCostNode { m_startEdgeIndex = graph.m_edges.Count, m_numEdges = targets.Count });
            foreach (int t in targets)
                graph.m_edges.Add(new hkaiDirectedGraphExplicitCostEdge
                {
                    m_cost = HkHalf(Vector3.Distance(NavMesh.V3(graph.m_positions[c]), NavMesh.V3(graph.m_positions[t]))), m_flags = 0, m_target = (uint)t,
                });
        }

        var tree = new hkcdStaticAabbTree
        {
            m_treePtr = new hkcdStaticTreeDefaultTreeStorage6 { m_domain = mesh.m_aabb, m_nodes = BuildTree6(faceVerts.Select(fv => Bounds(fv.Select(v => verts[v]))).ToList(), min, max) },
        };

        return new hkRootLevelContainer
        {
            m_namedVariants = new()
            {
                new hkRootLevelContainerNamedVariant { m_name = "hkaiNavMesh", m_className = "hkaiNavMesh", m_variant = mesh },
                new hkRootLevelContainerNamedVariant { m_name = "hkcdStaticAabbTree", m_className = "hkcdStaticAabbTree", m_variant = tree },
                new hkRootLevelContainerNamedVariant { m_name = "hkaiDirectedGraphExplicitCost", m_className = "hkaiDirectedGraphExplicitCost", m_variant = graph },
            },
        };
    }

    /// <summary>Havok half: the top 16 bits of the IEEE float.</summary>
    public static short HkHalf(float f) => (short)(BitConverter.SingleToInt32Bits(f) >> 16);
    public static float FromHkHalf(short h) => BitConverter.Int32BitsToSingle(h << 16);

    static List<hkcdStaticTreeCodec3Axis6> BuildTree6(List<(Vector3 Min, Vector3 Max)> boxes, Vector3 dmin, Vector3 dmax)
    {
        var nodes = new List<hkcdStaticTreeCodec3Axis6>();
        if (boxes.Count == 0) return nodes;
        Emit(Enumerable.Range(0, boxes.Count).ToList(), dmin, dmax);
        return nodes;

        void Emit(List<int> ids, Vector3 pmin, Vector3 pmax)
        {
            var (min, max) = Bounds(ids.SelectMany(i => new[] { boxes[i].Min, boxes[i].Max }));
            var q = CollisionBuilder.Quantize(min, max, pmin, pmax);
            var node = new hkcdStaticTreeCodec3Axis6 { m_xyz_0 = q.X, m_xyz_1 = q.Y, m_xyz_2 = q.Z };
            nodes.Add(node);
            if (ids.Count == 1)
            {
                node.m_hiData = (byte)(ids[0] >> 16);
                node.m_loData = (ushort)ids[0];
                return;
            }
            var ext = max - min;
            int axis = ext.X >= ext.Y && ext.X >= ext.Z ? 0 : ext.Y >= ext.Z ? 1 : 2;
            ids.Sort((a, b) => (boxes[a].Min + boxes[a].Max)[axis].CompareTo((boxes[b].Min + boxes[b].Max)[axis]));
            int mid = ids.Count / 2;
            node.m_hiData = (byte)(0x80 | mid >> 16);
            node.m_loData = (ushort)mid;
            Emit(ids.GetRange(0, mid), q.Min, q.Max);
            Emit(ids.GetRange(mid, ids.Count - mid), q.Min, q.Max);
        }
    }

    static (Vector3 Min, Vector3 Max) Bounds(IEnumerable<Vector3> points)
    {
        Vector3 min = new(float.MaxValue), max = new(float.MinValue);
        foreach (var p in points) { min = Vector3.Min(min, p); max = Vector3.Max(max, p); }
        return (min, max);
    }
}
