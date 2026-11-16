using HKX2;
using SoulsFormats;
namespace BonfireHavok;
/// <summary>
/// nav-dump MAP OUTDIR: every navmesh of a vanilla DS3 map as "LNV3" files for analysis on the SoulsFormatsNEXT side
/// (NVA lives there): u32 verts, float3 each; u32 faces, per face u32 start edge, u16 edge count, i16 cluster; u32 edges,
/// per edge i32 a, i32 b, u32 opposite edge, u32 opposite face, u8 flags; u32 streaming sets, per set u32 this uid,
/// u32 opposite uid, u32 n, n x (face, edge, opposite face, opposite edge).
/// </summary>
public static class NavDump
{
    public static int Run(string map, string outDir)
    {
        string dir = Path.Combine(@"C:\Modding\BonfireCollection\data\ds3\map", map);
        Directory.CreateDirectory(outDir);
        int n = 0;
        foreach (var f in BND4.Read(Path.Combine(dir, $"{map}.nvmhktbnd.dcx")).Files)
        {
            var m = NavMesh.Get(Program.Read(f.Bytes.ToArray())).Mesh;
            using var w = new BinaryWriter(File.Create(Path.Combine(outDir, Path.GetFileNameWithoutExtension(f.Name) + ".lnv3")));
            w.Write(m.m_vertices.Count); foreach (var v in m.m_vertices) { w.Write(v.X); w.Write(v.Y); w.Write(v.Z); }
            w.Write(m.m_faces.Count); foreach (var fc in m.m_faces) { w.Write(fc.m_startEdgeIndex); w.Write((ushort)fc.m_numEdges); w.Write(fc.m_clusterIndex); }
            w.Write(m.m_edges.Count); foreach (var e in m.m_edges) { w.Write(e.m_a); w.Write(e.m_b); w.Write(e.m_oppositeEdge); w.Write(e.m_oppositeFace); w.Write(e.m_flags); }
            w.Write(m.m_streamingSets.Count);
            foreach (var s in m.m_streamingSets)
            {
                w.Write(s.m_thisUid); w.Write(s.m_oppositeUid); w.Write(s.m_meshConnections.Count);
                foreach (var c in s.m_meshConnections) { w.Write(c.m_faceIndex); w.Write(c.m_edgeIndex); w.Write(c.m_oppositeFaceIndex); w.Write(c.m_oppositeEdgeIndex); }
            }
            n++;
        }
        Console.WriteLine($"{map}: {n} navmeshes dumped to {outDir}");
        return 0;
    }
}
