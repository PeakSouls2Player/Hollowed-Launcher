using System.Numerics;
using Lordran.Tools.Textures;
using SoulsFormats;

namespace GearPort.Ds1ToDs3;

/// <summary>
/// port-ds3-from-ds1-models [--budget S] [--resume 1]: every "new" weapon/shield of out/ds3/ds1-to-ds3-weapons.tsv
/// whose model id is ours as a DS3 part, out/ds3/parts/wp_a_MMMM.partsbnd.dcx + its _l twin (same bytes, as Bonfire
/// writes them; Bonfire's package step takes a part once its _l twin exists). Log: out/ds3/models.tsv.
/// <list type="bullet">
/// <item>Frame (OBSERVED, probe-ds3-from-ds1 frames/extents): DS3 ships DS1 meshes unchanged — Barbed Straight Sword
/// wp_a_0221 = DS1 WP_A_0264, Plank Shield wp_a_2021 = WP_A_1523, Black Bow of Pharis wp_a_1415 = WP_A_1304 have the
/// same bounding boxes to 1e-6 — and DS3's own swords lie across X like DS1's: no turn (unlike DS3 → DS2).</item>
/// <item>Template binder: the DS3 template weapon's own part when the data has it, else a DS3 part of the same
/// wepmotionCategory, else wp_a_0221: its BND4 header, FLVER header, the two weapon vertex layouts (static: position,
/// normal, two tangents, colour, UV0 Short4 = two UV sets; dynamic adds bone indices/weights), GX lists and material
/// (P_WP[ARSN].mtd; DS1 alpha-edged _Edge/_Alp materials → P_WP[ARSN]_e.mtd, DS3's edge variant). A template whose
/// material is not P_WP[ARSN] (fist parts with none, the Torch's _em_Glow) gives wp_a_0221's material and layouts.</item>
/// <item>Nodes and dummies: DS1's own (DS3's Plank Shield keeps DS1's nodes and dummies exactly); dummy ids DS1 lacks
/// but the template has (DS3's 122 pommel, 300/301 blade SFX line, spear/bow extras) are added from the template,
/// stretched to the DS1 model's extents on each side of the grip (Echoes' WeaponPorter rule); effect ids (200-299) the
/// template carries once and DS1 several times are the template's one (<see cref="TemplateSfx"/>: the Torch's fire 206).</item>
/// <item>Meshes: DS1 vertices as they are (identity frame); palette bone indices resolved to node indices (v20014 parts
/// have no palette); triangle strips → lists for every face set (LOD and motion-blur sets kept); NormalW = the
/// vertex's node (static; DS3 binds unskinned vertices by it, 0 for dynamic), two
/// tangents, one white colour, UV0 copied into the second set (as Bonfire's DS2 → DS3 weapons).</item>
/// <item>Textures (Bonfire's DS1 → DS3 texture rules, Ds3Tex): albedo relabelled sRGB (lossless); DS1 BC5 normal →
/// BC7 X/Y in R/G; DS1 specular (R intensity, G/B gloss-ish) → DS3 reflectance _r grey = R × 0.30 (calibrated: DS3's
/// _r of the three reused DS1 weapons averages 0.28-0.39 × DS1's _s red); shininess _s a solid 64 (Bonfire's).</item>
/// </list>
/// </summary>
public static class WeaponModels
{
    const float ReflectanceFromSpecular = 0.30f;
    static readonly DCX.DcxDfltCompressionInfo Dcx = new(DCX.DfltCompressionPreset.DCX_DFLT_10000_44_9);

    public static string PartsDir { get { string d = Path.Combine(Ds3From1.OutDir, "parts"); Directory.CreateDirectory(d); return d; } }

    public static int Run()
    {
        var map = new Ds3From1.Table(Map.WeaponsTsv);
        var ds3 = Ds3From1.LoadDs3();
        var jobs = map.Rows.Where(c => c[map["result"]] == "new" && int.Parse(c[map["ds3Model"]]) is int m && (m >= Ids.WeaponModelBase && m < Ids.WeaponModelBase + 300 || m >= Ids.ShieldModelBase && m < Ids.ShieldModelBase + 200)).ToList();
        // --only 5054,5019: those DS3 models alone; --parts-out DIR: written there instead of out\ds3\parts (a staging
        // folder). Either one leaves out\ds3\models.tsv as it is (the run's log lines go to the console).
        var only = Program.Paths.TryGetValue("only", out var o) ? o.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet() : null;
        if (only != null) jobs = jobs.Where(c => only.Contains(c[map["ds3Model"]])).ToList();
        string partsDir = Program.Paths.TryGetValue("parts-out", out var po) ? Directory.CreateDirectory(po).FullName : PartsDir;
        // templates with a DS3 part in the data, per wepmotionCategory
        var available = ds3["EquipParamWeapon"].Rows.Where(Map.Ds3BaseWeapon)
            .Select(r => (Motion: Cells.I(r, "wepmotionCategory"), Model: Cells.I(r, "equipModelId")))
            .Where(x => File.Exists(Ds3Part(x.Model))).GroupBy(x => x.Motion).ToDictionary(g => g.Key, g => g.First().Model);
        var log = new System.Collections.Concurrent.ConcurrentBag<string>();
        int ok = 0, failed = 0, pending = 0, kept = 0;
        Parallel.ForEach(jobs, new ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount }, c =>
        {
            int model = int.Parse(c[map["ds3Model"]]), ds1Model = int.Parse(c[map["ds1Model"]]);
            string name = $"WP_A_{model:0000}", outPath = Path.Combine(partsDir, name.ToLowerInvariant() + ".partsbnd.dcx");
            if (Program.Resume && File.Exists(outPath.Replace(".partsbnd", "_l.partsbnd"))) { log.Add($"{c[map["ds1Id"]]}\t{c[map["name"]]}\t{name}\tok\tkept from an earlier run"); Interlocked.Increment(ref kept); return; }
            if (Program.OutOfTime) { Interlocked.Increment(ref pending); return; }
            var tRow = ds3["EquipParamWeapon"][int.Parse(c[map["templateId"]])]!;
            int tModel = Cells.I(tRow, "equipModelId");
            string why = "template's own part";
            if (!File.Exists(Ds3Part(tModel)))
            {
                tModel = available.TryGetValue(Cells.I(tRow, "wepmotionCategory"), out int alt) ? alt : 221;
                why = available.ContainsKey(Cells.I(tRow, "wepmotionCategory")) ? $"same-class part wp_a_{tModel:0000} (template's not in the data)" : "wp_a_0221 (no same-class part in the data)";
            }
            try
            {
                var notes = new List<string> { $"binder {why}" };
                // a paired fist template (isDualBlade, fist moveset 42: Caestus, Claw) draws file 201 in the left hand
                bool leftFist = Cells.I(tRow, "isDualBlade") != 0 && Cells.I(tRow, "wepmotionCategory") == 42;
                var bnd = Convert(Path.Combine(Ds3From1.Dsr, "parts", $"WP_A_{ds1Model:0000}.partsbnd.dcx"), $"WP_A_{ds1Model:0000}", Ds3Part(tModel), name, notes, leftFist);
                bnd.Write(outPath, Dcx);
                bnd.Write(outPath.Replace(".partsbnd", "_l.partsbnd"), Dcx);   // twin last: it marks the part complete
                log.Add($"{c[map["ds1Id"]]}\t{c[map["name"]]}\t{name}\tok\t{string.Join("; ", notes)}");
                Interlocked.Increment(ref ok);
            }
            catch (Exception e) { log.Add($"{c[map["ds1Id"]]}\t{c[map["name"]]}\t{name}\tFAILED\t{e.GetType().Name}: {e.Message} @ {e.StackTrace?.Split('\n').FirstOrDefault(l => l.Contains("Ds1ToDs3"))?.Trim()}"); Interlocked.Increment(ref failed); }
        });
        if (only == null && partsDir == PartsDir) File.WriteAllLines(Path.Combine(Ds3From1.OutDir, "models.tsv"), new[] { "ds1Id\tname\tpart\tresult\tnotes" }.Concat(log.OrderBy(l => l)));
        else foreach (var l in log.OrderBy(l => l)) Console.WriteLine("  " + l);
        Console.WriteLine($"DS1 weapon models → DS3 parts: {ok} converted, {kept} kept, {failed} failed{(pending > 0 ? $", {pending} left for the next run" : "")} → {partsDir}");
        return pending > 0 ? 3 : failed > 0 ? 2 : 0;
    }

    public static string Ds3Part(int model) => Path.Combine(Ds3From1.Ds3Parts, $"wp_a_{model:0000}.partsbnd.dcx");

    /// <summary>One DS1 weapon part → a DS3 weapon part binder (see the class notes).</summary>
    public static BND4 Convert(string ds1Path, string ds1Name, string templatePath, string name, List<string> notes, bool leftFist = false)
    {
        var dbnd = BND3.Read(ds1Path);
        var src = FLVER2.Read(dbnd.Files.First(f => f.ID == 200 || f.Name.EndsWith(".flver", StringComparison.OrdinalIgnoreCase)).Bytes);
        var ds1Tex = Textures(dbnd);
        var tBnd = BND4.Read(templatePath);
        var tFl = FLVER2.Read(tBnd.Files.First(f => f.ID == 200).Bytes);
        FLVER2? w221 = null;
        FLVER2 W221() => w221 ??= FLVER2.Read(BND4.Read(Ds3Part(221)).Files.First(f => f.ID == 200).Bytes);
        // The material: the template's when it is a plain P_WP[ARSN] one (g_Diffuse/g_Bumpmap slots the DS1 textures go
        // into), else wp_a_0221's. A template part with no materials (fist weapons' empty parts) and a template whose
        // material is another shader both borrow it: the Torch (wp_a_2300, the Skull Lantern's template) is
        // P_WP[ARSN]_em_Glow with SAT_Equip_em_snp_* slots, which no DS1 texture maps to, so the lantern was drawn with
        // the Torch's own texture paths and burn/emissive shader and its own textures went unused (2026-11-17: no
        // lantern mesh visible in hand in DS3).
        static bool Arsn(FLVER2 f) => f.Materials.Count > 0 && f.Materials[0].Textures.Any(t => t.ParamName == "g_DiffuseTexture") && f.Materials[0].Textures.Any(t => t.ParamName == "g_BumpmapTexture");
        var matSrc = Arsn(tFl) ? tFl : W221();
        if (matSrc != tFl) notes.Add(tFl.Materials.Count == 0 ? "template part has no material (an empty fist part): material, GX list and layouts from wp_a_0221"
                                                             : $"template material {Path.GetFileName(tFl.Materials[0].MTD)} is not P_WP[ARSN]: material, GX list and layouts from wp_a_0221");
        // the two weapon layouts: from the template (when its material is used), or from wp_a_0221 (the layouts go with the
        // material's shader: ARSN's two tangents + colour, not e.g. the Torch's UV1 burn channel)
        var donor = matSrc == tFl && tFl.BufferLayouts.Any(l => l.All(m => m.Semantic != FLVER.LayoutSemantic.BoneWeights)) && tFl.BufferLayouts.Any(l => l.Any(m => m.Semantic == FLVER.LayoutSemantic.BoneWeights))
            ? tFl : W221();
        var staticLayout = donor.BufferLayouts.First(l => l.All(m => m.Semantic != FLVER.LayoutSemantic.BoneWeights));
        var dynamicLayout = donor.BufferLayouts.First(l => l.Any(m => m.Semantic == FLVER.LayoutSemantic.BoneWeights));
        int Count(FLVER2.BufferLayout l, FLVER.LayoutSemantic s) => l.Count(m => m.Semantic == s);
        var tMat = matSrc.Materials[0];
        // NormalW of a static vertex is the index of the node it hangs on (vanilla DS3 weapon parts: 539 of 559 static
        // meshes have NormalW = their node; the rest carry per-vertex node indices). It used to be the template's first
        // vertex's NormalW: the Uchigatana's (wp_a_0500, Iaito's template) is 3, its Case node, which a 3-node DS1 part
        // does not have, so the Iaito's every vertex pointed past the node list and nothing was drawn (2026-11-17).

        var fl = new FLVER2
        {
            Header = new FLVER2.FLVERHeader
            {
                BigEndian = false, Version = tFl.Header.Version, Unicode = tFl.Header.Unicode, Unk4A = tFl.Header.Unk4A, Unk4C = tFl.Header.Unk4C, Unk5C = tFl.Header.Unk5C,
                Unk5D = tFl.Header.Unk5D, Unk68 = tFl.Header.Unk68,
            },
            Nodes = src.Nodes.Select(n => new FLVER.Node(n) { Name = n.Name.Equals(ds1Name, StringComparison.OrdinalIgnoreCase) ? name : n.Name }).ToList(),
            Dummies = src.Dummies.Where(d => !TemplateSfx(tFl, src, d.ReferenceID)).Select(d => new FLVER.Dummy(d)).ToList(),
            GXLists = matSrc.GXLists, BufferLayouts = [staticLayout, dynamicLayout], Materials = new(), Meshes = new(),
        };

        // textures: one DS3 set per distinct DS1 texture set
        var tpf = new TPF { Platform = TPF.TPFPlatform.PC, Encoding = 1, Flag2 = 3, Textures = new() };
        var made = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);   // DS1 texture + role → our texture name
        string texDir = $@"N:\FDP\data\Model\parts\Weapon\{name}\tex\";
        void Add(string n, byte[] dds) { dds = Dds.EnsureMips(dds); tpf.Textures.Add(new TPF.Texture { Name = n, Format = Ds3Tex.TpfFormat(dds), Type = TPF.TexType.Texture, Bytes = dds, Mipmaps = (byte)Dds.Read(dds).Mips.Count }); }   // run 19: full mip chain
        Add(name + "_s", Ds3Tex.Solid(64, 64, 64));
        string Tex(FLVER2.Material m, string param, string role)
        {
            var t = m.Textures.FirstOrDefault(x => x.ParamName == param && !string.IsNullOrEmpty(x.Path));
            string n1 = t == null ? "" : Path.GetFileNameWithoutExtension(t.Path.Replace('\\', '/'));
            if (n1 == "" || !ds1Tex.TryGetValue(n1, out var tex))
            {
                string flat = $"{name}_flat{role}";
                if (!made.ContainsKey(flat)) { made[flat] = flat; Add(flat, role == "_n" ? Ds3Tex.FlatNormal() : role == "_r" ? Ds3Tex.Solid(56, 56, 56) : Ds3Tex.Solid(128, 128, 128)); }
                if (role == "_a") notes.Add($"material {m.Name}: no DS1 albedo, grey");
                return flat;
            }
            string key = n1 + role;
            if (made.TryGetValue(key, out var have)) return have;
            int k = made.Values.Count(v => v.EndsWith(role) && !v.Contains("_flat"));
            string ours = $"{name}{(k == 0 ? "" : $"_{k}")}{role}";
            made[key] = ours;
            Add(ours, role switch { "_n" => Ds3Tex.Normal(tex), "_r" => Reflectance(tex), _ => Albedo(tex) });
            return ours;
        }
        foreach (var m in src.Materials)
        {
            string mtd = Path.GetFileNameWithoutExtension(m.MTD.Replace('\\', '/'));
            bool edge = mtd.Contains("_Edge", StringComparison.OrdinalIgnoreCase) || mtd.Contains("Alp", StringComparison.OrdinalIgnoreCase);
            var nm = new FLVER2.Material { Name = m.Name, MTD = edge ? tMat.MTD.Replace("[ARSN].mtd", "[ARSN]_e.mtd") : tMat.MTD, GXIndex = tMat.GXIndex, Index = 0, Textures = new() };
            if (edge) notes.Add($"material {m.Name}: {mtd} → {Path.GetFileName(nm.MTD)}");
            string a = Tex(m, "g_Diffuse", "_a"), r = Tex(m, "g_Specular", "_r"), n = Tex(m, "g_Bumpmap", "_n");
            foreach (var tt in tMat.Textures)
            {
                string v = tt.ParamName switch
                {
                    "g_DiffuseTexture" => texDir + a + ".tif", "g_SpecularTexture" => texDir + r + ".tif",
                    "g_ShininessTexture" => texDir + name + "_s.tif", "g_BumpmapTexture" => texDir + n + ".tif",
                    _ => tt.Path,   // damaged normal, blood mask: DS3's system textures as the template names them
                };
                nm.Textures.Add(new FLVER2.Texture { ParamName = tt.ParamName, Path = v, TilingScale = tt.TilingScale });
            }
            fl.Materials.Add(nm);
        }

        foreach (var sm in src.Meshes)
        {
            bool dyn = sm.Dynamic != 0;
            var layout = dyn ? dynamicLayout : staticLayout;
            int nUv = Count(layout, FLVER.LayoutSemantic.UV) * 2;   // UV0 Short4 = two sets
            int Node(FLVER.Vertex v, int k) => sm.BoneIndices.Count > 0 ? sm.BoneIndices[Math.Min(v.BoneIndices[k], sm.BoneIndices.Count - 1)] : v.BoneIndices[k];
            var mesh = new FLVER2.Mesh
            {
                Dynamic = sm.Dynamic, MaterialIndex = sm.MaterialIndex, BoneIndices = new(), FaceSets = new(),
                NodeIndex = !dyn && sm.Vertices.Count > 0 ? Node(sm.Vertices[0], 0) : sm.NodeIndex,
                VertexBuffers = [new FLVER2.VertexBuffer(dyn ? 1 : 0)], Vertices = new(),
            };
            if (!dyn && sm.Vertices.Any(v => Node(v, 0) != mesh.NodeIndex)) notes.Add($"static mesh on several nodes: kept on node {mesh.NodeIndex}");
            foreach (var v in sm.Vertices)
            {
                var nv = new FLVER.Vertex(v) { NormalW = dyn ? 0 : Node(v, 0) };
                var bi = new FLVER.VertexBoneIndices();
                for (int k = 0; k < 4; k++) bi[k] = Node(v, k);
                nv.BoneIndices = bi;
                if (!dyn) nv.BoneWeights = new FLVER.VertexBoneWeights();
                var t0 = v.Tangents.Count > 0 ? v.Tangents[0] : new Vector4(1, 0, 0, 1);
                nv.Tangents = Enumerable.Repeat(t0, Count(layout, FLVER.LayoutSemantic.Tangent)).ToList();
                var uv0 = v.UVs.Count > 0 ? v.UVs[0] : Vector3.Zero;
                nv.UVs = Enumerable.Range(0, nUv).Select(i => i < v.UVs.Count ? v.UVs[i] : uv0).ToList();
                nv.Colors = Enumerable.Repeat(new FLVER.VertexColor(1f, 1f, 1f, 1f), Count(layout, FLVER.LayoutSemantic.VertexColor)).ToList();
                mesh.Vertices.Add(nv);
            }
            foreach (var fs in sm.FaceSets)
                mesh.FaceSets.Add(new FLVER2.FaceSet(fs.Flags, false, fs.CullBackfaces, fs.Unk06, fs.Triangulate(allowPrimitiveRestarts: true, includeDegenerateFaces: false)));
            fl.Meshes.Add(mesh);
        }
        var verts = fl.Meshes.SelectMany(m => m.Vertices).ToList();
        if (verts.Count == 0) throw new InvalidDataException("DS1 part has no vertices");
        Vector3 min = verts.Aggregate(new Vector3(float.MaxValue), (x, v) => Vector3.Min(x, v.Position)), max = verts.Aggregate(new Vector3(float.MinValue), (x, v) => Vector3.Max(x, v.Position));
        fl.Header.BoundingBoxMin = min; fl.Header.BoundingBoxMax = max;
        foreach (var n in fl.Nodes) { n.BoundingBoxMin = new Vector3(float.MaxValue); n.BoundingBoxMax = new Vector3(float.MinValue); }
        foreach (var m in fl.Meshes.Where(m => m.Dynamic == 0 && m.Vertices.Count > 0))
        {
            var n = fl.Nodes[m.NodeIndex];
            n.BoundingBoxMin = Vector3.Min(n.BoundingBoxMin, m.Vertices.Aggregate(new Vector3(float.MaxValue), (x, v) => Vector3.Min(x, v.Position)));
            n.BoundingBoxMax = Vector3.Max(n.BoundingBoxMax, m.Vertices.Aggregate(new Vector3(float.MinValue), (x, v) => Vector3.Max(x, v.Position)));
        }

        // dummies DS3's template has and DS1's part lacks, stretched to our extents
        var tVerts = tFl.Meshes.SelectMany(m => m.Vertices).ToList();
        Vector3 tMin = tVerts.Count > 0 ? tVerts.Aggregate(new Vector3(float.MaxValue), (x, v) => Vector3.Min(x, v.Position)) : tFl.Header.BoundingBoxMin;
        Vector3 tMax = tVerts.Count > 0 ? tVerts.Aggregate(new Vector3(float.MinValue), (x, v) => Vector3.Max(x, v.Position)) : tFl.Header.BoundingBoxMax;
        static float Stretch(float p, float oldMin, float oldMax, float newMin, float newMax) =>
            p >= 0 ? (oldMax > 1e-4f ? p * newMax / oldMax : p) : (oldMin < -1e-4f ? p * newMin / oldMin : p);
        var have = fl.Dummies.Select(d => d.ReferenceID).ToHashSet();
        var dropped = src.Dummies.Where(d => TemplateSfx(tFl, src, d.ReferenceID)).GroupBy(d => d.ReferenceID).Select(g => $"{g.Key} x{g.Count()}").ToList();
        if (dropped.Count > 0) notes.Add($"DS1 SFX dummies the template also uses replaced by the template's: {string.Join(", ", dropped)}");
        short parent = src.Dummies.FirstOrDefault(d => d.ReferenceID == 100)?.ParentBoneIndex ?? (short)0;
        var added = new List<short>();
        foreach (var d in tFl.Dummies.Where(d => !have.Contains(d.ReferenceID)))
        {
            var nd = new FLVER.Dummy(d)
            {
                Position = new Vector3(Stretch(d.Position.X, tMin.X, tMax.X, min.X, max.X), Stretch(d.Position.Y, tMin.Y, tMax.Y, min.Y, max.Y), Stretch(d.Position.Z, tMin.Z, tMax.Z, min.Z, max.Z)),
                ParentBoneIndex = parent, AttachBoneIndex = -1,
            };
            fl.Dummies.Add(nd);
            added.Add(d.ReferenceID);
        }
        if (added.Count > 0) notes.Add($"dummies added from the template: {string.Join(",", added.Distinct())}");

        var outBnd = new BND4 { Format = tBnd.Format, BigEndian = false, Unicode = tBnd.Unicode, Extended = tBnd.Extended, Unk04 = tBnd.Unk04, Unk05 = tBnd.Unk05, Version = tBnd.Version, BitBigEndian = tBnd.BitBigEndian, Files = new() };
        string root = $@"N:\FDP\data\INTERROOT_win64\parts\Weapon\{name}";
        outBnd.Files.Add(new BinderFile(Binder.FileFlags.Flag1, 100, $@"{root}\{name}.tpf", tpf.Write()));
        outBnd.Files.Add(new BinderFile(Binder.FileFlags.Flag1, 200, $@"{root}\{name}.flver", fl.Write()));
        // 2026-11-17 (Michael: "The bone fists should look like they're being worn as the player's hands"): DS3's paired fists
        // draw file 201 in the left hand (vanilla Caestus wp_a_1101_1: the right model mirrored in Z). DS1 has one fist model
        // per hand, so the Dragon Bone Fist (on Caestus) had no 201: its left hand was bare. The left fist is now the right
        // one mirrored (FistFrame.MirrorZ). Paired non-fist templates (twinblades) are left alone: no DS1 port lands there.
        if (leftFist && tBnd.Files.Any(f => f.ID == 201))
        {
            outBnd.Files.Add(new BinderFile(Binder.FileFlags.Flag1, 201, $@"{root}\{name}_1.flver", FistFrame.MirrorZ(fl).Write()));
            notes.Add("left fist (201) = the right one mirrored in Z");
        }
        notes.Add($"{fl.Meshes.Count} meshes, {verts.Count} vertices, {fl.Materials.Count} materials, {tpf.Textures.Count} textures");
        return outBnd;
    }

    /// <summary>True for an effect dummy id (200-299) the DS3 template part carries once (a point effect: the Torch's fire on
    /// its one 206 at the head) while the DS1 part carries it several times: the DS3 effect would land on each, so the DS1
    /// dummies of that id go and the template's one comes in, stretched like any other missing template dummy. Ids the
    /// template spreads over several dummies (shields' 206 rows) keep DS1's own, laid out on DS1's geometry.
    /// 2026-11-17 (everyitem fx1, Skull Lantern 60540000 "flame and light work but no lantern in the hand"): the DS1
    /// lantern's four 206s (its glow points, inside the skull 12-15 cm off the grip) each got the Torch's whole fire, so
    /// four torch flames sat on the skull and hid it; with the template's one 206 the flame rides the handle's end (the
    /// torch's head side) and the skull hangs clear of it.</summary>
    static bool TemplateSfx(FLVER2 template, FLVER2 ds1, short id) =>
        id is >= 200 and <= 299 && template.Dummies.Count(d => d.ReferenceID == id) == 1 && ds1.Dummies.Count(d => d.ReferenceID == id) > 1;

    /// <summary>The textures of a DS1 parts binder by name (full DDS files).</summary>
    public static Dictionary<string, byte[]> Textures(IBinder bnd)
    {
        var tex = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in bnd.Files.Where(f => f.Name.EndsWith(".tpf", StringComparison.OrdinalIgnoreCase)))
            foreach (var t in TPF.Read(f.Bytes).Textures) tex.TryAdd(t.Name, t.Bytes.Length > 4 && t.Bytes[0] == 'D' && t.Bytes[1] == 'D' ? t.Bytes : t.Headerize());
        return tex;
    }

    /// <summary>DS1 albedo → DS3: the same blocks under a DX10 sRGB header (Bonfire's Relabel).</summary>
    public static byte[] Albedo(byte[] dds)
    {
        var f = Dds.Read(dds).Format;
        return f switch
        {
            BcFormat.BC1 => Ds3Tex.Relabel(dds, Ds3Tex.BC1_UNORM_SRGB),
            BcFormat.BC3 => Ds3Tex.Relabel(dds, Ds3Tex.BC3_UNORM_SRGB),
            BcFormat.BC7 => Ds3Tex.Relabel(dds, 99),   // BC7_UNORM_SRGB
            _ => Encode(Dds.Read(dds).DecodeTop(), BcFormat.BC1, Ds3Tex.BC1_UNORM_SRGB),
        };
    }

    /// <summary>DS1 specular (R = intensity) → DS3 reflectance grey R × 0.30, BC1 sRGB with mips.</summary>
    public static byte[] Reflectance(byte[] dds)
    {
        var img = Dds.Read(dds).DecodeTop();
        for (int i = 0; i < img.Pixels.Length; i++)
        {
            byte g = (byte)Math.Clamp(Math.Round(img.Pixels[i].R * ReflectanceFromSpecular), 0, 255);
            img.Pixels[i] = new Rgba(g, g, g, 255);
        }
        return Encode(img, BcFormat.BC1, Ds3Tex.BC1_UNORM_SRGB);
    }

    public static byte[] Encode(Image img, BcFormat fmt, int dxgi) => Ds3Tex.WriteDx10(img.Width, img.Height, img.MipChain().Select(m => Bcn.Encode(fmt, m)).ToList(), dxgi);
}
