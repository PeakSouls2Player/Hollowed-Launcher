using System.Numerics;
using Lordran.Tools.Textures;
using SoulsFormats;

namespace GearPort;

/// <summary>
/// A DS3 weapon or shield part (parts\wp_a_NNNN.partsbnd.dcx) as a DSR one (parts\WP_A_MMMM.partsbnd.dcx), built on the
/// DSR template weapon's own binder: the template keeps DSR's FLVER header (v2000C), MTD, buffer layouts, nodes and
/// dummies; meshes, bounds and textures are replaced and the dummies (tip, grip, hit capsule, trail) are stretched with
/// the new extents, as the DS2 port does.
/// <list type="bullet">
/// <item>Frame (OBSERVED, DSR Claymore WP_A_0266 vs DS3 wp_a_0602): DSR weapons, like DS3's once the DS3 node transforms
/// are baked, run the blade along -Y and lie flat across X, so no turn.</item>
/// <item>DSR parts carry two FLVERs: 200 (the weapon) and 201 (WP_A_NNNN_1, the blade alone; INFERRED to be the shell
/// for weapon buffs). Both get the DS3 geometry; the buff shell then covers the hilt too.</item>
/// <item>DSR face sets: None, LodLevel1/2 and the three MotionBlur variants, all strips. Each gets the same triangle
/// list (no LOD reduction).</item>
/// <item>Textures (TPF id 100, one TPF): WP_A_MMMM (format 0 DXT1, 5 DXT5 with alpha), _n (36: BC5/ATI2, X = R,
/// Y = G), _s (0: specular colour, from DS3's reflectance _r). Capped at 1024 px. Extra DS3 materials get WP_A_MMMM_1 ...</item>
/// </list>
/// </summary>
public static class DsrWeaponModel
{
    public const int MaxTexture = 1024;
    const byte FmtDxt1 = 0, FmtDxt5 = 5, FmtBc5 = 36;

    /// <summary>The SAT_Equip param suffix for an old-style DS3 texture param.</summary>
    static string SatRole(string param) => param switch { "g_DiffuseTexture" => "_AlbedoMap_0", "g_BumpmapTexture" => "_NormalMap_0", "g_SpecularTexture" => "_ReflectanceMap_0", _ => "\0" };

    public static byte[] Convert(string ds3Parts, string templateParts, int templateModel, int modelId, List<string> notes)
    {
        var parts = BND4.Read(ds3Parts);
        var srcFile = parts.Files.FirstOrDefault(f => f.ID == 200) ?? parts.Files.First(f => f.Name.EndsWith(".flver", StringComparison.OrdinalIgnoreCase));
        var src = FLVER2.Read(srcFile.Bytes);
        if (parts.Files.Any(f => f.ID == 201)) notes.Add("DS3 second model (sheath/left blade) left out");
        if (src.Meshes.Sum(m => m.Vertices.Count) == 0) throw new InvalidDataException("DS3 part has no mesh");
        var tex = parts.Files.Where(f => f.Name.EndsWith(".tpf", StringComparison.OrdinalIgnoreCase))
            .SelectMany(f => TPF.Read(f.Bytes).Textures).GroupBy(t => t.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        var sets = new List<((byte[] Bytes, byte Format) D, byte[] N, (byte[] Bytes, byte Format) S)>();
        foreach (var (m, i) in src.Materials.Select((m, i) => (m, i)))
        {
            TPF.Texture? Find(string param) =>
                // DLC weapons use the SAT_Equip material params (..._AlbedoMap_0, _NormalMap_0, _ReflectanceMap_0) as DS3 armour does
                m.Textures.FirstOrDefault(t => t.ParamName == param || t.ParamName.EndsWith(SatRole(param), StringComparison.Ordinal)) is { } t && !string.IsNullOrEmpty(t.Path)
                && tex.TryGetValue(Path.GetFileNameWithoutExtension(t.Path.Replace('\\', '/')), out var x) ? x : null;
            var a = Find("g_DiffuseTexture"); var n = Find("g_BumpmapTexture"); var r = Find("g_SpecularTexture");
            if (a == null) notes.Add($"material {i}: no albedo, grey");
            sets.Add((a != null ? Color(a.Bytes) : GreyD, n != null ? Normal(n.Bytes) : FlatN, r != null ? Color(r.Bytes) : GreyS));
        }
        return Build(src, sets, p => p, templateParts, templateModel, modelId);
    }

    public static (byte[] Bytes, byte Format) GreyD => (Dds.Encode(Solid(128, 128, 128), BcFormat.BC1, false), FmtDxt1);
    public static (byte[] Bytes, byte Format) GreyS => (Dds.Encode(Solid(40, 40, 40), BcFormat.BC1, false), FmtDxt1);
    public static byte[] FlatN => Dds.Encode(Solid(128, 128, 255), BcFormat.BC5, false);

    /// <summary>Geometry of <paramref name="src"/> (turned into DSR's frame by <paramref name="turn"/>) and one DSR texture
    /// set per source material (albedo, BC5 normal, specular colour) on the DSR template part.</summary>
    public static byte[] Build(FLVER2 src, List<((byte[] Bytes, byte Format) D, byte[] N, (byte[] Bytes, byte Format) S)> sets, Func<Vector3, Vector3> turn,
                               string templateParts, int templateModel, int modelId, bool keepOuterDummies = false)
    {
        string tName = $"WP_A_{templateModel:D4}", nName = $"WP_A_{modelId:D4}";
        var bnd = BND3.Read(templateParts);
        // 2026-11-17: a template part with no texture and no mesh (DSR's bare Fists WP_A_1005, Dark Hand WP_A_1004) has nothing
        // to build on: Demon's Fist (template Fists) failed ("Sequence contains no matching element") and kept the empty
        // Fists model, so DSR drew no fist at all. Such a template gives way to the Caestus part WP_A_1000 (same fist class).
        if (!bnd.Files.Any(f => f.ID == 100 || f.Name.EndsWith(".tpf", StringComparison.OrdinalIgnoreCase))
            || !bnd.Files.Where(f => FLVER2.Is(f.Bytes)).Any(f => FLVER2.Read(f.Bytes).Meshes.Any(m => m.Vertices.Count > 0)))
        {
            string caestus = Path.Combine(Path.GetDirectoryName(templateParts)!, "WP_A_1000.partsbnd.dcx");
            bnd = BND3.Read(caestus); tName = "WP_A_1000";
        }
        // DSR's fist parts (WP_A_1000-1005) carry their reach dummy 120 past the fist; claws on them stretched it 1.7-1.8 m out
        if (tName.StartsWith("WP_A_10", StringComparison.OrdinalIgnoreCase) && tName.Length == 9) keepOuterDummies = true;
        var tpfFile = bnd.Files.First(f => f.ID == 100 || f.Name.EndsWith(".tpf", StringComparison.OrdinalIgnoreCase));
        var tpf = TPF.Read(tpfFile.Bytes);
        TPF.Texture Like(string suffix) => tpf.Textures.FirstOrDefault(t => t.Name.Equals(tName + suffix, StringComparison.OrdinalIgnoreCase)) ?? tpf.Textures[0];
        var (tD, tN, tS) = (Like(""), Like("_n"), Like("_s"));
        var textures = new List<TPF.Texture>();
        for (int i = 0; i < sets.Count; i++)
        {
            string name = nName + (i == 0 ? "" : $"_{i}");
            textures.Add(Copy(tD, name, sets[i].D.Bytes, sets[i].D.Format));
            textures.Add(Copy(tN, name + "_n", sets[i].N, FmtBc5));
            textures.Add(Copy(tS, name + "_s", sets[i].S.Bytes, sets[i].S.Format));
        }
        tpf.Textures = textures;
        foreach (var f in bnd.Files)
        {
            if (f == tpfFile) f.Bytes = tpf.Write();
            else if (FLVER2.Is(f.Bytes)) f.Bytes = ConvertFlver(src, FLVER2.Read(f.Bytes), tName, nName, Math.Max(1, sets.Count), turn, keepOuterDummies).Write();
            f.Name = f.Name.Replace(tName, nName, StringComparison.OrdinalIgnoreCase);
        }
        return bnd.Write();
    }

    static TPF.Texture Copy(TPF.Texture t, string name, byte[] bytes, byte format) =>
        new(name, format, t.Flags1, Dds.EnsureMips(bytes), t.Platform) { Type = t.Type, Mipmaps = (byte)Dds.Read(Dds.EnsureMips(bytes)).Mips.Count };   // run 19: full mip chain, count from the texture (was the template's)

    public static Image Solid(byte r, byte g, byte b)
    {
        var img = new Image(4, 4);
        for (int i = 0; i < img.Pixels.Length; i++) img.Pixels[i] = new Rgba(r, g, b, 255);
        return img;
    }

    public static Image Capped(byte[] dds)
    {
        var img = Dds.Read(dds).DecodeTop();
        if (img.Width <= MaxTexture && img.Height <= MaxTexture) return img;
        double s = (double)MaxTexture / Math.Max(img.Width, img.Height);
        return img.ResizeArea(Math.Max(4, (int)(img.Width * s)), Math.Max(4, (int)(img.Height * s)));
    }

    public static (byte[] Bytes, byte Format) Color(byte[] dds)
    {
        var img = Capped(dds);
        return img.Pixels.Any(p => p.A < 250) ? (Dds.Encode(img, BcFormat.BC3), FmtDxt5) : (Dds.Encode(img, BcFormat.BC1), FmtDxt1);
    }

    /// <summary>DS3 normal (BC7, X = R, Y = G) → DSR BC5 (X = R, Y = G).</summary>
    static byte[] Normal(byte[] dds)
    {
        var img = Capped(dds);
        for (int i = 0; i < img.Pixels.Length; i++) img.Pixels[i] = new Rgba(img.Pixels[i].R, img.Pixels[i].G, 0, 255);
        return Dds.Encode(img, BcFormat.BC5);
    }

    static FLVER2 ConvertFlver(FLVER2 src, FLVER2 dst, string tName, string nName, int materialCount, Func<Vector3, Vector3> turn, bool keepOuterDummies = false)
    {
        var tMat = dst.Materials[0];
        dst.Materials = new();
        for (int i = 0; i < materialCount; i++)
        {
            string name = nName + (i == 0 ? "" : $"_{i}");
            var m = new FLVER2.Material { Name = name, MTD = tMat.MTD, GXIndex = tMat.GXIndex, Index = tMat.Index, Textures = new() };
            foreach (var t in tMat.Textures)
            {
                string path = t.Path;
                if (path != "")
                {
                    string dir = path[..(path.LastIndexOf('\\') + 1)].Replace(tName, nName, StringComparison.OrdinalIgnoreCase);
                    path = dir + Path.GetFileName(path.Replace('\\', '/')).Replace(tName, name, StringComparison.OrdinalIgnoreCase);
                    // run 19: a template whose textures use another prefix/model (WP_M_0231 for WP_A_0231; Silver Knight Shield
                    // draws WP_M_1533) kept those names, which this TPF does not pack: the item drew untextured (5 DSR weapons/shields).
                    // Every WP_ texture is this model's own: NAME (diffuse), NAME_n, NAME_s.
                    // 2026-11-17: the test was "starts with this model's name", which a template texture carrying a word after
                    // the model id passed once renamed: Mail Breaker (WP_A_0106_mailbreaker) and Winged Spear
                    // (WP_A_0702_longspear) gave WP_A_3014_mailbreaker / WP_A_3061_longspear, not in this TPF (26 DS3 / DS2
                    // rapiers and spears drew untextured). The name must now be exactly NAME + role, the role by param first.
                    string fn = Path.GetFileNameWithoutExtension(path.Replace('\\', '/'));
                    string role = t.ParamName switch { "g_Diffuse" => "", "g_Specular" => "_s", "g_Bumpmap" => "_n",
                        _ => fn.EndsWith("_n", StringComparison.OrdinalIgnoreCase) ? "_n" : fn.EndsWith("_s", StringComparison.OrdinalIgnoreCase) ? "_s" : "" };
                    if (fn.StartsWith("WP_", StringComparison.OrdinalIgnoreCase) && !fn.Equals(name + role, StringComparison.OrdinalIgnoreCase))
                        path = path[..(path.Length - Path.GetFileName(path.Replace('\\', '/')).Length)] + name + role + Path.GetExtension(path);
                }
                m.Textures.Add(new FLVER2.Texture { ParamName = t.ParamName, Path = path, TilingScale = t.TilingScale, TilingTypeU = t.TilingTypeU, TilingTypeV = t.TilingTypeV, Unk14 = t.Unk14, Unk18 = t.Unk18, Unk1C = t.Unk1C });
            }
            dst.Materials.Add(m);
        }
        foreach (var node in dst.Nodes) node.Name = node.Name.Replace(tName, nName, StringComparison.OrdinalIgnoreCase);

        var tMesh = dst.Meshes[0];
        var tVerts = dst.Meshes.SelectMany(m => m.Vertices).ToList();
        Vector3 tMin = tVerts.Count > 0 ? Min(tVerts) : dst.Header.BoundingBoxMin, tMax = tVerts.Count > 0 ? Max(tVerts) : dst.Header.BoundingBoxMax;
        int normalW = tMesh.Vertices.Count > 0 ? tMesh.Vertices[0].NormalW : 127;
        var faceFlags = tMesh.FaceSets.Select(f => f.Flags).Distinct().ToList();
        if (!faceFlags.Contains(FLVER2.FaceSet.FSFlags.None)) faceFlags.Insert(0, FLVER2.FaceSet.FSFlags.None);

        Matrix4x4 World(int node)
        {
            var m = Matrix4x4.Identity;
            for (int i = node; i >= 0 && i < src.Nodes.Count; i = src.Nodes[i].ParentIndex) m *= src.Nodes[i].ComputeLocalTransform();
            return m;
        }
        bool ds3Static = src.Header.Version >= 0x20014;
        Vector3 hMin = src.Header.BoundingBoxMin - new Vector3(0.01f), hMax = src.Header.BoundingBoxMax + new Vector3(0.01f);
        bool Inside(Vector3 q) => q.X >= hMin.X && q.Y >= hMin.Y && q.Z >= hMin.Z && q.X <= hMax.X && q.Y <= hMax.Y && q.Z <= hMax.Z;
        static bool Contains(FLVER.Node n, Vector3 q) => q.X >= n.BoundingBoxMin.X - 0.01f && q.Y >= n.BoundingBoxMin.Y - 0.01f && q.Z >= n.BoundingBoxMin.Z - 0.01f
            && q.X <= n.BoundingBoxMax.X + 0.01f && q.Y <= n.BoundingBoxMax.Y + 0.01f && q.Z <= n.BoundingBoxMax.Z + 0.01f;
        Matrix4x4 VertexWorld(FLVER2.Mesh mesh, FLVER.Vertex v)
        {
            int Node(int k) => mesh.BoneIndices.Count > 0 ? mesh.BoneIndices[Math.Min(v.BoneIndices[k], mesh.BoneIndices.Count - 1)] : v.BoneIndices[k];
            // run 19: a skinned (Dynamic 1) mesh's vertices are already in model (bind) space; transforming them by their
            // bones' world matrices shifted bow / crossbow parts weighted to an offset bone (DS3 Repeating Crossbow: limbs
            // 1.16 m from the grip instead of 0.59). Only a static mesh is relative to its node.
            if (mesh.Dynamic == 1 && v.BoneWeights[0] > 0) return Matrix4x4.Identity;
            // 2026-12-03 (queue dsr-dragonhead, DSR boot y15: the Giant Door Shield 7179000 was invisible at rest and filled the
            // screen at the camera mid-swing): a static mesh hangs on its own node (Mesh.NodeIndex), not on the node its vertices'
            // bone index 0 names (0 = Model_Dmy on most parts), as the DS3 -> DS2 port learned (2cd7c67). Giant Door wp_a_1612
            // keeps its vertices 4.4 m off on node 1 (T 1.65, 0.06, -4.12). A vertex the own node leaves outside the header's
            // bounds is taken by the node whose stored bounds hold it (Wargod Wooden Shield's strap, stored in node 1's frame).
            // DS3 sources only (FLVER 0x20014+): DS2 parts (DsrFromDs2) keep the earlier rule.
            if (mesh.Dynamic == 0 && ds3Static)
            {
                var own = World(mesh.NodeIndex);
                if (Inside(Vector3.Transform(v.Position, own))) return own;
                for (int i = 0; i < src.Nodes.Count; i++)
                    if (i != mesh.NodeIndex && src.Nodes[i].BoundingBoxMin.X <= src.Nodes[i].BoundingBoxMax.X && Contains(src.Nodes[i], v.Position) && Inside(Vector3.Transform(v.Position, World(i)))) return World(i);
                return own;
            }
            if (mesh.Dynamic == 0 || v.BoneWeights[0] <= 0) return World(Node(0));
            var sum = new Matrix4x4();
            for (int k = 0; k < 4; k++) if (v.BoneWeights[k] > 0) sum += World(Node(k)) * v.BoneWeights[k];
            return sum;
        }

        // run 19: a bow / crossbow template's mesh is skinned (Dynamic 1, palette of move_poit / bone_* nodes). Its vertices need
        // a bone weight, or DSR collapses them: 23 ported bows and crossbows drew nothing. Every vertex is bound (weight 1) to the
        // node that dominates the template's own vertices (vanilla: node 2, move_poit01 on crossbows, bone_makituki = the grip
        // on bows): the port moves rigidly with the grip (no string or limb bend).
        int rigidSlot = 0;
        if (tMesh.Dynamic == 1 && tMesh.BoneIndices.Count > 0)
        {
            var dominant = dst.Meshes.Where(m => m.Dynamic == 1).SelectMany(m => m.Vertices.Select(v => (m, v)))
                .Select(x => Enumerable.Range(0, 4).OrderByDescending(k => x.v.BoneWeights[k]).First() is int k && x.v.BoneWeights[k] > 0 && x.m.BoneIndices.Count > 0
                    ? x.m.BoneIndices[Math.Min(x.v.BoneIndices[k], x.m.BoneIndices.Count - 1)] : -1)
                .Where(n => n >= 0).GroupBy(n => n).OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault(tMesh.BoneIndices[0]);
            rigidSlot = Math.Max(0, tMesh.BoneIndices.IndexOf(dominant));
        }

        var meshes = new List<FLVER2.Mesh>();
        foreach (var sMesh in src.Meshes.Where(m => m.Vertices.Count > 0))
        {
            if (sMesh.Vertices.Count > ushort.MaxValue) throw new InvalidDataException($"mesh of {sMesh.Vertices.Count} vertices: DSR indices are 16-bit");
            var faceSet = sMesh.FaceSets.FirstOrDefault(f => f.Flags == FLVER2.FaceSet.FSFlags.None) ?? sMesh.FaceSets[0];
            var tris = faceSet.Triangulate(allowPrimitiveRestarts: true, includeDegenerateFaces: false);
            var mesh = new FLVER2.Mesh
            {
                MaterialIndex = Math.Min(sMesh.MaterialIndex, materialCount - 1),
                NodeIndex = tMesh.NodeIndex,
                BoneIndices = new List<int>(tMesh.BoneIndices),
                Dynamic = tMesh.Dynamic,
                UseBoneWeights = tMesh.UseBoneWeights,
                VertexBuffers = [new FLVER2.VertexBuffer(tMesh.VertexBuffers[0].LayoutIndex)],
                FaceSets = faceFlags.Select(fl => new FLVER2.FaceSet(fl, false, faceSet.CullBackfaces, faceSet.Unk06, new List<int>(tris))).ToList(),
                Vertices = sMesh.Vertices.Select(v =>
                {
                    var w = VertexWorld(sMesh, v);
                    Vector3 Dir(Vector3 d) => Vector3.Normalize(Vector3.TransformNormal(d, w) is var t && t.LengthSquared() > 1e-12f ? t : d);
                    var tan = v.Tangents.Count > 0 ? v.Tangents[0] : new Vector4(1, 0, 0, 1);
                    var nv = new FLVER.Vertex(v)
                    {
                        Position = turn(Vector3.Transform(v.Position, w)), Normal = turn(Dir(v.Normal)), NormalW = normalW,
                        BoneIndices = new FLVER.VertexBoneIndices(), BoneWeights = new FLVER.VertexBoneWeights(),
                    };
                    if (tMesh.Dynamic == 1) { nv.BoneIndices[0] = rigidSlot; nv.BoneWeights[0] = 1f; }
                    nv.Tangents = [new Vector4(turn(Dir(new Vector3(tan.X, tan.Y, tan.Z))), tan.W)];
                    nv.UVs = [v.UVs.Count > 0 ? v.UVs[0] : Vector3.Zero];
                    nv.Colors = [new FLVER.VertexColor(1f, 1f, 1f, 1f)];
                    return nv;
                }).ToList(),
            };
            if (tMesh.BoundingBox != null)
                mesh.BoundingBox = new FLVER2.Mesh.BoundingBoxes { Min = Min(mesh.Vertices), Max = Max(mesh.Vertices), Unk = tMesh.BoundingBox.Unk };
            meshes.Add(mesh);
        }
        dst.Meshes = meshes;

        var verts = meshes.SelectMany(m => m.Vertices).ToList();
        Vector3 min = Min(verts), max = Max(verts);
        dst.Header.BoundingBoxMin = min; dst.Header.BoundingBoxMax = max;
        foreach (var node in dst.Nodes.Where(n => n.Name.Contains(nName, StringComparison.OrdinalIgnoreCase))) { node.BoundingBoxMin = min; node.BoundingBoxMax = max; }

        static float Stretch(float p, float oldMin, float oldMax, float newMin, float newMax)
        {
            if (p >= 0) return oldMax > 1e-4f ? p * newMax / oldMax : p;
            return oldMin < -1e-4f ? p * newMin / oldMin : p;
        }
        // keepOuterDummies (DS2 fists/claws on the Caestus template): a dummy past the template mesh (Caestus' 120, 16 cm in
        // front of the knuckles) keeps its distance past the new end rather than scaling with it: claws reaching 0.55 m would
        // otherwise put it 1.7 m out (DSR's own Claw has it 22 cm short of the claw tips)
        float Axis(float p, float oldMin, float oldMax, float newMin, float newMax) =>
            keepOuterDummies && p > oldMax ? p - oldMax + newMax : keepOuterDummies && p < oldMin ? p - oldMin + newMin : Stretch(p, oldMin, oldMax, newMin, newMax);
        foreach (var d in dst.Dummies)
            d.Position = new Vector3(Axis(d.Position.X, tMin.X, tMax.X, min.X, max.X), Axis(d.Position.Y, tMin.Y, tMax.Y, min.Y, max.Y), Axis(d.Position.Z, tMin.Z, tMax.Z, min.Z, max.Z));
        return dst;
    }

    static Vector3 Min(IEnumerable<FLVER.Vertex> vs) => vs.Aggregate(new Vector3(float.MaxValue), (a, v) => Vector3.Min(a, v.Position));
    static Vector3 Max(IEnumerable<FLVER.Vertex> vs) => vs.Aggregate(new Vector3(float.MinValue), (a, v) => Vector3.Max(a, v.Position));
}

/// <summary>
/// port-dsr-model OUT_DIR MODEL [MODEL...] (2026-11-17): rebuilds single DSR weapon/shield parts (WP_A_MODEL.partsbnd.dcx)
/// exactly as port-dsr-weapons / port-dsr-ds2-weapons do, from the rows they logged in out\dsr\weapons.tsv /
/// ds2-weapons.tsv (source model, template model), into OUT_DIR instead of out\dsr\parts (which the DSCollection launcher
/// mounts): for staging a converter fix without a full run. Reads the DSR template parts from the game (--dsr, read only).
/// </summary>
public static class DsrModelCmd
{
    public static int Run(string[] a)
    {
        if (a.Length < 3) { Console.Error.WriteLine("port-dsr-model OUT_DIR MODEL [MODEL...]"); return 1; }
        string outDir = a[1]; Directory.CreateDirectory(outDir);
        var rows = new Dictionary<int, (bool Ds2, int Src, int Template, string Name)>();
        foreach (var (file, srcCol, ds2) in new[] { ("weapons.tsv", "ds3Model", false), ("ds2-weapons.tsv", "ds2Model", true) })
        {
            string p = DsrWeapons.OutDsr(file); if (!File.Exists(p)) continue;
            var lines = File.ReadAllLines(p); var h = lines[0].Split('\t');
            int cM = Array.IndexOf(h, "dsrModel"), cS = Array.IndexOf(h, srcCol), cT = Array.IndexOf(h, "templateModel"), cN = Array.IndexOf(h, "name"), cR = Array.IndexOf(h, "result"), cI = Array.IndexOf(h, "dsrId");
            foreach (var l in lines.Skip(1).Select(l => l.Split('\t')))
                if (int.TryParse(l[cM], out int m) && int.TryParse(l[cS], out int s) && int.TryParse(l[cT], out int t) && l[cR] == "ok")
                {
                    // a row whose model failed kept the template's model (dsrModel = templateModel, e.g. Demon's Fist on the bare
                    // Fists WP_A_1005): its own part goes by its family, as the full run numbers it (ModelBase + k)
                    if (m == t && int.TryParse(l[cI], out int fam))
                        m = ds2 ? DsrFromDs2.ModelBase + (fam - DsrFromDs2.FamilyBase) / 1000 : DsrWeapons.ModelBase + (fam - DsrWeapons.FamilyBase) / 1000;
                    rows.TryAdd(m, (ds2, s, t, l[cN]));
                }
        }
        int rc = 0;
        foreach (var ms in a[2..])
        {
            int model = int.Parse(ms);
            if (!rows.TryGetValue(model, out var r)) { Console.WriteLine($"WP_A_{model:D4}: no ok row in weapons.tsv / ds2-weapons.tsv"); rc = 2; continue; }
            var notes = new List<string>();
            string template = DsrWeapons.DsrData("parts", $"WP_A_{r.Template:D4}.partsbnd.dcx");
            byte[] bytes = r.Ds2 ? DsrFromDs2.Model(r.Src, template, r.Template, model, notes)
                                 : DsrWeaponModel.Convert(Program.Data("ds3", "parts", $"wp_a_{r.Src:0000}.partsbnd.dcx"), template, r.Template, model, notes);
            string outPath = Path.Combine(outDir, $"WP_A_{model:D4}.partsbnd.dcx");
            File.WriteAllBytes(outPath, bytes);
            Console.WriteLine($"WP_A_{model:D4} ({r.Name}, {(r.Ds2 ? "DS2" : "DS3")} {r.Src}, template WP_A_{r.Template:D4}) -> {outPath}{(notes.Count > 0 ? "; " + string.Join("; ", notes) : "")}");
        }
        return rc;
    }
}
