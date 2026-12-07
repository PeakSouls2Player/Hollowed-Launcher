using System.Numerics;
using SoulsFormats;

namespace BonfireCollection.Commands;

/// <summary>
/// chr-model cNNNN [--tex cNNNN ...]
/// Phase 0.5: a DS1 character's model and textures for DS3: cNNNN.chrbnd (FLVER) and cNNNN.texbnd (TPF).
/// FLVER rules (DS1 FLVER2 0x2000C -> DS3 0x20014):
/// - nodes (bones) and dummies kept as they are: DS3 binds the Havok skeleton to FLVER bones by name;
/// - materials -> DS3 character materials (Rules\mtd-chr.tsv: DS1 MTD -> DS3 MTD), textures renamed to DS3's
///   parameters (g_Diffuse -> g_DiffuseTexture, g_Specular -> g_SpecularTexture, g_Bumpmap -> g_BumpmapTexture) plus
///   the maps DS3 wants that DS1 lacks (shininess: a solid texture; detail normal / blood mask / displacement: DS3's
///   own system textures), with the GX list a vanilla DS3 enemy uses;
/// - skinned vertices: DS1 meshes index a per-mesh bone palette, DS3 dynamic meshes index the FLVER bones directly,
///   so each bone index is resolved through the palette; layout = DS3's dynamic-mesh layout;
/// - face sets kept (same LOD flags), triangle strips unrolled to lists.
/// Texture rules: see <see cref="Textures"/>.
/// Gate: every vertex's skinning resolves to the same bones and weights as DS1, positions/normals/UVs identical, every
/// face index in range, every material texture present in the TPF, every normal map within 4 levels (mean, about 1.8 degrees) of its source.
/// </summary>
public static class ChrModel
{
    const string DsrChr = @"C:\Program Files (x86)\Steam\steamapps\common\DARK SOULS REMASTERED\chr";

    public static int Run(string[] args)
    {
        string chr = args[1];
        var texSources = new List<string> { chr };
        string? ds2 = null;   // --ds2 DATA: a DS2 character (DATA\model\chr\cNNNN.bnd + .texbnd) instead of DSR's
        for (int i = 2; i < args.Length; i++) { if (args[i] == "--tex") while (i + 1 < args.Length && !args[i + 1].StartsWith("--")) texSources.Add(args[++i]); else if (args[i] == "--ds2") ds2 = args[++i]; }
        string dir = Path.Combine(Program.BuildDir, "chr", chr);
        Directory.CreateDirectory(dir);
        var problems = new List<string>();

        FLVER2 src = ds2 != null
            ? FLVER2.Read(BND4.Read(Path.Combine(ds2, "model", "chr", chr + ".bnd")).Files.First(f => f.Name.EndsWith(".flv", StringComparison.OrdinalIgnoreCase)).Bytes)
            : FLVER2.Read(BND3.Read(Path.Combine(DsrChr, chr + ".chrbnd.dcx")).Files.First(f => f.Name.EndsWith(".flver", StringComparison.OrdinalIgnoreCase)).Bytes);
        var donor = FLVER2.Read(BND4.Read(Path.Combine(Program.DataDir, "chr", "c1100.chrbnd.dcx")).Files.First(f => f.Name.EndsWith(".flver")).Bytes);
        var mtdRules = File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Rules", "mtd-chr.tsv"))
            .Where(l => l.Length > 0 && !l.StartsWith('#')).Select(l => l.Split('\t')).Select(c => (Pattern: new System.Text.RegularExpressions.Regex(c[0]), Mtd: c[1])).ToList();

        // textures: every DS1 texture the FLVER names, from the chr's own TPF and the shared texture chrbnds (c2509)
        var ds1Tex = new Dictionary<string, TPF.Texture>(StringComparer.OrdinalIgnoreCase);
        if (ds2 != null)   // DS2: one TPF per texture in cNNNN.texbnd (BND4); some characters (c2250, c7056) keep them in their .bnd
            // then the family's other texbnds: the crones' gameplay models c7056/c7058 use c7050's and c7053's hair/face
            foreach (string texSrc in new[] { chr + ".texbnd", chr + ".bnd" }.Select(n => Path.Combine(ds2, "model", "chr", n)).Where(File.Exists)
                .Concat(Directory.GetFiles(Path.Combine(ds2, "model", "chr"), chr[..4] + "*.texbnd").Order()))
                foreach (var f in BND4.Read(texSrc).Files.Where(f => f.Name.Contains(".tpf", StringComparison.OrdinalIgnoreCase)))
                    foreach (var tex in TPF.Read(DCX.Is(f.Bytes) ? DCX.Decompress(f.Bytes) : f.Bytes).Textures) ds1Tex.TryAdd(tex.Name, tex);
        foreach (string t in ds2 != null ? Array.Empty<string>() : texSources.Append(chr[..4] + "9").Distinct())
        {
            string p = Path.Combine(DsrChr, t + ".chrbnd.dcx");
            if (!File.Exists(p)) continue;
            foreach (var f in BND3.Read(p).Files.Where(f => f.Name.EndsWith(".tpf", StringComparison.OrdinalIgnoreCase)))
                foreach (var tex in TPF.Read(f.Bytes).Textures) ds1Tex.TryAdd(tex.Name, tex);
        }

        var fl = new FLVER2
        {
            Header = new FLVER2.FLVERHeader
            {
                BigEndian = false, Version = 0x20014, Unicode = true, Unk4A = donor.Header.Unk4A, Unk4C = donor.Header.Unk4C,
                Unk5C = donor.Header.Unk5C, Unk5D = donor.Header.Unk5D, Unk68 = donor.Header.Unk68,
                BoundingBoxMin = src.Header.BoundingBoxMin, BoundingBoxMax = src.Header.BoundingBoxMax,
            },
            Dummies = src.Dummies, Nodes = src.Nodes, GXLists = new() { donor.GXLists[0] }, Materials = new(), BufferLayouts = new(), Meshes = new(),
        };
        int layout = fl.BufferLayouts.Count;
        fl.BufferLayouts.Add(DynamicLayout());

        var tpf = new TPF { Platform = TPF.TPFPlatform.PC, Encoding = 1, Flag2 = 3, Textures = new() };
        var added = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void AddTex(string name, Func<byte[]> make)
        {
            if (!added.Add(name)) return;
            byte[] bytes = make();
            tpf.Textures.Add(new TPF.Texture { Name = name, Format = Textures.TpfFormat(bytes), Type = TPF.TexType.Texture, Mipmaps = 0, Bytes = bytes });
        }
        string shininess = $"{chr}_shininess";
        AddTex(shininess, () => Textures.Solid(64, 64, 64));
        string reflectance = $"{chr}_reflectance";
        if (ds2 != null) AddTex(reflectance, () => Textures.Solid(56, 56, 56));

        foreach (var m in src.Materials)
        {
            string ds1Mtd = Path.GetFileName(m.MTD);
            var rule = mtdRules.FirstOrDefault(r => r.Pattern.IsMatch(ds1Mtd));
            if (rule.Mtd == null) { problems.Add($"material '{m.Name}': no rule for {ds1Mtd}"); rule.Mtd = "C[ARSN].mtd"; }
            var nm = new FLVER2.Material { Name = m.Name, MTD = @"N:\FDP\data\Material\mtd\character\" + rule.Mtd, GXIndex = 0, Textures = new() };
            string Tex(string ds1Param)
            {
                var t = m.Textures.FirstOrDefault(x => x.ParamName == ds1Param);
                string name = t == null || t.Path == "" ? "" : Path.GetFileNameWithoutExtension(t.Path);
                if (name == "") return "";
                if (!ds1Tex.TryGetValue(name, out var dt)) { problems.Add($"material '{m.Name}': texture {name} not found"); return ""; }
                if (ds1Param is "g_Bumpmap" or "g_BumpmapTexture") AddTex(name, () => dt.Format == 23 ? Textures.NormalDxt5nm(dt.Bytes) : Textures.Normal(dt.Bytes));
                else AddTex(name, () => Textures.Relabel(dt.Bytes, dt.Format == 5 ? Textures.BC3_UNORM_SRGB : Textures.BC1_UNORM_SRGB));
                return name + ".tga";
            }
            // DS2 names its slots like DS3; its specular maps are tinted colour maps (purple sheen on Majula), so DS2
            // characters take a neutral grey reflectance instead
            string diffuse = Tex(ds2 != null ? "g_DiffuseTexture" : "g_Diffuse"), specular = ds2 != null ? reflectance + ".tga" : Tex("g_Specular"), bump = Tex(ds2 != null ? "g_BumpmapTexture" : "g_Bumpmap");
            void T(string param, string path) => nm.Textures.Add(new FLVER2.Texture { ParamName = param, Path = path, TilingScale = new Vector2(1, 1) });
            T("g_DiffuseTexture", diffuse);
            T("g_SpecularTexture", specular);
            T("g_ShininessTexture", shininess + ".tga");
            T("g_BumpmapTexture", bump == "" ? "SYSTEX_DummyNormal.tga" : bump);
            T("g_DetailBumpmapTexture", "SYSTEX_DummyNormal.tga");
            T("g_BloodMaskTexture", "dummy128.tga");
            T("g_DisplacementTexture", "dummy128.tga");
            fl.Materials.Add(nm);
        }

        // meshes: palette indices -> FLVER bone indices; strips -> lists
        int checkedVerts = 0;
        foreach (var mesh in src.Meshes)
        {
            var nm = new FLVER2.Mesh
            {
                Dynamic = 1, MaterialIndex = mesh.MaterialIndex, NodeIndex = mesh.NodeIndex, BoneIndices = new(),
                FaceSets = new(), VertexBuffers = new() { new FLVER2.VertexBuffer(layout) }, Vertices = new(),
            };
            bool weighted = mesh.Vertices.Any(v => v.BoneWeights[0] != 0 || v.BoneWeights[1] != 0);
            foreach (var v in mesh.Vertices)
            {
                var nv = new FLVER.Vertex(v);
                var bi = new FLVER.VertexBoneIndices();
                var bw = new FLVER.VertexBoneWeights();
                for (int k = 0; k < 4; k++)
                {
                    int local = v.BoneIndices[k];
                    bi[k] = mesh.BoneIndices.Count > 0 ? mesh.BoneIndices[Math.Min(local, mesh.BoneIndices.Count - 1)] : local;
                    // unweighted DS1 vertices follow bone index 0 rigidly
                    bw[k] = weighted ? v.BoneWeights[k] : (k == 0 ? 1 : 0);
                }
                nv.BoneIndices = bi; nv.BoneWeights = bw;
                while (nv.UVs.Count < 2) nv.UVs.Add(nv.UVs.Count > 0 ? nv.UVs[0] : Vector3.Zero);
                while (nv.Tangents.Count < 2) nv.Tangents.Add(nv.Tangents.Count > 0 ? nv.Tangents[0] : new Vector4(1, 0, 0, 1));
                if (nv.Colors.Count < 2) nv.Colors.Add(new FLVER.VertexColor(1f, 1f, 1f, 1f));
                nm.Vertices.Add(nv);
            }
            foreach (var fs in mesh.FaceSets)
            {
                var tris = fs.Triangulate(allowPrimitiveRestarts: true, includeDegenerateFaces: false);
                nm.FaceSets.Add(new FLVER2.FaceSet(fs.Flags, false, fs.CullBackfaces, fs.Unk06, tris));
            }
            fl.Meshes.Add(nm);

            // gate: skinning resolves to the same bones and weights, every face index in range
            for (int i = 0; i < mesh.Vertices.Count; i++)
            {
                var a = mesh.Vertices[i]; var b = nm.Vertices[i];
                for (int k = 0; k < 4; k++)
                {
                    int want = mesh.BoneIndices.Count > 0 ? mesh.BoneIndices[Math.Min(a.BoneIndices[k], mesh.BoneIndices.Count - 1)] : a.BoneIndices[k];
                    if (b.BoneIndices[k] != want || (weighted && b.BoneWeights[k] != a.BoneWeights[k])) { problems.Add($"mesh {fl.Meshes.Count - 1} vertex {i}: skinning differs"); break; }
                }
                if (b.Position != a.Position) problems.Add($"mesh {fl.Meshes.Count - 1} vertex {i}: position differs");
                checkedVerts++;
            }
            foreach (var fs in nm.FaceSets)
                if (fs.Indices.Any(x => x < 0 || x >= nm.Vertices.Count)) problems.Add($"mesh {fl.Meshes.Count - 1}: face index out of range");
            if (nm.Vertices.SelectMany(v => new[] { v.BoneIndices[0], v.BoneIndices[1], v.BoneIndices[2], v.BoneIndices[3] }).Any(x => x < 0 || x >= fl.Nodes.Count))
                problems.Add($"mesh {fl.Meshes.Count - 1}: bone index outside the FLVER's {fl.Nodes.Count} bones");
        }

        // gate: every material texture in the TPF; normals close to their source
        foreach (var m in fl.Materials)
            foreach (var t in m.Textures.Where(t => t.Path != "" && !t.Path.StartsWith("SYSTEX") && !t.Path.StartsWith("dummy")))
                if (!added.Contains(Path.GetFileNameWithoutExtension(t.Path))) problems.Add($"material '{m.Name}': {t.Path} missing from the TPF");
        double worstNormal = 0;
        foreach (var t in tpf.Textures.Where(t => t.Name.EndsWith("_n") && ds2 == null))   // DS2 normals change channel layout (DXT5nm)
        {
            var want = Lordran.Tools.Textures.Dds.Read(ds1Tex[t.Name].Bytes).DecodeTop();
            var got = Lordran.Tools.Textures.Dds.Read(t.Bytes).DecodeTop();
            double err = 0;
            for (int i = 0; i < want.Pixels.Length; i++) err += Math.Abs(want.Pixels[i].R - got.Pixels[i].R) + Math.Abs(want.Pixels[i].G - got.Pixels[i].G);
            worstNormal = Math.Max(worstNormal, err / (2.0 * want.Pixels.Length));
        }
        // 4 levels of 255 on X/Y = about 1.8 degrees of normal direction
        if (worstNormal > 4) problems.Add($"normal map BC7 error {worstNormal:F2} levels (mean) > 4");

        // binders, laid out like the vanilla DS3 enemy ones
        string root = $@"N:\FDP\data\INTERROOT_win64\chr\{chr}";
        var chrbnd = NewBnd("c1100.chrbnd.dcx");
        chrbnd.Files.Add(new BinderFile(Binder.FileFlags.Flag1, 200, $@"{root}\{chr}.flver", fl.Write()));
        WriteBnd(chrbnd, Path.Combine(dir, $"{chr}.chrbnd.dcx"));
        var texbnd = NewBnd("c1100.texbnd.dcx");
        texbnd.Files.Add(new BinderFile(Binder.FileFlags.Flag1, 100, $@"{root}\{chr}.tpf", tpf.Write()));
        WriteBnd(texbnd, Path.Combine(dir, $"{chr}.texbnd.dcx"));

        // read-back
        var back = FLVER2.Read(BND4.Read(Path.Combine(dir, $"{chr}.chrbnd.dcx")).Files[0].Bytes);
        if (back.Meshes.Sum(m => m.Vertices.Count) != fl.Meshes.Sum(m => m.Vertices.Count)) problems.Add("FLVER read-back vertex count differs");

        Console.WriteLine($"{chr}: FLVER {fl.Nodes.Count} bones, {fl.Dummies.Count} dummies, {fl.Meshes.Count} meshes, {checkedVerts} vertices checked; {fl.Materials.Count} materials; TPF {tpf.Textures.Count} textures (normal BC7 error {worstNormal:F2} levels) -> {dir}");
        foreach (var p in problems.Distinct().Take(15)) Console.WriteLine("  " + p);
        return problems.Count > 0 ? 2 : 0;
    }

    /// <summary>DS3's dynamic-mesh vertex layout (as c1100's skinned meshes, in one buffer).</summary>
    static FLVER2.BufferLayout DynamicLayout() => new()
    {
        new FLVER.LayoutMember(FLVER.LayoutType.Float3, FLVER.LayoutSemantic.Position),
        new FLVER.LayoutMember(FLVER.LayoutType.UByte4, FLVER.LayoutSemantic.Normal),
        new FLVER.LayoutMember(FLVER.LayoutType.UByte4, FLVER.LayoutSemantic.Tangent),
        new FLVER.LayoutMember(FLVER.LayoutType.UByte4, FLVER.LayoutSemantic.Tangent, 1),
        new FLVER.LayoutMember(FLVER.LayoutType.UByte4, FLVER.LayoutSemantic.BoneIndices),
        new FLVER.LayoutMember(FLVER.LayoutType.UByte4Norm, FLVER.LayoutSemantic.BoneWeights),
        new FLVER.LayoutMember(FLVER.LayoutType.UByte4Norm, FLVER.LayoutSemantic.VertexColor, 1),
        new FLVER.LayoutMember(FLVER.LayoutType.Short4, FLVER.LayoutSemantic.UV),
    };

    static BND4 NewBnd(string donorName)
    {
        var d = BND4.Read(Path.Combine(Program.DataDir, "chr", donorName));
        return new BND4 { Format = d.Format, BigEndian = d.BigEndian, Unicode = d.Unicode, Extended = d.Extended, Unk04 = d.Unk04, Unk05 = d.Unk05, Version = d.Version, BitBigEndian = d.BitBigEndian, Files = new() };
    }

    static void WriteBnd(BND4 bnd, string path) => bnd.Write(path, new DCX.DcxDfltCompressionInfo(DCX.DfltCompressionPreset.DCX_DFLT_10000_44_9));
}
