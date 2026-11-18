using System.Numerics;
using SoulsFormats;

namespace BonfireCollection.Commands;

/// <summary>
/// ds2-weapons [--data DIR] [--only NNNN ...]: every DS2 weapon and shield model as a DS3 weapon part.
/// Source: DS2 model\parts\weapon\wp_NNNN_m.bnd and model\parts\shield\sd_NNNN_m.bnd (BND4: NAME.flv + NAME_d/_n/_s
/// .tpf). Target: data\ds3-build\parts\wp_a_MMMM.partsbnd.dcx (+ _l, the low-detail twin DS3 loads at distance, same
/// content) laid out like vanilla wp_a_0200 (100 = TPF, 200 = FLVER), with its two vertex layouts (static: position,
/// normal, two tangents, colour 1, UV pair; dynamic adds bone indices/weights). Model ids: DS3 leaves 4000-5999 free; DS2
/// weapons take 4000 + index, shields 5600 + index, in DS2 id order (Rules\ds2-weapon-models.tsv records the map for
/// the params step). FLVER rules: DS3 weapon material P_WP[ARSN].mtd (albedo, reflectance, shininess, normal, damaged
/// normal, blood mask), its alpha-tested P_WP[ARSN]_e.mtd for DS2's _Alp materials (<see cref="Ds3Mtd"/>); DS2 albedo relabelled sRGB, DXT5nm normals to BC7, DS2's tinted specular replaced by a neutral
/// reflectance (as for maps and characters); nodes and dummies kept (DS3 reads blade points and grip from dummies);
/// meshes keep DS2's skinning resolved to node indices; strips to lists.
/// </summary>
public static class Ds2Weapons
{
    public static int Run(string[] args)
    {
        string data = Ds2Collision.DefaultData; bool refresh = false;
        var only = new HashSet<string>();
        for (int i = 1; i < args.Length; i++) { if (args[i] == "--data") data = args[++i]; else if (args[i] == "--refresh") refresh = true; else if (args[i] == "--only") while (i + 1 < args.Length && !args[i + 1].StartsWith("--")) only.Add(args[++i]); }
        string outDir = Path.Combine(Program.BuildDir, "parts"); Directory.CreateDirectory(outDir);
        var donorBnd = BND4.Read(Path.Combine(Program.DataDir, "parts", "wp_a_0200.partsbnd.dcx"));
        var donor = FLVER2.Read(donorBnd.Files.First(f => f.Name.EndsWith(".flver")).Bytes);

        var sources = new List<(string Kind, string Ds2Id, string Path)>();
        foreach (var (kind, dir, prefix) in new[] { ("weapon", "weapon", "wp_"), ("shield", "shield", "sd_") })
            foreach (string f in Directory.GetFiles(Path.Combine(data, "model", "parts", dir), prefix + "*_m.bnd").Order())
                sources.Add((kind, Path.GetFileName(f).Substring(3, 4), f));
        var map = new List<string> { "# DS2 weapon/shield model -> DS3 weapon model id (ds2-weapons)", "# kind\tds2Model\tds3Model" };
        int wi = 0, si = 0, ok = 0, failed = 0, skipped = 0;
        var jobs = new List<(string Kind, string Ds2Id, string Path, int Ds3Id)>();
        foreach (var (kind, ds2Id, path) in sources)
        {
            int ds3Id = kind == "weapon" ? 4000 + wi++ : 5600 + si++;
            map.Add($"{kind}\t{ds2Id}\t{ds3Id}");
            if (only.Count > 0 && !only.Contains(ds2Id)) continue;
            // resumable: a part already written is kept (the slow part is the BC7 normal encode)
            if (only.Count == 0 && !refresh && File.Exists(Path.Combine(outDir, $"wp_a_{ds3Id:0000}_l.partsbnd.dcx"))) { skipped++; continue; }
            jobs.Add((kind, ds2Id, path, ds3Id));
        }
        // every model on its own core (one weapon = a few textures; 376 models took ~4 h one at a time)
        Parallel.ForEach(jobs, j =>
        {
            try { Convert(j.Path, j.Ds3Id, donor, donorBnd, outDir); Interlocked.Increment(ref ok); }
            catch (Exception e) { Console.WriteLine($"  {j.Kind} {j.Ds2Id}: {e.Message}"); Interlocked.Increment(ref failed); }
        });
        ok += skipped;
        File.WriteAllLines(Path.Combine(AppContext.BaseDirectory, "Rules", "ds2-weapon-models.tsv"), map);
        File.WriteAllLines(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "Rules", "ds2-weapon-models.tsv"), map);
        Console.WriteLine($"DS2 weapons/shields: {ok} converted, {failed} failed ({wi} weapons -> 4000.., {si} shields -> 5600..) -> {outDir}");
        return failed > 0 ? 2 : 0;
    }

    /// <summary>The DS3 weapon MTD for a DS2 material: P_WP[ARSN].mtd, or for DS2's alpha-tested shaders (W[Ibl][DSB]_Alp_1bit,
    /// _Alp, W[c1060_gold]_Alp_1bit ...) its alpha-tested edge variant P_WP[ARSN]_e.mtd (same shader and texture slots,
    /// g_AlphaRef 128). 2026-11-17 (everyitem fx1, Chime of Want 42000000 "no chime in the hand"): every DS2 material had
    /// become plain P_WP[ARSN] (g_AlphaRef 0), so DS2's 1-bit cut-outs were drawn opaque with the DXT1 punch-through texels'
    /// colour, black: the Chime of Want's openwork cage over its bell (mesh 1, a quarter of its triangles cut out) drew as a
    /// solid black shell at the fist, and the cut-out cards of Disc Chime, Archdrake Chime, Priest's Chime ... as black
    /// patches. DS1 ports (GearPort) map DS1's _Alp/_Edge the same way.</summary>
    public static string Ds3Mtd(string ds2Mtd) =>
        Path.GetFileNameWithoutExtension((ds2Mtd ?? "").Replace('\\', '/')).Contains("_Alp", StringComparison.OrdinalIgnoreCase)
            ? @"N:\FDP\data\Material\mtd\parts\P_WP[ARSN]_e.mtd" : @"N:\FDP\data\Material\mtd\parts\P_WP[ARSN].mtd";

    static void Convert(string path, int ds3Id, FLVER2 donor, BND4 donorBnd, string outDir)
    {
        var bnd = BND4.Read(path);
        // run 19 (everyitem): the FLVER named like the binder first; wp_5600_m.bnd (Sorcerer's Twinblade) also holds WP_1220_M.flv,
        // first, whose textures it doesn't pack, so the DS3 part came out untextured
        string own = Path.GetFileNameWithoutExtension(path);
        var flvs = bnd.Files.Where(f => f.Name.EndsWith(".flv", StringComparison.OrdinalIgnoreCase)).ToList();
        var src = FLVER2.Read((flvs.FirstOrDefault(f => Path.GetFileNameWithoutExtension(f.Name.Replace('\\', '/')).Equals(own, StringComparison.OrdinalIgnoreCase)) ?? flvs.First()).Bytes);
        var tex = new Dictionary<string, TPF.Texture>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in bnd.Files.Where(f => f.Name.Contains(".tpf", StringComparison.OrdinalIgnoreCase)))
            foreach (var t in TPF.Read(DCX.Is(f.Bytes) ? DCX.Decompress(f.Bytes) : f.Bytes).Textures) tex.TryAdd(t.Name, t);
        string name = $"WP_A_{ds3Id:0000}";
        var tpf = new TPF { Platform = TPF.TPFPlatform.PC, Encoding = 1, Flag2 = 3, Textures = new() };
        var added = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // --refresh: textures already encoded by an earlier run are reused (rebuilding only the FLVER is seconds, not hours)
        var cached = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        string prev = Path.Combine(outDir, $"{name.ToLowerInvariant()}.partsbnd.dcx");
        if (File.Exists(prev)) foreach (var t in TPF.Read(BND4.Read(prev).Files.First(f => f.ID == 100).Bytes).Textures) cached[t.Name] = t.Bytes;
        // fresh: always re-encoded (normals carry DS2 gloss in B and reflectance comes from DS2 _s since 2026-11-16; older cached copies had B 128)
        void Add(string n, Func<byte[]> make, bool fresh = false) { if (!added.Add(n)) return; var b = !fresh && cached.TryGetValue(n, out var c) ? c : make(); tpf.Textures.Add(new TPF.Texture { Name = n, Format = Textures.TpfFormat(b), Type = TPF.TexType.Texture, Bytes = b }); }
        Add(name + "_s", () => Textures.Solid(64, 64, 64));
        Add(name + "_r", () => Textures.Solid(56, 56, 56));
        Add(name + "_flat_n", () => Textures.FlatNormal(Textures.EquipGloss), true);

        var fl = new FLVER2
        {
            Header = new FLVER2.FLVERHeader
            {
                BigEndian = false, Version = 0x20014, Unicode = true, Unk4A = donor.Header.Unk4A, Unk4C = donor.Header.Unk4C, Unk5C = donor.Header.Unk5C,
                Unk5D = donor.Header.Unk5D, Unk68 = donor.Header.Unk68, BoundingBoxMin = src.Header.BoundingBoxMin, BoundingBoxMax = src.Header.BoundingBoxMax,
            },
            Nodes = src.Nodes, Dummies = src.Dummies, GXLists = donor.GXLists, Materials = new(), BufferLayouts = donor.BufferLayouts, Meshes = new(),
        };
        foreach (var m in src.Materials)
        {
            string T(string param, bool normal)
            {
                var t = m.Textures.FirstOrDefault(x => x.ParamName == param);
                string n = t == null || string.IsNullOrEmpty(t.Path) ? "" : Path.GetFileNameWithoutExtension(t.Path);
                if (n == "" || !tex.TryGetValue(n, out var dt)) return "";
                var spec = Spec(); byte[] sb = spec == "" ? null : tex[spec].Bytes;
                Add(n, () => normal ? (dt.Format == 23 ? Textures.NormalDxt5nm(dt.Bytes, sb, Textures.EquipGloss) : Textures.Normal(dt.Bytes, sb, Textures.EquipGloss)) : Textures.Relabel(dt.Bytes, dt.Format == 5 ? Textures.BC3_UNORM_SRGB : Textures.BC1_UNORM_SRGB), normal);
                return n + ".tga";
            }
            // DS2's own specular map (R intensity, G gloss) for this material, if its binder holds it
            string Spec()
            {
                var s = m.Textures.FirstOrDefault(x => x.ParamName == "g_SpecularTexture");
                string sn = s == null || string.IsNullOrEmpty(s.Path) ? "" : Path.GetFileNameWithoutExtension(s.Path);
                return sn != "" && tex.ContainsKey(sn) ? sn : "";
            }
            string diffuse = T("g_DiffuseTexture", false), bump = T("g_BumpmapTexture", true);
            var nm = new FLVER2.Material { Name = m.Name, MTD = Ds3Mtd(m.MTD), GXIndex = 0, Textures = new() };
            void P(string p, string v) => nm.Textures.Add(new FLVER2.Texture { ParamName = p, Path = v, TilingScale = new Vector2(1, 1) });
            P("g_DiffuseTexture", diffuse); string specSrc = Spec(), refl = specSrc == "" ? name + "_r" : specSrc + "_refl";
            if (specSrc != "") Add(refl, () => Textures.Ds2Reflectance(tex[specSrc].Bytes), true);
            P("g_SpecularTexture", refl + ".tga"); P("g_ShininessTexture", name + "_s.tga");
            P("g_BumpmapTexture", bump == "" ? name + "_flat_n.tga" : bump);
            P("g_DamagedNormalTexture", "SYSTEX_DummyDamagedNormal.tif"); P("g_BloodMaskTexture", "dummy128.tga");
            fl.Materials.Add(nm);
        }
        foreach (var mesh in src.Meshes)
        {
            var nm = new FLVER2.Mesh { Dynamic = mesh.Dynamic, MaterialIndex = mesh.MaterialIndex, NodeIndex = mesh.NodeIndex, BoneIndices = new(), FaceSets = new(), VertexBuffers = new() { new FLVER2.VertexBuffer(mesh.Dynamic != 0 ? 1 : 0) }, Vertices = new() };
            foreach (var v in mesh.Vertices)
            {
                var nv = new FLVER.Vertex(v);
                var bi = new FLVER.VertexBoneIndices();
                for (int k = 0; k < 4; k++) { int l = v.BoneIndices[k]; bi[k] = mesh.BoneIndices.Count > 0 ? mesh.BoneIndices[Math.Min(l, mesh.BoneIndices.Count - 1)] : l; }
                nv.BoneIndices = bi;
                // UV0 Short4 carries two UV sets
                while (nv.UVs.Count < 2) nv.UVs.Add(nv.UVs.Count > 0 ? nv.UVs[0] : Vector3.Zero);
                while (nv.UVs.Count > 2) nv.UVs.RemoveAt(nv.UVs.Count - 1);
                while (nv.Tangents.Count < 2) nv.Tangents.Add(nv.Tangents.Count > 0 ? nv.Tangents[0] : new Vector4(1, 0, 0, 1));
                while (nv.Tangents.Count > 2) nv.Tangents.RemoveAt(nv.Tangents.Count - 1);
                if (mesh.Dynamic == 0) { nv.BoneWeights = new FLVER.VertexBoneWeights(); }
                nv.Colors.Clear(); nv.Colors.Add(new FLVER.VertexColor(1f, 1f, 1f, 1f));
                nm.Vertices.Add(nv);
            }
            foreach (var fs in mesh.FaceSets) nm.FaceSets.Add(new FLVER2.FaceSet(fs.Flags, false, fs.CullBackfaces, fs.Unk06, fs.Triangulate(allowPrimitiveRestarts: true, includeDegenerateFaces: false)));
            fl.Meshes.Add(nm);
        }
        var outBnd = new BND4 { Format = donorBnd.Format, BigEndian = false, Unicode = true, Extended = donorBnd.Extended, Unk04 = donorBnd.Unk04, Unk05 = donorBnd.Unk05, Version = donorBnd.Version, BitBigEndian = donorBnd.BitBigEndian, Files = new() };
        string root = $@"N:\FDP\data\INTERROOT_win64\parts\Weapon\{name}";
        outBnd.Files.Add(new BinderFile(Binder.FileFlags.Flag1, 100, $@"{root}\{name}.tpf", tpf.Write()));
        // run 22 (everyitem visual pass): DS2 ignores a static mesh's node transform, DS3 applies it. Source nodes translated
        // far from the grip (DS2 daggers 0.89 m, greatshields 2.6 m, twinblades 0.86 m) drew the weapon away from the hand
        // (empty hand, shield floating above the head). Their translation is cleared; small offsets (< 0.1 m) are left as they were.
        foreach (var n in fl.Meshes.Where(mm => mm.Dynamic == 0 && mm.NodeIndex >= 0 && mm.NodeIndex < fl.Nodes.Count).Select(mm => fl.Nodes[mm.NodeIndex]).Distinct())
            if (n.Translation.Length() > 0.1f) n.Translation = System.Numerics.Vector3.Zero;
        outBnd.Files.Add(new BinderFile(Binder.FileFlags.Flag1, 200, $@"{root}\{name}.flver", fl.Write()));
        var dcx = new DCX.DcxDfltCompressionInfo(DCX.DfltCompressionPreset.DCX_DFLT_10000_44_9);
        outBnd.Write(Path.Combine(outDir, $"{name.ToLowerInvariant()}.partsbnd.dcx"), dcx);
        outBnd.Write(Path.Combine(outDir, $"{name.ToLowerInvariant()}_l.partsbnd.dcx"), dcx);
    }
}
