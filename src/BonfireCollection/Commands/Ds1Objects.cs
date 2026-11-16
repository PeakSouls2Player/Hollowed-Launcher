using System.Numerics;
using BonfireCollection.Model;
using Lordran.Tools.Formats.Havok;
using SoulsFormats;

namespace BonfireCollection.Commands;

/// <summary>
/// ds1-objects mAA_BB_00_00 [--only oNNNN ...]: the DS1 objects a map places, as DS3 objbnds (half done here, half in
/// BonfireHavok ds3-objphysics). Name rule (ID plan): DS1 oNNNN -> DS3 o90NNNN (area 90 is unused by DS3). Per object:
/// - 100 TPF: textures as for characters (sRGB relabel, BC7 normals);
/// - 200/201 FLVER (201 = the broken state): static meshes stay static; meshes skinned to bones (animated objects)
///   become DS3 dynamic meshes with palette indices resolved (as chr-model);
/// - 300/301 physics: every rigid body's shape -> triangles in the neutral model
///   (data\model\obj\o90NNNN\{300,301}.lbod), turned into DS3 bodies by BonfireHavok ds3-objphysics;
/// - 400 anibnd: skeleton and animations through HkTagToPack with a DS3 object animation as template (poses checked
///   frame by frame), TAE re-written in DS3's container with DS1's events (object event types are shared).
/// The objbnd is written without its physics (ds3-objphysics adds 300/301).
/// </summary>
public static class Ds1Objects
{
    const string DsrObj = @"C:\Program Files (x86)\Steam\steamapps\common\DARK SOULS REMASTERED\obj";

    public static string Ds3Name(string ds1) => ds1.Length == 5 && ds1[0] == 'o' ? $"o90{ds1[1..]}" : ds1;

    public static int Run(string[] args)
    {
        string map = args[1];
        var only = new HashSet<string>();
        for (int i = 2; i < args.Length; i++) if (args[i] == "--only") while (i + 1 < args.Length && !args[i + 1].StartsWith("--")) only.Add(args[++i]);
        var msb = MSB1.Read(Path.Combine(Ds1Collision.DsrMap, "MapStudio", map + ".msb"));
        var models = msb.Parts.Objects.Select(o => o.ModelName).Distinct().Order().Where(m => only.Count == 0 || only.Contains(m)).ToList();
        string outDir = Path.Combine(Program.BuildDir, "obj"); Directory.CreateDirectory(outDir);
        var problems = new List<string>();
        var unsupported = new SortedDictionary<string, int>();
        var donorBnd = BND4.Read(Path.Combine(Program.DataDir, "obj", "o000100.objbnd.dcx"));
        var db = HkClassDb.Load();
        // DS1 objects mostly use the area's map textures (m19_* in map\mAA): fall back to them
        var areaTex = new Dictionary<string, TPF.Texture>(StringComparer.OrdinalIgnoreCase);
        foreach (string bhd in Directory.GetFiles(Path.Combine(Ds1Collision.DsrMap, map[..3]), $"{map[..3]}_*.tpfbhd"))
            foreach (var f in BXF3.Read(bhd, Path.ChangeExtension(bhd, ".tpfbdt")).Files)
                foreach (var t in TPF.Read(f.Bytes).Textures) areaTex.TryAdd(t.Name, t);

        int done = 0, bodiesTotal = 0, animsTotal = 0;
        foreach (string ds1 in models)
        {
            string path = Path.Combine(DsrObj, ds1 + ".objbnd.dcx");
            if (!File.Exists(path)) { problems.Add($"{ds1}: no objbnd"); continue; }
            string name = Ds3Name(ds1);
            var src = BND3.Read(path);
            string root = $@"N:\FDP\data\INTERROOT_win64\obj\o90\{name}";
            var bnd = new BND4 { Format = donorBnd.Format, BigEndian = false, Unicode = true, Extended = donorBnd.Extended, Unk04 = donorBnd.Unk04, Unk05 = donorBnd.Unk05, Version = donorBnd.Version, BitBigEndian = donorBnd.BitBigEndian, Files = new() };

            // textures: the object's own TPF
            var ds1Tex = new Dictionary<string, TPF.Texture>(StringComparer.OrdinalIgnoreCase);
            foreach (var f in src.Files.Where(f => f.Name.EndsWith(".tpf", StringComparison.OrdinalIgnoreCase)))
                foreach (var t in TPF.Read(f.Bytes).Textures) ds1Tex.TryAdd(t.Name, t);
            foreach (var (k, v) in areaTex) ds1Tex.TryAdd(k, v);
            var tpf = new TPF { Platform = TPF.TPFPlatform.PC, Encoding = 1, Flag2 = 3, Textures = new() };

            foreach (var f in src.Files.Where(f => f.Name.EndsWith(".flver", StringComparison.OrdinalIgnoreCase)))
            {
                var fl = FLVER2.Read(f.Bytes);
                var nf = ConvertFlver(fl, ds1Tex, tpf, $"{name}_shininess", problems, ds1);
                string suffix = Path.GetFileNameWithoutExtension(f.Name)[5..];   // "" or "_1"
                bnd.Files.Add(new BinderFile(Binder.FileFlags.Flag1, f.ID, $@"{root}\{name}{suffix}.flver", nf.Write()));
            }
            if (tpf.Textures.Count > 0) bnd.Files.Add(new BinderFile(Binder.FileFlags.Flag1, 100, $@"{root}\{name}.tpf", tpf.Write()));

            foreach (var f in src.Files.Where(f => f.Name.EndsWith(".hkx", StringComparison.OrdinalIgnoreCase)))
            {
                var un = new List<string>();
                var bodies = ObjPhysics.Read(f.Bytes, un);
                foreach (var u in un) unsupported[u] = unsupported.GetValueOrDefault(u) + 1;
                ObjPhysics.Write(Path.Combine(Ds1Collision.ModelDir, "obj", name, $"{f.ID}.lbod"), bodies);
                bodiesTotal += bodies.Count;
                if (bodies.Any(b => b.Tris.Count == 0)) problems.Add($"{ds1} {f.ID}: body with no triangles");
            }

            foreach (var f in src.Files.Where(f => f.Name.EndsWith(".anibnd", StringComparison.OrdinalIgnoreCase)))
            {
                var anibnd = ConvertAnibnd(BND3.Read(f.Bytes), name, db, problems, out int anims);
                animsTotal += anims;
                bnd.Files.Add(new BinderFile(Binder.FileFlags.Flag1, 400, $@"{root}\{name}.anibnd", anibnd.Write()));
            }

            bnd.Files.Sort((a, b) => a.ID.CompareTo(b.ID));
            bnd.Write(Path.Combine(outDir, $"{name}.objbnd.dcx"), new DCX.DcxDfltCompressionInfo(DCX.DfltCompressionPreset.DCX_DFLT_10000_44_9));
            done++;
        }
        Console.WriteLine($"{map}: {done} object models -> {outDir} (physics: {bodiesTotal} bodies in data\\model\\obj; {animsTotal} animations)");
        if (unsupported.Count > 0) Console.WriteLine("shapes not converted: " + string.Join(", ", unsupported.Select(u => $"{u.Key} x{u.Value}")));
        foreach (var p in problems.Distinct().Take(20)) Console.WriteLine("  " + p);
        return problems.Count > 0 ? 2 : 0;
    }

    /// <summary>One DS1 FLVER as DS3: static or skinned by its own meshes, materials by Rules\mtd-map.tsv (objects use
    /// DS3's map-style materials), textures into <paramref name="tpf"/>.</summary>
    public static FLVER2 ConvertFlver(FLVER2 fl, Dictionary<string, TPF.Texture> ds1Tex, TPF tpf, string shininess, List<string> problems, string label)
    {
        var rules = File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Rules", "mtd-map.tsv")).Where(l => l.Length > 0 && !l.StartsWith('#')).Select(l => l.Split('\t'))
            .Select(c => (Pattern: new System.Text.RegularExpressions.Regex(c[0]), Mtd: c[1])).ToList();
        var added = tpf.Textures.Select(t => t.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        void Add(string n, byte[] dds) { if (added.Add(n)) tpf.Textures.Add(new TPF.Texture { Name = n, Format = Textures.TpfFormat(dds), Type = TPF.TexType.Texture, Bytes = dds }); }
        Add(shininess, Textures.Solid(48, 48, 48));
        var nf = new FLVER2
        {
            Header = new FLVER2.FLVERHeader { BigEndian = false, Version = 0x20014, Unicode = true, Unk68 = 4, BoundingBoxMin = fl.Header.BoundingBoxMin, BoundingBoxMax = fl.Header.BoundingBoxMax },
            Nodes = fl.Nodes, Dummies = fl.Dummies, GXLists = new() { new FLVER2.GXList() }, Materials = new(), BufferLayouts = new(), Meshes = new(),
        };
        nf.GXLists[0].Add(new FLVER2.GXItem());
        bool skinned = fl.Meshes.Any(m => m.Dynamic == 1);
        nf.BufferLayouts.Add(new FLVER2.BufferLayout
        {
            new FLVER.LayoutMember(FLVER.LayoutType.Float3, FLVER.LayoutSemantic.Position),
            new FLVER.LayoutMember(FLVER.LayoutType.UByte4, FLVER.LayoutSemantic.Normal),
            new FLVER.LayoutMember(FLVER.LayoutType.UByte4, FLVER.LayoutSemantic.Tangent),
            new FLVER.LayoutMember(FLVER.LayoutType.UByte4, FLVER.LayoutSemantic.BoneIndices),
            new FLVER.LayoutMember(FLVER.LayoutType.UByte4Norm, FLVER.LayoutSemantic.BoneWeights),
            new FLVER.LayoutMember(FLVER.LayoutType.UByte4Norm, FLVER.LayoutSemantic.VertexColor, 1),
            new FLVER.LayoutMember(FLVER.LayoutType.Short4, FLVER.LayoutSemantic.UV),
        });
        foreach (var m in fl.Materials)
        {
            var rule = rules.FirstOrDefault(r => r.Pattern.IsMatch(Path.GetFileName(m.MTD)));
            var nm = new FLVER2.Material { Name = m.Name, MTD = @"N:\FDP\data\Material\mtd\map\" + (rule.Mtd ?? "M[ARSN].mtd"), GXIndex = 0, Textures = new() };
            string Tex(string param)
            {
                var t = m.Textures.FirstOrDefault(x => x.ParamName == param);
                string n = t == null || t.Path == "" ? "" : Path.GetFileNameWithoutExtension(t.Path);
                if (n == "") return "";
                if (!ds1Tex.TryGetValue(n, out var dt)) { problems.Add($"{label}: texture {n} not in its TPF (shared texture?)"); return ""; }
                // DSR _s maps are packed (R gloss, G metal): grey F0 from metalness, as map pieces (Textures.Ds1Specular)
                Add(n, param == "g_Bumpmap" ? Textures.Normal(dt.Bytes) : param == "g_Specular" ? Textures.Ds1Specular(dt.Bytes)
                    : Textures.Relabel(dt.Bytes, Textures.Ds1ColourDxgi(dt.Bytes)));
                return n + ".tga";
            }
            string d = Tex("g_Diffuse"), s = Tex("g_Specular"), b = Tex("g_Bumpmap");
            void T(string p, string v) => nm.Textures.Add(new FLVER2.Texture { ParamName = p, Path = v, TilingScale = new Vector2(1, 1) });
            T("g_DiffuseTexture", d); T("g_SpecularTexture", s == "" ? "Reflectance_060_060_060_r.tif" : s); T("g_ShininessTexture", shininess + ".tga");
            T("g_BumpmapTexture", b == "" ? "SYSTEX_DummyNormal.tga" : b); T("g_DisplacementTexture", "dummy128.tga");
            nf.Materials.Add(nm);
        }
        foreach (var mesh in fl.Meshes)
        {
            var nm = new FLVER2.Mesh { Dynamic = mesh.Dynamic, MaterialIndex = mesh.MaterialIndex, NodeIndex = mesh.NodeIndex, BoneIndices = new(), FaceSets = new(), VertexBuffers = new() { new FLVER2.VertexBuffer(0) }, Vertices = new() };
            foreach (var v in mesh.Vertices)
            {
                var nv = new FLVER.Vertex(v);
                // A static mesh (no bone list): DS3 reads NormalW as the bone index; DS1's 127 kept it from drawing (2026-11-05).
                if (nm.Dynamic == 0) nv.NormalW = 0;
                var bi = new FLVER.VertexBoneIndices(); var bw = new FLVER.VertexBoneWeights();
                bool weighted = v.BoneWeights[0] != 0 || v.BoneWeights[1] != 0;
                for (int k = 0; k < 4; k++)
                {
                    int local = v.BoneIndices[k];
                    bi[k] = mesh.BoneIndices.Count > 0 ? mesh.BoneIndices[Math.Min(local, mesh.BoneIndices.Count - 1)] : Math.Max(0, mesh.NodeIndex);
                    bw[k] = weighted ? v.BoneWeights[k] : (k == 0 ? 1 : 0);
                }
                nv.BoneIndices = bi; nv.BoneWeights = bw;
                while (nv.UVs.Count < 2) nv.UVs.Add(nv.UVs.Count > 0 ? nv.UVs[0] : Vector3.Zero);
                while (nv.UVs.Count > 2) nv.UVs.RemoveAt(2);
                if (nv.Tangents.Count == 0) nv.Tangents.Add(new Vector4(1, 0, 0, 1));
                while (nv.Tangents.Count > 1) nv.Tangents.RemoveAt(1);
                if (nv.Colors.Count == 0) nv.Colors.Add(new FLVER.VertexColor(1f, 1f, 1f, 1f));
                while (nv.Colors.Count < 2) nv.Colors.Add(nv.Colors[0]);
                nm.Vertices.Add(nv);
            }
            foreach (var fs in mesh.FaceSets)
                nm.FaceSets.Add(new FLVER2.FaceSet(fs.Flags, false, fs.CullBackfaces, fs.Unk06, fs.Triangulate(allowPrimitiveRestarts: true, includeDegenerateFaces: false)));
            nf.Meshes.Add(nm);
        }
        _ = skinned;
        return nf;
    }

    /// <summary>A DS1 object anibnd (BND3: skeleton + animations as DSR tagfiles + TAE) as a DS3 one.</summary>
    static BND4 ConvertAnibnd(BND3 src, string name, HkClassDb db, List<string> problems, out int anims)
    {
        anims = 0;
        var donor = BND4.Read(Path.Combine(Program.DataDir, "chr", "c1100.anibnd.dcx"));
        byte[] U(byte[] b) => DCX.Is(b) ? DCX.Decompress(b) : b;
        HkPackfile T(Func<BinderFile, bool> pick) { var pf = new HkPackfile(U(donor.Files.First(pick).Bytes)); db.Complete(pf); return pf; }
        var animT = T(f => Path.GetFileName(f.Name).StartsWith("a") && new HkPackfile(U(f.Bytes)).ClassSignatures.ContainsKey("hkaDefaultAnimatedReferenceFrame"));
        var skelT = T(f => Path.GetFileName(f.Name).Equals("skeleton.hkx", StringComparison.OrdinalIgnoreCase));
        var bnd = new BND4 { Format = donor.Format, BigEndian = false, Unicode = true, Extended = donor.Extended, Unk04 = donor.Unk04, Unk05 = donor.Unk05, Version = donor.Version, BitBigEndian = donor.BitBigEndian, Files = new() };
        string root = $@"N:\FDP\data\INTERROOT_win64\obj\o90\{name}";
        foreach (var f in src.Files)
        {
            string fn = Path.GetFileNameWithoutExtension(f.Name);
            try
            {
                if (f.Name.EndsWith(".tae", StringComparison.OrdinalIgnoreCase))
                {
                    var tae = TAE.Read(f.Bytes);
                    var outTae = new TAE { Format = TAE.TAEFormat.DS3, BigEndian = false, Flags = new byte[] { 1, 0, 1, 2, 2, 1, 1, 1 }, ID = tae.ID, SkeletonName = "skeleton.hkt", SibName = $"{name}.sib", EventBank = 0, Animations = new() };
                    foreach (var a in tae.Animations)
                    {
                        long id = ChrTae.Ds3AnimId(a.ID);
                        var na = new TAE.Animation(id, new TAE.Animation.AnimMiniHeader.Standard(), $"a{id / 1000000:000}_{id % 1000000:000000}.hkt") { Events = new(), EventGroups = new() };
                        var groups = new Dictionary<int, TAE.EventGroup>();
                        foreach (var e in a.Events)
                        {
                            var ne = new TAE.Event(e.StartTime, e.EndTime, e.Type, e.Unk04, e.GetParameterBytes(false), false);
                            if (!groups.TryGetValue(e.Type, out var g)) { groups[e.Type] = g = new TAE.EventGroup(e.Type); na.EventGroups.Add(g); }
                            ne.Group = g; na.Events.Add(ne);
                        }
                        outTae.Animations.Add(na);
                    }
                    bnd.Files.Add(new BinderFile(Binder.FileFlags.Flag1, 3000000, $@"{root}\tae\{name}.tae", outTae.Write()));
                }
                else if (fn.Equals("skeleton", StringComparison.OrdinalIgnoreCase))
                    bnd.Files.Add(new BinderFile(Binder.FileFlags.Flag1, 1000000, $@"{root}\hkx\skeleton.HKX", HkTagToPack.Convert(f.Bytes, skelT)));
                else if (f.Name.EndsWith(".hkx", StringComparison.OrdinalIgnoreCase))
                {
                    string ds3 = ChrHavok.Ds3AnimName(fn);
                    long id = long.Parse(ds3[1..4]) * 1000000 + long.Parse(ds3[5..]);
                    byte[] pack = HkTagToPack.Convert(f.Bytes, animT);
                    var srcAnim = new HkSplineAnim(new HkTagfile(f.Bytes));
                    var back = new HkPackfile(pack); db.Complete(back);
                    var objs = back.Objects.Select(o => back.ReadObject(o.Offset)).ToList();
                    var ours = HkSplineAnim.FromPack(objs.First(o => o.Class == "hkaSplineCompressedAnimation"), objs.FirstOrDefault(o => o.Class == "hkaAnimationBinding"));
                    for (int fr = 0; fr < srcAnim.NumFrames; fr++)
                        for (int t = 0; t < srcAnim.TrackCount; t++)
                            if (Vector3.Distance(srcAnim.Sample(t, fr).T, ours.Sample(t, fr).T) > 1e-4f) { problems.Add($"{name} {fn}: pose differs"); goto next; }
                    next:
                    bnd.Files.Add(new BinderFile(Binder.FileFlags.Flag1, (int)(1000000000 + id), $@"{root}\hkx\{ds3}.hkx", pack));
                    anims++;
                }
            }
            catch (Exception e) { problems.Add($"{name} {f.Name}: {e.GetType().Name}: {e.Message}"); }
        }
        return bnd;
    }
}
