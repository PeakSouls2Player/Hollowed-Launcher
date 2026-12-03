using System.Numerics;
using System.Text;
using Lordran.Tools.Textures;
using SoulsFormats;

namespace GearPort;

/// <summary>
/// A DS3 weapon or shield part (parts\wp_a_NNNN.partsbnd.dcx) as a DS2 weapon model: wp_MMMM_m.bnd, _m_a.bnd and
/// _m_l.bnd (sd_ for shields), built on the DS2 template weapon's own binders the way Echoes of Lordran ports DS1
/// weapons (WeaponPorter.PortModel): the template keeps DS2's header, material (W[Ibl][DSB]), buffer layouts, GX lists,
/// nodes and .acb; meshes, bounds and textures are replaced, and the template's dummies (grip, hit capsule, trail) are
/// stretched with the new extents.
/// <list type="bullet">
/// <item>Frame (OBSERVED on shared weapons, Claymore DS3 wp_a_0602 vs DS2 wp_1820 and Uchigatana wp_a_0500 vs
/// wp_1700): same grip origin and blade axis (-Y), but DS3 lays the blade flat across X where DS2 lays it across Z, so
/// weapons turn 90° about Y: (x, y, z) → (-z, y, x) (a rotation, so face winding holds). Shields turn a quarter about Z,
/// (x, y, z) → (-y, x, z) (2026-12-03; before, they were taken unturned from the round Buckler wp_a_2000 vs sd_1000).</item>
/// <item>Only the main FLVER (binder id 200) is ported; DS3's second model (201: sheaths, "saya") has no DS2 slot.</item>
/// <item>Textures: DS3 albedo _a → DS2 _d (DXT1, DXT5 when it has alpha); DS3 BC7 normal _n (X = R, Y = G) → DS2
/// DXT5nm (X = A, Y = G); DS3 reflectance _r → DS2 specular _s (both are specular colour). Each DS3 material keeps its
/// own texture set; extra materials get their own TPF entries (WP_MMMM_M_1_d ...).</item>
/// </list>
/// </summary>
public static class Ds2WeaponModel
{
    public sealed record Output(string Name, byte[] Bytes);
    sealed record TexSet(string Suffix, (byte[] Bytes, byte Format) D, (byte[] Bytes, byte Format) N, (byte[] Bytes, byte Format) S);

    /// <param name="ds3Parts">DS3 wp_a_NNNN.partsbnd.dcx</param>
    /// <param name="templateBnds">the DS2 template's wp_TTTT_m.bnd, _m_a.bnd, _m_l.bnd (any that exist)</param>
    /// <summary>The SAT_Equip param suffix for an old-style DS3 texture param.</summary>
    static string SatRole(string param) => param switch { "g_DiffuseTexture" => "_AlbedoMap_0", "g_BumpmapTexture" => "_NormalMap_0", "g_SpecularTexture" => "_ReflectanceMap_0", _ => "\0" };

    public static List<Output> Convert(string ds3Parts, IEnumerable<string> templateBnds, int templateModel, int modelId, bool shield, List<string> notes)
    {
        var parts = BND4.Read(ds3Parts);
        var srcFile = parts.Files.FirstOrDefault(f => f.ID == 200) ?? parts.Files.First(f => f.Name.EndsWith(".flver", StringComparison.OrdinalIgnoreCase));
        var src = FLVER2.Read(srcFile.Bytes);
        if (parts.Files.Any(f => f.ID == 201)) notes.Add("sheath/second model left out");
        var tex = parts.Files.Where(f => f.ID == 100 || f.Name.EndsWith(".tpf", StringComparison.OrdinalIgnoreCase))
            .SelectMany(f => TPF.Read(f.Bytes).Textures).GroupBy(t => t.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        // one DS2 texture set per DS3 material: suffix "" for the first, "_1", "_2"... for the rest
        var sets = new List<TexSet>();
        foreach (var (m, i) in src.Materials.Select((m, i) => (m, i)))
        {
            TPF.Texture? Find(string param) =>
                // DLC weapons use the SAT_Equip material params (..._AlbedoMap_0, _NormalMap_0, _ReflectanceMap_0) as DS3 armour does
                m.Textures.FirstOrDefault(t => t.ParamName == param || t.ParamName.EndsWith(SatRole(param), StringComparison.Ordinal)) is { } t && !string.IsNullOrEmpty(t.Path)
                && tex.TryGetValue(Path.GetFileNameWithoutExtension(t.Path.Replace('\\', '/')), out var x) ? x : null;
            var a = Find("g_DiffuseTexture"); var n = Find("g_BumpmapTexture"); var r = Find("g_SpecularTexture");
            sets.Add(new TexSet(i == 0 ? "" : $"_{i}",
                a != null ? Ds2Tex.Color(a.Bytes) : (Ds2Tex.Solid(128, 128, 128), Ds2Tex.FormatDxt1),
                n != null ? (Ds2Tex.Normal(n.Bytes), Ds2Tex.FormatNormal) : (Ds2Tex.FlatNormal(), Ds2Tex.FormatNormal),
                r != null ? Ds2Tex.Color(r.Bytes) : (Ds2Tex.Solid(56, 56, 56), Ds2Tex.FormatDxt1)));
            if (a == null) notes.Add($"material {i}: no albedo, grey");
        }
        var lowSets = sets.Select(s => new TexSet(s.Suffix, Low(s.D), (Ds2Tex.Downscale(s.N.Bytes, 256), s.N.Format), Low(s.S))).ToList();

        string prefix = shield ? "SD" : "WP", tName = $"{prefix}_{templateModel}_M", nName = $"{prefix}_{modelId}_M";
        var outputs = new List<Output>();
        foreach (string path in templateBnds.Where(File.Exists))
        {
            string suffix = Path.GetFileNameWithoutExtension(path)[$"{prefix}_{templateModel}_m".Length..];   // "", "_a", "_l"
            bool low = suffix == "_l";
            var bnd = BND4.Read(path);
            var files = new List<BinderFile>();
            BinderFile? tpfTemplate = null;
            foreach (var file in bnd.Files)
            {
                string fname = Path.GetFileName(file.Name.Replace('\\', '/'));
                if (fname.EndsWith(".flv", StringComparison.OrdinalIgnoreCase))
                    file.Bytes = ConvertFlver(src, FLVER2.Read(file.Bytes), tName, nName, shield, sets.Count).Write();
                else if (fname.EndsWith(".tpf", StringComparison.OrdinalIgnoreCase)) { tpfTemplate ??= file; continue; }   // rewritten below
                else if (fname.EndsWith(".acb", StringComparison.OrdinalIgnoreCase))
                    file.Bytes = ReplaceModelId(file.Bytes, templateModel, modelId);
                file.Name = file.Name.Replace(templateModel.ToString(), modelId.ToString());
                files.Add(file);
            }
            if (tpfTemplate != null)
            {
                // the template's TPF layout (one texture per file, name NAME_d/_n/_s, "_L" in the file name of the low set)
                foreach (var set in low ? lowSets : sets)
                    foreach (var (kind, data) in new[] { ("_d", set.D), ("_n", set.N), ("_s", set.S) })
                    {
                        var t = TPF.Read(tpfTemplate.Bytes);
                        var tx = t.Textures[0];
                        tx.Name = nName + set.Suffix + kind;
                        tx.Bytes = Dds.EnsureMips(data.Bytes); tx.Format = data.Format; tx.Mipmaps = (byte)Dds.Read(tx.Bytes).Mips.Count;   // run 19: full mip chain
                        t.Textures = [tx];
                        files.Add(new BinderFile(tpfTemplate.Flags, 0, $"{nName}{set.Suffix}{kind}{(low ? "_L" : "")}.tpf", t.Write()));
                    }
            }
            // ids in file order, as DS2 numbers them
            for (int i = 0; i < files.Count; i++) files[i].ID = i;
            bnd.Files = files;
            outputs.Add(new Output($"{prefix.ToLowerInvariant()}_{modelId}_m{suffix}.bnd", bnd.Write()));
        }
        return outputs;
    }

    static (byte[] Bytes, byte Format) Low((byte[] Bytes, byte Format) t) => (Ds2Tex.Downscale(t.Bytes, 256), t.Format);

    /// <summary>DS3 geometry into a copy of the DS2 template FLVER (Echoes' ConvertFlver plus the DS3 frame turn and one
    /// material per DS3 material).</summary>
    static FLVER2 ConvertFlver(FLVER2 src, FLVER2 dst, string tName, string nName, bool shield, int materialCount)
    {
        var tMat = dst.Materials[0];
        dst.Materials = new();
        for (int i = 0; i < materialCount; i++)
        {
            string suffix = i == 0 ? "" : $"_{i}";
            var m = new FLVER2.Material { Name = tMat.Name.Replace(tName, nName) + suffix, MTD = tMat.MTD, GXIndex = tMat.GXIndex, Index = tMat.Index, Textures = new() };
            foreach (var t in tMat.Textures)
            {
                string path = t.Path.Replace(tName + "_", nName + suffix + "_").Replace(tName, nName);
                // run 19: a template whose textures are named the other way round (WP_M_1360_d) or belong to another model
                // (Crystal Shield's template draws SD_1230_M_*) kept those names, which are not packed: the item drew untextured.
                // Every own _d/_n/_s texture is the one this bnd packs: NAME + material suffix + kind.
                string fn = Path.GetFileNameWithoutExtension(path.Replace('\\', '/'));
                string kind = fn.Length > 2 ? fn[^2..].ToLowerInvariant() : "";
                if (kind is "_d" or "_n" or "_s" && (fn.StartsWith("WP_", StringComparison.OrdinalIgnoreCase) || fn.StartsWith("SD_", StringComparison.OrdinalIgnoreCase))
                    && !fn.Contains("damage", StringComparison.OrdinalIgnoreCase) && !fn.StartsWith(nName + suffix + "_", StringComparison.OrdinalIgnoreCase))
                    path = path[..(path.Length - Path.GetFileName(path.Replace('\\', '/')).Length)] + nName + suffix + kind + Path.GetExtension(path);
                m.Textures.Add(new FLVER2.Texture { ParamName = t.ParamName, Path = path, TilingScale = t.TilingScale });
            }
            dst.Materials.Add(m);
        }
        foreach (var node in dst.Nodes) node.Name = node.Name.Replace(tName, nName);

        var tMesh = dst.Meshes[0];
        var tVerts = dst.Meshes.SelectMany(m => m.Vertices).ToList();
        Vector3 tMin = tVerts.Count > 0 ? Min(tVerts) : dst.Header.BoundingBoxMin, tMax = tVerts.Count > 0 ? Max(tVerts) : dst.Header.BoundingBoxMax;
        int normalW = tMesh.Vertices.Count > 0 ? tMesh.Vertices[0].NormalW : 127;
        // 2026-11-17: DS2 models its staves head-up (+Y, cast point 200 near the +Y end: Sorcerer's Staff wp_3800 200 at +0.48
        // of +0.53) where DS3's run head-down (-Y, head dummy 181: Court Sorcerer's Staff 181 at -0.485 of -0.53). The DS3
        // staves kept their head at -Y while the template's 200 was stretched to the +Y end, so they were held upside down
        // and cast from the butt. A DS3 catalyst head (181 below the grip, with the cast-aim point 185 that only casting
        // weapons carry: DS3 crossbows have a 181 too, on a head-up DS2 crossbow template) on a head-up DS2 template (200 in the top half)
        // is also turned 180 degrees about X: (x, y, z) -> (-z, -y, -x), still a rotation.
        bool headUp = !shield && tMax.Y > 0.05f && dst.Dummies.Any(d => d.ReferenceID == 200 && d.Position.Y > 0.5f * tMax.Y)
                      && src.Dummies.Any(d => d.ReferenceID == 181 && d.Position.Y < -0.05f) && src.Dummies.Any(d => d.ReferenceID == 185);
        // 2026-11-17 (Michael: "The bone fists should look like they're being worn as the player's hands"): DS2's fist and claw
        // templates (Caestus wp_3500, Manikin Claws wp_3430) are modelled in DS2's fist frame (attach dummy 1 forward -Y, up
        // -X; FistFrame), not its sword frame, so the sword turn left DS3 fists a quarter turn off on the hand (knuckles and
        // claws out of the back of the hand). On such a template DS3 geometry takes (x, y, z) -> (-y, -z, x).
        // install-prep15d (2026-12-03, everyitem gsb2: Sacred Chime of Filianore held bell-mouth up like a goblet): the
        // mirror case. DS2's chimes (Cleric's Sacred Chime wp_4010, Witchtree Bellvine wp_4020) have their cast point 200 in
        // the bottom half (-0.228 of -0.262), every DS3 chime / talisman its head 181 in the top half (Filianore +0.161 at the
        // bell). Kept as is the bell sat at the wrong end of the DS2 hand, opposite the template's cast point; the 10 such
        // ports (all on chime templates) take the same 180-degree turn about X, so DS3's 181 end lands on DS2's 200 end.
        bool headDown = !shield && !headUp && tMin.Y < -0.05f && dst.Dummies.Any(d => d.ReferenceID == 200 && d.Position.Y < 0.5f * tMin.Y)
                        && src.Dummies.Any(d => d.ReferenceID == 181 && d.Position.Y > 0.05f);
        headUp |= headDown;
        bool fist = !shield && !headUp && FistFrame.IsDs2Fist(dst);
        // 2026-12-03 (everyitem gd1: the Giant Door Shield floated a body-width off the arm): DS2 builds every shield face toward
        // -Z with its long end toward -Y, DS3 face toward -Z with its long end toward -X (Bonfire Ds2WeaponDummies.Frame, the
        // DS2 -> DS3 turn (y, -x, z) checked in game in everyitem v011). DS3 shields here turn the inverse quarter about Z,
        // (x, y, z) -> (-y, x, z): long end to -Y, face kept (Giant Door wp_a_1612: long X 1.63 m -> Y, as Havel's sd_1590).
        // install-prep15c (2026-12-03, everyitem gsa: the Giant Door Shield lay ~45 degrees across the back at idle and in guard,
        // and on the back (two-handing the other hand) the camera sat inside it): after the quarter turn a DS3 shield's plate
        // still leans 10-27 degrees about X (plate normal (0, 0.36, -0.93) on the Giant Door; shield-frame --plane 1), every
        // vanilla DS2 shield stands straight (normal (0, 0, -1) within 2 degrees, all 87 sd_ models). On a greatshield
        // template - DS2's greatshield grip frame, dummy 1 forward (0, -0.174, 0.985) / up (-1, 0, 0), 17 vanilla models,
        // where the other shields have (0, 0.174, 0.985) / (1, 0, 0) - the turned plate is stood up: rotated about X through the
        // grip (dummy 1, the origin) until its normal has no Y, so the grip-to-plate distance stays DS3's own. A lean read as
        // over 35 degrees (none of the 13 ports today: 10-27) is taken as a misread and gets 20, the median of the measured ports.
        Vector3 Quarter(Vector3 p) => new(-p.Y, p.X, p.Z);
        var stand = Matrix4x4.Identity;   // set below, once VertexWorld can place the source vertices
        Vector3 Turn(Vector3 p) => shield ? Vector3.Transform(Quarter(p), stand) : headUp ? new Vector3(-p.Z, -p.Y, -p.X) : fist ? FistFrame.ToDs2(p) : new Vector3(-p.Z, p.Y, p.X);
        Vector4 Turn4(Vector4 p) => new Vector4(Turn(new Vector3(p.X, p.Y, p.Z)), p.W);
        var meshes = new List<FLVER2.Mesh>();
        // DS3 keeps a static mesh in the local space of the node its vertices name (v20014: bone index = node index, or
        // through the mesh's palette); DS2's template meshes are in model space, so the node's world transform is baked in
        Matrix4x4 World(int node)
        {
            var m = Matrix4x4.Identity;
            for (int i = node; i >= 0 && i < src.Nodes.Count; i = src.Nodes[i].ParentIndex) m *= src.Nodes[i].ComputeLocalTransform();
            return m;
        }
        // run 19/20: the skinning fixes (bone weights on a skinned template, no second bone transform) apply on every template.
        // The crashes first blamed on them (whips, greatbows, Lothric War Banner, Butcher Knife: DarkSoulsII.exe+0xB3370C /
        // +0xB338CF) were FaceSet.Unk06: DS2's draw loops over Unk06 entries of the mesh's bone palette (vanilla: always the
        // palette size), and a DS3 source value larger than the palette read garbage bone indices. Fixed below; boot-checked
        // in run 20 (whips, greatbows, War Banner, Butcher Knife and 21 other models with oversize Unk06).
        const bool skinFix = true;
        Vector3 hMin = src.Header.BoundingBoxMin - new Vector3(0.01f), hMax = src.Header.BoundingBoxMax + new Vector3(0.01f);
        bool Inside(Vector3 q) => q.X >= hMin.X && q.Y >= hMin.Y && q.Z >= hMin.Z && q.X <= hMax.X && q.Y <= hMax.Y && q.Z <= hMax.Z;
        static bool Contains(FLVER.Node n, Vector3 q) => q.X >= n.BoundingBoxMin.X - 0.01f && q.Y >= n.BoundingBoxMin.Y - 0.01f && q.Z >= n.BoundingBoxMin.Z - 0.01f
            && q.X <= n.BoundingBoxMax.X + 0.01f && q.Y <= n.BoundingBoxMax.Y + 0.01f && q.Z <= n.BoundingBoxMax.Z + 0.01f;
        Matrix4x4 VertexWorld(FLVER2.Mesh mesh, FLVER.Vertex v)
        {
            int Node(int k) => mesh.BoneIndices.Count > 0 ? mesh.BoneIndices[Math.Min(v.BoneIndices[k], mesh.BoneIndices.Count - 1)] : v.BoneIndices[k];
            // run 19: a skinned (Dynamic 1) mesh's vertices are already in model (bind) space (as in DsrWeaponModel) - only on
            // the templates verified in game (SkinFixTemplates); elsewhere the earlier transform is kept (see below)
            if (skinFix && mesh.Dynamic == 1 && v.BoneWeights[0] > 0) return Matrix4x4.Identity;
            // 2026-12-03: a static mesh hangs on its own node (Mesh.NodeIndex), not on the node its vertices' bone index 0 names
            // (0 = Model_Dmy on most parts): only the own node's transform brings the vertices into the header's bounds. Giant Door
            // wp_a_1612 keeps its vertices 4.4 m off on node 1 (T 1.65, 0.06, -4.12), so the DS2 shield hung 4 m off the arm;
            // shield-frame --scan lists the 9 ported parts where the two differ (Wolf Knight's Greatsword 0.75 m, others 0-0.2 m).
            if (mesh.Dynamic == 0)
            {
                // Wargod Wooden Shield wp_a_2129: one static mesh on node 0 also holds the strap, stored in node 1's frame (raw
                // -2.5..0.5 / -5..3.9, node 1 scales it by 0.08): a vertex the own node leaves outside the header's bounds is
                // taken by the node whose stored bounds hold it
                var own = World(mesh.NodeIndex);
                if (Inside(Vector3.Transform(v.Position, own))) return own;
                for (int i = 0; i < src.Nodes.Count; i++)
                    if (i != mesh.NodeIndex && src.Nodes[i].BoundingBoxMin.X <= src.Nodes[i].BoundingBoxMax.X && Contains(src.Nodes[i], v.Position) && Inside(Vector3.Transform(v.Position, World(i)))) return World(i);
                return own;
            }
            if (v.BoneWeights[0] <= 0) return World(Node(0));
            var sum = new Matrix4x4();
            for (int k = 0; k < 4; k++) if (v.BoneWeights[k] > 0) sum += World(Node(k)) * v.BoneWeights[k];
            return sum;
        }
        // run 19: a skinned template mesh (DS2 bows, crossbows, whips) needs bone weights on every vertex, else DS2 draws
        // nothing (11 ported bows / crossbows / whips were invisible): bind each one (weight 1) to the template's dominant node
        int rigidSlot = 0;
        if (skinFix && tMesh.Dynamic == 1 && tMesh.BoneIndices.Count > 0)
        {
            var dominant = dst.Meshes.Where(m => m.Dynamic == 1).SelectMany(m => m.Vertices.Select(v => (m, v)))
                .Select(x => Enumerable.Range(0, 4).OrderByDescending(k => x.v.BoneWeights[k]).First() is int k && x.v.BoneWeights[k] > 0 && x.m.BoneIndices.Count > 0
                    ? x.m.BoneIndices[Math.Min(x.v.BoneIndices[k], x.m.BoneIndices.Count - 1)] : -1)
                .Where(n => n >= 0).GroupBy(n => n).OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault(tMesh.BoneIndices[0]);
            rigidSlot = Math.Max(0, tMesh.BoneIndices.IndexOf(dominant));
        }
        // install-prep15c: the greatshield stand-up (see Quarter above). Vector3.Transform(v, CreateRotationX(a)) gives
        // y' = y cos a - z sin a, so a = atan(ny / nz) takes the normal's Y to 0 (Giant Door: a = -21.3 degrees).
        if (shield && dst.Dummies.FirstOrDefault(d => d.ReferenceID == 1) is { } grip && grip.Forward.Y < -0.05f && grip.Upward.X < -0.5f)
        {
            var plate = ShieldLean.Of(src.Meshes.Where(m => m.FaceSets.Count > 0).Select(m => (
                (IReadOnlyList<Vector3>)m.Vertices.Select(v => Quarter(Vector3.Transform(v.Position, VertexWorld(m, v)))).ToList(),
                (IReadOnlyList<int>)(m.FaceSets.FirstOrDefault(f => f.Flags == FLVER2.FaceSet.FSFlags.None) ?? m.FaceSets[0]).Triangulate(allowPrimitiveRestarts: true, includeDegenerateFaces: false))));
            float a = MathF.Atan(plate.Normal.Y / plate.Normal.Z);
            if (MathF.Abs(a) > 35f * MathF.PI / 180f) a = -20f * MathF.PI / 180f;
            stand = Matrix4x4.CreateRotationX(a);
        }
        foreach (var sMesh in src.Meshes)
        {
            var faceSet = sMesh.FaceSets.FirstOrDefault(f => f.Flags == FLVER2.FaceSet.FSFlags.None) ?? sMesh.FaceSets[0];
            var mesh = new FLVER2.Mesh
            {
                MaterialIndex = Math.Min(sMesh.MaterialIndex, materialCount - 1),
                NodeIndex = tMesh.NodeIndex,
                BoneIndices = new List<int>(tMesh.BoneIndices),
                Dynamic = tMesh.Dynamic,
                UseBoneWeights = tMesh.UseBoneWeights,
                VertexBuffers = [new FLVER2.VertexBuffer(tMesh.VertexBuffers[0].LayoutIndex)],
                // run 19: DS2 reads FaceSet.Unk06 as the mesh's bone-palette count (vanilla: whip 12/5, greatbow 6, crossbow 1/6; Ds2Armor
                // already writes it). Copying the DS3 source's value (11, 27, 31, 56 ...) made DS2's skinning loop read past the
                // palette and crash (exe+0xB3370C / +0xB338CF): the Butcher Knife, whips, greatbows, Lothric War Banner.
                FaceSets = [new FLVER2.FaceSet(FLVER2.FaceSet.FSFlags.None, false, faceSet.CullBackfaces, (short)tMesh.BoneIndices.Count, faceSet.Triangulate(allowPrimitiveRestarts: true, includeDegenerateFaces: false))],
                Vertices = sMesh.Vertices.Select(v =>
                {
                    var w = VertexWorld(sMesh, v);
                    Vector3 Dir(Vector3 d) => Vector3.Normalize(Vector3.TransformNormal(d, w) is var t && t.LengthSquared() > 1e-12f ? t : d);
                    var tan = v.Tangents.Count > 0 ? v.Tangents[0] : new Vector4(1, 0, 0, 1);
                    var tdir = Dir(new Vector3(tan.X, tan.Y, tan.Z));
                    var nv = new FLVER.Vertex(v)
                    {
                        Position = Turn(Vector3.Transform(v.Position, w)), Normal = Turn(Dir(v.Normal)), NormalW = normalW,
                        BoneIndices = new FLVER.VertexBoneIndices(), BoneWeights = new FLVER.VertexBoneWeights(),
                    };
                    if (skinFix && tMesh.Dynamic == 1) { nv.BoneIndices[0] = rigidSlot; nv.BoneWeights[0] = 1f; }
                    nv.Tangents = [Turn4(new Vector4(tdir, tan.W))];
                    nv.UVs = [v.UVs.Count > 0 ? v.UVs[0] : Vector3.Zero];
                    nv.Colors = [new FLVER.VertexColor(1f, 1f, 1f, 1f), new FLVER.VertexColor(1f, 1f, 1f, 1f)];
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
        foreach (var node in dst.Nodes.Where(n => n.Name.Contains(nName))) { node.BoundingBoxMin = min; node.BoundingBoxMax = max; }

        static float Stretch(float p, float oldMin, float oldMax, float newMin, float newMax)
        {
            if (p >= 0) return oldMax > 1e-4f ? p * newMax / oldMax : p;
            return oldMin < -1e-4f ? p * newMin / oldMin : p;
        }
        // 2026-12-03: a shield's attach dummies 1 (grip) and 2 stay where the template has them: DS2 puts dummy 2 at the same
        // place on every shield whatever its size (78 vanilla sd_ models: (0, -0.054, 0.057) or (0, 0.048, 0.053)); stretched
        // with a template only 0.6-1.4 cm deep it went up to 0.6 m off the shield (Kite Shield sd_9007: z 0.57)
        foreach (var d in dst.Dummies.Where(d => !(shield && d.ReferenceID is 1 or 2)))
            d.Position = new Vector3(Stretch(d.Position.X, tMin.X, tMax.X, min.X, max.X), Stretch(d.Position.Y, tMin.Y, tMax.Y, min.Y, max.Y), Stretch(d.Position.Z, tMin.Z, tMax.Z, min.Z, max.Z));
        return dst;
    }

    static Vector3 Min(IEnumerable<FLVER.Vertex> vs) => vs.Aggregate(new Vector3(float.MaxValue), (a, v) => Vector3.Min(a, v.Position));
    static Vector3 Max(IEnumerable<FLVER.Vertex> vs) => vs.Aggregate(new Vector3(float.MinValue), (a, v) => Vector3.Max(a, v.Position));

    /// <summary>Echoes' in-place id patch for the .acb (same digit count).</summary>
    static byte[] ReplaceModelId(byte[] bytes, int from, int to)
    {
        if (from.ToString().Length != to.ToString().Length) throw new InvalidOperationException("model ids must have the same digit count");
        var result = (byte[])bytes.Clone();
        foreach (var enc in new Encoding[] { Encoding.ASCII, Encoding.Unicode })
        {
            byte[] a = enc.GetBytes(from.ToString()), b = enc.GetBytes(to.ToString());
            for (int i = 0; i + a.Length <= result.Length; i++)
                if (result.AsSpan(i, a.Length).SequenceEqual(a)) b.CopyTo(result, i);
        }
        return result;
    }
}

/// <summary>port-model-ds2 DS3_PARTS TEMPLATE_DIR TEMPLATE_MODEL MODEL_ID weapon|shield OUT_DIR: one model, for testing.</summary>
public static class PortModelCmd
{
    public static int Run(string[] a)
    {
        bool shield = a[4] == "shield";
        string prefix = shield ? "sd" : "wp";
        var templates = new[] { "", "_a", "_l" }.Select(s => Path.Combine(a[1], $"{prefix}_{a[2]}_m{s}.bnd"));
        var notes = new List<string>();
        var outs = Ds2WeaponModel.Convert(a[0], templates, int.Parse(a[2]), int.Parse(a[3]), shield, notes);
        Directory.CreateDirectory(a[5]);
        foreach (var o in outs) File.WriteAllBytes(Path.Combine(a[5], o.Name), o.Bytes);
        Console.WriteLine($"{outs.Count} binders → {a[5]}; {string.Join("; ", notes)}");
        return 0;
    }
}

/// <summary>
/// port-ds2-models [--data DIR]: every "new" weapon/shield of out/ds3-to-ds2-weapons.tsv as DS2 model binders under
/// out/ds2/pack/gamedata/model/parts/{weapon,shield}/ (the layout of Echoes of Lordran's pack; the loader also wants
/// the same bytes under partslq/model_lq/..., which the pack step copies). DIR holds ds3/parts and ds2/model/parts.
/// </summary>
public static class PortModelsCmd
{
    public static int Run()
    {
        string data = Program.Paths["data"];
        string tsv = Path.Combine(Program.Paths["out"], "ds3-to-ds2-weapons.tsv");
        var head = File.ReadLines(tsv).First().Split('\t');
        int Col(string n) => Array.IndexOf(head, n);
        var rows = WeaponMap.Tsv(tsv).Skip(1).Where(c => c[Col("ds2Item")] != "" && !c[Col("how")].StartsWith("same") && !c[Col("how")].StartsWith("skip")
                                                && c[Col("ds2Model")] != c[Col("templateModel")]).ToList();   // no DS3 mesh: the template's own model
        string outRoot = Path.Combine(Program.Paths["out"], "ds2", "pack", "gamedata", "model", "parts");
        var log = new System.Collections.Concurrent.ConcurrentBag<string>();
        int ok = 0, failed = 0, pending = 0;
        Parallel.ForEach(rows, c =>
        {
            bool shield = c[Col("kind")] == "shield";
            string folder = shield ? "shield" : "weapon", prefix = shield ? "sd" : "wp";
            int template = int.Parse(c[Col("templateModel")]), model = int.Parse(c[Col("ds2Model")]);
            if (ConverterVersions.Keep(Path.Combine(outRoot, folder, $"{prefix}_{model}_m.bnd"), ConverterVersions.Ds2WeaponModel))
            {
                log.Add($"{c[Col("ds3Id")]}\t{c[Col("name")]}\t{prefix}_{model}\tok\tkept from an earlier run");
                Interlocked.Increment(ref ok);
                return;
            }
            if (Program.OutOfTime) { Interlocked.Increment(ref pending); return; }
            string src = Path.Combine(data, "ds3", "parts", $"wp_a_{int.Parse(c[Col("ds3Model")]):0000}.partsbnd.dcx");
            try
            {
                var notes = new List<string>();
                var outs = Ds2WeaponModel.Convert(src, new[] { "", "_a", "_l" }.Select(s => Path.Combine(data, "ds2", "model", "parts", folder, $"{prefix}_{template}_m{s}.bnd")), template, model, shield, notes);
                Directory.CreateDirectory(Path.Combine(outRoot, folder));
                foreach (var o in outs) File.WriteAllBytes(Path.Combine(outRoot, folder, o.Name), o.Bytes);
                log.Add($"{c[Col("ds3Id")]}\t{c[Col("name")]}\t{prefix}_{model}\tok\t{outs.Count} binders; {string.Join("; ", notes)}");
                Interlocked.Increment(ref ok);
            }
            catch (Exception e) { log.Add($"{c[Col("ds3Id")]}\t{c[Col("name")]}\t{prefix}_{model}\tFAILED\t{e.Message}"); Interlocked.Increment(ref failed); }
        });
        File.WriteAllLines(Path.Combine(Program.Paths["out"], "ds2", "models.tsv"), new[] { "ds3Id\tname\tds2Model\tresult\tnotes" }.Concat(log.OrderBy(l => l)));
        Console.WriteLine($"DS2 models: {ok} ok, {failed} failed{(pending > 0 ? $", {pending} left for the next run" : "")} → {outRoot}");
        return pending > 0 ? 3 : failed > 0 ? 2 : 0;
    }
}
