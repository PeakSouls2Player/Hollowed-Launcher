using System.Numerics;
using SoulsFormats;

namespace BonfireCollection.Commands;

/// <summary>
/// ds2-anim-objects TARGET [--data DIR]: the DS2 objects of a slot's maps that move (doors, levers, lifts, gates,
/// drawbridges, chests, the Majula rotating door: a binder with skeleton.hkx and a*.hkx clips) as DS3 animated objects.
/// DS2 SotFS writes its object Havok files as hk_2014.1.0-r1 packfiles, the version DS3 reads (BonfireHavok
/// hkx-validate: a DS2 door's skeleton, clips and physics all read and rewrite stably), so they carry over as they are:
/// - 200 FLVER: DS2's bones kept; each vertex skinned to the bone its DS2 mesh binds it to (DS2 stores bound vertices
///   bone-local: moved into the bind pose, as map pieces), materials as for map pieces, the skinned object layout
///   (Ds1Objects: DS3 dynamic meshes, global bone indices);
/// - 100 TPF: the binder's textures, else DS2's map archives;
/// - 300 physics: the binder's oAA_BBBB_h.hkx (hkpPhysicsData, bodies named after the bones they follow);
/// - 400 anibnd: skeleton.hkx (1000000), clips aAA_BB_CCCC -> a0AA_{BB*10000+CCCC:000000} (1000000000 + id), a TAE
///   (3000000) with one entry per clip and no events yet (DS2 object event data lives in its .acb).
/// Model ids o539NNN (area 53 = our slot; o538NNN are the ladders). Writes Rules\ds2-anim-objects.tsv
/// (target, DS2 model, DS3 model, clips DS2=DS3 ...) for ds2-msb and the event presets.
/// </summary>
public static class Ds2AnimObjects
{
    public static int Run(string[] args)
    {
        string target = args[1], data = Ds2Collision.DefaultData;
        for (int i = 2; i < args.Length; i++) if (args[i] == "--data") data = args[++i];
        var members = Ds2Group.Members(target);
        var models = members.SelectMany(m => MSB2.Read(Path.Combine(data, "map", m, m + ".msb")).Parts.Objects.Select(o => o.ModelName)).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();
        string outDir = Path.Combine(Program.BuildDir, "obj"); Directory.CreateDirectory(outDir);
        var donor = BND4.Read(Path.Combine(Program.DataDir, "obj", "o300310.objbnd.dcx"));
        var donorAni = BND4.Read(donor.Files.First(f => f.Name.EndsWith(".anibnd", StringComparison.OrdinalIgnoreCase)).Bytes);
        var donorFl = FLVER2.Read(donor.Files.First(f => f.ID == 200).Bytes);

        var texIndex = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string h in Directory.GetFiles(Path.Combine(data, "model", "map"), "t*.tpfbhd").Where(h => !h.Contains("_low")))
            foreach (var f in BXF4.Read(h, Path.ChangeExtension(h, ".tpfbdt")).Files) texIndex.TryAdd(Path.GetFileName(f.Name).Split('.')[0], h);
        TPF.Texture? MapTex(string name)
        {
            if (!texIndex.TryGetValue(name, out var h)) return null;
            foreach (var f in BXF4.Read(h, Path.ChangeExtension(h, ".tpfbdt")).Files.Where(f => Path.GetFileName(f.Name).Split('.')[0].Equals(name, StringComparison.OrdinalIgnoreCase)))
                foreach (var t in TPF.Read(DCX.Is(f.Bytes) ? DCX.Decompress(f.Bytes) : f.Bytes).Textures) if (t.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) return t;
            return null;
        }

        var rows = new List<string> { "# DS2 animated object -> DS3 object (ds2-anim-objects); clips as DS2=DS3 anim id", "# target\tds2Model\tds3Model\tclips" };
        var problems = new List<string>();
        int next = 539000, built = 0, clipsTotal = 0;
        // objects the event presets name (Rules\ds2-preset-calls.tsv: instance arguments and machine owners) need an entity
        // even when they don't move (Majula's rotunda switch): they are built too, without an anibnd
        var named = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string callsPath = Path.Combine(AppContext.BaseDirectory, "Rules", "ds2-preset-calls.tsv");
        if (File.Exists(callsPath))
        {
            var instances = new HashSet<int>();
            foreach (var c in File.ReadLines(callsPath).Where(l => l.Length > 0 && !l.StartsWith('#')).Select(l => l.Split('\t')))
            {
                foreach (var kv in c[5].Split(';').Select(p => p.Split('=', 2)).Where(p => p.Length == 2 && (p[0].Contains("インスタンス") || p[0].Contains("ＩＮＳＴＡＮＣＥ") || p[0].Contains("ＯＢＪ"))))
                    if (int.TryParse(kv[1], out int v) && v > 0) instances.Add(v);
                if (c.Length > 6 && int.TryParse(c[6], out int ow) && ow > 0) instances.Add(ow);
            }
            foreach (string m in members)
                foreach (var o in MSB2.Read(Path.Combine(data, "map", m, m + ".msb")).Parts.Objects.Where(o => instances.Contains(o.MapObjectInstanceParamID)))
                    named.Add(o.ModelName);
        }
        // ids stay with their models across runs; --keep reuses an objbnd already built
        bool keep = args.Contains("--keep");
        string rulesOut = @"C:\Modding\BonfireCollection\src\BonfireCollection\Rules\ds2-anim-objects.tsv";
        var oldIds = File.Exists(rulesOut) ? File.ReadLines(rulesOut).Where(l => l.Length > 0 && !l.StartsWith('#')).Select(l => l.Split('\t')).ToDictionary(c => c[1], c => c, StringComparer.OrdinalIgnoreCase) : new(StringComparer.OrdinalIgnoreCase);
        var usedIds = oldIds.Values.Select(c => int.Parse(c[2][1..])).ToHashSet();
        foreach (string model in models)
        {
            string path = Path.Combine(data, "model", "obj", model + ".bnd");
            if (!File.Exists(path)) continue;
            var bnd = BND4.Read(path);
            byte[] U(BinderFile f) => DCX.Is(f.Bytes) ? DCX.Decompress(f.Bytes).ToArray() : f.Bytes.ToArray();
            var skel = bnd.Files.FirstOrDefault(f => Path.GetFileName(f.Name).Equals("skeleton.hkx", StringComparison.OrdinalIgnoreCase));
            var clips = bnd.Files.Where(f => System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(f.Name), @"^a\d\d_\d\d_\d{4}\.hkx$", System.Text.RegularExpressions.RegexOptions.IgnoreCase)).ToList();
            var flvFile = bnd.Files.Where(f => f.Name.Contains(".flv", StringComparison.OrdinalIgnoreCase)).OrderBy(f => f.Name.Length).FirstOrDefault();
            bool animated = skel != null && clips.Count > 0;
            if (flvFile == null || !animated && !named.Contains(model)) continue;
            if (!animated) { skel = null; clips.Clear(); }
            string ds3;
            if (oldIds.TryGetValue(model, out var old)) ds3 = old[2];
            else { while (usedIds.Contains(next)) next++; usedIds.Add(next); ds3 = $"o{next}"; }
            if (keep && old != null && File.Exists(Path.Combine(outDir, $"{ds3}.objbnd.dcx"))) { rows.Add(string.Join("\t", old)); built++; continue; }
            var src = FLVER2.Read(U(flvFile));
            if (src.Meshes.Sum(m => m.Vertices.Count) == 0) continue;
            string root = $@"N:\FDP\data\INTERROOT_win64\obj\{ds3[..3]}\{ds3}";

            // textures
            var tex = new Dictionary<string, TPF.Texture>(StringComparer.OrdinalIgnoreCase);
            foreach (var f in bnd.Files.Where(f => f.Name.Contains(".tpf", StringComparison.OrdinalIgnoreCase)))
                foreach (var t in TPF.Read(U(f)).Textures) tex.TryAdd(t.Name, t);
            var outTex = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            string flat = ds3 + "_flat_n"; outTex[flat] = Textures.FlatNormal();
            string Tex(FLVER2.Material m, string param, bool normal)
            {
                var t = m.Textures.FirstOrDefault(x => x.ParamName == param);
                string n = t == null || string.IsNullOrEmpty(t.Path) ? "" : Path.GetFileNameWithoutExtension(t.Path);
                if (n == "") return "";
                if (!tex.TryGetValue(n, out var dt)) { dt = MapTex(n)!; if (dt == null) { problems.Add($"{model}: texture {n} not found"); return ""; } }
                if (!outTex.ContainsKey(n))
                    outTex[n] = normal || dt.Format == 23 ? (dt.Format == 23 ? Textures.NormalDxt5nm(dt.Bytes) : Textures.Normal(dt.Bytes))
                        : Textures.Relabel(dt.Bytes, dt.Format == 5 ? Textures.BC3_UNORM_SRGB : Textures.BC1_UNORM_SRGB);
                return n + ".tga";
            }

            // FLVER: DS2 bones, vertices skinned to their bound bone in the bind pose
            var fl = new FLVER2
            {
                Header = new FLVER2.FLVERHeader
                {
                    BigEndian = false, Version = 0x20014, Unicode = true, Unk4A = donorFl.Header.Unk4A, Unk4C = donorFl.Header.Unk4C, Unk5C = donorFl.Header.Unk5C,
                    Unk5D = donorFl.Header.Unk5D, Unk68 = donorFl.Header.Unk68, BoundingBoxMin = src.Header.BoundingBoxMin, BoundingBoxMax = src.Header.BoundingBoxMax,
                },
                Nodes = src.Nodes.Select(n => new FLVER.Node(n)).ToList(), Dummies = src.Dummies, GXLists = donorFl.GXLists, Materials = new(), Meshes = new(),
                BufferLayouts = new()
                {
                    new FLVER2.BufferLayout
                    {
                        new FLVER.LayoutMember(FLVER.LayoutType.Float3, FLVER.LayoutSemantic.Position),
                        new FLVER.LayoutMember(FLVER.LayoutType.UByte4, FLVER.LayoutSemantic.Normal),
                        new FLVER.LayoutMember(FLVER.LayoutType.UByte4, FLVER.LayoutSemantic.Tangent),
                        new FLVER.LayoutMember(FLVER.LayoutType.UByte4, FLVER.LayoutSemantic.BoneIndices),
                        new FLVER.LayoutMember(FLVER.LayoutType.UByte4Norm, FLVER.LayoutSemantic.BoneWeights),
                        new FLVER.LayoutMember(FLVER.LayoutType.UByte4Norm, FLVER.LayoutSemantic.VertexColor, 1),
                        new FLVER.LayoutMember(FLVER.LayoutType.Short4, FLVER.LayoutSemantic.UV),
                    },
                },
            };
            var world = src.Nodes.Select((_, i) => NodeWorld(src, i)).ToArray();
            var matIndex = new Dictionary<int, int>();
            for (int mi = 0; mi < src.Materials.Count; mi++)
            {
                var m = src.Materials[mi];
                if (Path.GetFileName(m.MTD).StartsWith("Shadow", StringComparison.OrdinalIgnoreCase)) continue;
                string diffuse = Tex(m, "g_DiffuseTexture", false), bump = Tex(m, "g_BumpmapTexture", true);
                if (diffuse == "" && m.Textures.Any(t => t.ParamName == "g_DiffuseTexture2")) diffuse = Tex(m, "g_DiffuseTexture2", false);
                if (diffuse == "") continue;
                bool alpha = m.MTD.Contains("_Alp");
                var nm = new FLVER2.Material { Name = m.Name, MTD = @"N:\FDP\data\Material\mtd\map\" + (alpha ? "M[ARSN]_al.mtd" : "M[ARSN].mtd"), GXIndex = 0, Textures = new() };
                Vector2 Scale(string p) => m.Textures.FirstOrDefault(t => t.ParamName == p)?.TilingScale is { X: > 0 } s ? s : Vector2.One;
                void T(string p, string v, Vector2 s) => nm.Textures.Add(new FLVER2.Texture { ParamName = p, Path = v, TilingScale = s });
                T("g_DiffuseTexture", diffuse, Scale("g_DiffuseTexture")); T("g_SpecularTexture", "Reflectance_060_060_060_r.tif", Vector2.One);
                T("g_ShininessTexture", flat + ".tga", Vector2.One); T("g_BumpmapTexture", bump == "" ? flat + ".tga" : bump, bump == "" ? Vector2.One : Scale("g_BumpmapTexture"));
                T("g_DisplacementTexture", "dummy128.tga", Vector2.One);
                matIndex[mi] = fl.Materials.Count; fl.Materials.Add(nm);
            }
            foreach (var mesh in src.Meshes)
            {
                if (!matIndex.TryGetValue(mesh.MaterialIndex, out int mat)) continue;
                var nm = new FLVER2.Mesh { Dynamic = 1, MaterialIndex = mat, NodeIndex = Math.Max(0, mesh.NodeIndex), BoneIndices = new(), FaceSets = new(), VertexBuffers = new() { new FLVER2.VertexBuffer(0) }, Vertices = new() };
                foreach (var v in mesh.Vertices)
                {
                    var nv = new FLVER.Vertex(v);
                    bool weighted = v.BoneWeights[0] != 0 || v.BoneWeights[1] != 0;
                    var bi = new FLVER.VertexBoneIndices(); var bw = new FLVER.VertexBoneWeights();
                    for (int k = 0; k < 4; k++)
                    {
                        int local = v.BoneIndices[k];
                        bi[k] = mesh.BoneIndices.Count > 0 ? mesh.BoneIndices[Math.Min(local, mesh.BoneIndices.Count - 1)] : Math.Max(0, mesh.NodeIndex);
                        bw[k] = weighted ? v.BoneWeights[k] : (k == 0 ? 1 : 0);
                    }
                    // rigidly bound (unweighted) vertices are stored bone-local: into the bind pose
                    if (!weighted && bi[0] >= 0 && bi[0] < world.Length && !world[bi[0]].IsIdentity)
                    {
                        nv.Position = Vector3.Transform(v.Position, world[bi[0]]);
                        nv.Normal = Vector3.Normalize(Vector3.TransformNormal(v.Normal, world[bi[0]]));
                    }
                    nv.BoneIndices = bi; nv.BoneWeights = bw;
                    while (nv.UVs.Count < 2) nv.UVs.Add(nv.UVs.Count > 0 ? nv.UVs[0] : Vector3.Zero);
                    while (nv.UVs.Count > 2) nv.UVs.RemoveAt(nv.UVs.Count - 1);
                    if (nv.Tangents.Count == 0) nv.Tangents.Add(new Vector4(1, 0, 0, 1));
                    while (nv.Tangents.Count > 1) nv.Tangents.RemoveAt(1);
                    nv.Colors.Clear(); nv.Colors.Add(new FLVER.VertexColor(1f, 1f, 1f, 1f));
                    nm.Vertices.Add(nv);
                }
                foreach (var fs in mesh.FaceSets) nm.FaceSets.Add(new FLVER2.FaceSet(fs.Flags, false, fs.CullBackfaces, fs.Unk06, fs.Triangulate(allowPrimitiveRestarts: true, includeDegenerateFaces: false)));
                fl.Meshes.Add(nm);
            }
            if (fl.Meshes.Count == 0) { problems.Add($"{model}: no textured mesh"); continue; }

            // anibnd: DS2's Havok 2014 skeleton and clips as they are, a TAE listing the clips
            var ani = new BND4 { Format = donorAni.Format, BigEndian = false, Unicode = true, Extended = donorAni.Extended, Unk04 = donorAni.Unk04, Unk05 = donorAni.Unk05, Version = donorAni.Version, BitBigEndian = donorAni.BitBigEndian, Files = new() };
            if (skel != null) ani.Files.Add(new BinderFile(Binder.FileFlags.Flag1, 1000000, $@"{root}\hkx\skeleton.hkx", U(skel)));
            var tae = TAE.Read(donorAni.Files.First(f => f.Name.EndsWith(".tae", StringComparison.OrdinalIgnoreCase)).Bytes);
            var template = tae.Animations[0];
            tae.Animations = new(); tae.SibName = $"{ds3}.sib";
            var clipMap = new List<string>();
            foreach (var c in clips.OrderBy(c => c.Name))
            {
                var m = System.Text.RegularExpressions.Regex.Match(Path.GetFileName(c.Name), @"^a(\d\d)_(\d\d)_(\d{4})");
                long id = long.Parse(m.Groups[1].Value) * 1000000 + long.Parse(m.Groups[2].Value) * 10000 + long.Parse(m.Groups[3].Value);
                string name = $"a{id / 1000000:000}_{id % 1000000:000000}";
                ani.Files.Add(new BinderFile(Binder.FileFlags.Flag1, (int)(1000000000 + id), $@"{root}\hkx\{name}.hkx", U(c)));
                tae.Animations.Add(new TAE.Animation(id, new TAE.Animation.AnimMiniHeader.Standard(), $"{name}.hkt") { Events = new(), EventGroups = new() });
                clipMap.Add($"{Path.GetFileNameWithoutExtension(c.Name)}={id}");
            }
            ani.Files.Add(new BinderFile(Binder.FileFlags.Flag1, 3000000, $@"{root}\tae\{ds3}.tae", tae.Write()));
            ani.Files.Sort((a, b) => a.ID.CompareTo(b.ID));

            var tpf = new TPF { Platform = TPF.TPFPlatform.PC, Encoding = 1, Flag2 = 3, Textures = outTex.Select(kv => new TPF.Texture { Name = kv.Key, Format = Textures.TpfFormat(kv.Value), Type = TPF.TexType.Texture, Bytes = kv.Value }).ToList() };
            var obj = new BND4 { Format = donor.Format, BigEndian = false, Unicode = true, Extended = donor.Extended, Unk04 = donor.Unk04, Unk05 = donor.Unk05, Version = donor.Version, BitBigEndian = donor.BitBigEndian, Files = new() };
            obj.Files.Add(new BinderFile(Binder.FileFlags.Flag1, 100, $@"{root}\{ds3}.tpf", tpf.Write()));
            obj.Files.Add(new BinderFile(Binder.FileFlags.Flag1, 200, $@"{root}\{ds3}.flver", fl.Write()));
            var phys = bnd.Files.FirstOrDefault(f => Path.GetFileName(f.Name).Equals($"{model}_h.hkx", StringComparison.OrdinalIgnoreCase));
            if (phys != null) obj.Files.Add(new BinderFile(Binder.FileFlags.Flag1, 300, $@"{root}\{ds3}.hkx", U(phys)));
            if (skel != null) obj.Files.Add(new BinderFile(Binder.FileFlags.Flag1, 400, $@"{root}\{ds3}.anibnd", ani.Write()));
            obj.Write(Path.Combine(outDir, $"{ds3}.objbnd.dcx"), new DCX.DcxDfltCompressionInfo(DCX.DfltCompressionPreset.DCX_DFLT_10000_44_9));
            rows.Add($"{target}\t{model}\t{ds3}\t{string.Join(" ", clipMap)}");
            built++; clipsTotal += clips.Count;
        }
        File.WriteAllLines(Path.Combine(AppContext.BaseDirectory, "Rules", "ds2-anim-objects.tsv"), rows);
        File.WriteAllLines(@"C:\Modding\BonfireCollection\src\BonfireCollection\Rules\ds2-anim-objects.tsv", rows);
        Console.WriteLine($"{target}: {built} animated DS2 objects ({clipsTotal} clips) -> {outDir}");
        foreach (var p in problems.Distinct().Take(15)) Console.WriteLine("  " + p);
        return 0;
    }

    static Matrix4x4 NodeWorld(FLVER2 fl, int i)
    {
        var m = Matrix4x4.Identity;
        for (int n = i; n >= 0 && n < fl.Nodes.Count; n = fl.Nodes[n].ParentIndex) m *= fl.Nodes[n].ComputeLocalTransform();
        return m;
    }
}
