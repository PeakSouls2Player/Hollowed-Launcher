using HKX2;
using SoulsFormats;
namespace BonfireHavok;
public static class Probe
{
    public static void Mirror(string behbnd)
    {
        foreach (var f in BND4.Read(behbnd).Files.Where(f => f.Name.EndsWith(".hkx", StringComparison.OrdinalIgnoreCase)))
        {
            var bytes = (DCX.Is(f.Bytes) ? DCX.Decompress(f.Bytes) : f.Bytes).ToArray();
            var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
            void Walk(object o, string path)
            {
                if (o == null || !seen.Add(o)) return;
                if (o is hkbMirroredSkeletonInfo m)
                {
                    foreach (var fi in m.GetType().GetFields()) { var v = fi.GetValue(m); Console.WriteLine($"{path}.{fi.Name} = {(v is System.Collections.ICollection c ? $"count {c.Count}" : v)}"); }
                    return;
                }
                if (o is IHavokObject)
                    foreach (var fi in o.GetType().GetFields())
                    {
                        var v = fi.GetValue(o);
                        if (v is IHavokObject) Walk(v, path + "." + fi.Name);
                        else if (v is System.Collections.IEnumerable e && v is not string) { int i = 0; foreach (var x in e) if (x is IHavokObject) Walk(x, $"{path}.{fi.Name}[{i++}]"); }
                    }
            }
            Walk(Program.Read(bytes), Path.GetFileName(f.Name));
        }
    }
}

    public static class ProbeTypes
    {
        public static void Dump(params string[] names)
        {
            var asm = typeof(HKX2.hkRootLevelContainer).Assembly;
            var todo = new Queue<Type>(names.Select(n => asm.GetType("HKX2." + n)!));
            var done = new HashSet<Type>();
            while (todo.Count > 0)
            {
                var t = todo.Dequeue();
                if (t == null || !done.Add(t)) continue;
                Console.WriteLine($"{t.Name} : {t.BaseType?.Name}");
                foreach (var f in t.GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.DeclaredOnly))
                {
                    Console.WriteLine($"    {f.Name} : {Pretty(f.FieldType)}");
                    var ft = f.FieldType.IsGenericType ? f.FieldType.GetGenericArguments()[0] : f.FieldType;
                    if (ft.Namespace == "HKX2" && !ft.IsEnum) todo.Enqueue(ft);
                }
                if (t.BaseType?.Namespace == "HKX2") todo.Enqueue(t.BaseType);
            }
        }
        static string Pretty(Type t) => t.IsGenericType ? $"{t.Name.Split('`')[0]}<{string.Join(",", t.GetGenericArguments().Select(Pretty))}>" : t.Name;
    }

public static class ProbeSections
{
    public static void Run(string bhd)
    {
        var f = SoulsFormats.BXF4.Read(bhd, Path.ChangeExtension(bhd, ".hkxbdt")).Files[0];
        var raw = f.Bytes;
        var root = Program.Read((SoulsFormats.DCX.Is(raw) ? SoulsFormats.DCX.Decompress(raw) : raw).ToArray());
        foreach (var (body, _, _, shape) in CompressedMesh.Shapes(root))
        {
            var t = shape.m_data.m_meshTree;
            Console.WriteLine($"{f.Name} {body}: sections {t.m_sections.Count} prims {t.m_primitives.Count} packed {t.m_packedVertices.Count} shared {t.m_sharedVertices.Count} sharedIdx {t.m_sharedVerticesIndex.Count} runs {t.m_primitiveDataRuns.Count} keys {shape.m_triangleIndexToShapeKey.Count} numPrimKeys {t.m_numPrimitiveKeys} bitsPerKey {t.m_bitsPerKey}");
            foreach (var s in t.m_sections.Take(6))
                Console.WriteLine($"  fpv {s.m_firstPackedVertex} npv {s.m_numPackedVertices} nsi {s.m_numSharedIndices} shared {s.m_sharedVertices.m_data:x8} prims {s.m_primitives.m_data:x8} runs {s.m_dataRuns.m_data:x8} leaf {s.m_leafIndex} page {s.m_page} flags {s.m_flags}");
            foreach (int k in new[] { 241, 242, 243 }) { var sk = t.m_sections[k]; int f0 = (int)(sk.m_primitives.m_data >> 8), n0 = (int)(sk.m_primitives.m_data & 0xFF); Console.WriteLine($"sec {k}: npv {sk.m_numPackedVertices} nsi {sk.m_numSharedIndices} shared {sk.m_sharedVertices.m_data:x} prims {f0}+{n0} flags {sk.m_flags} page {sk.m_page} layer {sk.m_layerData} unused {sk.m_unusedData}"); Console.WriteLine("   " + string.Join(" ", t.m_primitives.Skip(f0).Take(n0).Where(pr => Math.Max(Math.Max(pr.m_indices_0, pr.m_indices_1), Math.Max(pr.m_indices_2, pr.m_indices_3)) >= sk.m_numPackedVertices + sk.m_numSharedIndices).Select(pr => $"[{pr.m_indices_0},{pr.m_indices_1},{pr.m_indices_2},{pr.m_indices_3}]"))); }
            Console.WriteLine($"numShapeKeyBits {shape.m_numShapeKeyBits} keys: " + string.Join(" ", shape.m_triangleIndexToShapeKey.Take(24).Select(k => k.ToString("x"))) + " ... " + string.Join(" ", shape.m_triangleIndexToShapeKey.Skip(300).Take(8).Select(k => k.ToString("x"))));
            int ok8 = 0, bad8 = 0, okHalf = 0;
            foreach (uint k in shape.m_triangleIndexToShapeKey) { uint v = k >> 14; int sec = (int)(v >> 8), pr = (int)(v & 0xFF); if (sec < t.m_sections.Count && pr < (t.m_sections[sec].m_primitives.m_data & 0xFF)) ok8++; else bad8++; int sec2 = (int)(v >> 9), pr2 = (int)((v >> 1) & 0xFF); if (sec2 < t.m_sections.Count && pr2 < (t.m_sections[sec2].m_primitives.m_data & 0xFF)) okHalf++; }
            var real = shape.m_triangleIndexToShapeKey.Where(k => k != uint.MaxValue).Select(k => k >> 14).ToList();
            Console.WriteLine($"non-sentinel keys {real.Count} (sentinel {shape.m_triangleIndexToShapeKey.Count - real.Count}); distinct {real.Distinct().Count()}; max {real.Max():x}; prims {t.m_primitives.Count}; first 12: " + string.Join(" ", real.Take(12).Select(v => $"{v >> 8}/{v & 0xFF}")));
            Console.WriteLine($"layout sec<<8|prim valid {ok8}, invalid {bad8}; layout sec<<9|prim<<1|half valid {okHalf}; max key {shape.m_triangleIndexToShapeKey.Max() >> 14:x}");
            var s1 = t.m_sections[1]; int pf = (int)(s1.m_primitives.m_data >> 8);
            foreach (var pr in t.m_primitives.Skip(pf).Take(20)) Console.Write($"[{pr.m_indices_0},{pr.m_indices_1},{pr.m_indices_2},{pr.m_indices_3}] ");
            Console.WriteLine();
            var hist = t.m_primitives.GroupBy(pr => pr.m_indices_2 == pr.m_indices_3 ? "2=3" : pr.m_indices_0 == pr.m_indices_1 ? "0=1" : pr.m_indices_3 == 255 ? "3=255" : "quad").Select(g => $"{g.Key}:{g.Count()}");
            Console.WriteLine(string.Join(" ", hist));
            break;
        }
    }
}
public static class ProbeTree
{
    public static void Run(string bhd, int files)
    {
        foreach (var f in SoulsFormats.BXF4.Read(bhd, Path.ChangeExtension(bhd, ".hkxbdt")).Files.Take(files))
        {
            var raw = f.Bytes;
            var root = Program.Read((SoulsFormats.DCX.Is(raw) ? SoulsFormats.DCX.Decompress(raw) : raw).ToArray());
            foreach (var (body, _, _, shape) in CompressedMesh.Shapes(root))
            {
                var tris = CompressedMesh.Decode(shape.m_data);
                try
                {
                    var r = StaticTree.Check(shape.m_data, tris);
                    Console.WriteLine($"{body}: sections {r.Sections} leafBad {r.LeafBad} boxBad {r.BoxBad} primLeaves {r.PrimLeaves} primBad {r.PrimBad}");
                }
                catch (Exception e) { Console.WriteLine($"{body}: {e.GetType().Name} {e.Message}"); }
                foreach (var (sec, si) in shape.m_data.m_meshTree.m_sections.Select((s, i) => (s, i)).Where(x => x.s.m_nodes.Count > 200).Take(1))
                    Console.WriteLine($"   section {si}: prims {sec.m_primitives.m_data & 0xFF}, nodes {sec.m_nodes.Count}: " + string.Join(" ", sec.m_nodes.Select(x => x.m_data.ToString("x2"))));
                var n = shape.m_data.m_meshTree.m_nodes;
                Console.WriteLine("   first nodes: " + string.Join(" ", n.Take(6).Select(x => $"[{x.m_xyz_0:x2}{x.m_xyz_1:x2}{x.m_xyz_2:x2} {x.m_hiData:x2}{x.m_loData:x2}]")) + $"  count {n.Count}, leafIdx of sec0..3: {string.Join(",", shape.m_data.m_meshTree.m_sections.Take(4).Select(s => s.m_leafIndex))}");
            }
        }
    }
}
public static class ProbeLayers
{
    public static void Run(string bhd)
    {
        var f = SoulsFormats.BXF4.Read(bhd, Path.ChangeExtension(bhd, ".hkxbdt")).Files[0];
        var raw = f.Bytes;
        var root = Program.Read((SoulsFormats.DCX.Is(raw) ? SoulsFormats.DCX.Decompress(raw) : raw).ToArray());
        foreach (var (body, pos, rot, shape) in CompressedMesh.Shapes(root))
        {
            var d = shape.m_data; var t = d.m_meshTree;
            Console.WriteLine($"{body} pos {pos} rot {rot}");
            Console.WriteLine($"simd nodes {d.m_simdTree.m_nodes.Count}; sections {t.m_sections.Count}");
            foreach (var n in d.m_simdTree.m_nodes.Take(4)) Console.WriteLine($"  data {n.m_data_0:x8} {n.m_data_1:x8} {n.m_data_2:x8} {n.m_data_3:x8} lx {n.m_lx} hx {n.m_hx}");
            Console.WriteLine($"quadIsFlat bits {shape.m_quadIsFlat.m_storage.m_numBits} triangleIsInterior bits {shape.m_triangleIsInterior.m_storage.m_numBits}");
            Console.WriteLine($"welding: secMask {shape.m_edgeWeldingMap.m_secondaryKeyMask:x} secBits {shape.m_edgeWeldingMap.m_sencondaryKeyBits} primary {shape.m_edgeWeldingMap.m_primaryKeyToIndex.Count} values {shape.m_edgeWeldingMap.m_valueAndSecondaryKeys.Count}");
            Console.WriteLine($"shape flags {shape.m_flags:x} keyBits {shape.m_numShapeKeyBits} dispatch {shape.m_dispatchType} radius {shape.m_convexRadius} user {shape.m_userData} tagCodec {shape.m_shapeTagCodecInfo:x} props {shape.m_properties?.m_entries.Count}");
            var p = shape.m_pParam;
            Console.WriteLine($"fsnp: tris {p.m_triangleDataArray.Count} prims {p.m_primitiveDataArray.Count} vstride {p.m_vertexDataStride} tstride {p.m_triangleDataStride} version {p.m_version}");
            foreach (var td in p.m_triangleDataArray.Take(4)) Console.WriteLine($"  tri prim {td.m_primitiveDataIndex} tdi {td.m_triangleDataIndex} v {td.m_vertexIndexA},{td.m_vertexIndexB},{td.m_vertexIndexC}");
            foreach (var pd in p.m_primitiveDataArray.Take(3)) Console.WriteLine($"  prim vdata {pd.m_vertexData.Count} tdata {pd.m_triangleData.Count} pdata {pd.m_primitiveData.Count} [{string.Join(" ", pd.m_primitiveData.Take(16).Select(b => b.ToString("x2")))}] mat {pd.m_materialNameData}");
            Console.WriteLine($"runs: " + string.Join(" ", t.m_primitiveDataRuns.Take(10).Select(r => $"{r.m_value.m_data}@{r.m_index}+{r.m_count}")));
            Console.WriteLine($"tree numPrimitiveKeys {t.m_numPrimitiveKeys} bitsPerKey {t.m_bitsPerKey} maxKey {t.m_maxKeyValue:x}");
            break;
        }
    }
}
public static class ProbeNav
{
    public static void Run(string nvmbnd, int count)
    {
        foreach (var f in SoulsFormats.BND4.Read(nvmbnd).Files.Take(count))
        {
            var raw = f.Bytes;
            var root = (HKX2.hkRootLevelContainer)Program.Read((SoulsFormats.DCX.Is(raw) ? SoulsFormats.DCX.Decompress(raw) : raw).ToArray());
            Console.WriteLine(Path.GetFileName(f.Name) + ": " + string.Join(", ", root.m_namedVariants.Select(v => $"{v.m_name}/{v.m_className}")));
            foreach (var v in root.m_namedVariants)
            {
                if (v.m_variant is HKX2.hkaiNavMesh nm)
                {
                    Console.WriteLine($"  navmesh faces {nm.m_faces.Count} edges {nm.m_edges.Count} verts {nm.m_vertices.Count} faceData {nm.m_faceData.Count}/{nm.m_faceDataStriding} edgeData {nm.m_edgeData.Count}/{nm.m_edgeDataStriding} flags {nm.m_flags} erosion {nm.m_erosionRadius} streamingSets {nm.m_streamingSets.Count} ({string.Join(",", nm.m_streamingSets.Select(s => $"{s.m_thisUid:x}->{s.m_oppositeUid:x}:{s.m_meshConnections.Count}"))}) user {nm.m_userData}");
                    Console.WriteLine($"  face0 {nm.m_faces[0].m_startEdgeIndex} n{nm.m_faces[0].m_numEdges} user {nm.m_faces[0].m_startUserEdgeIndex}/{nm.m_faces[0].m_numUserEdges} cluster {nm.m_faces[0].m_clusterIndex}; faceData0..7 {string.Join(" ", nm.m_faceData.Take(8).Select(x => x.ToString("x")))}");
                    Console.WriteLine($"  edges0..3 {string.Join(" | ", nm.m_edges.Take(4).Select(e => $"{e.m_a}-{e.m_b} opp {e.m_oppositeEdge:x}/{e.m_oppositeFace:x} fl {e.m_flags} c {e.m_userEdgeCost}"))}");
                    Console.WriteLine($"  edge flags: {string.Join(" ", nm.m_edges.GroupBy(e => e.m_flags).Select(g => $"{g.Key}:{g.Count()}"))}; faces numEdges: {string.Join(" ", nm.m_faces.GroupBy(x => x.m_numEdges).OrderBy(g => g.Key).Select(g => $"{g.Key}:{g.Count()}"))}; clusters {nm.m_faces.Select(x => x.m_clusterIndex).Distinct().Count()}");
                }
                if (v.m_variant is HKX2.hkaiDirectedGraphExplicitCost g)
                    Console.WriteLine($"  graph nodes {g.m_nodes.Count} edges {g.m_edges.Count} positions {g.m_positions.Count} nodeData {g.m_nodeData.Count}/{g.m_nodeDataStriding} edgeData {g.m_edgeData.Count}/{g.m_edgeDataStriding} sets {g.m_streamingSets.Count}; e0 cost {g.m_edges.FirstOrDefault()?.m_cost} fl {g.m_edges.FirstOrDefault()?.m_flags}");
                if (v.m_variant is HKX2.hkcdStaticAabbTree t)
                    Console.WriteLine($"  aabbtree nodes {t.m_treePtr.m_nodes.Count} first {string.Join(" ", t.m_treePtr.m_nodes.Take(5).Select(n => $"[{n.m_xyz_0:x2}{n.m_xyz_1:x2}{n.m_xyz_2:x2} {n.m_hiData:x2}{n.m_loData:x4}]"))}");
            }
        }
    }
}
