using System.Numerics;
using System.Text.RegularExpressions;
using SoulsFormats;

namespace DSCollection.Launcher.Model.Models;

/// <summary>
/// One mesh of a part, already in Godot's space: right-handed, Y up, metres. FromSoftware's space is left-handed,
/// so X is mirrored and every triangle's winding reversed (Godot treats clockwise triangles as front faces).
/// </summary>
public sealed record PartMesh(int Material, float[] Positions, float[] Normals, float[] Uvs, int[] Indices, int MaskGroup)
{
    public int VertexCount => Positions.Length / 3;
}

/// <summary>Texture names (keys of <see cref="PartModel.Textures"/>) a material uses.</summary>
public sealed record PartMaterial(string Name, string Mtd, string? Albedo, string? Normal);

/// <summary>A FLVER part (armor piece, weapon, face) converted to plain arrays plus its DDS textures. No Godot types.</summary>
public sealed class PartModel
{
    public required string Name { get; init; }
    public required IReadOnlyList<PartMesh> Meshes { get; init; }
    public required IReadOnlyList<PartMaterial> Materials { get; init; }
    /// <summary>DDS files by texture name, lower case (e.g. "hd_m_2100_a").</summary>
    public required IReadOnlyDictionary<string, byte[]> Textures { get; init; }

    static readonly Regex MaskTag = new(@"#(\d\d)#", RegexOptions.Compiled);

    /// <summary>
    /// Reads a .partsbnd.dcx. Only the full-detail face set (LOD 0, no motion blur) of each mesh is kept.
    /// A material named "#NN#..." belongs to mask group NN: EquipParamProtector's MaskNN hides it.
    /// </summary>
    public static PartModel ReadPartsbnd(string path, IReadOnlyDictionary<string, byte[]>? extraTextures = null)
    {
        var bnd = BND4.Read(path);
        var flverFile = bnd.Files.FirstOrDefault(f => f.Name.EndsWith(".flver", StringComparison.OrdinalIgnoreCase))
                        ?? throw new InvalidDataException($"{Path.GetFileName(path)} holds no .flver");
        var textures = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in bnd.Files.Where(f => f.Name.EndsWith(".tpf", StringComparison.OrdinalIgnoreCase)))
            foreach (var t in TPF.Read(f.Bytes).Textures)
                textures.TryAdd(t.Name.ToLowerInvariant(), t.Bytes);
        if (extraTextures != null)
            foreach (var (k, v) in extraTextures) textures.TryAdd(k, v);
        return FromFlver(Path.GetFileName(path).Split('.')[0], FLVER2.Read(flverFile.Bytes), textures);
    }

    public static PartModel FromFlver(string name, FLVER2 flver, IReadOnlyDictionary<string, byte[]> textures)
    {
        var materials = flver.Materials.Select(m => new PartMaterial(
            m.Name,
            Path.GetFileName(m.MTD ?? ""),
            FindTexture(m, textures, "AlbedoMap", "g_DiffuseTexture", "_a"),
            FindTexture(m, textures, "NormalMap", "g_BumpmapTexture", "_n"))).ToList();

        var meshes = new List<PartMesh>();
        foreach (var mesh in flver.Meshes)
        {
            var faceSet = mesh.FaceSets.FirstOrDefault(fs => fs.Flags == FLVER2.FaceSet.FSFlags.None) ?? mesh.FaceSets.FirstOrDefault();
            if (faceSet == null || mesh.Vertices.Count == 0) continue;
            var tri = faceSet.Triangulate(allowPrimitiveRestarts: mesh.Vertices.Count < ushort.MaxValue);
            int n = mesh.Vertices.Count;
            var pos = new float[n * 3];
            var nrm = new float[n * 3];
            var uv = new float[n * 2];
            for (int i = 0; i < n; i++)
            {
                var v = mesh.Vertices[i];
                pos[i * 3] = -v.Position.X; pos[i * 3 + 1] = v.Position.Y; pos[i * 3 + 2] = v.Position.Z;
                var no = v.Normal;
                nrm[i * 3] = -no.X; nrm[i * 3 + 1] = no.Y; nrm[i * 3 + 2] = no.Z;
                if (v.UVs.Count > 0) { uv[i * 2] = v.UVs[0].X; uv[i * 2 + 1] = v.UVs[0].Y; }
            }
            var idx = new List<int>(tri.Count);
            for (int i = 0; i + 2 < tri.Count; i += 3)
            {
                int a = tri[i], b = tri[i + 1], c = tri[i + 2];
                if (a == b || b == c || a == c || a >= n || b >= n || c >= n) continue;
                idx.Add(a); idx.Add(c); idx.Add(b);
            }
            if (idx.Count == 0) continue;
            string matName = mesh.MaterialIndex < flver.Materials.Count ? flver.Materials[mesh.MaterialIndex].Name : "";
            var tag = MaskTag.Match(matName);
            meshes.Add(new PartMesh(mesh.MaterialIndex, pos, nrm, uv, idx.ToArray(), tag.Success ? int.Parse(tag.Groups[1].Value) : -1));
        }
        return new PartModel { Name = name, Meshes = meshes, Materials = materials, Textures = textures };
    }

    static string? FindTexture(FLVER2.Material m, IReadOnlyDictionary<string, byte[]> textures, string paramA, string paramB, string suffix)
    {
        foreach (var t in m.Textures)
        {
            if (string.IsNullOrEmpty(t.Path)) continue;
            bool wanted = t.ParamName.Contains(paramA, StringComparison.OrdinalIgnoreCase) || t.ParamName.Contains(paramB, StringComparison.OrdinalIgnoreCase);
            if (!wanted) continue;
            string key = Path.GetFileNameWithoutExtension(t.Path.Replace('\\', '/')).ToLowerInvariant();
            if (textures.ContainsKey(key)) return key;
        }
        // Fallback: a texture of this part whose name ends in the usual suffix (_a albedo, _n normal).
        foreach (var t in m.Textures)
        {
            string key = Path.GetFileNameWithoutExtension((t.Path ?? "").Replace('\\', '/')).ToLowerInvariant();
            if (key.EndsWith(suffix) && textures.ContainsKey(key)) return key;
        }
        return null;
    }
}

/// <summary>Bone transforms of the DS3 player skeleton (chr\c0000.chrbnd.dcx), in Godot's space.</summary>
public sealed class Skeleton
{
    public IReadOnlyDictionary<string, Matrix4x4> World { get; }

    Skeleton(Dictionary<string, Matrix4x4> world) => World = world;

    public static Skeleton ReadChrbnd(string path)
    {
        var bnd = BND4.Read(path);
        var file = bnd.Files.FirstOrDefault(f => f.Name.EndsWith(".flver", StringComparison.OrdinalIgnoreCase))
                   ?? throw new InvalidDataException($"{Path.GetFileName(path)} holds no .flver");
        var flver = FLVER2.Read(file.Bytes);
        var mirror = Matrix4x4.CreateScale(-1, 1, 1);
        var world = new Dictionary<string, Matrix4x4>();
        for (int i = 0; i < flver.Nodes.Count; i++)
        {
            var m = Matrix4x4.Identity;
            for (int j = i, guard = 0; j >= 0 && guard < 256; j = flver.Nodes[j].ParentIndex, guard++)
                m *= flver.Nodes[j].ComputeLocalTransform();
            // Same mirror as the meshes, applied on both sides so the bone's own axes stay a rotation.
            world.TryAdd(flver.Nodes[i].Name, mirror * m * mirror);
        }
        return new Skeleton(world);
    }

    public Matrix4x4? this[string bone] => World.TryGetValue(bone, out var m) ? m : null;
}
