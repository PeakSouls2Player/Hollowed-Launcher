namespace BonfireHavok;
public static class ProbeGraph
{
    public static void Run(string nvmbnd)
    {
        var f = SoulsFormats.BND4.Read(nvmbnd).Files[0];
        var raw = f.Bytes;
        var p = NavMesh.Get(Program.Read((SoulsFormats.DCX.Is(raw) ? SoulsFormats.DCX.Decompress(raw) : raw).ToArray()));
        var m = p.Mesh; var g = p.Graph!;
        for (int c = 0; c < g.m_nodes.Count; c++)
        {
            var faces = Enumerable.Range(0, m.m_faces.Count).Where(i => m.m_faces[i].m_clusterIndex == c).ToList();
            var verts = faces.SelectMany(i => Enumerable.Range(m.m_faces[i].m_startEdgeIndex, m.m_faces[i].m_numEdges).Select(e => NavMesh.V3(m.m_vertices[m.m_edges[e].m_a]))).ToList();
            var centroid = verts.Aggregate(System.Numerics.Vector3.Zero, (a, b) => a + b) / verts.Count;
            var n = g.m_nodes[c];
            Console.WriteLine($"cluster {c}: faces {faces.Count} pos {g.m_positions[c]} vertex-avg {centroid}  edges: " + string.Join(", ", g.m_edges.Skip(n.m_startEdgeIndex).Take(n.m_numEdges).Select(e => $"->{e.m_target} cost {(float)BitConverter.Int16BitsToHalf(e.m_cost):F3} dist {System.Numerics.Vector3.Distance(NavMesh.V3(g.m_positions[c]), NavMesh.V3(g.m_positions[(int)e.m_target])):F3}")));
        }
    }
}
