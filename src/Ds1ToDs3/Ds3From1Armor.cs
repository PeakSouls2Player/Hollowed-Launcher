using System.Numerics;
using System.Text.RegularExpressions;
using Lordran.Tools.Textures;
using SoulsFormats;
using static GearPort.Cells;

namespace GearPort.Ds1ToDs3;

/// <summary>
/// port-ds3-from-ds1-armor [--budget S] [--resume 1]: every "new" piece of out/ds3/ds1-to-ds3-armor.tsv as DS3 parts
/// (out/ds3/parts/{hd,bd,am,lg}_{m,f}_MMMM.partsbnd.dcx + _l twins) and an EquipParamProtector row in out/ds3/Data0.bdt;
/// log out/ds3/armor.tsv, names out/ds3/text-armor.tsv.
/// <list type="bullet">
/// <item>Rig (<see cref="Rig"/>): DS1 T-pose → DS3 A-pose per bone, p' = Σ w·p·W1⁻¹·W3 (frame check: 30 bones agree
/// within 0.03° except the thumb roots 10.2° and Spine1→Neck 2.3°, rest-pose differences, as Echoes found DS1 → DS2).
/// Output nodes: DS3 c0000's 136 skeleton nodes (vertices index them directly, v20014 parts have no palette, as Bonfire's
/// DS2 → DS3 armour) + one model node named after the part (vanilla parts have one); per-bone bounding boxes in the
/// bone's own frame (as vanilla's), empty boxes elsewhere.</item>
/// <item>Layout and material from a vanilla DS3 part of the slot (hd_m_2200, bd_m_6100, am_m_2000, lg_m_2200, P_XX[ARSN]):
/// position, normal, tangent, bone indices/weights, UV0 Short4 + UV1 UByte4Norm (4 UV sets: DS1's UV twice, then
/// vanilla's constant mask coordinates (0.8, 0.8) / (0.8, 0) — measured on hd_m_2200), no vertex colour; SAT_Equip
/// texture slots (AlbedoMap_0, NormalMap_0, ReflectanceMap_0, DS3's system blend/emissive/damage maps). DS1 _Edge/_Alp
/// materials → P_XX[ARSN]_e. DS1 skin meshes (Ps_Body) keep DS1's skin texture from Common_Body.tpf (DS3's character
/// skin tone does not apply to them). DS1 cloth physics: none in DS1 parts.</item>
/// <item>Textures as for weapons (sRGB albedo, BC7 normal, reflectance = DS1 specular red × 0.30), normals at half the
/// DS1 size from 1024 px up (DS3's own armour normals are half their albedo: HD_M_2200 512/1024, BD_M_0100 1024/2048).</item>
/// <item>DS1 display groups ("#NN#" materials, hidden while any worn piece or an empty slot's bare row 900000-903000 has
/// invisibleFlagNN): resolved for the piece worn on its own (its own flags and the other slots' bare rows); a part
/// whose every mesh would be hidden keeps its lowest group. DS3's own groups (MaskNN) and hiding flags come with the
/// template row.</item>
/// <item>Rows: copy of the DS3 piece of the same slot whose DS1 counterpart (shared by name) is nearest in DS1 hiding
/// flags, then physical defence and weight: its masks, flags, sounds and icon. DS1's own: model, gender, weight,
/// durability, poise and defences, each = the template's DS3 value × DS1(piece)/DS1(template's DS1 piece) (absorption
/// scaled as 1 − cut rate; slash/strike/thrust and dark follow physical).</item>
/// </list>
/// </summary>
public static class Armor
{
    static readonly string[] Prefix = ["HD", "BD", "AM", "LG"];
    static readonly string[] TemplatePart = ["hd_m_2200", "bd_m_6100", "am_m_2000", "lg_m_2200"];
    static readonly DCX.DcxDfltCompressionInfo Dcx = new(DCX.DfltCompressionPreset.DCX_DFLT_10000_44_9);
    static readonly (string Ds1, string Ds3)[] Absorb =
        [("defensePhysics", "PhysDamageCutRate"), ("defensePhysics", "SlashDamageCutRate"), ("defensePhysics", "StrikeDamageCutRate"), ("defensePhysics", "ThrustDamageCutRate"),
         ("defenseMagic", "MagicDamageCutRate"), ("defenseFire", "FireDamageCutRate"), ("defenseThunder", "ThunderDamageCutRate"), ("defensePhysics", "DarkDamageCutRate")];
    static readonly (string Ds1, string Ds3)[] Flat =
        [("defensePhysics", "defensePhys"), ("defenseMagic", "defenseMagic"), ("defenseFire", "defenseFire"), ("defenseThunder", "defenseThunder"), ("defensePhysics", "defenseDark"),
         ("resistPoison", "resistPoison"), ("resistDisease", "resistToxic"), ("resistBlood", "resistBlood"), ("resistCurse", "resistCurse"), ("saDurability", "saDurability")];

    public static int Run()
    {
        var ds1 = Ds3From1.LoadDs1();
        var t1 = Ds3From1.Ds1Text();
        var map = new Ds3From1.Table(Map.ArmorTsv);
        var rig = Rig.Load();
        var frame = rig.FrameCheck();
        Console.WriteLine($"rig frame check: {frame.Bones} bones, worst {frame.Worst} {frame.MaxDeg:0.00}°");

        var bare = Enumerable.Range(0, 4).Select(s => ds1["EquipParamProtector"][900_000 + s * 1000]).ToArray();
        var common = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        foreach (string f in new[] { "Common_Body.tpf", "Common_Body_M.tpf" })
            if (File.Exists(Path.Combine(Ds3From1.Dsr, "parts", f)))
                foreach (var t in TPF.Read(Path.Combine(Ds3From1.Dsr, "parts", f)).Textures) common.TryAdd(t.Name, t.Bytes);

        // parts: one per (slot, DS3 model, gender), converted once
        var partJobs = new Dictionary<string, (int Slot, string Ds1Path, string Ds1Name, PARAM.Row Piece)>();
        var piecesParts = new Dictionary<int, List<string>>();
        foreach (var c in map.Rows.Where(c => c[map["result"]] == "new"))
        {
            var d1 = ds1["EquipParamProtector"][int.Parse(c[map["ds1Id"]])]!;
            int slot = int.Parse(c[map["slot"]]), m1 = int.Parse(c[map["ds1Model"]]), m3 = int.Parse(c[map["ds3Model"]]), g1 = int.Parse(c[map["ds1Gender"]]);
            var list = piecesParts[d1.ID] = new();
            foreach (var (gIn, gOut) in g1 == 0 ? new[] { ("A", "m") } : new[] { ("M", "m"), ("F", "f") })
            {
                string ds1Name = $"{Prefix[slot]}_{gIn}_{m1:0000}", path = Path.Combine(Ds3From1.Dsr, "parts", ds1Name + ".partsbnd.dcx");
                if (!File.Exists(path)) continue;
                string part = $"{Prefix[slot]}_{gOut.ToUpperInvariant()}_{m3:0000}";
                partJobs.TryAdd(part, (slot, path, ds1Name, d1));
                list.Add(part);
            }
        }
        var log = new System.Collections.Concurrent.ConcurrentBag<string>();
        int ok = 0, failed = 0, pending = 0, kept = 0;
        var commonMap = common;
        Parallel.ForEach(partJobs, new ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount }, j =>
        {
            string outPath = Path.Combine(WeaponModels.PartsDir, j.Key.ToLowerInvariant() + ".partsbnd.dcx");
            string prevL = Path.Combine(Program.Paths.GetValueOrDefault("prev", Program.Paths["out"]), "ds3", "parts", j.Key.ToLowerInvariant() + "_l.partsbnd.dcx");
            if (Program.Resume && (File.Exists(outPath.Replace(".partsbnd", "_l.partsbnd")) || File.Exists(prevL))) { log.Add($"\t\t{j.Key}\tpart\tkept from an earlier run"); Interlocked.Increment(ref kept); return; }
            if (Program.OutOfTime) { Interlocked.Increment(ref pending); return; }
            try
            {
                var notes = new List<string>();
                var bnd = BuildPart(j.Value.Ds1Path, j.Value.Ds1Name, j.Key, j.Value.Slot, j.Value.Piece, bare, rig, commonMap, notes);
                bnd.Write(outPath, Dcx);
                bnd.Write(outPath.Replace(".partsbnd", "_l.partsbnd"), Dcx);
                log.Add($"\t\t{j.Key}\tpart ok\t{j.Value.Ds1Name}: {string.Join("; ", notes)}");
                Interlocked.Increment(ref ok);
            }
            catch (Exception e) { log.Add($"\t\t{j.Key}\tpart FAILED\t{j.Value.Ds1Name}: {e.GetType().Name} {e.Message} @ {e.StackTrace?.Split('\n').FirstOrDefault(l => l.Contains("Ds1ToDs3"))?.Trim()}"); Interlocked.Increment(ref failed); }
        });

        // rows (the regulation is opened only now: the part conversion takes long, and an earlier open would overwrite
        // whatever another step saved to out/ds3/Data0.bdt meanwhile)
        var reg = Ds3Regulation.Open();
        var p3 = reg["EquipParamProtector"];
        int removed = p3.Rows.RemoveAll(r => Ids.InArmor(r.ID));
        // template pool: DS1 pieces with a same-named DS3 piece (ds3Same; before 2026-11-09 those rows were "shared", not ported)
        int sameCol = Array.IndexOf(map.Head, "ds3Same");
        var shared = map.Rows.Where(c => sameCol >= 0 ? c.Length > sameCol && c[sameCol] != "" : c[map["result"]] == "shared")
            .Select(c => (D1: ds1["EquipParamProtector"][int.Parse(c[map["ds1Id"]])]!, D3: p3[int.Parse(c[sameCol >= 0 ? sameCol : map["ds3Id"]])]!)).Where(x => x.D1 != null && x.D3 != null).ToList();
        var text = new List<string> { "fmg\tid\ttext" };
        int rows = 0;
        foreach (var c in map.Rows.Where(c => c[map["result"]] == "new"))
        {
            var d1 = ds1["EquipParamProtector"][int.Parse(c[map["ds1Id"]])]!;
            int slot = int.Parse(c[map["slot"]]), id = int.Parse(c[map["ds3Id"]]), m3 = int.Parse(c[map["ds3Model"]]), g3 = int.Parse(c[map["ds3Gender"]]);
            string name = c[map["name"]];
            var parts = piecesParts[d1.ID];
            bool partsOk = parts.Count > 0 && parts.All(p => File.Exists(Path.Combine(WeaponModels.PartsDir, p.ToLowerInvariant() + "_l.partsbnd.dcx"))
                || File.Exists(Path.Combine(Program.Paths.GetValueOrDefault("prev", Program.Paths["out"]), "ds3", "parts", p.ToLowerInvariant() + "_l.partsbnd.dcx")));
            var t = shared.Where(s => Map.Slot(s.D3) == slot && Map.Slot(s.D1) == slot)
                .OrderBy(s => Hamming(s.D1, d1)).ThenBy(s => Math.Abs(Get(s.D1, "defensePhysics") - Get(d1, "defensePhysics")) + Math.Abs(Get(s.D1, "weight") - Get(d1, "weight"))).ThenBy(s => s.D3.ID).First();
            var r = Ds3From1.AddRow(p3, t.D3, id, name);
            Set(r, "equipModelId", m3);
            Set(r, "equipModelGender", g3);
            // DS1 draws nothing for this piece (Dragon Arms/Legs under the dragon body): the template's model, as DS3's own
            if (!partsOk && pending == 0) { Set(r, "equipModelId", I(t.D3, "equipModelId")); Set(r, "equipModelGender", I(t.D3, "equipModelGender")); }
            double R(string f) => Get(t.D1, f) > 0 ? Get(d1, f) / Get(t.D1, f) : Get(d1, f) > 0 ? 1.5 : 1;
            foreach (var (f1, f3) in Absorb)
            {
                double abs = (1 - Get(t.D3, f3)) * R(f1);
                Set(r, f3, Math.Round(1 - Math.Clamp(abs, 0, 0.9), 4));
            }
            foreach (var (f1, f3) in Flat) Set(r, f3, Math.Round(Get(t.D3, f3) * R(f1)));
            Set(r, "weight", Math.Round(Get(t.D3, "weight") * R("weight"), 1));
            double dur = Math.Max(1, Math.Round(Get(t.D3, "durability") * R("durability")));
            Set(r, "durability", dur); Set(r, "durabilityMax", dur);
            for (int i = 1; i <= 16; i++) if (I(r, $"originEquipPro{i}") == t.D3.ID) Set(r, $"originEquipPro{i}", id);
            text.Add($"12\t{id}\t{name}");
            if (t1.Get(22, d1.ID) is { Length: > 0 } sd) text.Add($"22\t{id}\t{WeaponParams.Esc(sd)}");
            if (t1.Get(26, d1.ID) is { Length: > 0 } ld) text.Add($"26\t{id}\t{WeaponParams.Esc(ld)}");
            log.Add($"{d1.ID}\t{name}\t{id}\trow{(partsOk ? "" : " (PARTS MISSING)")}\tmodel {m3} gender {g3} [{string.Join(",", parts)}]; template {t.D3.ID} {reg.Params.RowName("EquipParamProtector", t.D3.ID)} (DS1 {t.D1.ID}, hiding-flag distance {Hamming(t.D1, d1)}); phys cut {Get(r, "PhysDamageCutRate"):0.###} weight {Get(r, "weight")}");
            rows++;
        }
        reg.Save("EquipParamProtector");
        File.WriteAllLines(Path.Combine(Ds3From1.OutDir, "armor.tsv"), new[] { "ds1Id\tname\tds3Id\tresult\tnotes" }.Concat(log.OrderBy(l => l)));
        File.WriteAllLines(Path.Combine(Ds3From1.OutDir, "text-armor.tsv"), text);
        Console.WriteLine($"DS1 armour → DS3: {rows} rows, {ok} parts converted, {kept} kept, {failed} failed{(pending > 0 ? $", {pending} left for the next run" : "")}{(removed > 0 ? $" ({removed} earlier rows replaced)" : "")} → {Ds3From1.OutDir}");
        return pending > 0 ? 3 : failed > 0 ? 2 : 0;
    }

    /// <summary>DS1 hiding flags (invisibleFlag00-47) that differ between two pieces.</summary>
    static int Hamming(PARAM.Row a, PARAM.Row b) => Enumerable.Range(0, 48).Count(i => (I(a, $"invisibleFlag{i:D2}") != 0) != (I(b, $"invisibleFlag{i:D2}") != 0));

    public static int Ds1Group(string materialName) => Regex.Match(materialName ?? "", @"^#(\d+)#") is { Success: true } m ? int.Parse(m.Groups[1].Value) : -1;

    public static BND4 BuildPart(string ds1Path, string ds1Name, string part, int slot, PARAM.Row piece, PARAM.Row?[] bare, Rig rig, Dictionary<string, byte[]> common, List<string> notes)
    {
        var dbnd = BND3.Read(ds1Path);
        var src = FLVER2.Read(dbnd.Files.First(f => f.ID == 200 || f.Name.EndsWith(".flver", StringComparison.OrdinalIgnoreCase)).Bytes);
        var tex = WeaponModels.Textures(dbnd);
        foreach (var (k, v) in common) tex.TryAdd(k, v);
        var tBnd = BND4.Read(Path.Combine(Ds3From1.Ds3Parts, TemplatePart[slot] + ".partsbnd.dcx"));
        var tFl = FLVER2.Read(tBnd.Files.First(f => f.ID == 200).Bytes);
        var layout = tFl.BufferLayouts.First(l => l.Any(m => m.Semantic == FLVER.LayoutSemantic.BoneWeights));
        var tMat = tFl.Materials[0];

        // DS1 display groups, for the piece worn alone
        bool Hidden(int g) => g >= 0 && (I(piece, $"invisibleFlag{g:D2}") != 0 || bare.Where((b, s) => s != slot && b != null).Any(b => I(b!, $"invisibleFlag{g:D2}") != 0));
        var keep = src.Meshes.Where(m => !Hidden(Ds1Group(src.Materials[m.MaterialIndex].Name))).ToList();
        if (keep.Count == 0)
        {
            int lowest = src.Meshes.Min(m => Ds1Group(src.Materials[m.MaterialIndex].Name));
            keep = src.Meshes.Where(m => Ds1Group(src.Materials[m.MaterialIndex].Name) == lowest).ToList();
            notes.Add($"every mesh in a hidden group: kept group #{lowest}");
        }
        int dropped = src.Meshes.Count - keep.Count;
        if (dropped > 0) notes.Add($"{dropped} meshes in DS1 display groups hidden when worn alone: {string.Join(",", src.Meshes.Except(keep).Select(m => Ds1Group(src.Materials[m.MaterialIndex].Name)).Distinct().Order().Select(g => $"#{g}#"))}");

        var skel = rig.Target;
        var fl = new FLVER2
        {
            Header = new FLVER2.FLVERHeader
            {
                BigEndian = false, Version = tFl.Header.Version, Unicode = tFl.Header.Unicode, Unk4A = tFl.Header.Unk4A, Unk4C = tFl.Header.Unk4C, Unk5C = tFl.Header.Unk5C,
                Unk5D = tFl.Header.Unk5D, Unk68 = tFl.Header.Unk68,
            },
            Nodes = skel.Nodes.Select(n => new FLVER.Node(n) { BoundingBoxMin = new Vector3(float.MaxValue), BoundingBoxMax = new Vector3(float.MinValue) }).ToList(),
            Dummies = new(), GXLists = tFl.GXLists, BufferLayouts = [layout], Materials = new(), Meshes = new(),
        };
        int modelNode = fl.Nodes.Count;
        fl.Nodes.Add(new FLVER.Node { Name = part, ParentIndex = -1, FirstChildIndex = -1, NextSiblingIndex = -1, PreviousSiblingIndex = -1, Scale = Vector3.One,
            BoundingBoxMin = new Vector3(float.MaxValue), BoundingBoxMax = new Vector3(float.MinValue) });

        // textures
        var tpf = new TPF { Platform = TPF.TPFPlatform.PC, Encoding = 1, Flag2 = 3, Textures = new() };
        var made = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string fb = $"FB_{part[3]}_{part[5..]}";
        string texDir = $@"N:\FDP\data\Model\parts\FullBody\{fb}\{part}\tex\";
        void Add(string n, byte[] dds) { dds = Dds.EnsureMips(dds); tpf.Textures.Add(new TPF.Texture { Name = n, Format = Ds3Tex.TpfFormat(dds), Type = TPF.TexType.Texture, Bytes = dds, Mipmaps = (byte)Dds.Read(dds).Mips.Count }); }   // run 19: full mip chain
        string Tex(FLVER2.Material m, string param, string role)
        {
            var t = m.Textures.FirstOrDefault(x => x.ParamName == param && !string.IsNullOrEmpty(x.Path));
            string n1 = t == null ? "" : Path.GetFileNameWithoutExtension(t.Path.Replace('\\', '/'));
            if (n1 == "" || !tex.TryGetValue(n1, out var b))
            {
                string flat = $"{part}_flat{role}";
                if (!made.ContainsKey(flat)) { made[flat] = flat; Add(flat, role == "_n" ? Ds3Tex.FlatNormal() : role == "_r" ? Ds3Tex.Solid(40, 40, 40) : Ds3Tex.Solid(128, 128, 128)); }
                if (role == "_a") notes.Add($"material {m.Name}: no DS1 albedo ({n1}), grey");
                return flat;
            }
            string key = n1 + role;
            if (made.TryGetValue(key, out var have)) return have;
            // DS1's own suffix after the part name ("BD_M_2560_1" → "_1"); shared skin textures keep their own name
            string stem = n1.StartsWith(ds1Name, StringComparison.OrdinalIgnoreCase) ? n1[ds1Name.Length..] : "_" + n1;
            if (role != "_a" && stem.EndsWith(role.Replace("_r", "_s"), StringComparison.OrdinalIgnoreCase)) stem = stem[..^2];
            string ours = $"{part}{stem}{role}";
            made[key] = ours;
            Add(ours, role switch { "_n" => HalfNormal(b), "_r" => WeaponModels.Reflectance(b), _ => WeaponModels.Albedo(b) });
            return ours;
        }

        var rebind = src.Nodes.Select(n => rig.Rebind(n.Name)).ToArray();
        var target = src.Nodes.Select(n => rig.Map(n.Name)).ToArray();
        var unknown = src.Nodes.Where(n => !rig.Knows(n.Name) && !n.Name.StartsWith(ds1Name, StringComparison.OrdinalIgnoreCase)).Select(n => n.Name).ToList();
        var matIndex = new Dictionary<int, int>();
        int unweighted = 0;
        var w3 = rig.TargetWorld;
        var inv3 = w3.Select(m => { Matrix4x4.Invert(m, out var i); return i; }).ToArray();
        foreach (var sm in keep)
        {
            if (!matIndex.TryGetValue(sm.MaterialIndex, out int mi))
            {
                var m = src.Materials[sm.MaterialIndex];
                string mtd = Path.GetFileNameWithoutExtension(m.MTD.Replace('\\', '/'));
                bool edge = mtd.Contains("_Edge", StringComparison.OrdinalIgnoreCase) || mtd.Contains("Alp", StringComparison.OrdinalIgnoreCase);
                var nm = new FLVER2.Material { Name = Regex.Replace(m.Name, @"^#\d+#", ""), MTD = edge ? tMat.MTD.Replace("[ARSN].mtd", "[ARSN]_e.mtd") : tMat.MTD, GXIndex = tMat.GXIndex, Index = 0, Textures = new() };
                string a = Tex(m, "g_Diffuse", "_a"), r = Tex(m, "g_Specular", "_r"), n = Tex(m, "g_Bumpmap", "_n");
                foreach (var tt in tMat.Textures)
                {
                    string v = tt.ParamName.Contains("AlbedoMap") ? texDir + a + ".tif" : tt.ParamName.Contains("NormalMap") ? texDir + n + ".tif" : tt.ParamName.Contains("ReflectanceMap") ? texDir + r + ".tif" : tt.Path;
                    nm.Textures.Add(new FLVER2.Texture { ParamName = tt.ParamName, Path = v, TilingScale = tt.TilingScale });
                }
                mi = matIndex[sm.MaterialIndex] = fl.Materials.Count;
                fl.Materials.Add(nm);
            }
            var mesh = new FLVER2.Mesh { Dynamic = 1, MaterialIndex = mi, NodeIndex = modelNode, BoneIndices = new(), FaceSets = new(), VertexBuffers = [new FLVER2.VertexBuffer(0)], Vertices = new() };
            foreach (var v in sm.Vertices)
            {
                var infl = new List<(int Node, float W)>();
                for (int k = 0; k < 4; k++)
                {
                    if (v.BoneWeights[k] <= 0) continue;
                    int bi = v.BoneIndices[k];
                    infl.Add((sm.BoneIndices.Count > 0 ? sm.BoneIndices[Math.Min(bi, sm.BoneIndices.Count - 1)] : bi, v.BoneWeights[k]));
                }
                if (infl.Count == 0) { unweighted++; infl.Add((sm.BoneIndices.Count > 0 ? sm.BoneIndices[Math.Min(v.BoneIndices[0], sm.BoneIndices.Count - 1)] : sm.NodeIndex, 1f)); }
                float sum = infl.Sum(x => x.W);
                Vector3 pos = Vector3.Zero, nrm = Vector3.Zero, tan = Vector3.Zero;
                var dst = new Dictionary<int, float>();
                foreach (var (node0, w0) in infl)
                {
                    int node = Math.Clamp(node0, 0, src.Nodes.Count - 1);
                    float w = w0 / sum; var M = rebind[node];
                    pos += w * Vector3.Transform(v.Position, M);
                    nrm += w * Vector3.TransformNormal(v.Normal, M);
                    if (v.Tangents.Count > 0) tan += w * Vector3.TransformNormal(new Vector3(v.Tangents[0].X, v.Tangents[0].Y, v.Tangents[0].Z), M);
                    dst[target[node]] = dst.GetValueOrDefault(target[node]) + w;
                }
                var nv = new FLVER.Vertex(v) { Position = pos, Normal = nrm.LengthSquared() > 1e-12f ? Vector3.Normalize(nrm) : Vector3.UnitY, NormalW = 0, Bitangent = Vector4.Zero };
                float tw = v.Tangents.Count > 0 ? v.Tangents[0].W : 1;
                nv.Tangents = [new Vector4(tan.LengthSquared() > 1e-12f ? Vector3.Normalize(tan) : Vector3.UnitX, tw)];
                var uv0 = v.UVs.Count > 0 ? v.UVs[0] : Vector3.Zero;
                nv.UVs = [uv0, uv0, new Vector3(0.8f, 0.8f, 0), new Vector3(0.8f, 0, 0)];
                nv.Colors = new();
                var top = dst.OrderByDescending(x => x.Value).Take(4).ToList();
                float ts = top.Sum(x => x.Value);
                nv.BoneIndices = new FLVER.VertexBoneIndices(); nv.BoneWeights = new FLVER.VertexBoneWeights();
                for (int k = 0; k < top.Count; k++)
                {
                    nv.BoneIndices[k] = top[k].Key; nv.BoneWeights[k] = top[k].Value / ts;
                    // per-bone box in the bone's own frame (vanilla parts' node boxes)
                    var lp = Vector3.Transform(pos, inv3[top[k].Key]);
                    var nd = fl.Nodes[top[k].Key];
                    nd.BoundingBoxMin = Vector3.Min(nd.BoundingBoxMin, lp); nd.BoundingBoxMax = Vector3.Max(nd.BoundingBoxMax, lp);
                }
                mesh.Vertices.Add(nv);
            }
            var fs = sm.FaceSets.FirstOrDefault(f => f.Flags == FLVER2.FaceSet.FSFlags.None) ?? sm.FaceSets[0];
            foreach (var f in sm.FaceSets)
                mesh.FaceSets.Add(new FLVER2.FaceSet(f.Flags, false, f.CullBackfaces, 0, f.Triangulate(allowPrimitiveRestarts: true, includeDegenerateFaces: false)));
            fl.Meshes.Add(mesh);
        }
        var all = fl.Meshes.SelectMany(m => m.Vertices).ToList();
        fl.Header.BoundingBoxMin = all.Aggregate(new Vector3(float.MaxValue), (x, v) => Vector3.Min(x, v.Position));
        fl.Header.BoundingBoxMax = all.Aggregate(new Vector3(float.MinValue), (x, v) => Vector3.Max(x, v.Position));
        if (unweighted > 0) notes.Add($"{unweighted} unweighted vertices bound to their first bone");
        if (unknown.Count > 0) notes.Add($"DS1 nodes not in DS1's c0000 (carried with Pelvis): {string.Join(",", unknown.Distinct().Take(6))}");

        var outBnd = new BND4 { Format = tBnd.Format, BigEndian = false, Unicode = tBnd.Unicode, Extended = tBnd.Extended, Unk04 = tBnd.Unk04, Unk05 = tBnd.Unk05, Version = tBnd.Version, BitBigEndian = tBnd.BitBigEndian, Files = new() };
        string root = $@"N:\FDP\data\INTERROOT_win64\parts\FullBody\{part}";
        outBnd.Files.Add(new BinderFile(Binder.FileFlags.Flag1, 100, $@"{root}\{part}.tpf", tpf.Write()));
        outBnd.Files.Add(new BinderFile(Binder.FileFlags.Flag1, 200, $@"{root}\{part}.flver", fl.Write()));
        notes.Add($"{fl.Meshes.Count} meshes, {all.Count} vertices, {fl.Materials.Count} materials, {tpf.Textures.Count} textures");
        return outBnd;
    }

    /// <summary>A DS1 normal map as DS3's armour normals are kept: half the size from 1024 px up, BC7, X/Y in R/G.</summary>
    static byte[] HalfNormal(byte[] dds)
    {
        var img = Dds.Read(dds).DecodeTop();
        if (Math.Max(img.Width, img.Height) >= 1024) img = img.MipChain()[1];
        for (int i = 0; i < img.Pixels.Length; i++) { img.Pixels[i].B = Ds3Tex.EquipGloss; img.Pixels[i].A = 255; }   // B = shininess in DS3
        return Ds3Tex.WriteDx10(img.Width, img.Height, img.MipChain().Select(Bc7.Encode).ToList(), Ds3Tex.BC7_UNORM);
    }
}
