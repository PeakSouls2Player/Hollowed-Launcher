using HKX2;
namespace BonfireHavok;
public static class ObjBox
{
    public static void Run(int want)
    {
        int found = 0;
        foreach (var path in Directory.GetFiles(@"C:\Modding\BonfireCollection\data\ds3\obj", "*.objbnd.dcx"))
            foreach (var f in SoulsFormats.BND4.Read(path).Files.Where(f => f.Name.EndsWith(".hkx", StringComparison.OrdinalIgnoreCase)))
            {
                var seen = new HashSet<object>(ReferenceEqualityComparer.Instance); var st = new Stack<object>(); st.Push(Program.Read(f.Bytes.ToArray()));
                while (st.Count > 0)
                {
                    var o = st.Pop(); if (!seen.Add(o)) continue;
                    if (o is hknpBodyCinfo body && body.m_shape is hknpConvexPolytopeShape p && found++ == want)
                    {
                        Console.WriteLine($"nulls: verts {p.m_vertices == null} planes {p.m_planes == null} faces {p.m_faces == null} indices {p.m_indices == null}");
                        foreach (var fi in p.GetType().GetFields()) Console.WriteLine($"   field {fi.Name} = {fi.GetValue(p)}");
                        Console.WriteLine($"{Path.GetFileName(path)} body '{body.m_name}': verts {p.m_vertices?.Count} planes {p.m_planes.Count} faces {p.m_faces.Count} indices {p.m_indices.Count}; flags {p.m_flags:x} keyBits {p.m_numShapeKeyBits} dispatch {p.m_dispatchType} radius {p.m_convexRadius} props {p.m_properties?.m_entries?.Count}");
                        foreach (var v in p.m_vertices) Console.WriteLine($"   v {v.X:F4} {v.Y:F4} {v.Z:F4} w=0x{BitConverter.SingleToInt32Bits(v.W):x8}");
                        foreach (var pl in p.m_planes) Console.WriteLine($"   plane {pl.X:F4} {pl.Y:F4} {pl.Z:F4} {pl.W:F4}");
                        Console.WriteLine("   faces " + string.Join(" ", p.m_faces.Select(fc => $"[{fc.m_firstIndex}+{fc.m_numIndices} a{fc.m_minHalfAngle}]")) + "  indices " + string.Join(",", p.m_indices));
                        Console.WriteLine($"   body motion {body.m_motionId} material {body.m_materialId} filter 0x{body.m_collisionFilterInfo:x} flags 0x{body.m_flags:x} quality {body.m_qualityId} pos {body.m_position}");
                        if (p.m_properties?.m_entries?.FirstOrDefault()?.m_object is hknpShapeMassProperties mp) Console.WriteLine($"   mass props key {p.m_properties.m_entries[0].m_key}: present");
                        return;
                    }
                    foreach (var fi in o.GetType().GetFields()) { var v = fi.GetValue(o); if (v is IHavokObject) st.Push(v); else if (v is System.Collections.IList l && v is not string) foreach (var x in l) if (x is IHavokObject) st.Push(x); }
                }
            }
    }
}
