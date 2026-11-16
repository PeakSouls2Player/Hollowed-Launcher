using HKX2;
namespace BonfireHavok;
/// <summary>obj-shapes: classes used by vanilla DS3 object physics hkx (all objbnds), with counts.</summary>
public static class ObjShapes
{
    public static void Box()
    {
        foreach (var path in Directory.GetFiles(@"C:\Modding\BonfireCollection\data\ds3\obj", "*.objbnd.dcx"))
            foreach (var f in SoulsFormats.BND4.Read(path).Files.Where(f => f.Name.EndsWith(".hkx", StringComparison.OrdinalIgnoreCase)))
            {
                if (Program.Read(f.Bytes.ToArray()) is not hkRootLevelContainer root || root.m_namedVariants == null || root.m_namedVariants.Count == 0 || root.m_namedVariants[0].m_variant is not hknpPhysicsSceneData sc) continue;
                foreach (var body in sc.m_systemDatas.Where(s => s?.m_bodyCinfos != null).SelectMany(s => s.m_bodyCinfos))
                    if (body?.m_shape is hknpConvexPolytopeShape p && p.m_vertices?.Count > 0 && p.m_faces?.Count == 6)
                    {
                        Console.WriteLine($"{Path.GetFileName(path)} body {body.m_name}: flags {p.m_flags:x} keyBits {p.m_numShapeKeyBits} dispatch {p.m_dispatchType} radius {p.m_convexRadius} user {p.m_userData} props {p.m_properties?.m_entries.Count}");
                        foreach (var v in p.m_vertices) Console.WriteLine($"   v {v.X:F4} {v.Y:F4} {v.Z:F4} w=0x{BitConverter.SingleToInt32Bits(v.W):x8}");
                        foreach (var pl in p.m_planes) Console.WriteLine($"   plane {pl}");
                        Console.WriteLine("   faces " + string.Join(" ", p.m_faces.Select(fc => $"[{fc.m_firstIndex}+{fc.m_numIndices} a{fc.m_minHalfAngle}]")) + "  indices " + string.Join(",", p.m_indices));
                        var mp = p.m_properties?.m_entries.FirstOrDefault()?.m_object as hknpShapeMassProperties;
                        Console.WriteLine($"   body motion {body.m_motionId} material {body.m_materialId} filter {body.m_collisionFilterInfo:x} flags {body.m_flags:x} quality {body.m_qualityId}");
                        return;
                    }
            }
    }

    public static void Run()
    {
        var counts = new SortedDictionary<string, int>(); int files = 0, bad = 0;
        foreach (var path in Directory.GetFiles(@"C:\Modding\BonfireCollection\data\ds3\obj", "*.objbnd.dcx"))
            foreach (var f in SoulsFormats.BND4.Read(path).Files.Where(f => f.Name.EndsWith(".hkx", StringComparison.OrdinalIgnoreCase)))
            {
                files++;
                try
                {
                    var seen = new HashSet<object>(ReferenceEqualityComparer.Instance); var st = new Stack<object>(); st.Push(Program.Read(f.Bytes.ToArray()));
                    while (st.Count > 0) { var o = st.Pop(); if (!seen.Add(o)) continue; counts[o.GetType().Name] = counts.GetValueOrDefault(o.GetType().Name) + 1;
                        foreach (var fi in o.GetType().GetFields()) { var v = fi.GetValue(o); if (v is IHavokObject) st.Push(v); else if (v is System.Collections.IList l && v is not string) foreach (var x in l) if (x is IHavokObject) st.Push(x); } }
                }
                catch { bad++; }
            }
        Console.WriteLine($"{files} object hkx, {bad} unreadable");
        foreach (var (k, v) in counts.Where(c => c.Key.StartsWith("hknp") || c.Key.StartsWith("fsnp") || c.Key.Contains("Constraint") || c.Key.StartsWith("hka")).OrderByDescending(c => c.Value)) Console.WriteLine($"  {k}: {v}");
    }
}
