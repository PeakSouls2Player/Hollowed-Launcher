using System.Numerics;
using Lordran.Tools.Commands;
using SoulsFormats;

namespace BonfireCollection.Commands;

/// <summary>
/// ds2-armor [--probe] [--only NNNN ...] [--slot HD|BD|AM|LG] [--refresh]: every DS2 armour part as a DS3 armour part.
/// Source: DS2 model\parts\{head,body,arm,leg}\{hd,bd,am,lg}_NNNN_{m,f}.bnd (BND4: NAME.flv, NAME_n_d/_n/_s .tpf, cloth
/// hkx/clm, FB_NNNN_M.acb). Target: data\ds3-build\parts\{HD,BD,AM,LG}_{M,F}_MMMM.partsbnd.dcx (+ _l, same content),
/// laid out like the slot's vanilla set-1000 part (100 = TPF, 200 = FLVER, its two vertex layouts). Model ids: DS3 leaves 1300-1899 free; every DS2 model id
/// (shared by the slots of a set) takes 1300 + index in id order (Rules\ds2-armor-models.tsv). A DS2 part with only an
/// _m file is unisex: the _f file is a copy (DS3 asks for _F on a female character).
/// Skeleton rule (the PlayerRig rebind, other direction): both player rigs name their bones alike ("L_UpperArm"); DS2's
/// player skeleton comes from bd_1060_m (66 nodes), DS3's from c0000.chrbnd's FLVER. A vertex skinned to DS2 bone b
/// moves rigidly with b from DS2's bind pose into DS3's: p' = Σ wᵢ · p · W2[bᵢ]⁻¹ · W3[m(bᵢ)]; a DS2 bone DS3 lacks
/// moves with its nearest DS2 ancestor DS3 has. The output FLVER carries DS3's whole skeleton (c0000's nodes) and
/// vertices index it directly (v20014 parts have no per-mesh palette). DS2 cloth is dropped (DS3 cloth is a different
/// Havok setup): cloth meshes stay, skinned rigidly to their bones.
/// Materials: DS3's part shader P[ARSN].mtd (albedo, reflectance, shininess, normal) for opaque parts,
/// P[ARSN]_al for DS2 alpha-tested ones; textures as for weapons (sRGB albedo, DXT5nm → BC7, neutral reflectance).
/// --probe prints both skeletons, the name map and the bind-pose frame check without writing anything.
/// </summary>
public static class Ds2Armor
{
    static readonly (string Folder, string Ds2, string Ds3)[] Slots = { ("head", "hd", "HD"), ("body", "bd", "BD"), ("arm", "am", "AM"), ("leg", "lg", "LG") };

    public static int Run(string[] args)
    {
        string data = Ds2Collision.DefaultData; bool probe = false, refresh = false; string? slot = null;
        var only = new HashSet<string>();
        for (int i = 1; i < args.Length; i++)
        {
            if (args[i] == "--data") data = args[++i]; else if (args[i] == "--probe") probe = true; else if (args[i] == "--refresh") refresh = true;
            else if (args[i] == "--slot") slot = args[++i].ToUpperInvariant();
            else if (args[i] == "--only") while (i + 1 < args.Length && !args[i + 1].StartsWith("--")) only.Add(args[++i]);
        }
        var ds3Skel = FLVER2.Read(BND4.Read(Path.Combine(Program.DataDir, "chr", "c0000.chrbnd.dcx")).Files.First(f => f.Name.EndsWith(".flver", StringComparison.OrdinalIgnoreCase)).Bytes);
        var ds2Part = FLVER2.Read(BND4.Read(Path.Combine(data, "model", "parts", "body", "bd_1060_m.bnd")).Files.First(f => f.Name.EndsWith(".flv", StringComparison.OrdinalIgnoreCase)).Bytes);
        var ds2Skel = new FLVER2 { Nodes = ds2Part.Nodes.Take(ds2Part.Nodes.FindIndex(n => n.Name.StartsWith("BD_", StringComparison.OrdinalIgnoreCase))).ToList() };
        var rig = new Rig(ds2Skel, ds3Skel);
        if (probe) return rig.Probe();
        int ci = Array.IndexOf(args, "--check");
        if (ci > 0) return Check(args[ci + 1], ds3Skel);
        // the FLVER writer's own exception is hidden behind its unfilled-reservation error: show the first one
        if (args.Contains("--debug")) { int seen = 0; AppDomain.CurrentDomain.FirstChanceException += (_, e) => { if (Interlocked.Increment(ref seen) <= 3) Console.WriteLine("first-chance: " + e.Exception.GetType().Name + " " + e.Exception.Message + " " + e.Exception.StackTrace?.Split('\n').FirstOrDefault()?.Trim()); }; }

        string outDir = Path.Combine(Program.BuildDir, "parts"); Directory.CreateDirectory(outDir);
        // per slot: vanilla set 1000 (P[ARSN] part shaders; its vertex layout: colours 0/1, UV0 Short4 + UV1 Byte4)
        var templates = Slots.ToDictionary(s => s.Ds3, s => BND4.Read(Path.Combine(Program.DataDir, "parts", $"{s.Ds3.ToLowerInvariant()}_m_1000.partsbnd.dcx")));
        // DS2's shared part textures (naked skin BD_1001_*, underwear): parts\common.commonbnd.dcx
        var common = new Dictionary<string, TPF.Texture>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in BND4.Read(Path.Combine(data, "model", "parts", "common.commonbnd.dcx")).Files.Where(f => f.Name.EndsWith(".tpf", StringComparison.OrdinalIgnoreCase)))
            foreach (var t in TPF.Read(DCX.Is(f.Bytes) ? DCX.Decompress(f.Bytes) : f.Bytes).Textures) common.TryAdd(t.Name, t);

        // every DS2 armour model id across the four slots, in id order -> DS3 1300 + index
        var files = new List<(string Slot, string Ds3Prefix, string Id, string Gender, string Path)>();
        foreach (var (folder, p2, p3) in Slots)
            foreach (string f in Directory.GetFiles(Path.Combine(data, "model", "parts", folder), p2 + "_*_?.bnd"))
            {
                var n = Path.GetFileNameWithoutExtension(f).Split('_');   // bd 1490 m
                if (n.Length != 3 || n[2] is not ("m" or "f")) continue;
                files.Add((folder, p3, n[1], n[2], f));
            }
        var ids = files.Select(f => f.Id).Distinct().Order().ToList();
        if (ids.Count > 600) { Console.Error.WriteLine($"{ids.Count} DS2 armour models do not fit DS3's free 1300-1899"); return 1; }
        var ds3Of = ids.Select((id, i) => (id, i)).ToDictionary(x => x.id, x => 1300 + x.i);
        var map = new List<string> { "# DS2 armour model -> DS3 armour model id (ds2-armor)", "# ds2Model\tds3Model" };
        map.AddRange(ids.Select(id => $"{id}\t{ds3Of[id]}"));
        File.WriteAllLines(Path.Combine(AppContext.BaseDirectory, "Rules", "ds2-armor-models.tsv"), map);
        File.WriteAllLines(@"C:\Modding\BonfireCollection\src\BonfireCollection\Rules\ds2-armor-models.tsv", map);

        var jobs = files.Where(f => (only.Count == 0 || only.Contains(f.Id)) && (slot == null || f.Ds3Prefix == slot)).ToList();
        int ok = 0, failed = 0, skipped = 0;
        var problems = new System.Collections.Concurrent.ConcurrentBag<string>();
        Parallel.ForEach(jobs, j =>
        {
            string name = $"{j.Ds3Prefix}_{j.Gender.ToUpperInvariant()}_{ds3Of[j.Id]:0000}";
            if (!refresh && only.Count == 0 && File.Exists(Path.Combine(outDir, name.ToLowerInvariant() + "_l.partsbnd.dcx"))) { Interlocked.Increment(ref skipped); return; }
            try
            {
                var bnd = Convert(j.Path, name, rig, templates[j.Ds3Prefix], common, outDir, problems);
                // unisex DS2 part: the female file is the same model
                if (j.Gender == "m" && !files.Any(x => x.Slot == j.Slot && x.Id == j.Id && x.Gender == "f"))
                    Write(bnd, $"{j.Ds3Prefix}_F_{ds3Of[j.Id]:0000}", outDir, renameFrom: name);
                Interlocked.Increment(ref ok);
            }
            catch (Exception e) { problems.Add($"{Path.GetFileName(j.Path)}: {e.GetType().Name} {e.Message[..Math.Min(200, e.Message.Length)]} {e.StackTrace?.Split('\n').FirstOrDefault()?.Trim()}"); Interlocked.Increment(ref failed); }
        });
        Console.WriteLine($"DS2 armour parts: {ok} converted, {skipped} kept, {failed} failed ({ids.Count} models -> 1300..{1299 + ids.Count}) -> {outDir}");
        foreach (var x in problems.Take(20)) Console.WriteLine("  " + x);
        if (problems.Count > 20) Console.WriteLine($"  ... {problems.Count} problems");
        return failed > 0 ? 2 : 0;
    }

    static BND4 Convert(string path, string name, Rig rig, BND4 template, Dictionary<string, TPF.Texture> common, string outDir, System.Collections.Concurrent.ConcurrentBag<string> problems)
    {
        var tFlver = FLVER2.Read(template.Files.First(f => f.ID == 200).Bytes);
        var bnd = BND4.Read(path);
        var src = FLVER2.Read(bnd.Files.First(f => f.Name.EndsWith(".flv", StringComparison.OrdinalIgnoreCase)).Bytes);
        var tex = new Dictionary<string, TPF.Texture>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in bnd.Files.Where(f => f.Name.EndsWith(".tpf", StringComparison.OrdinalIgnoreCase)))
            foreach (var t in TPF.Read(DCX.Is(f.Bytes) ? DCX.Decompress(f.Bytes) : f.Bytes).Textures) tex.TryAdd(t.Name, t);
        foreach (var (k, t) in common) tex.TryAdd(k, t);

        var tpf = new TPF { Platform = TPF.TPFPlatform.PC, Encoding = 1, Flag2 = 3, Textures = new() };
        var added = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var cached = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        string prev = Path.Combine(outDir, name.ToLowerInvariant() + ".partsbnd.dcx");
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
                BigEndian = false, Version = 0x20014, Unicode = true, Unk4A = tFlver.Header.Unk4A, Unk4C = tFlver.Header.Unk4C, Unk5C = tFlver.Header.Unk5C,
                Unk5D = tFlver.Header.Unk5D, Unk68 = tFlver.Header.Unk68,
            },
            Nodes = rig.Ds3Nodes.Select(n => new FLVER.Node(n)).ToList(), Dummies = new(), GXLists = tFlver.GXLists, Materials = new(), BufferLayouts = tFlver.BufferLayouts, Meshes = new(),
        };
        // A bone of the part's own that the player skeleton lacks moves with its nearest ancestor in this part that the
        // skeleton has: DS2 helms skin to the face bones (Face_Eye_C, Face_Nose, Face_Lower_S, Face_Middle_S, children
        // of Head), and by name alone they fell to Pelvis, so a helm's visor, cheeks and chin stayed with the hips.
        var known = src.Nodes.Select((n, i) => { int j = i; while (j >= 0 && !rig.Knows(src.Nodes[j].Name)) j = src.Nodes[j].ParentIndex; return j >= 0 ? src.Nodes[j].Name : n.Name; }).ToArray();
        var rebind = known.Select(rig.Rebind).ToArray();
        var target = known.Select(rig.Map).ToArray();
        var min = new Vector3(float.MaxValue); var max = new Vector3(float.MinValue);
        int unweighted = 0;
        foreach (var sm in src.Meshes)
        {
            var m = src.Materials[sm.MaterialIndex];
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
            if (diffuse == "") { problems.Add($"{name}: material {m.Name} has no DS2 albedo in its binder ({string.Join(",", m.Textures.Select(x => Path.GetFileName(x.Path)))}), dropped"); continue; }
            string mtd = Path.GetFileNameWithoutExtension(m.MTD);
            bool alpha = mtd.Contains("Alp", StringComparison.OrdinalIgnoreCase) || mtd.Contains("_Edge", StringComparison.OrdinalIgnoreCase);
            var nm = new FLVER2.Material { Name = m.Name, MTD = alpha ? @"N:\FDP\data\Material\mtd\parts\P[ARSN]_al.mtd" : @"N:\FDP\data\Material\mtd\parts\P[ARSN].mtd", GXIndex = -1, Textures = new() };
            void P(string p, string v) => nm.Textures.Add(new FLVER2.Texture { ParamName = p, Path = v, TilingScale = new Vector2(1, 1) });
            P("g_DiffuseTexture", diffuse); string specSrc = Spec(), refl = specSrc == "" ? name + "_r" : specSrc + "_refl";
            if (specSrc != "") Add(refl, () => Textures.Ds2Reflectance(tex[specSrc].Bytes), true);
            P("g_SpecularTexture", refl + ".tga"); P("g_ShininessTexture", name + "_s.tga");
            P("g_BumpmapTexture", bump == "" ? name + "_flat_n.tga" : bump); P("g_DisplacementTexture", "dummy128.tga");
            fl.Materials.Add(nm);

            var mesh = new FLVER2.Mesh { Dynamic = 1, MaterialIndex = fl.Materials.Count - 1, NodeIndex = 0, BoneIndices = new(), FaceSets = new(), VertexBuffers = new() { new FLVER2.VertexBuffer(1) }, Vertices = new() };
            foreach (var v in sm.Vertices)
            {
                var infl = new List<(int Node, float W)>();
                for (int k = 0; k < 4; k++)
                {
                    float w = v.BoneWeights[k];
                    if (w <= 0) continue;
                    int l = v.BoneIndices[k];
                    infl.Add((sm.BoneIndices.Count > 0 ? sm.BoneIndices[Math.Min(l, sm.BoneIndices.Count - 1)] : l, w));
                }
                if (infl.Count == 0) { unweighted++; infl.Add((sm.BoneIndices.Count > 0 ? sm.BoneIndices[Math.Min(v.BoneIndices[0], sm.BoneIndices.Count - 1)] : sm.NodeIndex, 1f)); }
                float sum = infl.Sum(x => x.W);
                Vector3 pos = Vector3.Zero, nrm = Vector3.Zero, tan = Vector3.Zero;
                var dst = new Dictionary<int, float>();
                foreach (var (node, w0) in infl)
                {
                    int nd = Math.Clamp(node, 0, src.Nodes.Count - 1);
                    float w = w0 / sum; var M = rebind[nd];
                    pos += w * Vector3.Transform(v.Position, M);
                    nrm += w * Vector3.TransformNormal(v.Normal, M);
                    if (v.Tangents.Count > 0) tan += w * Vector3.TransformNormal(new Vector3(v.Tangents[0].X, v.Tangents[0].Y, v.Tangents[0].Z), M);
                    dst[target[nd]] = dst.GetValueOrDefault(target[nd]) + w;
                }
                var nv = new FLVER.Vertex(v) { Position = pos, Normal = nrm.LengthSquared() > 1e-12f ? Vector3.Normalize(nrm) : Vector3.UnitY, NormalW = 0 };
                float tw = v.Tangents.Count > 0 ? v.Tangents[0].W : 1;
                nv.Tangents = new() { new Vector4(tan.LengthSquared() > 1e-12f ? Vector3.Normalize(tan) : Vector3.UnitX, tw) };
                var uv0 = v.UVs.Count > 0 ? v.UVs[0] : Vector3.Zero;
                nv.UVs = new() { uv0, uv0, Vector3.Zero };   // UV0 Short4 = two sets, UV1 Byte4 = one more
                nv.Colors = new() { new FLVER.VertexColor(1f, 1f, 1f, 1f), new FLVER.VertexColor(1f, 1f, 1f, 1f) };
                var top = dst.OrderByDescending(x => x.Value).Take(4).ToList();
                float ts = top.Sum(x => x.Value);
                nv.BoneIndices = new FLVER.VertexBoneIndices(); nv.BoneWeights = new FLVER.VertexBoneWeights();
                for (int k = 0; k < top.Count; k++) { nv.BoneIndices[k] = top[k].Key; nv.BoneWeights[k] = top[k].Value / ts; }
                mesh.Vertices.Add(nv);
                min = Vector3.Min(min, pos); max = Vector3.Max(max, pos);
            }
            var fs = sm.FaceSets.FirstOrDefault(f => f.Flags == FLVER2.FaceSet.FSFlags.None) ?? sm.FaceSets[0];
            var tris = fs.Triangulate(allowPrimitiveRestarts: true, includeDegenerateFaces: false);
            foreach (var flags in new[] { FLVER2.FaceSet.FSFlags.None, FLVER2.FaceSet.FSFlags.LodLevel1, FLVER2.FaceSet.FSFlags.LodLevel2 })
                mesh.FaceSets.Add(new FLVER2.FaceSet(flags, false, fs.CullBackfaces, 0, new List<int>(tris)));
            fl.Meshes.Add(mesh);
        }
        if (fl.Meshes.Count == 0) throw new InvalidDataException("no mesh with textures");
        var v0 = fl.Meshes[0].Vertices[0];
        System.Diagnostics.Debug.WriteLine("");
        if (Environment.GetEnvironmentVariable("BC_DEBUG") == "1") Console.WriteLine($"{name} v0: pos {v0.Positions.Count} nrm {v0.Normals.Count} nw {v0.NormalWs.Count} uv {v0.UVs.Count} tan {v0.Tangents.Count} col {v0.Colors.Count}; layout {string.Join(" ", fl.BufferLayouts[1].Select(m => m.Semantic + "" + m.Index + ":" + m.Type))}");
        if (unweighted > 0) problems.Add($"{name}: {unweighted} unweighted vertices bound to their first bone");
        fl.Header.BoundingBoxMin = min; fl.Header.BoundingBoxMax = max;
        foreach (var n in fl.Nodes) { n.BoundingBoxMin = min; n.BoundingBoxMax = max; }
        // run 22: the shipping layout (see ShippingTemplate); the set-1000 layout above drew nothing in game
        Restyle(fl, name, Shipping(name[..2]));

        var outBnd = new BND4 { Format = template.Format, BigEndian = false, Unicode = true, Extended = template.Extended, Unk04 = template.Unk04, Unk05 = template.Unk05, Version = template.Version, BitBigEndian = template.BitBigEndian, Files = new() };
        string tName = Path.GetFileNameWithoutExtension(template.Files.First(f => f.ID == 200).Name);
        string root = Path.GetDirectoryName(template.Files.First(f => f.ID == 200).Name)!.Replace(tName, name);
        outBnd.Files.Add(new BinderFile(Binder.FileFlags.Flag1, 100, $@"{root}\{name}.tpf", tpf.Write()));
        outBnd.Files.Add(new BinderFile(Binder.FileFlags.Flag1, 200, $@"{root}\{name}.flver", fl.Write()));
        Write(outBnd, name, outDir, null);
        return outBnd;
    }

    /// <summary>--check PART: does the converted mesh sit on DS3's bind pose? Per bone, the vertices it dominates
    /// (weight ≥ 0.9), their centre and its distance to the bone's DS3 bind position (a vertex left in DS2's pose would
    /// be off by DS2→DS3's joint differences). Also every bone index in range and weights summing to 1.</summary>
    static int Check(string part, FLVER2 ds3Skel)
    {
        var fl = FLVER2.Read(BND4.Read(part).Files.First(f => f.ID == 200).Bytes);
        var w3 = ChrCompare.World(ds3Skel);
        int bad = 0;
        var perBone = new Dictionary<int, (Vector3 Sum, int N)>();
        foreach (var m in fl.Meshes)
            foreach (var v in m.Vertices)
            {
                float s = 0; for (int k = 0; k < 4; k++) { s += v.BoneWeights[k]; if (v.BoneWeights[k] > 0 && v.BoneIndices[k] >= fl.Nodes.Count) bad++; }
                if (Math.Abs(s - 1) > 4f / 255) bad++;
                for (int k = 0; k < 4; k++)
                    if (v.BoneWeights[k] >= 0.9f) { var e = perBone.GetValueOrDefault(v.BoneIndices[k]); perBone[v.BoneIndices[k]] = (e.Sum + v.Position, e.N + 1); }
            }
        Console.WriteLine($"{Path.GetFileName(part)}: {fl.Meshes.Count} meshes, {fl.Meshes.Sum(m => m.Vertices.Count)} vertices, {bad} bad weights/indices, bounds {fl.Header.BoundingBoxMin} .. {fl.Header.BoundingBoxMax}");
        foreach (var (b, e) in perBone.OrderBy(x => x.Key))
        {
            var c = e.Sum / e.N;
            Console.WriteLine($"  {fl.Nodes[b].Name,-16} {e.N,6} vertices, centre {c:0.000} bone {w3[b].Translation:0.000} distance {Vector3.Distance(c, w3[b].Translation):0.000}");
        }
        return bad > 0 ? 2 : 0;
    }

    /// <summary>
    /// Shipping DS3 armour parts per slot (the ones GearPort's DS1 → DS3 port takes its layout and materials from).
    /// Run 22, 2026-11-16 (Michael: "Some of the Armor inside Ds3 is invisible"): the parts above were laid out like the
    /// set-1000 parts (hd_m_1000 ...), pre-release leftovers (o9940 test textures, a 190-node skeleton, P[ARSN] shaders with
    /// no GX list) that no shipping piece uses, and DS3 drew nothing of them: a DS2 hood worn in game showed the bare head.
    /// <see cref="Restyle"/> puts a part on the shipping layout: the slot shader with its GX list, SAT_Equip texture slots, the
    /// skinned buffer layout, a model node, per-bone boxes in each bone's frame (as GearPort's Ds3From1Armor.BuildPart).
    /// </summary>
    public static readonly Dictionary<string, string> ShippingTemplate = new(StringComparer.OrdinalIgnoreCase) { ["HD"] = "hd_m_2200", ["BD"] = "bd_m_6100", ["AM"] = "am_m_2000", ["LG"] = "lg_m_2200" };
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, FLVER2> ShippingCache = new(StringComparer.OrdinalIgnoreCase);
    static FLVER2 Shipping(string slot) => ShippingCache.GetOrAdd(slot, s => FLVER2.Read(BND4.Read(Path.Combine(Program.DataDir, "parts", ShippingTemplate[s] + ".partsbnd.dcx")).Files.First(f => f.ID == 200).Bytes));

    /// <summary>The part's FLVER on the shipping layout of <paramref name="t"/>; geometry, skinning and textures unchanged.
    /// <paramref name="name"/> = the part name (HD_M_1303). Rerunnable: a part already on it is rewritten the same way.</summary>
    public static void Restyle(FLVER2 fl, string name, FLVER2 t)
    {
        var layout = t.BufferLayouts.First(l => l.Any(m => m.Semantic == FLVER.LayoutSemantic.BoneWeights));
        var tMat = t.Materials[0];
        string texDir = $@"N:\FDP\data\Model\parts\FullBody\FB_{name[3]}_{name[5..]}\{name}\tex\";
        string Stem(FLVER2.Material m, params string[] ps)
        {
            var x = m.Textures.FirstOrDefault(q => ps.Any(p => q.ParamName.Contains(p, StringComparison.OrdinalIgnoreCase)) && !string.IsNullOrEmpty(q.Path));
            return x == null ? "" : Path.GetFileNameWithoutExtension(x.Path.Replace('\\', '/'));
        }
        var mats = new List<FLVER2.Material>();
        foreach (var m in fl.Materials)
        {
            string mtd = Path.GetFileNameWithoutExtension(m.MTD.Replace('\\', '/'));
            bool alpha = mtd.Contains("_al", StringComparison.OrdinalIgnoreCase) || mtd.EndsWith("_e", StringComparison.OrdinalIgnoreCase);
            string a = Stem(m, "g_Diffuse", "AlbedoMap"), r = Stem(m, "g_Specular", "ReflectanceMap"), n = Stem(m, "g_Bumpmap", "NormalMap");
            var nm = new FLVER2.Material { Name = m.Name, MTD = alpha ? tMat.MTD.Replace("[ARSN].mtd", "[ARSN]_e.mtd") : tMat.MTD, GXIndex = tMat.GXIndex, Index = 0, Textures = new() };
            foreach (var tt in tMat.Textures)
            {
                string v = tt.ParamName.Contains("AlbedoMap") && a != "" ? texDir + a + ".tif" : tt.ParamName.Contains("NormalMap") && n != "" ? texDir + n + ".tif"
                    : tt.ParamName.Contains("ReflectanceMap") && r != "" ? texDir + r + ".tif" : tt.Path;
                nm.Textures.Add(new FLVER2.Texture { ParamName = tt.ParamName, Path = v, TilingScale = tt.TilingScale });
            }
            mats.Add(nm);
        }
        fl.Materials = mats;
        fl.GXLists = t.GXLists;
        fl.BufferLayouts = [layout];
        fl.Header.Version = t.Header.Version; fl.Header.Unicode = t.Header.Unicode; fl.Header.Unk4A = t.Header.Unk4A; fl.Header.Unk4C = t.Header.Unk4C;
        fl.Header.Unk5C = t.Header.Unk5C; fl.Header.Unk5D = t.Header.Unk5D; fl.Header.Unk68 = t.Header.Unk68;

        // the bones (DS3's c0000 nodes) plus one model node the meshes hang off, as shipping parts do
        // Any model node goes, not only this part's: a unisex DS2 part's _F file is a copy of the _M one and kept HD_M_NNNN
        // beside the new HD_F_NNNN (24 female helms had 138 nodes).
        int bones = fl.Nodes.FindIndex(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase)
            || System.Text.RegularExpressions.Regex.IsMatch(x.Name, @"^(HD|BD|AM|LG)_[MFA]_\d{4}$", System.Text.RegularExpressions.RegexOptions.IgnoreCase));
        if (bones >= 0) fl.Nodes.RemoveRange(bones, fl.Nodes.Count - bones);
        var world = ChrCompare.World(fl);
        var inv = world.Select(w => { Matrix4x4.Invert(w, out var i); return i; }).ToArray();
        foreach (var nd in fl.Nodes) { nd.BoundingBoxMin = new Vector3(float.MaxValue); nd.BoundingBoxMax = new Vector3(float.MinValue); }
        int modelNode = fl.Nodes.Count;
        fl.Nodes.Add(new FLVER.Node { Name = name, ParentIndex = -1, FirstChildIndex = -1, NextSiblingIndex = -1, PreviousSiblingIndex = -1, Scale = Vector3.One,
            BoundingBoxMin = new Vector3(float.MaxValue), BoundingBoxMax = new Vector3(float.MinValue) });
        foreach (var mesh in fl.Meshes)
        {
            mesh.NodeIndex = modelNode;
            mesh.Dynamic = 1;
            mesh.BoneIndices = new();
            mesh.VertexBuffers = [new FLVER2.VertexBuffer(0)];
            foreach (var v in mesh.Vertices)
            {
                var uv0 = v.UVs.Count > 0 ? v.UVs[0] : Vector3.Zero;
                v.UVs = [uv0, uv0, new Vector3(0.8f, 0.8f, 0), new Vector3(0.8f, 0, 0)];
                v.Colors = new();
                v.Bitangent = Vector4.Zero;
                for (int k = 0; k < 4; k++)
                {
                    if (v.BoneWeights[k] <= 0) continue;
                    int b = v.BoneIndices[k];
                    if (b < 0 || b >= modelNode) continue;
                    var lp = Vector3.Transform(v.Position, inv[b]);
                    var nd = fl.Nodes[b];
                    nd.BoundingBoxMin = Vector3.Min(nd.BoundingBoxMin, lp); nd.BoundingBoxMax = Vector3.Max(nd.BoundingBoxMax, lp);
                }
            }
        }
        var all = fl.Meshes.SelectMany(m => m.Vertices).Select(v => v.Position).ToList();
        if (all.Count > 0) { fl.Header.BoundingBoxMin = all.Aggregate(Vector3.Min); fl.Header.BoundingBoxMax = all.Aggregate(Vector3.Max); }
    }

    /// <summary>ds2-armor-restyle [--only NNNN ...]: <see cref="Restyle"/> on the DS2 armour parts already in the build (ids
    /// 1300-1599, both genders and the _l twins), rewritten in place. No texture is re-encoded.</summary>
    public static int RunRestyle(string[] args)
    {
        var only = new HashSet<string>();
        for (int i = 1; i < args.Length; i++) if (args[i] == "--only") while (i + 1 < args.Length && !args[i + 1].StartsWith("--")) only.Add(args[++i]);
        string dir = Path.Combine(Program.BuildDir, "parts");
        var templates = ShippingTemplate.ToDictionary(kv => kv.Key, kv => FLVER2.Read(BND4.Read(Path.Combine(Program.DataDir, "parts", kv.Value + ".partsbnd.dcx")).Files.First(f => f.ID == 200).Bytes), StringComparer.OrdinalIgnoreCase);
        var parts = Directory.GetFiles(dir, "??_?_1???.partsbnd.dcx")
            .Where(p => { var s = Path.GetFileName(p); int id = int.Parse(s[5..9]); return id is >= 1300 and < 1600 && "hd bd am lg".Contains(s[..2]) && (only.Count == 0 || only.Contains(s[5..9])); }).ToList();
        int ok = 0, failed = 0;
        var problems = new System.Collections.Concurrent.ConcurrentBag<string>();
        Parallel.ForEach(parts, p =>
        {
            try
            {
                string name = Path.GetFileName(p)[..9].ToUpperInvariant();
                var bnd = BND4.Read(p);
                var file = bnd.Files.First(f => f.ID == 200);
                var fl = FLVER2.Read(file.Bytes);
                Restyle(fl, name, templates[name[..2]]);
                file.Bytes = fl.Write();
                string root = $@"N:\FDP\data\INTERROOT_win64\parts\FullBody\{name}";
                foreach (var f in bnd.Files) f.Name = $@"{root}\{name}{(f.ID == 100 ? ".tpf" : ".flver")}";
                bnd.Write(p, Dcx);
                bnd.Write(p.Replace(".partsbnd.dcx", "_l.partsbnd.dcx"), Dcx);
                Interlocked.Increment(ref ok);
            }
            catch (Exception e) { problems.Add($"{Path.GetFileName(p)}: {e.GetType().Name} {e.Message}"); Interlocked.Increment(ref failed); }
        });
        Console.WriteLine($"DS2 armour parts restyled: {ok} ok, {failed} failed -> {dir}");
        foreach (var x in problems.Take(20)) Console.WriteLine("  " + x);
        return failed > 0 ? 2 : 0;
    }

    static readonly DCX.DcxDfltCompressionInfo Dcx = new(DCX.DfltCompressionPreset.DCX_DFLT_10000_44_9);

    static void Write(BND4 bnd, string name, string outDir, string? renameFrom)
    {
        if (renameFrom != null)
            foreach (var f in bnd.Files) f.Name = f.Name.Replace(renameFrom, name);   // texture names inside stay: one TPF per file
        bnd.Write(Path.Combine(outDir, name.ToLowerInvariant() + ".partsbnd.dcx"), Dcx);
        bnd.Write(Path.Combine(outDir, name.ToLowerInvariant() + "_l.partsbnd.dcx"), Dcx);
    }

    /// <summary>DS2 player rig → DS3 player rig, by bone name (see the class notes).</summary>
    sealed class Rig
    {
        readonly FLVER2 ds2, ds3;
        readonly Matrix4x4[] w2, w3;
        readonly Dictionary<string, int> by2, by3;
        public List<FLVER.Node> Ds3Nodes => ds3.Nodes;

        public Rig(FLVER2 ds2Skeleton, FLVER2 ds3Skeleton)
        {
            ds2 = ds2Skeleton; ds3 = ds3Skeleton;
            w2 = ChrCompare.World(ds2); w3 = ChrCompare.World(ds3);
            by2 = ds2.Nodes.Select((n, i) => (N: ChrCompare.Norm(n.Name), i)).GroupBy(x => x.N).ToDictionary(g => g.Key, g => g.First().i);
            by3 = ds3.Nodes.Select((n, i) => (N: ChrCompare.Norm(n.Name), i)).GroupBy(x => x.N).ToDictionary(g => g.Key, g => g.First().i);
        }

        (int Ds2, int Ds3) Anchor(string bone)
        {
            string n = ChrCompare.Norm(bone);
            bool has2 = by2.TryGetValue(n, out int b);
            // DS2 Spine1 (1.22 m, parent of Neck and the clavicles) is DS3 Spine2 (1.24 m); DS3 Spine1 is mid-back (1.15 m)
            if (has2 && n == "spine1" && by3.TryGetValue("spine2", out int s2)) return (b, s2);
            if (by3.TryGetValue(n, out int direct)) return (has2 ? b : -1, direct);
            if (has2)
                for (int x = ds2.Nodes[b].ParentIndex; x >= 0; x = ds2.Nodes[x].ParentIndex)
                    if (by3.TryGetValue(ChrCompare.Norm(ds2.Nodes[x].Name), out int m)) return (x, m);
            return (by2.GetValueOrDefault("pelvis", -1), by3["pelvis"]);
        }

        /// <summary>DS2 twist bones: DS3 names them differently and places them along the limb (DS2 at the joint), so a
        /// vertex is carried with the limb bone itself (no offset) and weighted to DS3's twist bone (it twists like DS3's).
        /// Character (DS2's origin node) is DS3's Master.</summary>
        static readonly Dictionary<string, (string Ds3, string Carry)> Alias = new()
        {
            ["l_foretwist"] = ("l_forearmtwist", "l_forearm"), ["r_foretwist"] = ("r_forearmtwist", "r_forearm"),
            ["luparmtwist"] = ("l_uparmtwist", "l_upperarm"), ["ruparmtwist"] = ("r_uparmtwist", "r_upperarm"),
            ["lcalftwist"] = ("l_calftwist", "l_calf"), ["rcalftwist"] = ("r_calftwist", "r_calf"),
            ["character"] = ("master", "master"),
        };

        /// <summary>Whether the DS2 player skeleton has this bone (or it is one of the aliased ones).</summary>
        public bool Knows(string bone) => Alias.ContainsKey(ChrCompare.Norm(bone)) || by2.ContainsKey(ChrCompare.Norm(bone));

        public int Map(string bone) => Alias.TryGetValue(ChrCompare.Norm(bone), out var a) && by3.TryGetValue(a.Ds3, out int t) ? t : Anchor(bone).Ds3;

        public Matrix4x4 Rebind(string bone)
        {
            if (Alias.TryGetValue(ChrCompare.Norm(bone), out var al)) bone = al.Carry;
            var (a, m) = Anchor(bone);
            if (a < 0) return Matrix4x4.Identity;
            Matrix4x4.Invert(w2[a], out var inv);
            return inv * w3[m];
        }

        public int Probe()
        {
            Console.WriteLine($"DS2 player skeleton {ds2.Nodes.Count} nodes, DS3 c0000 {ds3.Nodes.Count} nodes");
            Console.WriteLine("DS3 bones DS2 lacks: " + string.Join(", ", ds3.Nodes.Where(n => !by2.ContainsKey(ChrCompare.Norm(n.Name))).Select(n => $"{n.Name}<{(n.ParentIndex >= 0 ? ds3.Nodes[n.ParentIndex].Name : "")}")));
            Console.WriteLine("DS2 bones and where they go:");
            foreach (var n in ds2.Nodes)
            {
                var (a, _) = Anchor(n.Name); int m = Map(n.Name);
                string via = a >= 0 && ChrCompare.Norm(ds2.Nodes[a].Name) != ChrCompare.Norm(n.Name) ? $" (with {ds2.Nodes[a].Name})" : "";
                Console.WriteLine($"  {n.Name,-16} -> {ds3.Nodes[m].Name}{via}  ds2 {V(w2[by2[ChrCompare.Norm(n.Name)]].Translation)} ds3 {V(w3[m].Translation)}");
            }
            Console.WriteLine("frame check (bone→child direction carried by the rebind vs DS3's own):");
            double max = 0; string worst = "";
            for (int b = 0; b < ds2.Nodes.Count; b++)
            {
                if (!by3.TryGetValue(ChrCompare.Norm(ds2.Nodes[b].Name), out int m)) continue;
                int c = ds2.Nodes[b].FirstChildIndex;
                if (c < 0 || !by3.TryGetValue(ChrCompare.Norm(ds2.Nodes[c].Name), out int mc)) continue;
                var d2 = w2[c].Translation - w2[b].Translation; var d3 = w3[mc].Translation - w3[m].Translation;
                if (d2.Length() < 1e-4f || d3.Length() < 1e-4f) continue;
                var carried = Vector3.TransformNormal(d2, Rebind(ds2.Nodes[b].Name));
                double deg = Math.Acos(Math.Clamp(Vector3.Dot(Vector3.Normalize(carried), Vector3.Normalize(d3)), -1, 1)) * 180 / Math.PI;
                Console.WriteLine($"  {ds2.Nodes[b].Name}→{ds2.Nodes[c].Name} {deg:0.00}°");
                if (deg > max) { max = deg; worst = ds2.Nodes[b].Name; }
            }
            Console.WriteLine($"worst {worst} {max:0.00}°");
            return 0;
        }

        static string V(Vector3 v) => $"({v.X,6:0.000},{v.Y,6:0.000},{v.Z,6:0.000})";
    }
}
