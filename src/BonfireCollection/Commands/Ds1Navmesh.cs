using SoulsFormats;

namespace BonfireCollection.Commands;

/// <summary>
/// ds1-navmesh mAA_BB_00_00: DS1 navmeshes (the map's nvmbnd: one NVM per navmesh model) -> the neutral model
/// (data\model\mAA_BB\navmesh\NAME.nav). DS1 navmeshes are triangles with, per edge (1-2, 2-3, 3-1), the index of the
/// neighbouring triangle, AI flags and entity groups (door/gate triangles events switch). The neutral file keeps all of
/// it; "LNAV" v1, little-endian: u32 vertex count, float3 each; u32 triangle count, then per triangle 3 vertex indices,
/// 3 neighbour indices (-1 none), u32 flags; u32 entity count, per entity i32 id, u32 n, n triangle indices.
/// Check: every neighbour link is mutual and shares the edge's two vertices.
/// </summary>
public static class Ds1Navmesh
{
    public static int Run(string[] args)
    {
        string map = args[1];
        string path = Path.Combine(Ds1Collision.DsrMap, map, $"{map}.nvmbnd.dcx");
        var bnd = BND3.Read(path);
        int bad = 0, files = 0, tris = 0;
        var flags = new SortedDictionary<string, int>();
        foreach (var f in bnd.Files.Where(f => f.Name.EndsWith(".nvm", StringComparison.OrdinalIgnoreCase)))
        {
            var nvm = NVM.Read(f.Bytes);
            string name = Path.GetFileNameWithoutExtension(f.Name);
            for (int i = 0; i < nvm.Triangles.Count; i++)
            {
                var t = nvm.Triangles[i];
                int[] v = { t.VertexIndex1, t.VertexIndex2, t.VertexIndex3 };
                int[] n = { t.EdgeIndex1, t.EdgeIndex2, t.EdgeIndex3 };
                for (int k = 0; k < 3; k++)
                {
                    if (n[k] < 0) continue;
                    int a = v[k], b = v[(k + 1) % 3];
                    var o = nvm.Triangles[n[k]];
                    int[] ov = { o.VertexIndex1, o.VertexIndex2, o.VertexIndex3 };
                    int[] on = { o.EdgeIndex1, o.EdgeIndex2, o.EdgeIndex3 };
                    bool shares = ov.Contains(a) && ov.Contains(b);
                    bool mutual = on.Contains(i);
                    if (!shares || !mutual) bad++;
                }
                foreach (NVM.TriangleFlags fl in Enum.GetValues<NVM.TriangleFlags>())
                    if (fl != NVM.TriangleFlags.NONE && t.Flags.HasFlag(fl)) flags[fl.ToString()] = flags.GetValueOrDefault(fl.ToString()) + 1;
            }
            string outPath = Path.Combine(Ds1Collision.ModelDir, map, "navmesh", name + ".nav");
            Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
            using (var w = new BinaryWriter(File.Create(outPath)))
            {
                w.Write("LNAV"u8); w.Write(1);
                w.Write(nvm.Vertices.Count);
                foreach (var v in nvm.Vertices) { w.Write(v.X); w.Write(v.Y); w.Write(v.Z); }
                w.Write(nvm.Triangles.Count);
                foreach (var t in nvm.Triangles)
                {
                    w.Write(t.VertexIndex1); w.Write(t.VertexIndex2); w.Write(t.VertexIndex3);
                    w.Write(t.EdgeIndex1); w.Write(t.EdgeIndex2); w.Write(t.EdgeIndex3);
                    w.Write((uint)t.Flags);
                }
                w.Write(nvm.Entities.Count);
                foreach (var e in nvm.Entities) { w.Write(e.EntityID); w.Write(e.TriangleIndices.Count); foreach (int ti in e.TriangleIndices) w.Write(ti); }
            }
            files++; tris += nvm.Triangles.Count;
        }
        Console.WriteLine($"{map}: {files} navmeshes, {tris:N0} triangles, flags {string.Join(" ", flags.Select(f => $"{f.Key}:{f.Value}"))}; broken neighbour links {bad} -> {Path.Combine(Ds1Collision.ModelDir, map, "navmesh")}");
        return bad > 0 ? 2 : 0;
    }
}
