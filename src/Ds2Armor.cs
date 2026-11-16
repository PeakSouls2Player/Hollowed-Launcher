using System.Numerics;
using Lordran.Tools.Textures;
using SoulsFormats;
using static GearPort.Cells;

namespace GearPort;

/// <summary>
/// port-ds2-armor [--data DIR]: every "new" piece of out/ds3-to-ds2-armor.tsv as a DS2 armour part + rows.
/// Adapted from Echoes of Lordran's DS1â†’DS2 ArmorPorter/PlayerRig (same DS2 output format), with DS3 as the source:
/// <list type="bullet">
/// <item>Rig: a vertex skinned to DS3 bone b moves rigidly with b from DS3's bind pose (c0000.chrbnd FLVER) into DS2's
/// (bd_1060_m's 66-node player skeleton): p' = Î£ wáµ¢ Â· p Â· W3[báµ¢]â»Â¹ Â· W2[m(báµ¢)], m by bone name; a DS3 bone DS2 lacks
/// (Spine2, the twist/collar/shoulder helpers) moves with its nearest DS3 ancestor DS2 has. Bonfire's DS2â†’DS3 probe
/// found the two rigs' frames agree (A-pose both; 0.1Â° except thumbs/neck/toes), so this is its inverse.</item>
/// <item>DS3 parts are v20014 with vertices indexing the part's node list directly (no palette); DS2 parts get a
/// per-mesh palette of skeleton nodes + one model node (PlayerRig.Convert).</item>
/// <item>Materials: DS3 SAT_Equip textures AlbedoMap_0 â†’ DS2 _d, NormalMap_0 (BC7, X = R, Y = G) â†’ DXT5nm _n,
/// ReflectanceMap_0 â†’ DS2's packed part specular _s (R = luminance Ã— 0.35, G = 60 gloss, B = 123: DS2's measured
/// layout, see Echoes' ArmorPorter). Alpha-tested DS3 MTDs (_Alp, _al) â†’ DS2 P[Ibl][DSB]_Alp_1bit.</item>
/// <item>DS3 display groups (#NN# materials, shown or hidden by EquipParamProtector MaskNN): a mesh in group NN is kept
/// when the piece or a naked row in another slot sets MaskNN (groups are OR'd across worn pieces), else left out. DS3 cloth physics is dropped.</item>
/// <item>Rows: ArmorParam / ArmorReinforceParam / ItemParam copied from the shared DS2 piece of the same slot nearest
/// in DS3 absorption and weight; defences scaled per element by DS3 absorption (1 âˆ’ cut rate) target Ã· template, weight
/// by the template's DS2/DS3 ratio. Ids from map-ds2-armor.</item>
/// </list>
/// </summary>
public static class Ds2Armor
{
    static readonly string[] Prefix = ["HD", "BD", "AM", "LG"], Folder = ["head", "body", "arm", "leg"];
    static readonly string[] TemplatePart = ["head/hd_1060_m", "body/bd_1450_m", "arm/am_1060_m", "leg/lg_1060_m"];
    const string SkinTemplatePart = "arm/am_1001_m";
    const int BareModel = 1001;
    /// <summary>A DS2 EquipInterfere row that culls the whole face (groups 28/29, brows 61, beard 62) and hair: Drakeblood Helm's.</summary>
    const int FullFaceInterfere = 11600100;
    const int MaxTexture = 1024;   // DS2 ç´ ä½“, the bare body
    static readonly (string Ds3, string Ds2)[] Absorb =
        [("PhysDamageCutRate", "Physical"), ("SlashDamageCutRate", "Slash"), ("ThrustDamageCutRate", "Thrust"), ("StrikeDamageCutRate", "Strike"),
         ("MagicDamageCutRate", "Magic"), ("FireDamageCutRate", "Fire"), ("ThunderDamageCutRate", "Thunder"), ("DarkDamageCutRate", "Dark")];

    public static int Run()
    {
        string data = Program.Paths["data"];
        var ds3 = GameParams.LoadDs3(Program.Paths["ds3-reg"], Program.Paths["smithbox"]);
        string outDir = Path.Combine(Program.Paths["out"], "ds2");
        string regIn = File.Exists(Path.Combine(outDir, "regulation.bnd")) ? Path.Combine(outDir, "regulation.bnd") : Program.Paths["ds2-reg"];
        var reg = BND4.Read(regIn);
        var ds2 = GameParams.LoadDs2(regIn, Program.Paths["smithbox"]);
        var rig = new Rig(FLVER2.Read(BND4.Read(Program.Data("ds3", "c0000.chrbnd.dcx")).Files.First(f => f.Name.EndsWith(".flver", StringComparison.OrdinalIgnoreCase)).Bytes),
                          FLVER2.Read(BND4.Read(Path.Combine(data, "ds2", "model", "parts", "body", "bd_1060_m.bnd")).Files.First(f => f.Name.EndsWith(".flv", StringComparison.OrdinalIgnoreCase)).Bytes));
        var frame = rig.FrameCheck();
        Console.WriteLine($"rig frame check: {frame.Bones} bones, worst {frame.Worst} {frame.MaxDeg:0.00}Â°");

        string tsv = Path.Combine(Program.Paths["out"], "ds3-to-ds2-armor.tsv");
        var head = File.ReadLines(tsv).First().Split('\t');
        int Col(string n) => Array.IndexOf(head, n);
        var all = WeaponMap.Tsv(tsv).Skip(1).ToList();
        // template pool: DS3 pieces with a same-named DS2 piece (ds2Same; before 2026-11-09 those rows were "shared", not ported)
        int sameCol = Col("ds2Same");
        var shared = all.Where(c => sameCol >= 0 ? c.Length > sameCol && c[sameCol] != "" : c[Col("result")] == "shared")
            .Select(c => (D3: ds3["EquipParamProtector"][int.Parse(c[Col("ds3Id")])]!, Item: ds2["ItemParam"][int.Parse(c[sameCol >= 0 ? sameCol : Col("ds2Item")])]!))
            .Where(s => s.Item != null).ToList();
        var common = new Dictionary<string, TPF.Texture>(StringComparer.OrdinalIgnoreCase);
        foreach (string f in Directory.GetFiles(Path.Combine(data, "ds3", "parts"), "common_body*.tpf.dcx"))
            foreach (var t in TPF.Read(f).Textures) common.TryAdd(t.Name, t);

        var parts = new PartWriter(data, rig, Enumerable.Range(0, 4).Select(s => ds3["EquipParamProtector"][900_000 + s * 1000]!).ToArray());
        var log = new List<string> { "ds3Id\tname\tds2Item\tds2Model\tresult\tnotes" };
        int ok = 0, failed = 0;
        bool unfinished = false;
        string packDir = Path.Combine(outDir, "pack");
        // one DS2 model (a DS3 set) at a time: its parts share an ACB, so they are written together
        foreach (var set in all.Where(c => c[Col("result")] == "new").GroupBy(c => c[Col("ds2Model")]))
        {
        if (Program.OutOfTime) { unfinished = true; break; }
        foreach (var c in set)
        {
            var src = ds3["EquipParamProtector"][int.Parse(c[Col("ds3Id")])]!;
            int slot = int.Parse(c[Col("slot")]), model = int.Parse(c[Col("ds2Model")]), armorId = int.Parse(c[Col("ds2ArmorParam")]), itemId = int.Parse(c[Col("ds2Item")]);
            int ds3Model = int.Parse(c[Col("ds3Model")]);
            string name = c[Col("name")];
            try
            {
                var genders = new List<string>(); bool found = false;
                foreach (string g in new[] { "m", "f" })
                {
                    string path = Path.Combine(data, "ds3", "parts", $"{Prefix[slot].ToLowerInvariant()}_{g}_{ds3Model:D4}.partsbnd.dcx");
                    if (!File.Exists(path)) continue;
                    found = true;
                    string part = $"{Prefix[slot]}_{model}_{g.ToUpperInvariant()}";
                    if (ConverterVersions.Keep(Path.Combine(packDir, "gamedata", "model", "parts", Folder[slot], part.ToLowerInvariant() + ".bnd"), ConverterVersions.Ds2Armor)) { genders.Add(g); continue; }
                    if (parts.Add(path, src, slot, part, common)) genders.Add(g);
                }
                if (!found) throw new FileNotFoundException($"no DS3 part {Prefix[slot]}_?_{ds3Model:D4}");
                // DS3 draws nothing for this piece (Dragon arms/legs under the dragon body, texture-only binders): DS2's bare body
                bool bare = genders.Count == 0;
                if (bare) model = BareModel;

                var t = shared.Where(s => ArmorMap.ArmorSlot(s.D3) == slot && I(s.Item, "armorParamId") > 0)
                    .OrderBy(s => Math.Abs(Get(s.D3, "PhysDamageCutRate") - Get(src, "PhysDamageCutRate")) * 100 + Math.Abs(Get(s.D3, "weight") - Get(src, "weight"))).First();
                var tArmor = ds2["ArmorParam"][I(t.Item, "armorParamId")]!;
                var tReinf = ds2["ArmorReinforceParam"][I(tArmor, "armorReinforceId")]!;
                var armor = Add(ds2["ArmorParam"], tArmor, armorId, name);
                Set(armor, "armorId", armorId); Set(armor, "modelId", model); Set(armor, "modelGender", genders.Contains("f") ? 1 : 0);
                Set(armor, "armorReinforceId", armorId);
                // A closed DS3 helm (Mask00-03 hide the face in DS3) is not shaped around a face: DS2 must cull its face, brows
                // and beard too. The template's culling row only did when the template was closed (Black Knight Helm got the
                // Knight Helm's hair-only row and drew a visible face in front of its own black helm, 2026-11-16).
                if (slot == 0 && Enumerable.Range(0, 4).Any(k => I(src, $"Mask{k:D2}") != 0) && Has(armor, "interfereId"))
                    Set(armor, "interfereId", FullFaceInterfere);
                double wRatio = Get(t.D3, "weight") > 0 ? Get(tArmor, "weight") / Get(t.D3, "weight") : 1;
                Set(armor, "weight", Math.Round(Get(src, "weight") * wRatio, 1));
                var reinf = Add(ds2["ArmorReinforceParam"], tReinf, armorId, name);
                foreach (var (a3, a2) in Absorb)
                {
                    double ta = 1 - Get(t.D3, a3), sa = 1 - Get(src, a3);
                    double k = ta > 1e-3 ? sa / ta : 1;
                    foreach (string mm in new[] { "min", "max" }) if (Has(reinf, mm + a2)) Set(reinf, mm + a2, Math.Round(Get(tReinf, mm + a2) * k));
                }
                var item = Add(ds2["ItemParam"], t.Item, itemId, name);
                Set(item, "armorParamId", armorId);
                log.Add($"{src.ID}\t{name}\t{itemId}\t{model}\tok\t{(bare ? "bare (no DS3 mesh)" : string.Join("/", genders))}; template {t.Item.ID} {ds2.RowName("ItemParam", t.Item.ID)}");
                ok++;
            }
            catch (Exception e) { log.Add($"{src.ID}\t{name}\t{itemId}\t{model}\tFAILED\t{e.Message} @ {e.StackTrace?.Split('\n').FirstOrDefault(l => l.Contains("Ds2Armor"))?.Trim()}"); failed++; }
        }
        parts.Flush(packDir);
        }
        if (unfinished)
        {
            Console.WriteLine($"DS3 armour â†’ DS2: out of time after {parts.Count} part files; run again to continue");
            return 3;
        }
        foreach (var f in reg.Files)
        {
            string n = Path.GetFileNameWithoutExtension(f.Name.Replace('\\', '/'));
            if (n is "ItemParam" or "ArmorParam" or "ArmorReinforceParam") f.Bytes = ds2[n].Write();
        }
        Directory.CreateDirectory(outDir);
        reg.Write(Path.Combine(outDir, "regulation.bnd"));
        File.WriteAllLines(Path.Combine(outDir, "armor.tsv"), log.Concat(parts.Log));
        Console.WriteLine($"DS3 armour â†’ DS2: {ok} pieces, {failed} failed, {parts.Count} part files â†’ {outDir}");
        return failed > 0 ? 2 : 0;
    }

    static PARAM.Row Add(PARAM p, PARAM.Row template, int id, string name)
    {
        p.Rows.RemoveAll(r => r.ID == id);
        var row = Clone(p, template, id, name);
        int at = p.Rows.FindIndex(r => r.ID > id);
        p.Rows.Insert(at < 0 ? p.Rows.Count : at, row);
        return row;
    }

    // ---- skeleton --------------------------------------------------------------------------------------------------

    public static Matrix4x4[] World(FLVER2 f)
    {
        var w = new Matrix4x4[f.Nodes.Count]; var done = new bool[f.Nodes.Count];
        Matrix4x4 Get(int i)
        {
            if (done[i]) return w[i];
            var n = f.Nodes[i];
            var local = Matrix4x4.CreateScale(n.Scale) * Matrix4x4.CreateRotationX(n.Rotation.X) * Matrix4x4.CreateRotationZ(n.Rotation.Z)
                * Matrix4x4.CreateRotationY(n.Rotation.Y) * Matrix4x4.CreateTranslation(n.Translation);
            w[i] = n.ParentIndex >= 0 ? local * Get(n.ParentIndex) : local; done[i] = true;
            return w[i];
        }
        for (int i = 0; i < f.Nodes.Count; i++) Get(i);
        return w;
    }

    public static string Norm(string name) => name.Trim().Replace(' ', '_').ToLowerInvariant();

    /// <summary>DS3 player rig â†’ DS2 player rig (Echoes' PlayerRig with DS3 as the source side).</summary>
    public sealed class Rig
    {
        public List<FLVER.Node> Ds2Skeleton { get; }
        readonly FLVER2 src; readonly Matrix4x4[] w3, w2;
        readonly Dictionary<string, int> by3, by2;

        public Rig(FLVER2 ds3Skeleton, FLVER2 ds2FullPart)
            : this(ds3Skeleton, ds2FullPart.Nodes.Take(ds2FullPart.Nodes.FindIndex(n => n.Name.StartsWith("BD_", StringComparison.OrdinalIgnoreCase))).ToList()) { }

        /// <summary>Into any target skeleton (DSR: a template part's own node list).</summary>
        public Rig(FLVER2 ds3Skeleton, List<FLVER.Node> target)
        {
            src = ds3Skeleton; w3 = World(src);
            Ds2Skeleton = target;
            w2 = World(new FLVER2 { Nodes = Ds2Skeleton });
            by3 = src.Nodes.Select((n, i) => (N: Norm(n.Name), i)).GroupBy(x => x.N).ToDictionary(g => g.Key, g => g.First().i);
            by2 = Ds2Skeleton.Select((n, i) => (N: Norm(n.Name), i)).GroupBy(x => x.N).ToDictionary(g => g.Key, g => g.First().i);
        }

        /// <summary>DS3 twist bones: DS2 calls them L_ForeTwist / LUpArmTwist / LCalfTwist; DS3's Master is DS2's Character.</summary>
        static readonly Dictionary<string, string> Alias = new()
        {
            ["l_forearmtwist"] = "l_foretwist", ["r_forearmtwist"] = "r_foretwist", ["l_uparmtwist"] = "luparmtwist", ["r_uparmtwist"] = "ruparmtwist",
            ["l_calftwist"] = "lcalftwist", ["r_calftwist"] = "rcalftwist", ["master"] = "character",
        };

        (int Src, int Dst) Anchor(string bone)
        {
            string n = Norm(bone);
            bool has = by3.TryGetValue(n, out int b);
            if (by2.TryGetValue(n, out int direct) || (Alias.TryGetValue(n, out var al) && by2.TryGetValue(al, out direct))) return (has ? b : -1, direct);
            if (has)
                for (int x = src.Nodes[b].ParentIndex; x >= 0; x = src.Nodes[x].ParentIndex)
                    if (by2.TryGetValue(Norm(src.Nodes[x].Name), out int m)) return (x, m);
            return (by3.GetValueOrDefault("pelvis", -1), by2["pelvis"]);
        }

        public int Map(string bone) => Anchor(bone).Dst;

        /// <summary>Whether DS3's c0000 or DS2's skeleton has this bone (else Anchor falls back to Pelvis).</summary>
        public bool Knows(string bone)
        {
            string n = Norm(bone);
            return by3.ContainsKey(n) || by2.ContainsKey(n) || Alias.TryGetValue(n, out var al) && by2.ContainsKey(al);
        }

        public Matrix4x4 Rebind(string bone)
        {
            var (a, m) = Anchor(bone);
            if (a < 0) return Matrix4x4.Identity;
            Matrix4x4.Invert(w3[a], out var inv);
            return inv * w2[m];
        }

        /// <summary>Every mapped DS3 bone â†’ child direction carried into the target rig, against the target's own (degrees).</summary>
        public IEnumerable<string> FrameReport()
        {
            for (int b = 0; b < src.Nodes.Count; b++)
            {
                if (!by2.TryGetValue(Norm(src.Nodes[b].Name), out int m)) continue;
                for (int c = src.Nodes[b].FirstChildIndex; c >= 0; c = src.Nodes[c].NextSiblingIndex)
                {
                    if (!by2.TryGetValue(Norm(src.Nodes[c].Name), out int mc)) continue;
                    var d3 = w3[c].Translation - w3[b].Translation; var d2 = w2[mc].Translation - w2[m].Translation;
                    if (d3.Length() < 1e-4f || d2.Length() < 1e-4f) continue;
                    var carried = Vector3.TransformNormal(d3, Rebind(src.Nodes[b].Name));
                    double deg = Math.Acos(Math.Clamp(Vector3.Dot(Vector3.Normalize(carried), Vector3.Normalize(d2)), -1, 1)) * 180 / Math.PI;
                    yield return $"{src.Nodes[b].Name}->{src.Nodes[c].Name}\t{deg:0.0}\tlen3 {d3.Length():0.000} len2 {d2.Length():0.000}\tpos3 {w3[b].Translation} pos2 {w2[m].Translation}";
                }
            }
        }

        public (int Bones, double MaxDeg, string Worst) FrameCheck()
        {
            double max = 0; string worst = ""; int n = 0;
            for (int b = 0; b < src.Nodes.Count; b++)
            {
                if (!by2.TryGetValue(Norm(src.Nodes[b].Name), out int m)) continue;
                int c = src.Nodes[b].FirstChildIndex;
                if (c < 0 || !by2.TryGetValue(Norm(src.Nodes[c].Name), out int mc)) continue;
                var d3 = w3[c].Translation - w3[b].Translation; var d2 = w2[mc].Translation - w2[m].Translation;
                if (d3.Length() < 1e-4f || d2.Length() < 1e-4f) continue;
                var carried = Vector3.TransformNormal(d3, Rebind(src.Nodes[b].Name));
                double deg = Math.Acos(Math.Clamp(Vector3.Dot(Vector3.Normalize(carried), Vector3.Normalize(d2)), -1, 1)) * 180 / Math.PI;
                n++; if (deg > max) { max = deg; worst = $"{src.Nodes[b].Name}â†’{src.Nodes[c].Name}"; }
            }
            return (n, max, worst);
        }
    }

    // ---- parts -----------------------------------------------------------------------------------------------------

    enum Kind { Armour, Alpha, Skin }

    static Kind KindOf(FLVER2.Material m)
    {
        string mtd = Path.GetFileNameWithoutExtension(m.MTD.Replace('\\', '/'));
        if (mtd.Contains("Skin", StringComparison.OrdinalIgnoreCase) || mtd.StartsWith("P_Body", StringComparison.OrdinalIgnoreCase)) return Kind.Skin;
        if (mtd.Contains("Alp", StringComparison.OrdinalIgnoreCase) || mtd.EndsWith("_al", StringComparison.OrdinalIgnoreCase) || mtd.Contains("_al_", StringComparison.OrdinalIgnoreCase)) return Kind.Alpha;
        return Kind.Armour;
    }

    static string Mtd(Kind k) => k switch
    {
        Kind.Skin => @"N:\FRPG2\data\Material\mtd\common\Human[Skin][AO_0].mtd",
        Kind.Alpha => @"N:\FRPG2\data\Material\mtd\parts\P[Ibl][DSB]_Alp_1bit.mtd",
        _ => @"N:\FRPG2\data\Material\mtd\parts\P[Ibl][DSB].mtd",
    };

    /// <summary>Builds DS2 part binders (Echoes' ArmorPorter.BuildPart / Flush with a DS3 source).</summary>
    internal sealed class PartWriter(string data, Rig rig, PARAM.Row[] naked)
    {
        sealed record Pending(int Slot, string Part, byte[] Flv, Dictionary<string, (byte[] Bytes, byte Format)> Textures, BND4 Template);
        readonly Dictionary<string, List<Pending>> sets = new();
        public List<string> Log { get; } = new();
        public int Count { get; private set; }

        /// <summary>DS3 armour textures run to 2048-4096 px; DS2's own top out at 1024. Shrink to that, keeping the DS2 format
        /// byte in step with the re-encoded block format (DXT5nm normals stay format 23).</summary>
        static (byte[] Bytes, byte Format) Cap((byte[] Bytes, byte Format) t)
        {
            var small = Ds2Tex.Downscale(t.Bytes, MaxTexture);
            if (ReferenceEquals(small, t.Bytes)) return t;
            if (t.Format == Ds2Tex.FormatNormal) return (small, Ds2Tex.FormatNormal);
            return (small, Dds.Read(small).Format == BcFormat.BC1 ? Ds2Tex.FormatDxt1 : Ds2Tex.FormatDxt5);
        }

        /// <summary>Converts one DS3 part; false when it has no mesh at all (nothing to draw).</summary>
        public bool Add(string ds3PartPath, PARAM.Row piece, int slot, string part, Dictionary<string, TPF.Texture> common)
        {
            var bnd = BND4.Read(ds3PartPath);
            if (bnd.Files.FirstOrDefault(f => f.ID == 200 || f.Name.EndsWith(".flver", StringComparison.OrdinalIgnoreCase)) is not { } flv) return false;
            var src = FLVER2.Read(flv.Bytes);
            if (src.Meshes.Count == 0) return false;
            var tex = new Dictionary<string, TPF.Texture>(StringComparer.OrdinalIgnoreCase);
            foreach (var f in bnd.Files.Where(f => f.Name.EndsWith(".tpf", StringComparison.OrdinalIgnoreCase)))
                foreach (var x in TPF.Read(f.Bytes).Textures) tex[x.Name] = x;
            foreach (var (k, v) in common) tex.TryAdd(k, v);
            // run 19: a female part may draw textures packed only in the male part (and the other way round): DS3 Black Witch
            // Hat / Violet Wrappings came out all grey
            string other = System.Text.RegularExpressions.Regex.Replace(Path.GetFileName(ds3PartPath), @"^(\w\w)_([mf])_", m => $"{m.Groups[1].Value}_{(m.Groups[2].Value == "f" ? "m" : "f")}_");
            string otherPath = Path.Combine(Path.GetDirectoryName(ds3PartPath)!, other);
            if (File.Exists(otherPath))
                foreach (var f in BND4.Read(otherPath).Files.Where(f => f.Name.EndsWith(".tpf", StringComparison.OrdinalIgnoreCase)))
                    foreach (var x in TPF.Read(f.Bytes).Textures) tex.TryAdd(x.Name, x);

            var tBnd = BND4.Read(Path.Combine(data, "ds2", "model", "parts", TemplatePart[slot] + ".bnd"));
            var tFlv = FLVER2.Read(tBnd.Files.First(f => f.Name.EndsWith(".flv", StringComparison.OrdinalIgnoreCase)).Bytes);
            var skinFlv = FLVER2.Read(BND4.Read(Path.Combine(data, "ds2", "model", "parts", SkinTemplatePart + ".bnd")).Files.First(f => f.Name.EndsWith(".flv", StringComparison.OrdinalIgnoreCase)).Bytes);
            var armourLayout = tFlv.BufferLayouts.First(l => l.Any(m => m.Semantic == FLVER.LayoutSemantic.BoneWeights));
            var skinLayout = skinFlv.BufferLayouts.First(l => l.Any(m => m.Semantic == FLVER.LayoutSemantic.BoneWeights));
            var armourFill = MeanColors(tFlv); var skinFill = MeanColors(skinFlv);
            static int Count(FLVER2.BufferLayout l, FLVER.LayoutSemantic s) => l.Count(m => m.Semantic == s);

            // DS3 display groups: a group shows when any worn piece turns it on (OR). DS2 has no groups, so keep what DS3
            // shows with this piece and the naked rows (900000 + slotÂ·1000) in the other three slots.
            bool Keep(FLVER2.Material m)
            {
                var g = System.Text.RegularExpressions.Regex.Match(m.Name, @"#(\d+)#");
                if (!g.Success) return true;
                string field = $"Mask{int.Parse(g.Groups[1].Value):D2}";
                return !Has(piece, field) || I(piece, field) != 0 || naked.Where((n, s) => s != slot).Any(n => I(n, field) != 0);
            }

            // a part whose every mesh is switched off alone (Dragon arms, the F Sunless Veil) is drawn in DS3 only when another
            // piece turns a group on: keep its lowest group so the piece is not invisible in DS2
            static int Group(FLVER2.Material m) => System.Text.RegularExpressions.Regex.Match(m.Name, @"#(\d+)#") is { Success: true } g ? int.Parse(g.Groups[1].Value) : -1;
            int fallback = src.Meshes.Any(sm => Keep(src.Materials[sm.MaterialIndex])) ? -2 : src.Meshes.Min(sm => Group(src.Materials[sm.MaterialIndex]));
            // A bone of the part that c0000 lacks (Face_Middle_S, Face_Eye_C, Face_Nose, Dragon_*) takes the first bone up the
            // PART's own hierarchy that the rig knows (Head), not Pelvis: Lorian's face plate and the Undead Legion Helm were
            // bound to the hips and dragged off the head in DS2 (2026-11-16, 31 parts).
            string Known(int i) { for (int x = i; x >= 0; x = src.Nodes[x].ParentIndex) if (rig.Knows(src.Nodes[x].Name)) return src.Nodes[x].Name; return src.Nodes[i].Name; }
            var rebind = src.Nodes.Select((n, i) => rig.Rebind(Known(i))).ToArray();
            var target = src.Nodes.Select((n, i) => rig.Map(Known(i))).ToArray();
            var meshes = new List<(int Mat, Kind Kind, List<int> Palette, List<FLVER.Vertex> Verts, List<int> Tris, bool Cull)>();
            int dropped = 0;
            foreach (var sm in src.Meshes)
            {
                var mat = src.Materials[sm.MaterialIndex];
                if (!Keep(mat) && Group(mat) != fallback) { dropped++; continue; }
                var kind = KindOf(mat);
                var layout = kind == Kind.Skin ? skinLayout : armourLayout; var fill = kind == Kind.Skin ? skinFill : armourFill;
                int nColors = Count(layout, FLVER.LayoutSemantic.VertexColor), nUvs = Count(layout, FLVER.LayoutSemantic.UV), nTangents = Count(layout, FLVER.LayoutSemantic.Tangent);
                var palette = new List<int>();
                int Slot(int node) { int i = palette.IndexOf(node); if (i < 0) { palette.Add(node); i = palette.Count - 1; } return i; }
                var outVerts = new List<FLVER.Vertex>(sm.Vertices.Count);
                foreach (var v in sm.Vertices)
                {
                    var infl = new List<(int Node, float W)>();
                    for (int k = 0; k < 4; k++)
                    {
                        if (v.BoneWeights[k] <= 0) continue;
                        int bi = v.BoneIndices[k];
                        infl.Add((sm.BoneIndices.Count > 0 ? sm.BoneIndices[Math.Min(bi, sm.BoneIndices.Count - 1)] : bi, v.BoneWeights[k]));
                    }
                    if (infl.Count == 0) infl.Add((sm.BoneIndices.Count > 0 ? sm.BoneIndices[Math.Min(v.BoneIndices[0], sm.BoneIndices.Count - 1)] : v.BoneIndices[0], 1f));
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
                    var nv = new FLVER.Vertex(v) { Position = pos, Normal = nrm.LengthSquared() > 1e-12f ? Vector3.Normalize(nrm) : Vector3.UnitY, NormalW = 0 };
                    float tw = v.Tangents.Count > 0 ? v.Tangents[0].W : 1;
                    var t3 = tan.LengthSquared() > 1e-12f ? Vector3.Normalize(tan) : Vector3.UnitX;
                    nv.Tangents = Enumerable.Range(0, nTangents).Select(_ => new Vector4(t3, tw)).ToList();
                    nv.Bitangent = Vector4.Zero;
                    var uv0 = v.UVs.Count > 0 ? v.UVs[0] : Vector3.Zero;
                    nv.UVs = Enumerable.Range(0, nUvs).Select(i => i < v.UVs.Count ? v.UVs[i] : uv0).ToList();
                    nv.Colors = Enumerable.Range(0, nColors).Select(i => i == 0 ? new FLVER.VertexColor(1f, 1f, 1f, 1f) : fill[Math.Min(i, fill.Length - 1)]).ToList();
                    var top = dst.OrderByDescending(x => x.Value).Take(4).ToList();
                    float ts = top.Sum(x => x.Value);
                    nv.BoneIndices = new FLVER.VertexBoneIndices(); nv.BoneWeights = new FLVER.VertexBoneWeights();
                    for (int k = 0; k < top.Count; k++) { nv.BoneIndices[k] = Slot(top[k].Key); nv.BoneWeights[k] = top[k].Value / ts; }
                    outVerts.Add(nv);
                }
                var fs = sm.FaceSets.FirstOrDefault(f => f.Flags == FLVER2.FaceSet.FSFlags.None) ?? sm.FaceSets[0];
                meshes.Add((sm.MaterialIndex, kind, palette, outVerts, fs.Triangulate(allowPrimitiveRestarts: true, includeDegenerateFaces: false), fs.CullBackfaces));
            }
            if (meshes.Count == 0) throw new InvalidDataException($"{part}: every mesh is in a hidden display group");

            var dstF = new FLVER2 { Header = tFlv.Header };
            dstF.Nodes = rig.Ds2Skeleton.Select(n => new FLVER.Node(n)).ToList();
            int modelNode = dstF.Nodes.Count;
            dstF.Nodes.Add(new FLVER.Node { Name = part, ParentIndex = -1, FirstChildIndex = -1, NextSiblingIndex = -1, PreviousSiblingIndex = -1, Scale = Vector3.One });
            dstF.Dummies = tFlv.Dummies.Select(d =>
            {
                var nd = new FLVER.Dummy(d);
                nd.ParentBoneIndex = (short)(d.ParentBoneIndex >= 0 ? dstF.Nodes.FindIndex(n => n.Name == tFlv.Nodes[d.ParentBoneIndex].Name) : -1);
                nd.AttachBoneIndex = (short)(d.AttachBoneIndex >= 0 ? dstF.Nodes.FindIndex(n => n.Name == tFlv.Nodes[d.AttachBoneIndex].Name) : -1);
                return nd;
            }).ToList();
            dstF.BufferLayouts = [armourLayout, skinLayout];
            dstF.GXLists = [tFlv.GXLists[0]];
            dstF.Materials = new();

            var texOut = new Dictionary<string, (byte[] Bytes, byte Format)>(StringComparer.OrdinalIgnoreCase);
            string dir = $@"N:\FRPG2\data\Model\parts\FullBody\FB_{part[3..]}\tex\";
            var matIndex = new Dictionary<int, int>();
            foreach (var m in meshes)
            {
                if (matIndex.ContainsKey(m.Mat)) continue;
                var sm = src.Materials[m.Mat];
                // run 19: DS1-origin parts in DS3 (e.g. model 4400) name their slots the DS1 way (g_DiffuseTexture / g_SpecularTexture /
                // g_BumpmapTexture); matching only DS3's AlbedoMap_0 / ReflectanceMap_0 / NormalMap_0 left 130 DS2 sets on grey "_flat" textures.
                static string[] Aliases(string role) => role switch
                {
                    "AlbedoMap_0" => ["AlbedoMap_0", "g_DiffuseTexture"],
                    "ReflectanceMap_0" => ["ReflectanceMap_0", "g_SpecularTexture"],
                    "NormalMap_0" => ["NormalMap_0", "g_BumpmapTexture"],
                    _ => [role],
                };
                string Find(string role) => Aliases(role).Select(a => sm.Textures.FirstOrDefault(x => (x.ParamName.Equals(a, StringComparison.OrdinalIgnoreCase) || x.ParamName.Contains(a, StringComparison.OrdinalIgnoreCase))
                    && !string.IsNullOrEmpty(x.Path) && !Path.GetFileName(x.Path.Replace('\\', '/')).StartsWith("SYSTEX", StringComparison.OrdinalIgnoreCase))).FirstOrDefault(x => x != null) is { } x ? Path.GetFileNameWithoutExtension(x.Path.Replace('\\', '/')) : "";
                var dm = new FLVER2.Material($"{part}_{dstF.Materials.Count}", Mtd(m.Kind), 0) { GXIndex = 0, Index = 0 };
                foreach (var (ds2Slot, role, suffix) in new[] { ("g_DiffuseTexture", "AlbedoMap_0", "_d"), ("g_SpecularTexture", "ReflectanceMap_0", "_s"), ("g_BumpmapTexture", "NormalMap_0", "_n") })
                {
                    string s = Find(role);
                    // run 19: a reference to a texture this part does not pack (DS3 Black Witch Hat 8250 draws HD_1500_F_*, packs
                    // HD_M_8250_*): take the part's own texture of the same role instead of grey
                    if (s.Length > 0 && !tex.ContainsKey(s) && !s.StartsWith("holeblack", StringComparison.OrdinalIgnoreCase) && !s.StartsWith("Reflectance_", StringComparison.OrdinalIgnoreCase))
                    {
                        string[] ends = suffix switch { "_d" => ["_a", "_d"], "_s" => ["_r", "_s"], _ => ["_n"] };
                        string pre = part[..2];
                        if (tex.Keys.Where(k => k.StartsWith(pre, StringComparison.OrdinalIgnoreCase) && ends.Any(e => k.EndsWith(e, StringComparison.OrdinalIgnoreCase))).OrderBy(k => k).FirstOrDefault() is { } alt) s = alt;
                    }
                    bool have = s.Length > 0 && tex.ContainsKey(s);
                    string stem = have && s.LastIndexOf('_') is int u and > 0 && s.Length - u <= 3 ? s[..u] : s;   // AM_M_1010_a â†’ AM_M_1010
                    string n = have ? $"{part}_{stem.ToLowerInvariant()}{suffix}" : $"{part}_flat{suffix}";
                    if (!texOut.ContainsKey(n))
                        texOut[n] = Cap(have ? suffix switch
                        {
                            "_n" => (Ds2Tex.Normal(tex[s].Bytes), Ds2Tex.FormatNormal),
                            "_s" => (Specular(tex[s].Bytes), Ds2Tex.FormatDxt1),
                            _ => Ds2Tex.Color(tex[s].Bytes),
                        } : suffix switch
                        {
                            "_n" => (Ds2Tex.FlatNormal(), Ds2Tex.FormatNormal),
                            // run 19: DS3's shared fill textures outside the part (holeblack_*, Reflectance_RRR_GGG_BBB_r) by name, not grey
                            "_s" => (SharedFill(s) is { } sc ? Ds2Tex.Solid(sc.R, sc.G, sc.B) : Ds2Tex.Solid(20, 40, 123), Ds2Tex.FormatDxt1),
                            _ => (SharedFill(s) is { } dc ? Ds2Tex.Solid(dc.R, dc.G, dc.B) : Ds2Tex.Solid(128, 128, 128), Ds2Tex.FormatDxt1),
                        });
                    dm.Textures.Add(new FLVER2.Texture(ds2Slot, dir + n + (suffix == "_s" ? ".pxt" : ".tga"), Vector2.One, 0, 0, 0, 0, 0));
                }
                if (m.Kind != Kind.Skin)
                    dm.Textures.Add(new FLVER2.Texture("g_BreakBumpmapTexture", @"N:\FRPG2\data\Model\parts\Common\tex\WP_damage_metal_n.tga", new Vector2(2, 2), 0, 0, 0, 0, 0));
                matIndex[m.Mat] = dstF.Materials.Count;
                dstF.Materials.Add(dm);
            }
            dstF.Meshes = meshes.Select(m => new FLVER2.Mesh
            {
                MaterialIndex = matIndex[m.Mat], NodeIndex = modelNode, BoneIndices = m.Palette, Dynamic = 1, UseBoneWeights = true,
                VertexBuffers = [new FLVER2.VertexBuffer(m.Kind == Kind.Skin ? 1 : 0)],
                FaceSets = [new FLVER2.FaceSet(FLVER2.FaceSet.FSFlags.None, false, m.Cull, (short)m.Palette.Count, m.Tris)],
                Vertices = m.Verts,
            }).ToList();
            var allV = dstF.Meshes.SelectMany(x => x.Vertices).ToList();
            dstF.Header.BoundingBoxMin = allV.Aggregate(new Vector3(float.MaxValue), (a, v) => Vector3.Min(a, v.Position));
            dstF.Header.BoundingBoxMax = allV.Aggregate(new Vector3(float.MinValue), (a, v) => Vector3.Max(a, v.Position));
            dstF.Nodes[modelNode].BoundingBoxMin = dstF.Header.BoundingBoxMin; dstF.Nodes[modelNode].BoundingBoxMax = dstF.Header.BoundingBoxMax;

            string fb = $"FB_{part[3..]}";
            (sets.TryGetValue(fb, out var l) ? l : sets[fb] = new()).Add(new Pending(slot, part, dstF.Write(), texOut, tBnd));
            Log.Add($"\t{part}\t\t\tpart\t{meshes.Count} meshes, {allV.Count} vertices, {dstF.Materials.Count} materials, {dropped} meshes in hidden display groups dropped");
            return true;
        }

        public void Flush(string packDir)
        {
            foreach (var (fb, parts) in sets)
            {
                byte[] acb = Acb(parts[0].Template.Files.First(f => f.Name.EndsWith(".acb", StringComparison.OrdinalIgnoreCase)).Bytes, fb, parts.Select(p => p.Part), parts.SelectMany(p => p.Textures.Keys).Distinct());
                foreach (var p in parts)
                    foreach (bool low in new[] { true, false })   // _l first: a main binder on disk means the part is complete (--resume)
                    {
                        var t = p.Template;
                        var b = new BND4 { Version = t.Version, Format = t.Format, Unicode = t.Unicode, Extended = t.Extended, Unk04 = t.Unk04, Unk05 = t.Unk05, BigEndian = t.BigEndian, BitBigEndian = t.BitBigEndian };
                        var tpfTemplate = TPF.Read(t.Files.First(f => f.Name.EndsWith(".tpf", StringComparison.OrdinalIgnoreCase)).Bytes);
                        int id = 0;
                        b.Files.Add(new BinderFile(Binder.FileFlags.Flag1, id++, low ? $"{p.Part}_L.flv" : $"{p.Part}.flv", p.Flv));
                        foreach (var (n, (bytes, format)) in p.Textures)
                        {
                            // _l binders keep full-size pixels under the same names (Echoes: one name must never carry two pixel sets)
                            var tpf = new TPF { Platform = tpfTemplate.Platform, Encoding = tpfTemplate.Encoding, Flag2 = tpfTemplate.Flag2 };
                            var mipped = Dds.EnsureMips(bytes);   // run 19: full mip chain
                            tpf.Textures.Add(new TPF.Texture(n, format, 0, mipped, TPF.TPFPlatform.PC) { Mipmaps = (byte)Ds2Tex.MipCount(mipped) });
                            b.Files.Add(new BinderFile(Binder.FileFlags.Flag1, id++, low ? $"{n}_L.tpf" : $"{n}.tpf", tpf.Write()));
                        }
                        b.Files.Add(new BinderFile(Binder.FileFlags.Flag1, id++, $"{fb}.acb", acb));
                        string dir = Path.Combine(packDir, "gamedata", "model", "parts", Folder[p.Slot]);
                        Directory.CreateDirectory(dir);
                        File.WriteAllBytes(Path.Combine(dir, $"{p.Part.ToLowerInvariant()}{(low ? "_l" : "")}.bnd"), b.Write());
                        Count++;
                    }
            }
            sets.Clear();
        }

        static byte[] Acb(byte[] template, string fb, IEnumerable<string> parts, IEnumerable<string> textures)
        {
            var acb = ACB.Read(template);
            acb.Assets.Clear();
            foreach (string part in parts)
            {
                var m = ACB.Read(template).Assets.OfType<ACB.Asset.Model>().First();
                m.AbsolutePath = $@"N:\FRPG2_64\data\model\parts\FullBody\{fb}\model_sib\{part}.sib";
                m.RelativePath = $"model_sib/{part}.sib";
                acb.Assets.Add(m);
            }
            foreach (string n in textures)
            {
                string file = n + (n.EndsWith("_s") ? ".pxt" : ".tga");
                acb.Assets.Add(new ACB.Asset.Texture { AbsolutePath = $@"N:\FRPG2_64\data\model\parts\FullBody\{fb}\tex\{file}", RelativePath = $"tex/{file}" });
            }
            return acb.Write();
        }

        /// <summary>DS3 reflectance (specular colour) â†’ DS2's packed part specular: R intensity, G gloss, B 123.</summary>
        /// <summary>run 19: colours of DS3's shared fill textures that are not inside the part bnd: holeblack_* (black hole
    /// interiors) and Reflectance_RRR_GGG_BBB_r (solid reflectance named by its value). Null for anything else.</summary>
    internal static (byte R, byte G, byte B)? SharedFill(string name)
    {
        if (string.IsNullOrEmpty(name)) return null;
        if (name.StartsWith("holeblack", StringComparison.OrdinalIgnoreCase)) return (0, 0, 0);
        var m = System.Text.RegularExpressions.Regex.Match(name, @"^Reflectance_(\d{1,3})_(\d{1,3})_(\d{1,3})", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return m.Success ? ((byte)Math.Min(255, int.Parse(m.Groups[1].Value)), (byte)Math.Min(255, int.Parse(m.Groups[2].Value)), (byte)Math.Min(255, int.Parse(m.Groups[3].Value))) : null;
    }

    static byte[] Specular(byte[] dds)
        {
            var srcImg = Dds.Read(dds).DecodeTop();
            var dst = new Image(srcImg.Width, srcImg.Height);
            for (int i = 0; i < srcImg.Pixels.Length; i++)
            {
                var p = srcImg.Pixels[i];
                double lum = 0.299 * p.R + 0.587 * p.G + 0.114 * p.B;
                dst.Pixels[i] = new Rgba((byte)Math.Clamp(Math.Round(lum * 0.35), 0, 255), 60, 123, 255);
            }
            return Dds.Encode(dst, BcFormat.BC1);
        }

        static FLVER.VertexColor[] MeanColors(FLVER2 f)
        {
            var verts = f.Meshes.Where(m => m.BoneIndices.Count > 0).SelectMany(m => m.Vertices).ToList();
            int n = verts.Count == 0 ? 0 : verts.Max(v => v.Colors.Count);
            var r = new FLVER.VertexColor[Math.Max(1, n)];
            r[0] = new FLVER.VertexColor(1f, 1f, 1f, 1f);
            for (int i = 1; i < n; i++)
            {
                var vs = verts.Where(v => v.Colors.Count > i).Select(v => v.Colors[i]).ToList();
                r[i] = new FLVER.VertexColor(vs.Average(c => c.A), vs.Average(c => c.R), vs.Average(c => c.G), vs.Average(c => c.B));
            }
            return r;
        }
    }
}
