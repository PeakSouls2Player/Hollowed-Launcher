using System.Numerics;
using System.Text.RegularExpressions;
using SoulsFormats;

namespace BonfireCollection.Commands;

/// <summary>
/// map-pieces mAA_BB_00_00: DS1 map pieces -> DS3: one mAA_BB_00_00_NNNNNN.mapbnd.dcx per piece (model mXXXXBY ->
/// mXXXX0Y, the ID plan's rule for map models) and the area's textures in mAA_0000.tpfbhd/.tpfbdt (one TPF per
/// texture, as DS3 ships them). FLVER rules:
/// - static meshes (DS3 map layout: position, normal, tangent, colour, two UV pairs), face sets as triangle lists;
/// - materials -> DS3 map MTDs (Rules\mtd-map.tsv); DS1's baked lightmaps are dropped (DS3 lights maps with GI and
///   per-piece DOL maps we don't make yet: M[ARSN], not M[ARSN]_l);
/// - textures as for characters (sRGB albedo/specular relabel, BC7 normals), shininess from a solid texture.
/// Checks: vertex positions identical, face indices in range, every material texture present in the archive.
/// </summary>
public static class MapPieces
{
    public static int Run(string[] args)
    {
        string map = args[1];
        string area = map[..3];
        string target = MapIds.Target(map), targetArea = target[..3];
        string src = Path.Combine(Ds1Collision.DsrMap, map);
        string outDir = Path.Combine(Program.BuildDir, "map", target);
        string texOut = Path.Combine(Program.BuildDir, "map", targetArea);
        Directory.CreateDirectory(outDir); Directory.CreateDirectory(texOut);
        var problems = new List<string>();

        var rules = File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Rules", "mtd-map.tsv"))
            .Where(l => l.Length > 0 && !l.StartsWith('#')).Select(l => l.Split('\t')).Select(c => (Pattern: new Regex(c[0]), Mtd: c[1])).ToList();
        var donor = FLVER2.Read(BND4.Read(Path.Combine(Program.DataDir, "map", "m30_00_00_00", "m30_00_00_00_000500.mapbnd.dcx")).Files[0].Bytes);
        var mapbndDonor = BND4.Read(Path.Combine(Program.DataDir, "map", "m30_00_00_00", "m30_00_00_00_000500.mapbnd.dcx"));

        // every DS1 texture of the area
        var ds1Tex = new Dictionary<string, TPF.Texture>(StringComparer.OrdinalIgnoreCase);
        foreach (string bhd in Directory.GetFiles(Path.Combine(Ds1Collision.DsrMap, area), $"{area}_*.tpfbhd"))
            foreach (var f in BXF3.Read(bhd, Path.ChangeExtension(bhd, ".tpfbdt")).Files)
                foreach (var t in TPF.Read(f.Bytes).Textures) ds1Tex.TryAdd(t.Name, t);

        var outTex = new SortedDictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        var pending = new Dictionary<string, (TPF.Texture Tex, int Kind)>(StringComparer.OrdinalIgnoreCase);
        string shininess = $"{map[..6]}_bc_shininess";
        outTex[shininess] = Textures.Solid(48, 48, 48);
        // our own flat normal map: vanilla DS3 pieces always have one, and SYSTEX_DummyNormal (which we used for
        // materials without a normal map) isn't a texture DS3 ships, so those surfaces lit black/white
        string flatNormal = shininess.Replace("shininess", "flat_n");
        outTex[flatNormal] = Textures.FlatNormal();
        string Tex(FLVER2.Material m, string ds1Param, string label)
        {
            var t = m.Textures.FirstOrDefault(x => x.ParamName == ds1Param);
            string name = t == null || t.Path == "" ? "" : Path.GetFileNameWithoutExtension(t.Path);
            if (name == "") return "";
            if (!ds1Tex.TryGetValue(name, out var dt)) { problems.Add($"{label}: texture {name} not found"); return ""; }
            pending.TryAdd(name, (dt, ds1Param.StartsWith("g_Bumpmap") ? 1 : ds1Param == "g_Specular" ? 2 : 0));   // encoded after the models, on every core
            return name + ".tga";
        }

        int pieces = 0, verts = 0;
        foreach (string path in Directory.GetFiles(src, "m*.flver.dcx").Order())
        {
            string ds1Name = Path.GetFileName(path).Split('.')[0];      // m0010B1A18
            string model = ModelNumber(ds1Name);
            var fl = FLVER2.Read(DCX.Decompress(path));
            var nf = new FLVER2
            {
                Header = new FLVER2.FLVERHeader
                {
                    BigEndian = false, Version = 0x20014, Unicode = true, Unk4A = donor.Header.Unk4A, Unk4C = donor.Header.Unk4C,
                    Unk5C = donor.Header.Unk5C, Unk5D = donor.Header.Unk5D, Unk68 = donor.Header.Unk68,
                    BoundingBoxMin = fl.Header.BoundingBoxMin, BoundingBoxMax = fl.Header.BoundingBoxMax,
                },
                Nodes = fl.Nodes, Dummies = fl.Dummies, GXLists = donor.GXLists, Materials = new(), BufferLayouts = new() { StaticLayout() }, Meshes = new(),
            };
            foreach (var m in fl.Materials)
            {
                string ds1Mtd = Path.GetFileName(m.MTD);
                var rule = rules.FirstOrDefault(r => r.Pattern.IsMatch(ds1Mtd));
                if (rule.Mtd == null) { problems.Add($"{ds1Name} material {m.Name}: no rule for {ds1Mtd}"); rule.Mtd = "M[ARSN].mtd"; }
                var nm = new FLVER2.Material { Name = m.Name, MTD = @"N:\FDP\data\Material\mtd\map\" + rule.Mtd, GXIndex = 0, Textures = new() };
                string label = $"{ds1Name}/{m.Name}";
                string diffuse = Tex(m, "g_Diffuse", label), specular = Tex(m, "g_Specular", label);
                // DS1 snow/blend materials (A11_Snow) put a mask in g_Bumpmap and the real normal in g_Bumpmap_2/_3
                var bumps = m.Textures.Where(x => x.ParamName.StartsWith("g_Bumpmap") && x.Path != "").ToList();
                string BName(FLVER2.Texture x) => Path.GetFileNameWithoutExtension(x.Path);
                var bt = bumps.FirstOrDefault(x => diffuse != "" && BName(x).Equals(Path.GetFileNameWithoutExtension(diffuse) + "_n", StringComparison.OrdinalIgnoreCase))
                    ?? bumps.FirstOrDefault(x => BName(x).EndsWith("_n", StringComparison.OrdinalIgnoreCase))
                    // no *_n at all: g_Bumpmap as before (Firelink's water uses m10_water there; 2026-11-05)
                    ?? bumps.FirstOrDefault(x => x.ParamName == "g_Bumpmap");
                string bump = bt == null ? "" : Tex(m, bt.ParamName, label);
                void T(string p, string v) => nm.Textures.Add(new FLVER2.Texture { ParamName = p, Path = v, TilingScale = new Vector2(1, 1) });
                T("g_DiffuseTexture", diffuse);
                T("g_SpecularTexture", specular == "" ? "Reflectance_060_060_060_r.tif" : specular);
                T("g_ShininessTexture", shininess + ".tga");
                T("g_BumpmapTexture", bump == "" ? flatNormal + ".tga" : bump);
                T("g_DisplacementTexture", "dummy128.tga");
                nf.Materials.Add(nm);
            }
            foreach (var mesh in fl.Meshes)
            {
                var nm = new FLVER2.Mesh
                {
                    Dynamic = 0, MaterialIndex = mesh.MaterialIndex, NodeIndex = mesh.NodeIndex, BoneIndices = new(),
                    FaceSets = new(), VertexBuffers = new() { new FLVER2.VertexBuffer(0) }, Vertices = new(),
                };
                foreach (var v in mesh.Vertices)
                {
                    var nv = new FLVER.Vertex(v);
                    // A static mesh with no bone list: DS3 reads NormalW as the bone index, so DS1's 127 kept the mesh from
                    // drawing (2026-11-05, PvP arenas; vanilla DS3 pieces use 0).
                    nv.NormalW = 0;
                    // UV0 = the texture UVs; DS1's second set is the lightmap's (dropped) -> repeat UV0
                    while (nv.UVs.Count < 2) nv.UVs.Add(nv.UVs.Count > 0 ? nv.UVs[0] : Vector3.Zero);
                    nv.UVs[1] = nv.UVs[0];
                    while (nv.UVs.Count > 2) nv.UVs.RemoveAt(nv.UVs.Count - 1);
                    if (nv.Tangents.Count == 0) nv.Tangents.Add(new Vector4(1, 0, 0, 1));
                    while (nv.Tangents.Count > 1) nv.Tangents.RemoveAt(1);
                    if (nv.Colors.Count == 0) nv.Colors.Add(new FLVER.VertexColor(1f, 1f, 1f, 1f));
                    while (nv.Colors.Count < 2) nv.Colors.Add(nv.Colors[0]);
                    nm.Vertices.Add(nv);
                    if (nv.Position != v.Position && !float.IsNaN(v.Position.X + v.Position.Y + v.Position.Z)) problems.Add($"{ds1Name}: vertex moved");
                }
                foreach (var fs in mesh.FaceSets)
                {
                    var tris = fs.Triangulate(allowPrimitiveRestarts: true, includeDegenerateFaces: false);
                    if (tris.Any(i => i < 0 || i >= nm.Vertices.Count)) problems.Add($"{ds1Name}: face index out of range");
                    nm.FaceSets.Add(new FLVER2.FaceSet(fs.Flags, false, fs.CullBackfaces, fs.Unk06, tris));
                }
                nf.Meshes.Add(nm);
                verts += nm.Vertices.Count;
            }
            var bnd = new BND4
            {
                Format = mapbndDonor.Format, BigEndian = false, Unicode = true, Extended = mapbndDonor.Extended, Unk04 = mapbndDonor.Unk04,
                Unk05 = mapbndDonor.Unk05, Version = mapbndDonor.Version, BitBigEndian = mapbndDonor.BitBigEndian, Files = new(),
            };
            string piece = $"{target}_{model}";
            bnd.Files.Add(new BinderFile(Binder.FileFlags.Flag1, 200, $@"N:\FDP\data\INTERROOT_win64\map\{target}\{piece}\Model\{piece}.flver", nf.Write()));
            bnd.Write(Path.Combine(outDir, $"{piece}.mapbnd.dcx"), new DCX.DcxDfltCompressionInfo(DCX.DfltCompressionPreset.DCX_DFLT_10000_44_9));
            pieces++;
        }

        // BC5 -> BC7 normals are the slow part: all textures encode in parallel
        var encoded = new System.Collections.Concurrent.ConcurrentDictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        Parallel.ForEach(pending, kv => encoded[kv.Key] = kv.Value.Kind == 1 ? Textures.Normal(kv.Value.Tex.Bytes) : kv.Value.Kind == 2 ? Textures.Ds1Specular(kv.Value.Tex.Bytes)
            : Textures.Relabel(kv.Value.Tex.Bytes, Textures.Ds1ColourDxgi(kv.Value.Tex.Bytes)));
        foreach (var (k, v) in encoded) outTex[k] = v;

        // texture archive: one TPF per texture
        var arch = new BXF4 { Version = "07D7R6", Format = Binder.Format.IDs | Binder.Format.Names1 | Binder.Format.Names2 | Binder.Format.Compression, Unicode = true, Extended = 4, Files = new() };
        int id = 0;
        foreach (var (name, dds) in outTex)
        {
            var tpf = new TPF { Platform = TPF.TPFPlatform.PC, Encoding = 1, Flag2 = 3, Textures = new() { new TPF.Texture { Name = name, Format = Textures.TpfFormat(dds), Type = TPF.TexType.Texture, Bytes = dds } } };
            arch.Files.Add(new BinderFile(Binder.FileFlags.Flag1, id++, $"{name}.tpf.dcx", DCX.Compress(tpf.Write(), new DCX.DcxDfltCompressionInfo(DCX.DfltCompressionPreset.DCX_DFLT_10000_44_9))));
        }
        string tbhd = Path.Combine(texOut, $"{targetArea}_0000.tpfbhd");
        arch.Write(tbhd, Path.ChangeExtension(tbhd, ".tpfbdt"));

        Console.WriteLine($"{map}: {pieces} map pieces, {verts:N0} vertices -> {outDir}; {outTex.Count} textures -> {tbhd}");
        foreach (var p in problems.Distinct().Take(15)) Console.WriteLine("  " + p);
        return problems.Count > 0 ? 2 : 0;
    }

    /// <summary>DS1 map model mXXXXBY(Aaa) -> DS3 model number XXXX0Y (ID plan; as collision hXXXXBY -> hXXXX0Y).</summary>
    public static string ModelNumber(string ds1) { string n = ds1.Split('A')[0]; return n.Length == 7 && n[5] == 'B' ? $"{n[1..5]}0{n[6]}" : n[1..].PadLeft(6, '0'); }

    /// <summary>DS3's static map-piece vertex layout (as vanilla m30 pieces' first layout).</summary>
    public static FLVER2.BufferLayout StaticLayout() => new()
    {
        new FLVER.LayoutMember(FLVER.LayoutType.Float3, FLVER.LayoutSemantic.Position),
        new FLVER.LayoutMember(FLVER.LayoutType.UByte4, FLVER.LayoutSemantic.Normal),
        new FLVER.LayoutMember(FLVER.LayoutType.UByte4, FLVER.LayoutSemantic.Tangent),
        new FLVER.LayoutMember(FLVER.LayoutType.UByte4Norm, FLVER.LayoutSemantic.VertexColor, 1),
        new FLVER.LayoutMember(FLVER.LayoutType.Short4, FLVER.LayoutSemantic.UV),
    };
}
