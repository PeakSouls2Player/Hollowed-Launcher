using System.Numerics;
using System.Text.RegularExpressions;
using SoulsFormats;

namespace DSCollection.Launcher.Model.Models;

/// <summary>
/// One mesh of a part, already in Godot's space: right-handed, Y up, metres. FromSoftware's space is left-handed,
/// so X is mirrored and every triangle's winding reversed (Godot treats clockwise triangles as front faces).
/// </summary>
/// <remarks>
/// Skinning: <see cref="Bones"/> holds four indices into <see cref="PartModel.NodeNames"/> per vertex (-1 = none)
/// and <see cref="Weights"/> the matching weights. Rigid meshes get their mesh node with weight 1.
/// </remarks>
public sealed record PartMesh(int Material, float[] Positions, float[] Normals, float[] Uvs, int[] Indices, int MaskGroup,
    int[] Bones, float[] Weights, float[] Tangents, float[]? LightUvs = null, float[]? LayerUvs = null, float[]? Colors = null)
{
    public int VertexCount => Positions.Length / 3;
}

/// <summary>Texture names (keys of <see cref="PartModel.Textures"/>) a material uses.</summary>
/// <remarks><see cref="Emissive"/>: glow (DS3 _em, DS2 _e: the Smelter Demon's fire, Soul of Cinder's embers).
/// <see cref="Albedo2"/>, <see cref="BlendMask"/> and <see cref="Lightmap"/> are map pieces' second ground layer, the mask
/// between the two and the baked light (DS2 g_GITexture, DS1/DS3 g_Lightmap, on the last UV set). <see cref="LightmapRect"/>
/// (scale x, y, offset x, y) places the light UVs in a shared atlas, for pieces placed many times. DS3 bakes its light in
/// two maps (g_DOLTexture1, g_DOLTexture2): <see cref="Lightmap"/> holds the first, <see cref="Lightmap2"/> the second.
/// <see cref="Normal2"/>: a second normal map on the second UV set (LayerUvs), blended in by the vertex colour alpha as the
/// albedo is (DSR's FaceGen head: FaceGen's normal map on the face, the head atlas's toward the scalp).</remarks>
public sealed record PartMaterial(string Name, string Mtd, string? Albedo, string? Normal, string? Reflectance = null, string? Emissive = null,
    string? Albedo2 = null, string? BlendMask = null, string? Lightmap = null, float[]? LightmapRect = null, string? Lightmap2 = null,
    float[]? Tiling = null, string? Shininess = null, IReadOnlyList<RawTexture>? RawTextures = null,
    string? Normal2 = null)
{
    /// <summary>
    /// How many times a slot's texture repeats across its UVs (u, v), from the material's tiling scale: DS2's cliffs and
    /// floors repeat theirs 2 to 11 times, DS3's chainmail 50 by 40. Slots: 0 albedo, 1 second albedo, 2 normal map, 3 blend mask,
    /// 4 reflectance, 5 gloss.
    /// </summary>
    public (float U, float V) TilingOf(int slot) =>
        Tiling == null || slot < 0 || Tiling.Length < slot * 2 + 2 ? (1, 1) : (Tiling[slot * 2], Tiling[slot * 2 + 1]);

    /// <summary>The material definition's file name ("Water[DSB][M].mtd"): DS2 names its MTDs by full path.</summary>
    public string MtdFile => Mtd[(Mtd.LastIndexOfAny(['\\', '/']) + 1)..];
}

/// <summary>One entry of a FLVER material's own texture list as stored, with its tiling types (for <see cref="Hubs.HubDump"/>).</summary>
public sealed record RawTexture(string Param, string Path, Vector2 Scale, string Unk10, string Unk11);

/// <summary>A FLVER part (armor piece, weapon, face) converted to plain arrays plus its DDS textures. No Godot types.</summary>
public sealed class PartModel
{
    public required string Name { get; init; }
    public required IReadOnlyList<PartMesh> Meshes { get; init; }
    public required IReadOnlyList<PartMaterial> Materials { get; init; }
    /// <summary>DDS files by texture name, lower case (e.g. "hd_m_2100_a").</summary>
    public required IReadOnlyDictionary<string, byte[]> Textures { get; init; }
    /// <summary>The FLVER's node names; vertex bone indices point here. Matched to the skeleton by name.</summary>
    public IReadOnlyList<string> NodeNames { get; init; } = [];
    /// <summary>Parent of each node in <see cref="NodeNames"/> (-1 for roots), from the part's own FLVER.</summary>
    public IReadOnlyList<int> NodeParents { get; init; } = [];

    static readonly Regex MaskTag = new(@"#(\d\d)#", RegexOptions.Compiled);

    /// <summary>The farthest any vertex lies from the part's origin, in metres.</summary>
    public float Reach()
    {
        float far = 0;
        foreach (var m in Meshes)
            for (int i = 0; i + 2 < m.Positions.Length; i += 3)
                far = MathF.Max(far, MathF.Sqrt(m.Positions[i] * m.Positions[i] + m.Positions[i + 1] * m.Positions[i + 1] + m.Positions[i + 2] * m.Positions[i + 2]));
        return far;
    }

    /// <summary>
    /// A held item no one could hold: some of it lies more than 4 m from the grip (the longest weapons reach about 3).
    /// GearPort's DS2 ports of the Giant Door Shield and the Old Wolf Curved Sword lost their source nodes' offsets and
    /// scale, so they drew metres away from the hand.
    /// </summary>
    public bool IsMalformedHeldItem => Reach() > 4f;

    /// <summary>
    /// Reads a .partsbnd.dcx. Only the full-detail face set (LOD 0, no motion blur) of each mesh is kept.
    /// A material named "#NN#..." belongs to mask group NN: EquipParamProtector's MaskNN hides it.
    /// </summary>
    /// <param name="rigidInModelSpace">Map objects: rigid meshes (no bone weights) store their vertices in their node's
    /// space; place them by the node's bind transform (DS3's bonfire sword sits on its own node, and drew buried in the ash).</param>
    /// <param name="rigidBoneInNormalW">Character parts (weapons, armour): DS3 keeps each rigid vertex's own node in its
    /// normal's W (Astora's Straight Sword: the guard's rivets on nodes scaled to 4.5%, drawn full size as a disc).</param>
    public static PartModel ReadPartsbnd(string path, IReadOnlyDictionary<string, byte[]>? extraTextures = null, bool rigidInModelSpace = false,
        bool rigidBoneInNormalW = false)
    {
        var bnd = ReadBinder(path);
        var flverFile = FlverOf(bnd) ?? throw new InvalidDataException($"{Path.GetFileName(path)} holds no .flver");
        var textures = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in bnd.Files.Where(f => f.Name.EndsWith(".tpf", StringComparison.OrdinalIgnoreCase)))
            foreach (var t in TPF.Read(f.Bytes).Textures)
                textures.TryAdd(t.Name.ToLowerInvariant(), t.Bytes);
        if (extraTextures != null)
            foreach (var (k, v) in extraTextures) textures.TryAdd(k, v);
        return FromFlver(Path.GetFileName(path).Split('.')[0], FLVER2.Read(flverFile.Bytes), textures, rigidInModelSpace, rigidBoneInNormalW);
    }

    /// <summary>A binder file: BND3 (DSR) or BND4 (DS2, DS3), compressed or not.</summary>
    internal static IBinder ReadBinder(string path) => BND3.Is(path) ? BND3.Read(path) : BND4.Read(path);

    /// <summary>The model in a binder: ".flver" in DS3, ".flv" in DS2.</summary>
    internal static BinderFile? FlverOf(IBinder bnd) => bnd.Files.FirstOrDefault(f =>
        f.Name.EndsWith(".flver", StringComparison.OrdinalIgnoreCase) || f.Name.EndsWith(".flv", StringComparison.OrdinalIgnoreCase));

    public static PartModel FromFlver(string name, FLVER2 flver, IReadOnlyDictionary<string, byte[]> textures, bool rigidInModelSpace = false,
        bool rigidBoneInNormalW = false)
    {
        var nodeWorld = new Matrix4x4?[flver.Nodes.Count];
        Matrix4x4 NodeWorld(int i)
        {
            if (nodeWorld[i] is { } known) return known;
            var m = Matrix4x4.Identity;
            for (int j = i, d = 0; j >= 0 && j < flver.Nodes.Count && d < 256; j = flver.Nodes[j].ParentIndex, d++)
                m *= flver.Nodes[j].ComputeLocalTransform();
            return (nodeWorld[i] = m).Value;
        }
        var materials = flver.Materials.Select(m => WithTiling(m, new PartMaterial(
            m.Name,
            Path.GetFileName(m.MTD ?? ""),
            FindTexture(m, textures, "AlbedoMap", "g_Diffuse", "_a"),
            FindTexture(m, textures, "NormalMap", "g_Bumpmap", "_n"),
            FindTexture(m, textures, "ReflectanceMap", "g_Specular", "_r"),
            FindTexture(m, textures, "EmissiveMap", "g_Emissive", "_em"),
            ExactTexture(m, textures, "g_DiffuseTexture2", "g_Diffuse_2") ?? SuffixTexture(m, textures, "_GSBlendMap_AlbedoMap_1"),
            ExactTexture(m, textures, "g_BlendMaskTexture", "g_BlendMask") ?? SuffixTexture(m, textures, "_GSBlendMap_BlendEdgeTexture"),
            ExactTexture(m, textures, "g_GITexture", "g_Lightmap", "g_LightmapTexture", "g_DOLTexture1"),
            Lightmap2: ExactTexture(m, textures, "g_DOLTexture2"),
            // DS3's gloss map (_s, g_ShininessTexture / ShininessMap): how glossy each texel is. DS2's _s is its specular
            // colour (in Reflectance), so only the parameter name counts here.
            Shininess: ShininessTexture(m, textures),
            RawTextures: m.Textures.Select(t => new RawTexture(t.ParamName ?? "", t.Path ?? "", t.TilingScale, t.TilingTypeU.ToString(), t.TilingTypeV.ToString())).ToList()))).ToList();

        var meshes = new List<PartMesh>();
        foreach (var mesh in flver.Meshes)
        {
            var faceSet = mesh.FaceSets.FirstOrDefault(fs => fs.Flags == FLVER2.FaceSet.FSFlags.None) ?? mesh.FaceSets.FirstOrDefault();
            // Some DSR face meshes carry no positions (FaceGen fills them in at run time); skip those.
            if (faceSet == null || mesh.Vertices.Count == 0 || mesh.Vertices[0].Positions.Count == 0) continue;
            // A DS3 skinned mesh with no weight on any vertex: the game skins every vertex by nothing, so it draws nothing.
            // Leftovers from the piece it was made from, standing in the bind pose beside the real one: the Leather set's
            // second pair of legs (lg_m_7600, on node LG_M_7600_Z) and loose sleeves (bd_m_7600's BD_M_9420 meshes).
            if (flver.Header.Version >= 0x20013 && mesh.UseBoneWeights && mesh.Vertices.All(v => v.BoneWeights[0] == 0 && v.BoneWeights[1] == 0
                    && v.BoneWeights[2] == 0 && v.BoneWeights[3] == 0)) continue;
            var tri = faceSet.Triangulate(allowPrimitiveRestarts: mesh.Vertices.Count < ushort.MaxValue);
            int n = mesh.Vertices.Count;
            var pos = new float[n * 3];
            var nrm = new float[n * 3];
            var uv = new float[n * 2];
            var tan = new float[n * 4];
            var bones = new int[n * 4];
            var weights = new float[n * 4];
            // Map pieces: the baked light's UV set (the last one), the second ground layer's (the middle one, when there
            // are three) and the vertex colours (alpha: the blend between the two layers).
            int uvSets = mesh.Vertices[0].UVs.Count;
            int texSets = TextureUvSets(flver, mesh, uvSets);
            float[] uvScale = UvScales(flver, mesh, texSets);
            var lightUv = texSets > 1 ? new float[n * 2] : null;
            var layerUv = texSets > 2 ? new float[n * 2] : null;
            var col = mesh.Vertices[0].Colors.Count > 0 ? new float[n * 4] : null;
            for (int i = 0; i < n; i++)
            {
                var v = mesh.Vertices[i];
                var p = v.Position;
                var no = v.Normal;
                var nodeTurn = (Matrix4x4?)null;
                int rigidNode = -1;
                if (rigidInModelSpace && !mesh.UseBoneWeights)
                {
                    int b = v.BoneIndices[0];
                    // DS3 (FLVER 0x20013 on) keeps a rigid vertex's bone in its normal's W; DS1's 127 there means nothing.
                    bool inW = rigidBoneInNormalW && flver.Header.Version >= 0x20013 && v.NormalWs.Count > 0 && v.NormalW >= 0;
                    if (inW) b = v.NormalW;
                    int node = mesh.BoneIndices.Count > 0 ? (b >= 0 && b < mesh.BoneIndices.Count ? mesh.BoneIndices[b] : mesh.NodeIndex)
                        : inW && b < flver.Nodes.Count ? b : mesh.NodeIndex;
                    if (node >= 0 && node < flver.Nodes.Count)
                    {
                        var m = NodeWorld(node);
                        p = Vector3.Transform(p, m);
                        no = Vector3.Normalize(Vector3.TransformNormal(no, m));
                        nodeTurn = m;
                        rigidNode = node;
                    }
                }
                pos[i * 3] = -p.X; pos[i * 3 + 1] = p.Y; pos[i * 3 + 2] = p.Z;
                nrm[i * 3] = -no.X; nrm[i * 3 + 1] = no.Y; nrm[i * 3 + 2] = no.Z;
                if (v.UVs.Count > 0) { uv[i * 2] = v.UVs[0].X * uvScale[0]; uv[i * 2 + 1] = v.UVs[0].Y * uvScale[0]; }
                if (lightUv != null && v.UVs.Count == uvSets)
                {
                    int s = texSets - 1;
                    lightUv[i * 2] = v.UVs[s].X * uvScale[s]; lightUv[i * 2 + 1] = v.UVs[s].Y * uvScale[s];
                }
                if (layerUv != null && v.UVs.Count == uvSets) { layerUv[i * 2] = v.UVs[1].X * uvScale[1]; layerUv[i * 2 + 1] = v.UVs[1].Y * uvScale[1]; }
                if (col != null && v.Colors.Count > 0) { var c = v.Colors[0]; col[i * 4] = c.R; col[i * 4 + 1] = c.G; col[i * 4 + 2] = c.B; col[i * 4 + 3] = c.A; }
                if (v.Tangents.Count > 0)
                {
                    // Mirroring X flips the handedness of the tangent frame, so the bitangent sign flips too.
                    var t = v.Tangents[0];
                    var td = new Vector3(t.X, t.Y, t.Z);
                    if (nodeTurn is { } nt && td.LengthSquared() > 0) td = Vector3.Normalize(Vector3.TransformNormal(td, nt));
                    tan[i * 4] = -td.X; tan[i * 4 + 1] = td.Y; tan[i * 4 + 2] = td.Z; tan[i * 4 + 3] = -t.W;
                }
                float wsum = 0;
                for (int k = 0; k < 4; k++)
                {
                    float w = v.BoneWeights[k];
                    int b = v.BoneIndices[k];
                    if (mesh.BoneIndices.Count > 0 && b >= 0 && b < mesh.BoneIndices.Count) b = mesh.BoneIndices[b];
                    bones[i * 4 + k] = w > 0 && b >= 0 && b < flver.Nodes.Count ? b : -1;
                    weights[i * 4 + k] = bones[i * 4 + k] >= 0 ? w : 0;
                    wsum += weights[i * 4 + k];
                }
                if (wsum <= 0)
                {
                    // A rigid vertex rides on the node it was placed by (a weapon's or armor piece's own bone).
                    int own = rigidNode >= 0 ? rigidNode : mesh.NodeIndex;
                    bones[i * 4] = own >= 0 && own < flver.Nodes.Count ? own : -1;
                    for (int k = 1; k < 4; k++) { bones[i * 4 + k] = -1; weights[i * 4 + k] = 0; }
                    weights[i * 4] = 1;
                }
                else if (Math.Abs(wsum - 1) > 1e-3f)
                    for (int k = 0; k < 4; k++) weights[i * 4 + k] /= wsum;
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
            meshes.Add(new PartMesh(mesh.MaterialIndex, pos, nrm, uv, idx.ToArray(), tag.Success ? int.Parse(tag.Groups[1].Value) : -1,
                bones, weights, tan, lightUv, layerUv, col));
        }
        return new PartModel
        {
            Name = name, Meshes = meshes, Materials = materials, Textures = textures,
            NodeNames = flver.Nodes.Select(nd => nd.Name).ToList(),
            NodeParents = flver.Nodes.Select(nd => (int)nd.ParentIndex).ToList(),
        };
    }

    /// <summary>The texture in a parameter with exactly one of these names, when this part's textures hold it.</summary>
    static string? ExactTexture(FLVER2.Material m, IReadOnlyDictionary<string, byte[]> textures, params string[] names)
    {
        foreach (var t in m.Textures)
        {
            if (string.IsNullOrEmpty(t.Path) || !names.Contains(t.ParamName, StringComparer.OrdinalIgnoreCase)) continue;
            string key = Path.GetFileNameWithoutExtension(t.Path.Replace('\\', '/')).ToLowerInvariant();
            if (textures.ContainsKey(key)) return key;
        }
        return null;
    }

    /// <summary>The material's tiling scale for each texture slot that repeats (null when none does).</summary>
    static PartMaterial WithTiling(FLVER2.Material m, PartMaterial info)
    {
        (float, float) Scale(string? key, Func<string, bool> param)
        {
            if (key == null) return (1, 1);
            // The same texture can fill two slots at different scales (Majula's rockwall as both layers): the slot's own
            // parameter first, then any use of the texture.
            foreach (bool strict in new[] { true, false })
                foreach (var t in m.Textures)
                    if (!string.IsNullOrEmpty(t.Path) && t.TilingScale.X > 0 && t.TilingScale.Y > 0 && (!strict || param(t.ParamName))
                        && Path.GetFileNameWithoutExtension(t.Path.Replace('\\', '/')).Equals(key, StringComparison.OrdinalIgnoreCase))
                        return (t.TilingScale.X, t.TilingScale.Y);
            return (1, 1);
        }
        static bool Second(string p) => p.EndsWith('2') || p.EndsWith("_1");
        bool Has(string p, params string[] parts) => parts.Any(x => p.Contains(x, StringComparison.OrdinalIgnoreCase));
        var s = new[]
        {
            Scale(info.Albedo, p => Has(p, "Diffuse", "AlbedoMap") && !Second(p)),
            Scale(info.Albedo2, p => Has(p, "Diffuse", "AlbedoMap") && Second(p)),
            Scale(info.Normal, p => Has(p, "Bumpmap", "NormalMap") && !Second(p)),
            Scale(info.BlendMask, p => Has(p, "BlendMask", "BlendEdge")),
            Scale(info.Reflectance, p => Has(p, "Specular", "ReflectanceMap") && !Second(p)),
            Scale(info.Shininess, p => Has(p, "Shininess")),
        };
        if (s.All(x => x == (1f, 1f))) return info;
        return info with { Tiling = s.SelectMany(x => new[] { x.Item1, x.Item2 }).ToArray() };
    }

    /// <summary>A texture whose parameter name ends as given (DS3 MultiBlend2 layers: "..._GSBlendMap_AlbedoMap_1").</summary>
    static string? SuffixTexture(FLVER2.Material m, IReadOnlyDictionary<string, byte[]> textures, string suffix)
    {
        foreach (var t in m.Textures)
        {
            if (string.IsNullOrEmpty(t.Path) || !t.ParamName.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) continue;
            string key = Path.GetFileNameWithoutExtension(t.Path.Replace('\\', '/')).ToLowerInvariant();
            if (textures.ContainsKey(key)) return key;
        }
        return null;
    }

    /// <summary>
    /// How many of a vertex's UV sets are texture coordinates. DS3's MultiBlend pieces end with a UByte4Norm member that
    /// SoulsFormats reads as two more "UV" sets: packed blend data, not coordinates, so they are not counted.
    /// </summary>
    static int TextureUvSets(FLVER2 flver, FLVER2.Mesh mesh, int uvSets)
    {
        if (flver.Header.Version < 0x20013) return uvSets;
        int count = 0;
        foreach (var vb in mesh.VertexBuffers)
        {
            if (vb.LayoutIndex < 0 || vb.LayoutIndex >= flver.BufferLayouts.Count) return uvSets;
            foreach (var member in flver.BufferLayouts[vb.LayoutIndex])
            {
                if (member.Semantic != FLVER.LayoutSemantic.UV) continue;
                if (member.Type == FLVER.LayoutType.UByte4Norm) return Math.Min(count, uvSets);
                count += member.Type is FLVER.LayoutType.Float4 or FLVER.LayoutType.Short4 or FLVER.LayoutType.Half4 ? 2 : 1;
            }
        }
        return uvSets;
    }

    /// <summary>
    /// Scale for each UV set. Float UVs normally hold coordinates as they are, but some DS3 MultiBlend pieces (Firelink's
    /// stone steps) store them in the short UVs' fixed-point units (1/2048); read as they are, a whole step samples one
    /// texel and renders flat. A set reaching past ±64 is taken to be in those units and scaled back.
    /// </summary>
    static float[] UvScales(FLVER2 flver, FLVER2.Mesh mesh, int sets)
    {
        var scale = new float[Math.Max(sets, 1)];
        Array.Fill(scale, 1f);
        if (flver.Header.Version < 0x20013) return scale;  // DS3 only; DS1 and DS2 pieces are read as they always were
        for (int s = 0; s < scale.Length; s++)
        {
            float max = 0;
            foreach (var v in mesh.Vertices)
                if (s < v.UVs.Count) max = MathF.Max(max, MathF.Max(MathF.Abs(v.UVs[s].X), MathF.Abs(v.UVs[s].Y)));
            if (max > 64f) scale[s] = 1f / 2048f;
        }
        return scale;
    }

    static string? ShininessTexture(FLVER2.Material m, IReadOnlyDictionary<string, byte[]> textures)
    {
        foreach (var t in m.Textures)
        {
            if (string.IsNullOrEmpty(t.Path) || !t.ParamName.Contains("Shininess", StringComparison.OrdinalIgnoreCase)) continue;
            string key = Path.GetFileNameWithoutExtension(t.Path.Replace('\\', '/')).ToLowerInvariant();
            if (textures.ContainsKey(key)) return key;
        }
        return null;
    }

    static string? FindTexture(FLVER2.Material m, IReadOnlyDictionary<string, byte[]> textures, string paramA, string paramB, string suffix)
    {
        // Blend materials (DS3 *_m.mtd) lay a detail layer (g_DiffuseTexture: Pontiff's corrosion) over the part's own
        // texture in g_DiffuseTexture2; without the blend mask, the second layer is the one that looks right.
        bool blend = Path.GetFileNameWithoutExtension(m.MTD ?? "").EndsWith("_m", StringComparison.OrdinalIgnoreCase);
        var ordered = blend ? m.Textures.OrderBy(t => t.ParamName.EndsWith('2') ? 0 : 1).ToList() : m.Textures;
        foreach (var t in ordered)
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
        // GearPort's DSR ports of DS3 weapons keep the source's texture paths (wp_a_3116_longspear, _longspear_n) but
        // pack the textures under the part's own name (wp_a_3116, _n, _s): the path with its last name segment dropped.
        foreach (var t in m.Textures)
        {
            if (string.IsNullOrEmpty(t.Path)) continue;
            bool wanted = t.ParamName.Contains(paramA, StringComparison.OrdinalIgnoreCase) || t.ParamName.Contains(paramB, StringComparison.OrdinalIgnoreCase);
            if (!wanted) continue;
            string key = Path.GetFileNameWithoutExtension(t.Path.Replace('\\', '/')).ToLowerInvariant();
            string tail = "";
            foreach (var s in new[] { "_n", "_s", "_r", "_em", "_e", "_a", "_d" })
                if (key.EndsWith(s, StringComparison.Ordinal)) { tail = s; key = key[..^s.Length]; break; }
            int cut = key.LastIndexOf('_');
            if (cut <= 0) continue;
            string shorter = key[..cut];
            foreach (var candidate in new[] { shorter + tail, tail.Length == 0 ? shorter + "_a" : shorter + tail })
                if (textures.ContainsKey(candidate)) return candidate;
        }
        return null;
    }
}

/// <summary>Bind-pose bone transforms of a player skeleton (DS3 chr\c0000.chrbnd.dcx, DS2 model\chr\c0001.bnd), in Godot's space.</summary>
public sealed class Skeleton
{
    public IReadOnlyDictionary<string, Matrix4x4> World { get; }
    /// <summary>Bone name to parent bone name (null for roots).</summary>
    public IReadOnlyDictionary<string, string?> Parent { get; }
    /// <summary>Bone names, parents before children.</summary>
    public IReadOnlyList<string> Order { get; }

    /// <summary>
    /// The skeleton as a table (data\ref\skeletons\*.tsv): per bone in order, its name, its parent ("-" for none) and its
    /// bind world matrix (16 numbers, row major). The launcher ships one per body so a figure can always be posed.
    /// </summary>
    public void WriteTable(TextWriter w)
    {
        w.WriteLine("# bone\tparent\tbind world matrix m11..m44 (Godot space, row vectors)");
        foreach (var b in Order)
        {
            var m = World[b];
            float[] v = [m.M11, m.M12, m.M13, m.M14, m.M21, m.M22, m.M23, m.M24, m.M31, m.M32, m.M33, m.M34, m.M41, m.M42, m.M43, m.M44];
            w.WriteLine($"{b}\t{Parent[b] ?? "-"}\t{string.Join(' ', v.Select(x => x.ToString("R", System.Globalization.CultureInfo.InvariantCulture)))}");
        }
    }

    /// <summary>A skeleton shipped with the launcher (data\ref\skeletons\&lt;name&gt;.tsv: ds3-c0000, dsr-c0000, ds2-c0001), or null.</summary>
    public static Skeleton? Embedded(string name)
    {
        using var s = typeof(Skeleton).Assembly.GetManifestResourceStream($"skeletons.{name}.tsv");
        if (s == null) return null;
        using var r = new StreamReader(s);
        var bones = new List<(string, string?, Matrix4x4)>();
        while (r.ReadLine() is { } line)
        {
            if (line.Length == 0 || line[0] == '#') continue;
            var c = line.Split('\t');
            var f = c[2].Split(' ').Select(x => float.Parse(x, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
            bones.Add((c[0], c[1] == "-" ? null : c[1],
                new Matrix4x4(f[0], f[1], f[2], f[3], f[4], f[5], f[6], f[7], f[8], f[9], f[10], f[11], f[12], f[13], f[14], f[15])));
        }
        return Of(bones);
    }

    /// <summary>A skeleton from (bone, parent, bind world matrix) in parent-first order (tests, fitting checks).</summary>
    public static Skeleton Of(IEnumerable<(string Bone, string? Parent, Matrix4x4 World)> bones)
    {
        var list = bones.ToList();
        return new Skeleton(list.ToDictionary(b => b.Bone, b => b.World), list.ToDictionary(b => b.Bone, b => b.Parent), list.Select(b => b.Bone).ToList());
    }

    Skeleton(Dictionary<string, Matrix4x4> world, Dictionary<string, string?> parent, List<string> order)
    {
        World = world;
        Parent = parent;
        Order = order;
    }

    public static Skeleton ReadChrbnd(string path)
    {
        var file = PartModel.FlverOf(PartModel.ReadBinder(path)) ?? throw new InvalidDataException($"{Path.GetFileName(path)} holds no .flver");
        return FromFlver(FLVER2.Read(file.Bytes));
    }

    public static Skeleton FromFlver(FLVER2 flver)
    {
        var mirror = Matrix4x4.CreateScale(-1, 1, 1);
        var world = new Dictionary<string, Matrix4x4>();
        var parent = new Dictionary<string, string?>();
        var depth = new Dictionary<string, int>();
        for (int i = 0; i < flver.Nodes.Count; i++)
        {
            var m = Matrix4x4.Identity;
            int d = 0;
            for (int j = i; j >= 0 && d < 256; j = flver.Nodes[j].ParentIndex, d++)
                m *= flver.Nodes[j].ComputeLocalTransform();
            string name = flver.Nodes[i].Name;
            // Same mirror as the meshes, applied on both sides so the bone's own axes stay a rotation.
            if (!world.TryAdd(name, mirror * m * mirror)) continue;
            int pi = flver.Nodes[i].ParentIndex;
            parent[name] = pi >= 0 && pi < flver.Nodes.Count ? flver.Nodes[pi].Name : null;
            depth[name] = d;
        }
        return new Skeleton(world, parent, depth.OrderBy(kv => kv.Value).Select(kv => kv.Key).ToList());
    }

    public Matrix4x4? this[string bone] => World.TryGetValue(bone, out var m) ? m : null;
}
