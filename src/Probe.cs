using SoulsFormats;

namespace GearPort;

/// <summary>probe FILE...: binder entries, FLVER header/materials/layouts/nodes/dummies, TPF texture formats.</summary>
public static class Probe
{
    public static int Run(string[] files)
    {
        foreach (string path in files)
        {
            Console.WriteLine($"== {Path.GetFileName(path)}");
            byte[] bytes = File.ReadAllBytes(path);
            if (DCX.Is(bytes)) bytes = DCX.Decompress(bytes);
            var bnd = BND4.Is(bytes) ? (IBinder)BND4.Read(bytes) : BND3.Read(bytes);
            if (bnd is BND4 b4) Console.WriteLine($"  BND4 version={b4.Version} format={b4.Format} unicode={b4.Unicode} ext={b4.Extended}");
            foreach (var f in bnd.Files)
            {
                Console.WriteLine($"  [{f.ID}] {f.Name} flags={f.Flags} {f.Bytes.Length} B");
                var fb = DCX.Is(f.Bytes) ? DCX.Decompress(f.Bytes) : f.Bytes;
                if (FLVER2.Is(fb))
                {
                    var fl = FLVER2.Read(fb);
                    Console.WriteLine($"    FLVER v{fl.Header.Version:X} unicode={fl.Header.Unicode} unk4A={fl.Header.Unk4A} unk4C={fl.Header.Unk4C} unk5C={fl.Header.Unk5C} unk5D={fl.Header.Unk5D} unk68={fl.Header.Unk68} bbox {fl.Header.BoundingBoxMin}..{fl.Header.BoundingBoxMax}");
                    foreach (var m in fl.Materials) Console.WriteLine($"    mat '{m.Name}' {m.MTD} gx={m.GXIndex} | " + string.Join(" ; ", m.Textures.Select(t => $"{t.ParamName}={t.Path} {t.TilingScale}")));
                    for (int i = 0; i < fl.BufferLayouts.Count; i++) Console.WriteLine($"    layout{i}: " + string.Join(",", fl.BufferLayouts[i].Select(x => $"{x.Semantic}{x.Index}:{x.Type}")));
                    Console.WriteLine($"    gxlists {fl.GXLists.Count}: " + string.Join(" | ", fl.GXLists.Select(g => string.Join(",", g.Select(x => $"{x.ID}({x.Data.Length})")))));
                    Console.WriteLine($"    nodes {fl.Nodes.Count}: " + string.Join(", ", fl.Nodes.Take(Environment.GetEnvironmentVariable("PROBE_ALLNODES") != null ? 999 : 12).Select(n => $"{n.Name}[p{n.ParentIndex}]")));
                    Console.WriteLine($"    dummies {fl.Dummies.Count}: " + string.Join(" ", fl.Dummies.Select(d => $"{d.ReferenceID}@({d.Position.X:0.###},{d.Position.Y:0.###},{d.Position.Z:0.###})p{d.ParentBoneIndex}a{d.AttachBoneIndex}")));
                    foreach (var m in fl.Meshes) Console.WriteLine($"    mesh mat{m.MaterialIndex} dyn={m.Dynamic} node={m.NodeIndex} bones=[{string.Join(",", m.BoneIndices)}] verts={m.Vertices.Count} facesets={string.Join(",", m.FaceSets.Select(fs => $"{fs.Flags}:{fs.Indices.Count}{(fs.TriangleStrip ? "s" : "")}"))} vb={string.Join(",", m.VertexBuffers.Select(v => v.LayoutIndex))} uvs={m.Vertices.FirstOrDefault()?.UVs.Count} tan={m.Vertices.FirstOrDefault()?.Tangents.Count} col={m.Vertices.FirstOrDefault()?.Colors.Count}");
                }
                else if (fb.Length > 4 && fb[0] == 'T' && fb[1] == 'P' && fb[2] == 'F')
                {
                    var t = TPF.Read(fb);
                    Console.WriteLine($"    TPF platform={t.Platform} enc={t.Encoding} flag2={t.Flag2}: " + string.Join(" ; ", t.Textures.Select(x => $"{x.Name} fmt={x.Format} type={x.Type} mips={x.Mipmaps} {x.Bytes.Length}B")));
                }
            }
        }
        return 0;
    }
}
