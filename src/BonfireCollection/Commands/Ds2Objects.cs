using System.Numerics;
using SoulsFormats;

namespace BonfireCollection.Commands;

/// <summary>
/// ds2-objects TARGET [--data DIR]: the DS2 objects of a slot's maps (Ds2Group members) that DS3 can use as they are,
/// as DS3 objbnds + Rules\ds2-objects.tsv (DS2 model -> DS3 model, kind, ObjectParam template) for ds2-msb and
/// ds2-object-params. First kind: ladders.
/// Ladders (DS2 and DS3 share the convention, `ds2-obj-survey --dummies`): dummy 191 = bottom, 192 = top. A DS2 object
/// with both, taller than 2 m, is a ladder. DS3's ladder (vanilla o300700: ObjectParam isLadder 1, binder 200 FLVER +
/// 300 physics, no animation) has 191/193/195 at the bottom (z -0.5 / +0.5 / 0) and 192/194 at the top (z +0.5 /
/// -0.5); the rungs sit at z 0..0.8 in both games. Ours: DS2's mesh, those five dummies at DS2's bottom/top heights,
/// o300700's physics (it only blocks walking through), a 100 TPF with the textures the mesh uses (the object's own,
/// else DS2's map archives). Model ids: o538NNN (DS3 area 53 = our slot; vanilla uses only o531000/o532000).
/// Mesh rules as for map pieces: node transforms baked, M[ARSN].mtd, sRGB albedo, BC7 normals, standard reflectance,
/// white vertex colours, the static layout.
/// </summary>
public static class Ds2Objects
{
    public static int Run(string[] args)
    {
        string target = args[1], data = Ds2Collision.DefaultData;
        for (int i = 2; i < args.Length; i++) if (args[i] == "--data") data = args[++i];
        var members = Ds2Group.Members(target);
        var models = members.SelectMany(m => MSB2.Read(Path.Combine(data, "map", m, m + ".msb")).Parts.Objects.Select(o => o.ModelName)).Distinct().Order().ToList();
        var ladderBnd = BND4.Read(Path.Combine(Program.DataDir, "obj", "o300700.objbnd.dcx"));
        var ladderFl = FLVER2.Read(ladderBnd.Files.First(f => f.ID == 200).Bytes);
        string outDir = Path.Combine(Program.BuildDir, "obj"); Directory.CreateDirectory(outDir);

        // DS2 map texture archives, indexed by texture name (objects without their own TPF use the map's)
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

        var rows = new List<string> { "# DS2 object model -> DS3 object model (ds2-objects); kind; ObjectParam template row", "# target\tds2Model\tds3Model\tkind\ttemplate\twidth\theight\tcentreX" };
        var problems = new List<string>();
        int next = 538000, ladders = 0, doors = 0;
        foreach (string model in models)
        {
            string path = Path.Combine(data, "model", "obj", model + ".bnd");
            if (!File.Exists(path)) continue;
            var bnd = BND4.Read(path);
            var flvFile = bnd.Files.FirstOrDefault(f => f.Name.Contains(".flv", StringComparison.OrdinalIgnoreCase));
            if (flvFile == null) continue;
            var src = FLVER2.Read(DCX.Is(flvFile.Bytes) ? DCX.Decompress(flvFile.Bytes) : flvFile.Bytes);
            var bottom = src.Dummies.FirstOrDefault(d => d.ReferenceID == 191); var top = src.Dummies.FirstOrDefault(d => d.ReferenceID == 192);
            var size = src.Header.BoundingBoxMax - src.Header.BoundingBoxMin;
            bool ladder = bottom != null && top != null && top.Position.Y - bottom.Position.Y > 2 && size.X < 2.5f && float.IsFinite(size.Y);
            // doors: DS2 marks the hinge with dummies 190 and 191 at the origin; a thin leaf 2-8 m tall. DS3's door
            // (vanilla o300310: animated leaves opened through common event 20005611) stands in for
            // now, scaled to the DS2 door's height and centred on its leaf (ds2-msb)
            var d190 = src.Dummies.FirstOrDefault(d => d.ReferenceID == 190); var d191 = src.Dummies.FirstOrDefault(d => d.ReferenceID == 191);
            // ObjAct 312100: a two-way push door (no side qualification). 300310, used first, only opens from one side
            // ("Does not open from this side": spQualifiedType 2, id 4150) - DS2 doors open from both
            bool door = !ladder && d190 != null && d191 != null && d190.Position.Length() < 0.05f && d191.Position.Length() < 0.05f && size.Y is > 2f and < 8f && size.Z < 0.6f && size.X is > 0.8f and < 4.5f;
            if (door)
            {
                rows.Add($"{target}\t{model}\to300310\tdoor\t312100\t{size.X:0.###}\t{size.Y:0.###}\t{(src.Header.BoundingBoxMin.X + src.Header.BoundingBoxMax.X) / 2:0.###}");
                doors++;
                Console.WriteLine($"  door {model} -> o300310 (vanilla): {size.X:0.0} x {size.Y:0.0} m");
                continue;
            }
            if (!ladder) continue;

            string ds3 = $"o{next++}";
            var tex = new Dictionary<string, TPF.Texture>(StringComparer.OrdinalIgnoreCase);
            foreach (var f in bnd.Files.Where(f => f.Name.Contains(".tpf", StringComparison.OrdinalIgnoreCase)))
                foreach (var t in TPF.Read(DCX.Is(f.Bytes) ? DCX.Decompress(f.Bytes) : f.Bytes).Textures) tex.TryAdd(t.Name, t);
            var outTex = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            string flat = ds3 + "_flat_n";
            outTex[flat] = Textures.FlatNormal();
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

            var fl = new FLVER2
            {
                Header = new FLVER2.FLVERHeader
                {
                    BigEndian = false, Version = 0x20014, Unicode = true, Unk4A = ladderFl.Header.Unk4A, Unk4C = ladderFl.Header.Unk4C, Unk5C = ladderFl.Header.Unk5C,
                    Unk5D = ladderFl.Header.Unk5D, Unk68 = ladderFl.Header.Unk68, BoundingBoxMin = src.Header.BoundingBoxMin, BoundingBoxMax = src.Header.BoundingBoxMax,
                },
                Nodes = ladderFl.Nodes.Select(n => new FLVER.Node(n)).ToList(), GXLists = ladderFl.GXLists, Materials = new(), BufferLayouts = new() { MapPieces.StaticLayout() }, Meshes = new(),
                Dummies = new(),
            };
            fl.Nodes[0].Name = ds3;
            foreach (var n in fl.Nodes) { n.BoundingBoxMin = src.Header.BoundingBoxMin; n.BoundingBoxMax = src.Header.BoundingBoxMax; }
            // DS3's five ladder dummies at DS2's bottom/top heights (DS3 template: forward/up vectors, parents)
            float y0 = bottom!.Position.Y, y1 = top!.Position.Y, x = bottom.Position.X, z = bottom.Position.Z;
            foreach (var d in ladderFl.Dummies)
            {
                var nd = new FLVER.Dummy { ReferenceID = d.ReferenceID, Forward = d.Forward, Upward = d.Upward, UseUpwardVector = d.UseUpwardVector, Color = d.Color, ParentBoneIndex = d.ParentBoneIndex, AttachBoneIndex = d.AttachBoneIndex, Flag1 = d.Flag1, Unk30 = d.Unk30, Unk34 = d.Unk34 };
                nd.Position = new Vector3(x, d.ReferenceID is 192 or 194 ? y1 : y0, z + d.Position.Z);
                fl.Dummies.Add(nd);
            }
            var world = src.Nodes.Select((_, i) => NodeWorld(src, i)).ToArray();
            var matIndex = new Dictionary<int, int>();
            for (int mi = 0; mi < src.Materials.Count; mi++)
            {
                var m = src.Materials[mi];
                if (Path.GetFileName(m.MTD).StartsWith("Shadow", StringComparison.OrdinalIgnoreCase)) continue;
                string diffuse = Tex(m, "g_DiffuseTexture", false), bump = Tex(m, "g_BumpmapTexture", true);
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
                var nm = new FLVER2.Mesh { Dynamic = 0, MaterialIndex = mat, NodeIndex = 0, BoneIndices = new(), FaceSets = new(), VertexBuffers = new() { new FLVER2.VertexBuffer(0) }, Vertices = new() };
                foreach (var v in mesh.Vertices)
                {
                    var nv = new FLVER.Vertex(v);
                    int local = v.BoneIndices[0];
                    int node = mesh.BoneIndices.Count > 0 && local < mesh.BoneIndices.Count ? mesh.BoneIndices[local] : mesh.NodeIndex;
                    if (node >= 0 && node < world.Length && !world[node].IsIdentity) { nv.Position = Vector3.Transform(v.Position, world[node]); nv.Normal = Vector3.Normalize(Vector3.TransformNormal(v.Normal, world[node])); }
                    while (nv.UVs.Count < 2) nv.UVs.Add(nv.UVs.Count > 0 ? nv.UVs[0] : Vector3.Zero);
                    while (nv.UVs.Count > 2) nv.UVs.RemoveAt(nv.UVs.Count - 1);
                    if (nv.Tangents.Count == 0) nv.Tangents.Add(new Vector4(1, 0, 0, 1));
                    while (nv.Tangents.Count > 1) nv.Tangents.RemoveAt(1);
                    nv.Colors.Clear(); nv.Colors.Add(new FLVER.VertexColor(1f, 1f, 1f, 1f));
                    nv.BoneIndices = new FLVER.VertexBoneIndices(); nv.BoneWeights = new FLVER.VertexBoneWeights();
                    nm.Vertices.Add(nv);
                }
                foreach (var fs in mesh.FaceSets) nm.FaceSets.Add(new FLVER2.FaceSet(fs.Flags, false, fs.CullBackfaces, fs.Unk06, fs.Triangulate(allowPrimitiveRestarts: true, includeDegenerateFaces: false)));
                fl.Meshes.Add(nm);
            }
            if (fl.Meshes.Count == 0) { problems.Add($"{model}: no textured mesh"); continue; }

            var tpf = new TPF { Platform = TPF.TPFPlatform.PC, Encoding = 1, Flag2 = 3, Textures = outTex.Select(kv => new TPF.Texture { Name = kv.Key, Format = Textures.TpfFormat(kv.Value), Type = TPF.TexType.Texture, Bytes = kv.Value }).ToList() };
            string root = $@"N:\FDP\data\INTERROOT_win64\obj\{ds3[..3]}\{ds3}";
            var obj = new BND4 { Format = ladderBnd.Format, BigEndian = false, Unicode = true, Extended = ladderBnd.Extended, Unk04 = ladderBnd.Unk04, Unk05 = ladderBnd.Unk05, Version = ladderBnd.Version, BitBigEndian = ladderBnd.BitBigEndian, Files = new() };
            obj.Files.Add(new BinderFile(Binder.FileFlags.Flag1, 100, $@"{root}\{ds3}.tpf", tpf.Write()));
            obj.Files.Add(new BinderFile(Binder.FileFlags.Flag1, 200, $@"{root}\{ds3}.flver", fl.Write()));
            obj.Files.Add(new BinderFile(Binder.FileFlags.Flag1, 300, $@"{root}\{ds3}.hkx", ladderBnd.Files.First(f => f.ID == 300).Bytes));
            obj.Write(Path.Combine(outDir, $"{ds3}.objbnd.dcx"), new DCX.DcxDfltCompressionInfo(DCX.DfltCompressionPreset.DCX_DFLT_10000_44_9));
            rows.Add($"{target}\t{model}\t{ds3}\tladder\t300700");
            ladders++;
            Console.WriteLine($"  ladder {model} -> {ds3}: {y1 - y0:0.0} m, {fl.Meshes.Count} meshes, {outTex.Count} textures");
        }
        File.WriteAllLines(Path.Combine(AppContext.BaseDirectory, "Rules", "ds2-objects.tsv"), rows);
        File.WriteAllLines(@"C:\Modding\BonfireCollection\src\BonfireCollection\Rules\ds2-objects.tsv", rows);
        Console.WriteLine($"{target}: {ladders} DS2 ladders -> {outDir}, {doors} DS2 doors (vanilla stand-in)");
        foreach (var p in problems.Distinct().Take(15)) Console.WriteLine("  " + p);
        return problems.Count > 0 ? 2 : 0;
    }

    static Matrix4x4 NodeWorld(FLVER2 fl, int i)
    {
        var m = Matrix4x4.Identity;
        for (int n = i; n >= 0 && n < fl.Nodes.Count; n = fl.Nodes[n].ParentIndex) m *= fl.Nodes[n].ComputeLocalTransform();
        return m;
    }
}
