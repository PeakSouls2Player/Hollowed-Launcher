using System.Numerics;
using SoulsFormats;

namespace BonfireCollection.Commands;

/// <summary>
/// ds2-map-pieces mAA_BB_00_00 [--data DIR] [--all-models]: DS2 map pieces -> DS3 (only models a member MSB places,
/// unless --all-models; Rules\ds2-tex-overrides.tsv replaces textures SotFS doesn't ship) (target slot from Rules\map-ids.tsv, key
/// "ds2-mAA_BB_00_00"): one TARGET_NNNNNN.mapbnd.dcx per DS2 model mNNNN (model m00NNNN, MapPieces.ModelNumber) and the
/// textures the pieces use in TT\TT_0000.tpfbhd. DS2 sources (ds2-map-survey): FLVER 0x20010 in model\map\m*.mapbhd
/// (BXF4: .acb + mNNNN.flv.dcx + .mte.dcx), textures in t*.tpfbhd (TPF format 0/1 DXT1, 5 DXT5, 23 DXT5nm normals).
/// Rules:
/// - materials: DS2 MTD -> M[ARSN].mtd, or M[ARSN]_al.mtd when alpha-tested (_Alp, Grass); layered [M] materials keep
///   their first layer; Shadow.mtd meshes (shadow casters only) are dropped; GI_* materials with GI data -> M[ARSN]_l / _l_al with the GI UV in
///   UV0.zw and DS3 DOL lightmaps (Ds2Gi; --gi off drops the GI maps as before);
/// - textures: albedo/specular under DX10 sRGB headers (lossless); DXT5nm normals -> BC7 X/Y in R/G;
/// - vertices: DS2 map meshes can be bound to nodes; positions/normals go through the bound node's world transform when
///   it isn't the identity, so the result is always static; DS3 static layout (MapPieces).
/// Checks: face indices in range, no NaN positions, every material texture found.
/// </summary>
public static class Ds2MapPieces
{
    public static int Run(string[] args)
    {
        string map = args[1], data = Ds2Collision.DefaultData;
        bool allModels = false;
        for (int i = 2; i < args.Length; i++) { if (args[i] == "--data") data = args[++i]; else if (args[i] == "--all-models") allModels = true; }
        string target = MapIds.Target("ds2-" + map), targetArea = target[..3];
        string outDir = Path.Combine(Program.BuildDir, "map", target), texOut = Path.Combine(Program.BuildDir, "map", targetArea);
        Directory.CreateDirectory(outDir); Directory.CreateDirectory(texOut);
        var problems = new List<string>();
        var donor = FLVER2.Read(BND4.Read(Path.Combine(Program.DataDir, "map", "m30_00_00_00", "m30_00_00_00_000500.mapbnd.dcx")).Files[0].Bytes);
        var mapbndDonor = BND4.Read(Path.Combine(Program.DataDir, "map", "m30_00_00_00", "m30_00_00_00_000500.mapbnd.dcx"));
        // DS3's alpha-blended unlit map material, as Lothric Castle's cloud layers use it (m30 901030): albedo + two
        // opacity masks, its own vertex layout (normal Half4, tangent, 5 UV sets) and GX list
        var cloud = FLVER2.Read(BND4.Read(Path.Combine(Program.DataDir, "map", "m30_00_00_00", "m30_00_00_00_901030.mapbnd.dcx")).Files[0].Bytes);
        var cloudLayout = cloud.BufferLayouts[cloud.Meshes[0].VertexBuffers[0].LayoutIndex];
        var cloudGx = cloud.GXLists[cloud.Materials[0].GXIndex];
        // DS3's water (Farron Keep m35 000007: M[ARSN]_Water, two layers of albedo/reflectance/shininess, three normal maps
        // the shader scrolls; three tangents, UV0 pair + UV1) for DS2's Water*/Sea* materials (Majula's sea, pools)
        var waterFl = FLVER2.Read(BND4.Read(Path.Combine(Program.DataDir, "map", "m35_00_00_00", "m35_00_00_00_000007.mapbnd.dcx")).Files[0].Bytes);
        var waterLayout = waterFl.BufferLayouts[waterFl.Meshes[0].VertexBuffers[0].LayoutIndex];
        var waterGx = waterFl.GXLists[waterFl.Materials[0].GXIndex];
        const string OpacityMtd = @"N:\FDP\data\Material\mtd\map\M[A]_al_m_NoLight_Opacity.mtd", OpacityP = "Fujir_Nolight_OpacityBlend_snp_Texture2D_";

        // every DS2 map built into this slot (Ds2Group: neighbours merged into the primary's slot), primary first
        var members = Ds2Group.Members(target);
        if (members.Count == 0) members.Add(map);
        // baked GI (Ds2Gi, --gi off|bounce|bounce+sunmask, default bounce): DS2 GI_* materials of models with GI data
        // become DS3's lightmapped M[ARSN]_l / _l_al, the GI UV (the vertex's last DS2 UV) in UV0.zw. Off = as before.
        var giMode = Ds2Gi.ParseMode(args);
        var giPlan = giMode == Ds2Gi.Mode.Off ? null : Ds2Gi.Plan(members, data);
        var giLog = new List<string>();
        var ds2Tex = new Dictionary<string, TPF.Texture>(StringComparer.OrdinalIgnoreCase);
        foreach (string gm in members)
        {
            string tbhdIn = Path.Combine(data, "model", "map", $"t{gm[1..]}.tpfbhd");
            foreach (var f in BXF4.Read(tbhdIn, Path.ChangeExtension(tbhdIn, ".tpfbdt")).Files)
                foreach (var t in TPF.Read(DCX.Is(f.Bytes) ? DCX.Decompress(f.Bytes) : f.Bytes).Textures) ds2Tex.TryAdd(t.Name, t);
        }

        // textures a map borrows from other maps' archives (Majula's rocks/trees/river): index every t*.tpfbhd by the
        // TPF names in its header (cheap), read the one that has it on demand. Also the binders and TPFs under
        // model\parts, model\obj and model\chr: the DS2 objects and statues baked into a map take their albedos from
        // there (2026-11-06: 119 Majula materials fell back to grey, e.g. EneStone_d in parts\body\bd_7630_f.bnd).
        Dictionary<string, string>? sharedIndex = null;
        bool Shared(string name, out TPF.Texture tex)
        {
            tex = null!;
            if (sharedIndex == null)
            {
                sharedIndex = new(StringComparer.OrdinalIgnoreCase);
                foreach (string h in Directory.GetFiles(Path.Combine(data, "model", "map"), "t*.tpfbhd").Where(h => !h.Contains("_low")))
                    foreach (var f in BXF4.Read(h, Path.ChangeExtension(h, ".tpfbdt")).Files)
                        sharedIndex.TryAdd(Path.GetFileName(f.Name).Split('.')[0], h);
                foreach (string sub in new[] { "parts", "obj", "chr" })
                {
                    string dir = Path.Combine(data, "model", sub);
                    if (!Directory.Exists(dir)) continue;
                    foreach (string f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
                        foreach (var t in ContainerTextures(f)) sharedIndex.TryAdd(t.Name, f);
                }
            }
            if (!sharedIndex.TryGetValue(name, out string? bhdPath)) return false;
            if (!bhdPath.EndsWith(".tpfbhd", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var t in ContainerTextures(bhdPath))
                    if (t.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) { tex = t; ds2Tex[name] = t; return true; }
                return false;
            }
            foreach (var f in BXF4.Read(bhdPath, Path.ChangeExtension(bhdPath, ".tpfbdt")).Files.Where(f => Path.GetFileName(f.Name).Split('.')[0].Equals(name, StringComparison.OrdinalIgnoreCase)))
                foreach (var t in TPF.Read(DCX.Is(f.Bytes) ? DCX.Decompress(f.Bytes) : f.Bytes).Textures)
                    if (t.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) { tex = t; ds2Tex[name] = t; return true; }
            return false;
        }

        var missing = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        var greyed = new List<string>();
        static IEnumerable<string> Spellings(string n)
        {
            yield return n;
            var m = System.Text.RegularExpressions.Regex.Match(n, @"^m\d\d_\d\d_(.+)$");
            string bare = m.Success ? m.Groups[1].Value : n;
            if (m.Success) yield return bare;
            foreach (string b in new[] { n, bare }.Distinct())
                if (!System.Text.RegularExpressions.Regex.IsMatch(b, @"_[dnsa]\d*$")) { yield return b + "_d"; yield return b.Replace("_0", "0") + "_d"; }
        }
        var outTex = new SortedDictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        string shininess = $"{target[..6]}_ds2_shininess";
        outTex[shininess] = Textures.Solid(48, 48, 48);
        // our own flat normal map: vanilla DS3 pieces always have one, and SYSTEX_DummyNormal (which we used for
        // materials without a normal map) isn't a texture DS3 ships, so those surfaces lit black/white
        string flatNormal = shininess.Replace("shininess", "flat_n");
        outTex[flatNormal] = Textures.FlatNormal();
        string grey = shininess.Replace("shininess", "grey");
        outTex[grey] = Textures.Solid(110, 104, 96);
        var pending = new Dictionary<string, (TPF.Texture Tex, bool Normal)>(StringComparer.OrdinalIgnoreCase);
        var maskPending = new Dictionary<string, TPF.Texture>(StringComparer.OrdinalIgnoreCase);   // opacity masks from albedo alpha
        string white = shininess.Replace("shininess", "white_m");
        outTex[white] = Textures.Solid(255, 255, 255);
        // explicit replacements for textures SotFS doesn't ship (Rules\ds2-tex-overrides.tsv: map, model, material, slot,
        // replacement), e.g. Forest m10_10 m0013's roof-edge strip "m0001" names m0001_d, which exists in no DS2 archive
        // (2026-11-06): it takes the roof slope's own albedo instead of grey
        var texOverrides = new Dictionary<(string, string, string, string), string>();
        string overridesPath = Path.Combine(AppContext.BaseDirectory, "Rules", "ds2-tex-overrides.tsv");
        if (File.Exists(overridesPath))
            foreach (var c in File.ReadLines(overridesPath).Where(l => l.Length > 0 && !l.StartsWith('#')).Select(l => l.Split('\t')).Where(c => c.Length >= 5))
                texOverrides[(c[0].ToLowerInvariant(), c[1].ToLowerInvariant(), c[2], c[3])] = c[4];
        var overridesUsed = new SortedSet<string>();
        string curMap = map, curModel = "";   // the DS2 source being converted (for the override keys)
        string Tex(FLVER2.Material m, string param, string label, bool normal)
        {
            var t = m.Textures.FirstOrDefault(x => x.ParamName == param);
            string name = t == null || string.IsNullOrEmpty(t.Path) ? "" : Path.GetFileNameWithoutExtension(t.Path);
            if (name == "") return "";
            if (texOverrides.TryGetValue((curMap.ToLowerInvariant(), curModel.ToLowerInvariant(), m.Name, param), out string? ov))
            {
                overridesUsed.Add($"{curMap}/{curModel}/{m.Name} {param}: {name} -> {ov}");
                name = ov;
            }
            // DS2 materials often name a texture with the map prefix the archive drops (m10_04_tree_00_d -> tree_00_d)
            // or without its _d suffix; try those spellings before the other maps' archives
            TPF.Texture? dt = null;
            foreach (string cand in Spellings(name))
                if (ds2Tex.TryGetValue(cand, out dt) || Shared(cand, out dt)) { name = cand; break; }
            if (dt == null) { problems.Add($"{label}: texture {name} not found"); missing.Add(name); return ""; }
            pending.TryAdd(name, (dt, normal || dt.Format == 23));    // encoded after the models, on every core
            return name + ".tga";
        }

        int pieces = 0, verts = 0, dropped = 0;
        var modelsSeen = new HashSet<string>();
        // map pieces of every member, then the DS2 objects placed in them that have no DS3 role of their own (props,
        // pillars, gates, chests, corpses: Ds2StaticObjects) as static pieces m7NNNNN, their binders' textures added
        // only the models a member's SotFS MSB places as map pieces: the mapbhds also carry dev leftovers no map ever
        // places, whose textures DS2 never shipped (2026-11-06: 88 of Majula's 89 grey materials were on such models,
        // e.g. m10_04 m0120..m9000, all of m10_34's m0000..m0203). Ds2Msb places nothing else. --all-models builds them all.
        var placed = members.Select(gmap => MSB2.Read(Path.Combine(data, "map", gmap, gmap + ".msb")).Parts.MapPieces
            .Select(p => p.ModelName).ToHashSet(StringComparer.OrdinalIgnoreCase)).ToList();
        var unplaced = new List<string>();
        var sources = members.SelectMany((gmap, gk) => BXF4.Read(Path.Combine(data, "model", "map", $"m{gmap[1..]}.mapbhd"), Path.Combine(data, "model", "map", $"m{gmap[1..]}.mapbdt")).Files
            .Where(f => f.Name.Contains(".flv")).OrderBy(f => f.Name)
            .Where(f =>
            {
                string n = Path.GetFileName(f.Name).Split('.')[0];
                if (allModels || placed[gk].Contains(n)) return true;
                unplaced.Add($"{gmap}\t{n}\tm{Ds2Group.Model(n, gk)}");
                return false;
            })
            .Select(f => (Bytes: f.Bytes, Ds2Name: Path.GetFileName(f.Name).Split('.')[0], Model: Ds2Group.Model(Path.GetFileName(f.Name).Split('.')[0], gk), Label: gk > 0 ? $"{gmap}/{Path.GetFileName(f.Name).Split('.')[0]}" : Path.GetFileName(f.Name).Split('.')[0], Map: gmap)));
        var staticObjects = Ds2StaticObjects.Models(members, data);
        foreach (var (objModel, number) in staticObjects)
        {
            var obnd = BND4.Read(Path.Combine(data, "model", "obj", objModel + ".bnd"));
            foreach (var tf in obnd.Files.Where(x => x.Name.EndsWith(".tpf", StringComparison.OrdinalIgnoreCase) || x.Name.EndsWith(".tpf.dcx", StringComparison.OrdinalIgnoreCase)))
                foreach (var t in TPF.Read(DCX.Is(tf.Bytes) ? DCX.Decompress(tf.Bytes).ToArray() : tf.Bytes).Textures) ds2Tex.TryAdd(t.Name, t);
        }
        sources = sources.Concat(staticObjects.Select(o => (Bytes: Ds2StaticObjects.Flver(o.Key, data), Ds2Name: o.Key, Model: o.Value, Label: o.Key, Map: "obj")));
        foreach (var src0 in sources)
        {
            var f = (Bytes: src0.Bytes, Name: src0.Ds2Name + ".flv");
            curMap = src0.Map; curModel = src0.Ds2Name;
            string ds2Name = src0.Label;
            string model = src0.Model;
            if (!modelsSeen.Add(model)) { problems.Add($"{ds2Name}: model number {model} already taken in the group (variant hash clash)"); continue; }
            var fl = FLVER2.Read(DCX.Is(f.Bytes) ? DCX.Decompress(f.Bytes) : f.Bytes);
            var world = fl.Nodes.Select((_, i) => NodeWorld(fl, i)).ToArray();
            var nf = new FLVER2
            {
                Header = new FLVER2.FLVERHeader
                {
                    BigEndian = false, Version = 0x20014, Unicode = true, Unk4A = donor.Header.Unk4A, Unk4C = donor.Header.Unk4C,
                    Unk5C = donor.Header.Unk5C, Unk5D = donor.Header.Unk5D, Unk68 = donor.Header.Unk68,
                    BoundingBoxMin = fl.Header.BoundingBoxMin, BoundingBoxMax = fl.Header.BoundingBoxMax,
                },
                Nodes = fl.Nodes, Dummies = fl.Dummies, GXLists = donor.GXLists.ToList(), Materials = new(), BufferLayouts = new() { MapPieces.StaticLayout() }, Meshes = new(),
            };
            var materialIndex = new Dictionary<int, int>();
            var blended = new HashSet<int>();   // our material indices drawn with the opacity-blend material
            var water = new HashSet<int>();     // ... with DS3's water material
            var lightmapped = new HashSet<int>();   // ... with M[ARSN]_l / _l_al (DS2 GI)
            int giK = members.IndexOf(src0.Map);
            Ds2Gi.Model? gi = giPlan != null && giK >= 0 && giPlan.TryGetValue((giK, src0.Ds2Name.ToLowerInvariant()), out var gm) && gm.Lightmapped ? gm : null;
            int giMats = 0, giOther = 0;
            for (int mi = 0; mi < fl.Materials.Count; mi++)
            {
                var m = fl.Materials[mi];
                string mtd = Path.GetFileName(m.MTD);
                if (mtd.StartsWith("Shadow", StringComparison.OrdinalIgnoreCase)) continue;
                bool alpha = mtd.Contains("_Alp") || mtd.Contains("Grass");
                bool unlit = mtd.StartsWith("NoLit", StringComparison.OrdinalIgnoreCase);   // DS2 sky/backdrops: DS3's unlit map material
                // DS2's alpha-BLENDED unlit cards (NoLit..._Alp, not _1bit: haze and cloud layers) have no DS3 equivalent
                // with plain texture slots; as alpha-tested cut-outs they showed as huge hard-edged planes in the sky
                // (2026-10-27). They are DS3's opacity-blend clouds instead: albedo = DS2 diffuse, opacity 1 = the
                // diffuse's alpha as a mask, opacity 2 = white (2026-10-28)
                if (unlit && mtd.Contains("_Alp") && !mtd.Contains("1bit"))
                {
                    var dt = m.Textures.FirstOrDefault(x => x.ParamName == "g_DiffuseTexture");
                    string albedo = dt == null ? "" : Tex(m, "g_DiffuseTexture", $"{ds2Name}/{m.Name}", false);
                    if (albedo == "") continue;
                    string an = Path.GetFileNameWithoutExtension(albedo);
                    TPF.Texture? src = null;
                    foreach (string cand in Spellings(an)) if (ds2Tex.TryGetValue(cand, out src) || Shared(cand, out src)) break;
                    if (src == null) continue;
                    maskPending.TryAdd(an + "_opm", src);
                    var s = dt!.TilingScale is { X: > 0 } ts ? ts : new Vector2(1, 1);
                    var bm = new FLVER2.Material { Name = m.Name, MTD = OpacityMtd, Textures = new() };
                    bm.Textures.Add(new FLVER2.Texture { ParamName = OpacityP + "1_GSBlendMap_AlbedoMap_0", Path = albedo, TilingScale = s });
                    bm.Textures.Add(new FLVER2.Texture { ParamName = OpacityP + "4_GSBlendMap_OpacityTexture1", Path = an + "_opm.tga", TilingScale = s });
                    bm.Textures.Add(new FLVER2.Texture { ParamName = OpacityP + "5_GSBlendMap_OpacityTexture2", Path = white + ".tga", TilingScale = new Vector2(1, 1) });
                    if (!nf.GXLists.Contains(cloudGx)) nf.GXLists.Add(cloudGx);
                    bm.GXIndex = nf.GXLists.IndexOf(cloudGx);
                    if (!nf.BufferLayouts.Contains(cloudLayout)) nf.BufferLayouts.Add(cloudLayout);
                    materialIndex[mi] = nf.Materials.Count; blended.Add(nf.Materials.Count);
                    nf.Materials.Add(bm);
                    continue;
                }
                if (mtd.StartsWith("Water", StringComparison.OrdinalIgnoreCase) || mtd.StartsWith("Sea", StringComparison.OrdinalIgnoreCase))
                {
                    string wl = $"{ds2Name}/{m.Name}";
                    string d1 = Tex(m, "g_DiffuseTexture", wl, false), b1 = Tex(m, "g_BumpmapTexture", wl, true);
                    string d2 = m.Textures.Any(t => t.ParamName == "g_DiffuseTexture2") ? Tex(m, "g_DiffuseTexture2", wl, false) : "";
                    string b2 = m.Textures.Any(t => t.ParamName == "g_BumpmapTexture2") ? Tex(m, "g_BumpmapTexture2", wl, true) : "";
                    string b3 = m.Textures.Any(t => t.ParamName == "g_DetailBumpmapTexture") ? Tex(m, "g_DetailBumpmapTexture", wl, true) : "";
                    if (d1 == "") d1 = grey + ".tga";
                    if (b1 == "") b1 = flatNormal + ".tga";
                    Vector2 WS(string p) => m.Textures.FirstOrDefault(x => x.ParamName == p)?.TilingScale is { X: > 0 } s ? s : new Vector2(1, 1);
                    var wm = new FLVER2.Material { Name = m.Name, MTD = @"N:\FDP\data\Material\mtd\map\M[ARSN]_Water.mtd", Textures = new() };
                    void W(string p, string v, Vector2 s) => wm.Textures.Add(new FLVER2.Texture { ParamName = p, Path = v, TilingScale = s });
                    W("g_DiffuseTexture", d1, WS("g_DiffuseTexture")); W("g_DiffuseTexture2", d2 == "" ? d1 : d2, WS(d2 == "" ? "g_DiffuseTexture" : "g_DiffuseTexture2"));
                    W("g_SpecularTexture", "Reflectance_060_060_060_r.tif", Vector2.One); W("g_SpecularTexture2", "Reflectance_060_060_060_r.tif", Vector2.One);
                    W("g_ShininessTexture", shininess + ".tga", Vector2.One); W("g_ShininessTexture2", shininess + ".tga", Vector2.One);
                    W("g_BumpmapTexture", b1, WS("g_BumpmapTexture")); W("g_BumpmapTexture2", b2 == "" ? b1 : b2, WS(b2 == "" ? "g_BumpmapTexture" : "g_BumpmapTexture2"));
                    W("g_BumpmapTexture3", b3 == "" ? b1 : b3, WS(b3 == "" ? "g_BumpmapTexture" : "g_DetailBumpmapTexture"));
                    if (!nf.GXLists.Contains(waterGx)) nf.GXLists.Add(waterGx);
                    wm.GXIndex = nf.GXLists.IndexOf(waterGx);
                    if (!nf.BufferLayouts.Contains(waterLayout)) nf.BufferLayouts.Add(waterLayout);
                    materialIndex[mi] = nf.Materials.Count; water.Add(nf.Materials.Count);
                    nf.Materials.Add(wm);
                    continue;
                }
                string ds3Mtd = unlit ? (alpha ? "M[A]_al_NoLight.mtd" : "M[A]_NoLight.mtd") : (alpha ? "M[ARSN]_al.mtd" : "M[ARSN].mtd");
                // DS2 GI material whose GI map is the model's converted one: DS3's lightmapped variant of the same material
                bool giMat = !unlit && mtd.StartsWith("GI_", StringComparison.OrdinalIgnoreCase);
                string giTex = Path.GetFileNameWithoutExtension(m.Textures.FirstOrDefault(x => x.ParamName == "g_GITexture")?.Path ?? "");
                bool lm = gi != null && giMat && giTex.Equals(gi.Stem, StringComparison.OrdinalIgnoreCase);
                if (giMat && gi != null && !lm) giOther++;
                if (lm) { ds3Mtd = alpha ? "M[ARSN]_l_al.mtd" : "M[ARSN]_l.mtd"; giMats++; }
                var nm = new FLVER2.Material { Name = m.Name, MTD = @"N:\FDP\data\Material\mtd\map\" + ds3Mtd, GXIndex = 0, Textures = new() };
                string label = $"{ds2Name}/{m.Name}";
                // DS2 specular maps are tinted colour maps; DS3 reads that slot as reflectance, so they showed as purple/blue
                // sheen on rocks, grass and the sea (2026-10-27 screenshots): every piece takes DS3's standard
                // non-metal reflectance instead (what 1,733 vanilla m30 materials use). A missing albedo gets grey, not
                // an empty slot (black building fronts).
                string diffuse = Tex(m, "g_DiffuseTexture", label, false), bump = Tex(m, "g_BumpmapTexture", label, true), specular = "";
                // layered DS2 materials ([M], [M_mask]): when layer 1 names a texture DS2 doesn't ship, layer 2 is what
                // the surface actually shows; only then neutral grey
                string diffuseParam = "g_DiffuseTexture";
                if (diffuse == "" && m.Textures.Any(t => t.ParamName == "g_DiffuseTexture2")) { diffuse = Tex(m, "g_DiffuseTexture2", label, false); diffuseParam = "g_DiffuseTexture2"; }
                if (bump == "" && m.Textures.Any(t => t.ParamName == "g_BumpmapTexture2")) bump = Tex(m, "g_BumpmapTexture2", label, true);
                if (diffuse == "")
                {
                    diffuse = grey + ".tga";
                    string wanted = string.Join("|", m.Textures.Where(t => t.ParamName.StartsWith("g_DiffuseTexture") && !string.IsNullOrEmpty(t.Path)).Select(t => Path.GetFileNameWithoutExtension(t.Path)));
                    greyed.Add($"{ds2Name}\t{m.Name}\t{mtd}\t{(wanted == "" ? "(no diffuse slot)" : wanted)}");
                }
                // DS2 repeats textures per slot (Majula's grass 30x): DS3 honours FLVER texture tiling too (vanilla
                // M[ARSN] slots use 2x), so each slot keeps its DS2 scale; shininess follows the albedo
                Vector2 Scale(string p) => m.Textures.FirstOrDefault(x => x.ParamName == p)?.TilingScale is { X: > 0 } s ? s : new Vector2(1, 1);
                void T(string p, string v, Vector2 s) => nm.Textures.Add(new FLVER2.Texture { ParamName = p, Path = v, TilingScale = s });
                T("g_DiffuseTexture", diffuse, Scale(diffuseParam));
                if (!unlit)
                {
                    T("g_SpecularTexture", specular == "" ? "Reflectance_060_060_060_r.tif" : specular, specular == "" ? new Vector2(1, 1) : Scale("g_SpecularTexture"));
                    T("g_ShininessTexture", shininess + ".tga", Scale("g_DiffuseTexture"));
                    T("g_BumpmapTexture", bump == "" ? flatNormal + ".tga" : bump, bump == "" ? new Vector2(1, 1) : Scale("g_BumpmapTexture"));
                    T("g_DisplacementTexture", "dummy128.tga", new Vector2(1, 1));
                    if (lm)
                    {
                        // the model's own map; atlas parts get "_atlasNNN" from the slot's btab (vanilla naming)
                        T("g_DOLTexture1", Ds2Gi.DolName(target, model, 0) + ".tga", new Vector2(1, 1));
                        T("g_DOLTexture2", Ds2Gi.DolName(target, model, 1) + ".tga", new Vector2(1, 1));
                        lightmapped.Add(nf.Materials.Count);
                    }
                }
                materialIndex[mi] = nf.Materials.Count;
                nf.Materials.Add(nm);
            }
            foreach (var mesh in fl.Meshes)
            {
                if (!materialIndex.TryGetValue(mesh.MaterialIndex, out int mat)) { dropped++; continue; }
                var nm = new FLVER2.Mesh
                {
                    Dynamic = 0, MaterialIndex = mat, NodeIndex = mesh.NodeIndex, BoneIndices = new(),
                    FaceSets = new(), VertexBuffers = new() { new FLVER2.VertexBuffer(blended.Contains(mat) ? nf.BufferLayouts.IndexOf(cloudLayout) : water.Contains(mat) ? nf.BufferLayouts.IndexOf(waterLayout) : 0) }, Vertices = new(),
                };
                foreach (var v in mesh.Vertices)
                {
                    var nv = new FLVER.Vertex(v);
                    nv.NormalW = 0;  // static, no bone list: DS3 reads NormalW as the bone index (DS2's per-leaf choice broke it; 2026-11-05)
                    // bound to a node: DS2 indexes the mesh's BoneIndices list (or the node table when the mesh has none)
                    int local = v.BoneIndices[0];
                    int node = mesh.BoneIndices.Count > 0 && local < mesh.BoneIndices.Count ? mesh.BoneIndices[local] : mesh.NodeIndex;
                    if (node >= 0 && node < world.Length && !world[node].IsIdentity)
                    {
                        nv.Position = Vector3.Transform(v.Position, world[node]);
                        nv.Normal = Vector3.Normalize(Vector3.TransformNormal(v.Normal, world[node]));
                    }
                    while (nv.UVs.Count < 2) nv.UVs.Add(nv.UVs.Count > 0 ? nv.UVs[0] : Vector3.Zero);
                    // UV0.zw: the lightmap UV for lightmapped materials (DS2's GI UV = its vertex's last UV set), else UV0
                    nv.UVs[1] = lightmapped.Contains(mat) && v.UVs.Count >= 2 ? v.UVs[^1] : nv.UVs[0];
                    while (nv.UVs.Count > 2) nv.UVs.RemoveAt(nv.UVs.Count - 1);
                    if (nv.Tangents.Count == 0) nv.Tangents.Add(new Vector4(1, 0, 0, 1));
                    while (nv.Tangents.Count > 1) nv.Tangents.RemoveAt(1);
                    // DS2 vertex colours are layer-blend weights/AO for its own shaders; DS3 multiplies albedo by them, which
                    // tinted paths purple/blue (2026-10-27): white, as vanilla DS3 static pieces mostly are
                    nv.Colors.Clear(); nv.Colors.Add(new FLVER.VertexColor(1f, 1f, 1f, 1f)); nv.Colors.Add(new FLVER.VertexColor(1f, 1f, 1f, 1f));
                    nv.BoneIndices = new FLVER.VertexBoneIndices(); nv.BoneWeights = new FLVER.VertexBoneWeights();
                    if (blended.Contains(mat))
                    {
                        // the cloud layout: UV0-2 Float2 + UV3 UByte4Norm (two sets) = 5 UV sets, all DS2's UV; no colours
                        var uv = nv.UVs[0]; nv.UVs = new() { uv, uv, uv, Vector3.Zero, Vector3.Zero };
                        nv.Colors.Clear();
                    }
                    if (water.Contains(mat))
                    {
                        // the water layout: three tangents, UV0 pair + UV1; colour 1
                        var t0 = nv.Tangents[0]; nv.Tangents = new() { t0, t0, t0 };
                        var uv = nv.UVs[0]; nv.UVs = new() { uv, v.UVs.Count > 1 ? v.UVs[1] : uv, uv };
                        nv.Colors = new() { new FLVER.VertexColor(1f, 1f, 1f, 1f) };
                    }
                    if (float.IsNaN(nv.Position.X + nv.Position.Y + nv.Position.Z)) problems.Add($"{ds2Name}: NaN vertex");
                    nm.Vertices.Add(nv);
                }
                foreach (var fs in mesh.FaceSets)
                {
                    var tris = fs.Triangulate(allowPrimitiveRestarts: true, includeDegenerateFaces: false);
                    if (tris.Any(i => i < 0 || i >= nm.Vertices.Count)) problems.Add($"{ds2Name}: face index out of range");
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
            if (giPlan != null && giK >= 0 && giPlan.TryGetValue((giK, src0.Ds2Name.ToLowerInvariant()), out var gp))
                giLog.Add($"m{model}\t{src0.Map}\t{src0.Ds2Name}\t{gp.Stem}\t{(gp.UsesBase ? "own map" : "")}\t{string.Join(",", gp.AtlasMap.Select(a => $"{gp.AtlasStem[a.Key]}->atlas{a.Value:000}"))}\t{gp.Placed}\t{giMats}\t{giOther}\t{(gp.Lightmapped ? "" : gp.Reason)}");
        }

        // textures: albedo relabels are instant; DXT5nm -> BC7 normals are the slow part, so all of them run in parallel
        var encoded = new System.Collections.Concurrent.ConcurrentDictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        // DXT5nm (TPF format 23) keeps X in alpha; a normal map stored as plain DXT1/DXT5 keeps X/Y in R/G (decoding
        // those as DXT5nm gave garbage normals: the black/white houses in the 2026-10-27 Majula screenshots)
        Parallel.ForEach(pending, kv => encoded[kv.Key] = kv.Value.Normal ? (kv.Value.Tex.Format == 23 ? Textures.NormalDxt5nm(kv.Value.Tex.Bytes) : Textures.Normal(kv.Value.Tex.Bytes))
            : Textures.Relabel(kv.Value.Tex.Bytes, kv.Value.Tex.Format == 5 ? Textures.BC3_UNORM_SRGB : Textures.BC1_UNORM_SRGB));
        // opacity masks: the albedo's alpha in every channel (BC1 linear, full mips)
        Parallel.ForEach(maskPending, kv =>
        {
            var img = Lordran.Tools.Textures.Dds.Read(kv.Value.Bytes).DecodeTop();
            for (int i = 0; i < img.Pixels.Length; i++) { byte a = img.Pixels[i].A; img.Pixels[i] = new Lordran.Tools.Textures.Rgba(a, a, a, 255); }
            encoded[kv.Key] = Textures.WriteDx10(img.Width, img.Height, img.MipChain().Select(x => Lordran.Tools.Textures.Bcn.Encode(Lordran.Tools.Textures.BcFormat.BC1, x)).ToList(), Textures.BC1_UNORM);
        });
        foreach (var (k, v) in encoded) outTex[k] = v;

        var arch = new BXF4 { Version = "07D7R6", Format = Binder.Format.IDs | Binder.Format.Names1 | Binder.Format.Names2 | Binder.Format.Compression, Unicode = true, Extended = 4, Files = new() };
        int id = 0;
        foreach (var (name, dds) in outTex)
        {
            var tpf = new TPF { Platform = TPF.TPFPlatform.PC, Encoding = 1, Flag2 = 3, Textures = new() { new TPF.Texture { Name = name, Format = Textures.TpfFormat(dds), Type = TPF.TexType.Texture, Bytes = dds } } };
            arch.Files.Add(new BinderFile(Binder.FileFlags.Flag1, id++, $"{name}.tpf.dcx", DCX.Compress(tpf.Write(), new DCX.DcxDfltCompressionInfo(DCX.DfltCompressionPreset.DCX_DFLT_10000_44_9))));
        }
        string tbhd = Path.Combine(texOut, $"{targetArea}_0000.tpfbhd");
        arch.Write(tbhd, Path.ChangeExtension(tbhd, ".tpfbdt"));
        Console.WriteLine($"{map}: {pieces} map pieces ({dropped} shadow-only meshes dropped), {verts:N0} vertices -> {outDir}; {outTex.Count} textures -> {tbhd}");
        foreach (var p in problems.Distinct().Take(15)) Console.WriteLine("  " + p);
        if (unplaced.Count > 0)
        {
            string unplacedLog = Path.Combine(Program.BuildDir, $"ds2-unplaced-{map}.tsv");
            File.WriteAllLines(unplacedLog, new[] { "DS2 map\tDS2 model\tDS3 model (not built)" }.Concat(unplaced));
            Console.WriteLine($"  skipped {unplaced.Count} unplaced models (dev leftovers no member MSB places; --all-models builds them): " +
                string.Join(", ", unplaced.GroupBy(u => u.Split('\t')[0]).Select(g => $"{g.Key} {g.Count()}")) + $"; listed in {unplacedLog}");
        }
        foreach (var o in overridesUsed) Console.WriteLine($"  texture override (Rules\\ds2-tex-overrides.tsv): {o}");
        if (greyed.Count > 0)
        {
            // every grey fallback with its source model and the DS2 texture it wanted (2026-11-06)
            string greyLog = Path.Combine(Program.BuildDir, $"ds2-grey-{map}.tsv");
            File.WriteAllLines(greyLog, new[] { "source model\tmaterial\tDS2 mtd\twanted diffuse" }.Concat(greyed));
            Console.WriteLine($"  {greyed.Count} materials with no albedo anywhere (grey), listed in {greyLog}: {string.Join(", ", greyed.Take(10).Select(g => g.Replace('\t', ' ')))}");
        }
        if (missing.Count > 0) Console.WriteLine($"  {missing.Count} texture names not found anywhere: {string.Join(" ", missing)}");
        if (giPlan != null)
        {
            // per model: which DS2 GI map and atlases it uses (ds2-gi converts them, ds2-env writes the btab rows)
            string giTsv = Path.Combine(Program.BuildDir, $"ds2-gi-models-{map}.tsv");
            File.WriteAllLines(giTsv, new[] { "DS3 model\tDS2 map\tDS2 model\tDS2 GI map\tbase\tatlases (DS2 -> ours)\tplaced\tlightmapped materials\tGI materials naming another map\tnot lightmapped because" }.Concat(giLog));
            Console.WriteLine($"  GI ({giMode}): {giLog.Count(l => l.Split('\t')[7] != "0")} models with lightmapped materials, {giLog.Sum(l => int.Parse(l.Split('\t')[7]))} materials M[ARSN]_l/_l_al; per model in {giTsv}");
        }
        else Console.WriteLine("  GI off: no lightmapped materials (as before)");
        return problems.Count > 0 ? 2 : 0;
    }

    /// <summary>The textures inside one DS2 file under model\: a TPF, or a BND3/BND4 (DCX or not) holding TPFs. Empty for
    /// anything else or a file that does not read.</summary>
    static IEnumerable<TPF.Texture> ContainerTextures(string path)
    {
        var result = new List<TPF.Texture>();
        try
        {
            byte[] bytes = File.ReadAllBytes(path);
            if (DCX.Is(bytes)) bytes = DCX.Decompress(bytes);
            void AddTpf(byte[] b)
            {
                if (DCX.Is(b)) b = DCX.Decompress(b);
                if (TPF.Is(b)) result.AddRange(TPF.Read(b).Textures);
            }
            if (TPF.Is(bytes)) AddTpf(bytes);
            else if (BND4.Is(bytes)) foreach (var f in BND4.Read(bytes).Files) { if (f.Name.Contains(".tpf", StringComparison.OrdinalIgnoreCase)) AddTpf(f.Bytes); }
            else if (BND3.Is(bytes)) foreach (var f in BND3.Read(bytes).Files) { if (f.Name.Contains(".tpf", StringComparison.OrdinalIgnoreCase)) AddTpf(f.Bytes); }
        }
        catch (Exception) { }
        return result;
    }

    /// <summary>A FLVER node's world transform (scale, rotation XZY Euler radians as FLVER stores them, translation;
    /// parents applied).</summary>
    static Matrix4x4 NodeWorld(FLVER2 fl, int i)
    {
        var m = Matrix4x4.Identity;
        for (int n = i; n >= 0 && n < fl.Nodes.Count; n = fl.Nodes[n].ParentIndex)
            m *= fl.Nodes[n].ComputeLocalTransform();
        return m;
    }
}
