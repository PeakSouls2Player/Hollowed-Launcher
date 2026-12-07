using SoulsFormats;
namespace BonfireCollection.Commands;
/// <summary>flver-info BND: header, materials (MTD, textures), buffer layouts and bones of the binder's FLVER.</summary>
public static class FlverInfo
{
    public static int Run(string[] args)
    {
        byte[] raw = DCX.Decompress(args[1]);
        FLVER2 fl;
        if (FLVER2.Is(raw)) fl = FLVER2.Read(raw);
        else
        {
            IBinder bnd = BND4.Is(raw) ? BND4.Read(raw) : BND3.Read(raw);
            fl = FLVER2.Read(bnd.Files.First(x => x.Name.EndsWith(".flver", StringComparison.OrdinalIgnoreCase)).Bytes);
        }
        Console.WriteLine($"{Path.GetFileName(args[1])}: version {fl.Header.Version:X} unicode {fl.Header.Unicode} bones {fl.Nodes.Count} dummies {fl.Dummies.Count} meshes {fl.Meshes.Count} materials {fl.Materials.Count} layouts {fl.BufferLayouts.Count} gxlists {fl.GXLists.Count} unk5C {fl.Header.Unk5C} unk68 {fl.Header.Unk68}");
        foreach (var m in fl.Materials.Take(int.Parse(args.Length > 2 ? args[2] : "6")))
            Console.WriteLine($"  mat '{m.Name}' mtd {m.MTD} gx {m.GXIndex} tex: " + string.Join(", ", m.Textures.Select(t => $"{t.ParamName}={Path.GetFileName(t.Path)}")));
        foreach (var l in fl.BufferLayouts) Console.WriteLine("  layout: " + string.Join(" ", l.Select(m => $"{m.Semantic}{m.Index}:{m.Type}")));
        foreach (var me in fl.Meshes.Take(3)) Console.WriteLine($"  mesh mat {me.MaterialIndex} verts {me.Vertices.Count} facesets {me.FaceSets.Count} buffers {string.Join(",", me.VertexBuffers.Select(v => v.LayoutIndex))} dynamic {me.Dynamic} bones {me.BoneIndices.Count}");
        return 0;
    }
}
