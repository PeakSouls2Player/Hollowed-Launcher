using System.Numerics;
using HKX2;

namespace BonfireHavok;

/// <summary>
/// Decoder for hknpCompressedMeshShapeData (DS3 map collision). The mesh is cut into sections; each section quantizes
/// its own ("packed") vertices to 11/11/10 bits inside its codec box (codecParms 0-2 = offset, 3-5 = scale), and may
/// also reference "shared" vertices, quantized to 21/21/22 bits inside the whole tree's domain. A primitive is 4 byte
/// indices into the section's vertex list (packed first, then shared): a triangle when the last two are equal (DE AD DE AD marks a removed primitive),
/// otherwise a quad split (0,1,2)+(0,2,3). Each primitive's material key comes from the section's data runs.
/// </summary>
public static class CompressedMesh
{
    /// <summary>Removed primitives are stored as the bytes DE AD DE AD and decode to nothing.</summary>
    public static bool IsDead(hkcdStaticMeshTreeBasePrimitive p) =>
        p.m_indices_0 == 0xDE && p.m_indices_1 == 0xAD && p.m_indices_2 == 0xDE && p.m_indices_3 == 0xAD;

    [ThreadStatic] public static int deadPrimitives;

    public readonly record struct Tri(Vector3 A, Vector3 B, Vector3 C, int Section, int Primitive, int Key);

    public static List<Tri> Decode(hknpCompressedMeshShapeData data)
    {
        var tree = data.m_meshTree;
        var tris = new List<Tri>();
        Vector4 dmin = tree.m_domain.m_min, dmax = tree.m_domain.m_max;
        var dext = new Vector3(dmax.X - dmin.X, dmax.Y - dmin.Y, dmax.Z - dmin.Z);

        for (int s = 0; s < tree.m_sections.Count; s++)
        {
            var sec = tree.m_sections[s];
            var off = new Vector3(sec.m_codecParms_0, sec.m_codecParms_1, sec.m_codecParms_2);
            var scale = new Vector3(sec.m_codecParms_3, sec.m_codecParms_4, sec.m_codecParms_5);
            int sharedFirst = (int)(sec.m_sharedVertices.m_data >> 8), primFirst = (int)(sec.m_primitives.m_data >> 8);
            int primCount = (int)(sec.m_primitives.m_data & 0xFF);
            int runFirst = (int)(sec.m_dataRuns.m_data >> 8), runCount = (int)(sec.m_dataRuns.m_data & 0xFF);

            Vector3 Vertex(int index)
            {
                if (index < sec.m_numPackedVertices)
                {
                    uint v = tree.m_packedVertices[(int)sec.m_firstPackedVertex + index];
                    return off + scale * new Vector3(v & 0x7FF, (v >> 11) & 0x7FF, (v >> 22) & 0x3FF);
                }
                int si = sharedFirst + index - sec.m_numPackedVertices;
                if (index >= sec.m_numPackedVertices + sec.m_numSharedIndices || si >= tree.m_sharedVerticesIndex.Count || tree.m_sharedVerticesIndex[si] >= tree.m_sharedVertices.Count)
                    throw new InvalidDataException($"section {s}: index {index}, packed {sec.m_numPackedVertices}, shared {sec.m_numSharedIndices}, sharedFirst {sharedFirst}, si {si}/{tree.m_sharedVerticesIndex.Count}, sv {(si < tree.m_sharedVerticesIndex.Count ? tree.m_sharedVerticesIndex[si] : -1)}/{tree.m_sharedVertices.Count}");
                ulong sv = tree.m_sharedVertices[tree.m_sharedVerticesIndex[sharedFirst + index - sec.m_numPackedVertices]];
                return new Vector3(dmin.X, dmin.Y, dmin.Z) + dext * new Vector3(
                    (sv & 0x1FFFFF) / (float)0x1FFFFF, ((sv >> 21) & 0x1FFFFF) / (float)0x1FFFFF, ((sv >> 42) & 0x3FFFFF) / (float)0x3FFFFF);
            }

            int Key(int p)
            {
                for (int r = runFirst; r < runFirst + runCount; r++)
                {
                    var run = tree.m_primitiveDataRuns[r];
                    if (p >= run.m_index && p < run.m_index + run.m_count) return run.m_value.m_data;
                }
                return -1;
            }

            for (int p = 0; p < primCount; p++)
            {
                var prim = tree.m_primitives[primFirst + p];
                if (IsDead(prim)) { deadPrimitives++; continue; }
                Vector3 a = Vertex(prim.m_indices_0), b = Vertex(prim.m_indices_1), c = Vertex(prim.m_indices_2);
                int key = Key(p);
                tris.Add(new Tri(a, b, c, s, p, key));
                if (prim.m_indices_2 != prim.m_indices_3)
                    tris.Add(new Tri(a, c, Vertex(prim.m_indices_3), s, p, key));
            }
        }
        return tris;
    }

    /// <summary>Every compressed mesh in a collision hkx root, with the body name and position it sits at.</summary>
    public static IEnumerable<(string Body, Vector4 Position, Quaternion Orientation, fsnpCustomParamCompressedMeshShape Shape)> Shapes(IHavokObject root)
    {
        if (root is not hkRootLevelContainer rlc) yield break;
        foreach (var nv in rlc.m_namedVariants)
            if (nv.m_variant is hknpPhysicsSceneData scene)
                foreach (var sys in scene.m_systemDatas)
                    foreach (var body in sys.m_bodyCinfos)
                        if (body.m_shape is fsnpCustomParamCompressedMeshShape shape)
                            yield return (body.m_name, body.m_position, body.m_orientation, shape);
    }
}
