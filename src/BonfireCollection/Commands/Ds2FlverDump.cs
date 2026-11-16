using SoulsFormats;

namespace BonfireCollection.Commands;

/// <summary>ds2-flver-dump mAA_BB_00_00 MODEL [--data DIR]: one DS2 map model's materials (MTD, every texture slot with
/// its path and unknowns) and meshes (material, vertex count, node), to see how DS2 names its textures.</summary>
public static class Ds2FlverDump
{
    public static int Run(string[] args)
    {
        string map = args[1], model = args[2], data = Ds2Collision.DefaultData;
        for (int i = 3; i < args.Length; i++) if (args[i] == "--data") data = args[++i];
        List<BinderFile> files; FLVER2 fl;
        if (map.EndsWith(".dcx"))   // a DS3 map piece instead (compare conventions): ds2-flver-dump FILE.mapbnd.dcx -
        {
            files = new(); fl = FLVER2.Read(BND4.Read(map).Files.First(f => f.Name.EndsWith(".flver", StringComparison.OrdinalIgnoreCase)).Bytes);
        }
        else
        {
            string mapbhd = Path.Combine(data, "model", "map", $"m{map[1..]}.mapbhd");
            files = BXF4.Read(mapbhd, Path.ChangeExtension(mapbhd, ".mapbdt")).Files;
            var f = files.First(x => Path.GetFileName(x.Name).StartsWith(model + ".flv", StringComparison.OrdinalIgnoreCase));
            fl = FLVER2.Read(DCX.Is(f.Bytes) ? DCX.Decompress(f.Bytes) : f.Bytes);
        }
        foreach (var m in fl.Materials)
        {
            Console.WriteLine($"material {m.Name} mtd {m.MTD} gx {m.GXIndex}");
            foreach (var t in m.Textures) Console.WriteLine("  " + string.Join(" ", t.GetType().GetProperties().Select(p => $"{p.Name}={p.GetValue(t)}")));
        }
        foreach (var me in fl.Meshes)
        {
            // do the vertex normals point the same way as the triangles' geometric normals (winding)?
            int agree = 0, disagree = 0;
            foreach (var fs in me.FaceSets.Take(1))
            {
                var ix = fs.Triangulate(allowPrimitiveRestarts: true, includeDegenerateFaces: false);
                for (int i = 0; i + 2 < ix.Count; i += 3)
                {
                    var a = me.Vertices[ix[i]]; var b = me.Vertices[ix[i + 1]]; var c = me.Vertices[ix[i + 2]];
                    var n = System.Numerics.Vector3.Cross(b.Position - a.Position, c.Position - a.Position);
                    if (n.LengthSquared() < 1e-12f) continue;
                    if (System.Numerics.Vector3.Dot(n, a.Normal + b.Normal + c.Normal) > 0) agree++; else disagree++;
                }
            }
            Console.WriteLine("  facesets: " + string.Join(" | ", me.FaceSets.Select(fs => $"{fs.Flags} {fs.Indices.Count} idx strip {fs.TriangleStrip}")));
            var v0 = me.Vertices.FirstOrDefault();
            Console.WriteLine($"mesh material {me.MaterialIndex} verts {me.Vertices.Count} node {me.NodeIndex} bones {me.BoneIndices.Count} normals vs winding: agree {agree} disagree {disagree}; v0 normal {v0?.Normal} tangent {(v0?.Tangents.Count > 0 ? v0.Tangents[0] : default)} bitangent {v0?.Bitangent}");
        }
        var mte = files.FirstOrDefault(x => Path.GetFileName(x.Name).StartsWith(model + ".mte", StringComparison.OrdinalIgnoreCase));
        if (mte != null) { var b = DCX.Is(mte.Bytes) ? DCX.Decompress(mte.Bytes).ToArray() : mte.Bytes; Console.WriteLine("mte: " + BitConverter.ToString(b.Take(32).ToArray())); }
        var acb = files.FirstOrDefault(x => x.Name.EndsWith(".acb"));
        if (acb != null)
        {
            var a = ACB.Read(acb.Bytes);
            foreach (var asset in a.Assets)
            {
                string s = string.Join(" ", asset.GetType().GetProperties().Where(p => p.PropertyType == typeof(string) || p.PropertyType.IsPrimitive).Select(p => $"{p.Name}={p.GetValue(asset)}"));
                if (s.Contains(model, StringComparison.OrdinalIgnoreCase) || s.Contains("ground", StringComparison.OrdinalIgnoreCase)) Console.WriteLine($"acb {asset.GetType().Name} {s}");
            }
        }
        return 0;
    }
}
