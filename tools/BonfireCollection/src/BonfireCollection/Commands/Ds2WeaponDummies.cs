using System.Numerics;
using Lordran.Tools.Formats;
using SoulsFormats;

namespace BonfireCollection.Commands;

/// <summary>
/// ds2-weapon-dummies: DS3's weapon dummy points on every converted DS2 weapon part. DS3 player attacks place their hit
/// spheres on the weapon model's dummies (dagger wp_a_0200: 100 tip, 130 / 110 along the blade, 120 grip, 122 pommel,
/// 300/301 trail base/tip; bigger classes have more), and the moveset comes from the DS3 template weapon of the same
/// class (Rules\ds2-weapon-types.tsv), so each DS2 part gets that template model's dummies, stretched along the grip
/// axis (-Y) from the template's blade length to the DS2 blade's (DS2 trail tip 161, else the model's far end):
/// the hits land along the DS2 blade. The template's node list (root, dummy, Dummy_SFX parents) replaces DS2's.
/// Run after ds2-weapons; reads the vanilla regulation for template models.
/// <para>Orientation (2026-11-17): every part is turned from DS2's frame into DS3's before its dummies are placed: by its
/// DS2 attach dummy 1 for weapons (swords a quarter about Y, fists and claws, staves and bows each by their own frame),
/// a quarter about Z for shields (see <see cref="Frame"/>), then, as the run-22 staff rule (Michael: "the upside down
/// staffs is unique to ds2 staffs in ds3"), half a turn about X when the DS2 business end (cast point 200, else trail tip
/// 161) would still lie on the other side of the grip from the template's tip 100. Rotations only, so winding and
/// handedness stay; a skinned model's bones turn with it. Whips are never turned. Rerunnable: the part's vertices are
/// compared with the source's under no turn, the old half turn, and the target turn. The frames found are written to
/// ds2-weapon-frames.tsv next to the parts.</para>
/// <para>Shields (2026-12-03) also lean as DS3's do and keep their DS2 node offsets (see <see cref="Frame"/>); parts built
/// before take the step from their old turn ("unleaned" in ds2-weapon-frames.tsv).</para>
/// </summary>
public static class Ds2WeaponDummies
{
    public static int Run(string[] args)
    {
        var ds2 = ParamStore.LoadDs2(ExtractDs2.DefaultGame, Ds2Collision.DefaultData);
        string Rules(string f) => Path.Combine(AppContext.BaseDirectory, "Rules", f);
        var models = File.ReadLines(Rules("ds2-weapon-models.tsv")).Where(l => l.Length > 0 && !l.StartsWith('#')).Select(l => l.Split('\t'))
            .ToDictionary(c => (c[0], int.Parse(c[1])), c => int.Parse(c[2]));
        // DS3 model -> its DS2 source binder (for the business-end dummy of the orientation rule)
        var sourceOf = models.GroupBy(kv => kv.Value).ToDictionary(g => g.Key, g => g.First().Key);
        string Ds2Source((string Kind, int Id) k) => Path.Combine(Ds2Collision.DefaultData, "model", "parts", k.Kind, (k.Kind == "weapon" ? "wp_" : "sd_") + k.Id.ToString("0000") + "_m.bnd");
        var types = File.ReadLines(Rules("ds2-weapon-types.tsv")).Where(l => l.Length > 0 && !l.StartsWith('#')).Select(l => l.Split('\t'))
            .Select(c => (From: int.Parse(c[0]), To: int.Parse(c[1]), Template: int.Parse(c[2]))).ToList();
        string vanilla = File.Exists(Path.Combine(Program.DataDir, "Data0.bdt")) ? Path.Combine(Program.DataDir, "Data0.bdt") : Path.Combine(Program.DefaultDs3Root, "Data0.bdt");
        var reg = SoulsFormats.Cryptography.RegulationDecryptor.DecryptDS3Regulation(vanilla);
        var ew = PARAM.Read(reg.Files.First(f => f.Name.Contains("EquipParamWeapon")).Bytes);
        ew.ApplyParamdef(PARAMDEF.XmlDeserialize(@"C:\Modding\BonfireCollection\tools\smithbox\Assets\PARAM\DS3\Defs\EquipParamWeapon.xml"));

        // DS3 model -> template DS3 model (first DS2 weapon using it decides)
        var templateOf = new Dictionary<int, int>();
        var typeOf = new Dictionary<int, int>();
        // DS3 models whose template row is a paired weapon (isDualBlade: fists, twinblades ...). 2026-11-17: a template
        // part's file 201 alone is no sign of it: DS3 swords, katanas, greatswords and curved swords carry their sheath
        // there (wp_a_0201/0500/0602/0403 _1), so DS2 swords on those templates got an "empty left blade" they must not have.
        var dual = new HashSet<int>();
        // DS3 models whose template is a fist or claw (wepmotionCategory 42: Caestus, Claw ...), see FistFrameName
        var fistClass = new HashSet<int>();
        // 2026-12-03 (visualpass batch J: Blue Flame played the R2 cast with no spell): a casting hybrid (its behaviour
        // template, Rules\ds2-weapon-behaviour.tsv, is on a DS3 casting category) casts from the catalyst dummies 180-185
        // (181 = where the spell leaves), which only the casting template's part carries: its dummies come from that part
        // (Cleric's Candlestick wp_a_0216, Heysel Pick wp_a_0822, Golden Ritual Spear wp_a_1312), not the class template's
        var behaviours = File.Exists(Rules("ds2-weapon-behaviour.tsv"))
            ? File.ReadLines(Rules("ds2-weapon-behaviour.tsv")).Where(l => l.Length > 0 && !l.StartsWith('#')).Select(l => l.Split('\t'))
                .Select(c => (From: int.Parse(c[0]), To: int.Parse(c[1]), Template: int.Parse(c[2]))).ToList()
            : [];
        foreach (var r in ds2.Params["WeaponParam"].Rows.OrderBy(r => r.ID))
        {
            int model = Convert.ToInt32(r["weaponModelId"]!.Value), type = Convert.ToInt32(r["weaponTypeId"]!.Value);
            string kind = type is >= 410 and <= 469 or >= 580 and <= 589 ? "shield" : "weapon";
            if (!models.TryGetValue((kind, model), out int ds3)) continue;
            var bt = behaviours.FirstOrDefault(x => type >= x.From && type <= x.To);
            var castRow = kind == "weapon" && bt.Template != 0 && ew.Rows.FirstOrDefault(x => x.ID == bt.Template) is { } cr
                && Ds2WeaponParams.Ds3CastCategories.Contains(Convert.ToInt32(cr["spAtkCategory"]!.Value)) ? cr : null;
            // the first DS2 weapon using a model decides, except that a casting hybrid's own row wins over an earlier row of
            // another type on the same model (Blue Flame's model 1280 is first used by a type-140 row)
            if (templateOf.ContainsKey(ds3) && castRow == null) continue;
            typeOf[ds3] = type;
            dual.Remove(ds3); fistClass.Remove(ds3);
            var t = types.FirstOrDefault(x => type >= x.From && type <= x.To);
            var row = castRow ?? (t.Template == 0 ? null : ew.Rows.FirstOrDefault(x => x.ID == t.Template));
            if (row != null)
            {
                templateOf[ds3] = Convert.ToInt32(row["equipModelId"]!.Value);
                if (Convert.ToInt32(row["isDualBlade"]!.Value) != 0) dual.Add(ds3);
                if (Convert.ToInt32(row["wepmotionCategory"]!.Value) == 42) fistClass.Add(ds3);
            }
        }

        // template model -> its right-hand FLVER (200) and, for DS3's paired weapons (isDualBlade: twinblades, twinaxes ...),
        // its left-hand FLVER (201)
        var cache = new Dictionary<int, (FLVER2? Right, FLVER2? Left)>();
        (FLVER2? Right, FLVER2? Left) Template(int m)
        {
            if (cache.TryGetValue(m, out var f)) return f;
            string p = Path.Combine(Program.DataDir, "parts", $"wp_a_{m:0000}.partsbnd.dcx");
            if (!File.Exists(p)) return cache[m] = (null, null);
            var b = BND4.Read(p);
            return cache[m] = (FLVER2.Read(b.Files.First(x => x.ID == 200).Bytes), b.Files.FirstOrDefault(x => x.ID == 201) is { } l ? FLVER2.Read(l.Bytes) : null);
        }
        int done = 0, skipped = 0, turned = 0, paired = 0;
        // ds2-weapon-frames.tsv (written next to the parts): each part's DS2 frame, its turn into DS3's and what it was
        var report = new List<string> { "# ds2-weapon-dummies: DS2 frame -> DS3 per part (see Frame)", "part\tkind\tds2Model\tds2Type\ttemplateModel\tds2Frame\ttarget\tds2NodeTurn\tbefore" };
        var unsure = new List<string>();
        var leanOf = new Dictionary<int, (Matrix4x4 Map, string Frame)>();
        foreach (var (ds3, tm) in templateOf)
        {
            var (t, tLeft) = Template(tm);
            if (!dual.Contains(ds3)) tLeft = null;   // a sheath, not a left blade
            if (t == null) { skipped++; continue; }
            foreach (string suffix in new[] { "", "_l" })
            {
                string path = Path.Combine(Program.BuildDir, "parts", $"wp_a_{ds3:0000}{suffix}.partsbnd.dcx");
                if (!File.Exists(path)) continue;
                var bnd = BND4.Read(path);
                var file = bnd.Files.First(x => x.ID == 200);
                var fl = FLVER2.Read(file.Bytes);
                (string Kind, int Id) src = sourceOf[ds3];
                string? srcPath = Ds2Source(src);
                var source = ConvertedSource(srcPath);
                // whips (DS2 types 70-79) are left as they are: their chain is not a rigid head-and-handle (checked in game first)
                bool whip = typeOf.TryGetValue(ds3, out int wt) && wt is >= 70 and <= 79;
                bool shield = src.Kind == "shield";
                // DS2's frame -> DS3's (see Frame), with the staff rule's 180-degree head turn on top when the DS2 business end
                // would still lie on the other side of the grip from the template's tip
                var target = Matrix4x4.Identity; string frame = whip ? "whip" : "-";
                if (!whip && source != null)
                {
                    (target, frame) = Frame(source, shield, typeOf.TryGetValue(ds3, out int st) && st is >= 460 and <= 469);
                    if (!shield && HeadOpposite(t, source, target)) { target *= R180X; frame += "+head"; }
                    // a skinned part's bones turn with it (MapGeometry); one posed more than slightly is turned too, as DS3
                    // never poses DS2's bones (see NearlyUnrotatedBones), but its bind pose no longer matches its bones' frames
                    if (fl.Meshes.Any(m => m.Dynamic != 0) && !NearlyUnrotatedBones(fl) && suffix == "")
                        unsure.Add($"wp_a_{ds3:0000} ({src.Kind} {src.Id}): skinned with posed bones (over 3 degrees), turned with its vertices");
                }
                // a static DS2 mesh is drawn through its node's rotation (DS2 builds some models on their side and stands them
                // up by it: Butcher's Knife wp_2090, node 0 turned -90 degrees about Y, its header box the turned one), while
                // the part takes the template's unturned nodes: each mesh's vertices go through their DS2 node's rotation first
                var nodeTurn = Enumerable.Range(0, fl.Meshes.Count).Select(i => source != null && i < source.Meshes.Count ? NodeRotation(source, source.Meshes[i]) : Matrix4x4.Identity).ToArray();
                // 2026-12-03 (everyitem ds3-shieldgrip, Michael: "the hand seems to glitch through some of the shields in ds3"):
                // a DS2 shield whose stored header bounds are its vertices moved by their node (14 of the 84 sd_ models: Manikin
                // sd_1070 node T(0, -0.085, -0.036), Magic sd_1130 (0, 0, -0.036), Drangleic / Vessel sd_1230 / 1320
                // (0, -0.105, -0.080), Wicked Eye sd_1750 (0, 0, -0.110) ...) is drawn there by DS2; only the node's rotation
                // was taken (the template's node replaces DS2's and is reset below), so these plates sat 3.6-11 cm nearer the
                // grip, into the forearm. Shields take the node's whole transform when the header says so (as GearPort's DS3 ->
                // DS2 models since 2cd7c67); weapons keep the rotation alone (run 22: DS2 dagger / twinblade nodes 0.9 m off).
                var before = nodeTurn;
                if (shield && source != null && HeaderInNodeSpace(source))
                    nodeTurn = Enumerable.Range(0, fl.Meshes.Count).Select(i => i < source.Meshes.Count ? NodeTransform(source, source.Meshes[i]) : Matrix4x4.Identity).ToArray();
                // the lean, per model: the class lean unless less of it keeps more of the plate out of DS3's forearm
                // (see ChooseLean; Pate's Shield's wrist bracket)
                if (shield && !whip && source != null)
                {
                    if (!leanOf.TryGetValue(ds3, out var chosen)) leanOf[ds3] = chosen = ChooseLean(source, nodeTurn, typeOf.TryGetValue(ds3, out int gt) && gt is >= 460 and <= 469);
                    (target, frame) = chosen;
                    // no lean qualifies: the part stays as it was built (node rotation only, flat), so nothing gets deeper
                    if (frame.StartsWith("shield (kept")) nodeTurn = before;
                }
                // the part as it stands: DS2's own vertices (first run, and the live parts before 2026-11-17), the old staff
                // rule's half turn, already the target (a rerun), or a shield as built before 2026-12-03 (node rotation and the
                // quarter turn only: "unleaned"), judged on the vertices
                var oldShield = shield && source != null ? Frame(source, true, false, lean: false).Map : (Matrix4x4?)null;
                var current = Current(fl, source, nodeTurn, target, oldShield is { } os ? i => before[i] * os : null);
                if (current is "none" or "head")
                {
                    var was = current == "head" ? R180X : Matrix4x4.Identity;
                    MapGeometry(fl, i => Matrix4x4.Transpose(was) * nodeTurn[i] * target, Matrix4x4.Transpose(was) * target);
                    if (suffix == "") turned++;
                }
                else if (current == "unleaned" && oldShield is { } old)
                {
                    // back to DS2's own vertices through the old map, then the new one
                    Matrix4x4 Undo(Matrix4x4 m) => Matrix4x4.Invert(m, out var inv) ? inv : Matrix4x4.Identity;
                    MapGeometry(fl, i => Undo(before[i] * old) * nodeTurn[i] * target, Undo(old) * target);
                    if (suffix == "") turned++;
                }
                else if (current == null && suffix == "" && fl.Meshes.Any(m => m.Vertices.Count > 0))
                    unsure.Add($"wp_a_{ds3:0000} ({src.Kind} {src.Id}): matches no known turn of its DS2 source, left as it is");
                bool stood = nodeTurn.Any(n => !Same(n, Matrix4x4.Identity));
                if (suffix == "") report.Add($"wp_a_{ds3:0000}\t{src.Kind}\t{src.Id}\t{(typeOf.TryGetValue(ds3, out int ty0) ? ty0 : -1)}\t{tm}\t{frame}\t{MapName(target)}\t{(stood ? "node-turned " + string.Join(",", nodeTurn.Select(MapName).Distinct()) : "-")}\t{current ?? "?"}");
                // fists and claws (2026-11-17, Michael: "the bone fists should look like they're being worn"): DS2's fist
                // frame (see Frame); their dummies and left hand below
                bool fist = fistClass.Contains(ds3) && fl.Meshes.All(m => m.Dynamic == 0) && frame == FistFrameName;
                // blade lengths along -Y from the grip: template = its farthest dummy, DS2 = trail tip 161 / model end. The first
                // run reads 161 off the part (ds2-weapons keeps DS2's dummies, turned with the part above); a rerun, after the
                // template's dummies replaced it, reads it from the DS2 source turned the same way, so a rerun places the
                // dummies as the first run did.
                float tLen = BladeLength(t);
                float? tipY = fl.Dummies.FirstOrDefault(d => d.ReferenceID == 161)?.Position.Y;
                if (tipY == null && source?.Dummies.FirstOrDefault(d => d.ReferenceID == 161) is { } s161) tipY = Vector3.Transform(s161.Position, target).Y;
                float dLen = tipY is float ty && ty < -0.05f ? -ty : -fl.Header.BoundingBoxMin.Y;
                if (dLen < 0.05f) dLen = fl.Header.BoundingBoxMax.Y;   // modelled pointing +Y
                float k = tLen > 0.05f && dLen > 0.05f ? dLen / tLen : 1;
                // skinned DS2 weapons (whips, flails) keep their own bones: the dummies then hang off the root
                bool skinned = fl.Meshes.Any(m => m.Dynamic != 0);
                if (!skinned)
                {
                    var root = fl.Nodes[0];
                    fl.Nodes = t.Nodes.Select(n => new FLVER.Node(n)).ToList();
                    fl.Nodes[0].Name = root.Name;
                }
                // a fist's or claw's dummies run forward from the knuckles (-X), not along the grip: stretched along -X
                // from the template's reach to the part's
                float kx = fist ? ReachX(fl) / Math.Max(0.01f, ReachX(t)) : 1;
                Vector3 Place(FLVER.Dummy d) => fist ? StretchX(d.Position, kx) : Stretch(d, tLen, k);
                fl.Dummies = t.Dummies.Select(d => new FLVER.Dummy
                {
                    ReferenceID = d.ReferenceID, Position = Place(d),
                    Forward = d.Forward, Upward = d.Upward, UseUpwardVector = d.UseUpwardVector, Color = d.Color,
                    ParentBoneIndex = skinned ? (short)0 : d.ParentBoneIndex, AttachBoneIndex = skinned ? (short)-1 : d.AttachBoneIndex, Flag1 = d.Flag1, Unk30 = d.Unk30, Unk34 = d.Unk34,
                }).ToList();
                // staves (2026-11-17): DS3 glows and casts at the catalyst's head dummy 181 (DS3 staves: 5-20 cm inside the
                // head end) with 185 0.3-1.3 m beyond it. A DS2 staff's head is where DS2 casts, its point 200, which is not
                // always the model's end (Witchtree Branch: 0.54 of 1.05), so 181 goes on DS2's 200 and 185 keeps the
                // template's distance past it; the hit dummies stay stretched along the whole staff.
                if (t.Dummies.FirstOrDefault(d => d.ReferenceID == 181) is { } t181 && t181.Position.Y < -0.05f && Cast200(srcPath) is Vector3 c200)
                {
                    var cast = Vector3.Transform(c200, target);
                    if (cast.Y < -0.05f)
                        foreach (var d in fl.Dummies)
                            if (d.ReferenceID == 181) d.Position = cast;
                            else if (d.ReferenceID == 185 && t.Dummies.FirstOrDefault(x => x.ReferenceID == 185) is { } t185)
                                d.Position = new Vector3(cast.X, cast.Y + t185.Position.Y - t181.Position.Y, cast.Z);
                }
                if (!skinned) foreach (var m in fl.Meshes) m.NodeIndex = 0;
                // ds2-weapons' run-22 rule (a static mesh's node translated far off the grip draws the weapon away from the
                // hand) again after the template's nodes came in: the greatshield template wp_a_2201 carries its root at
                // (-2.21, 1.20, 0.61), which put DS2 greatshields (wp_a_5656-5658) 2.6 m off the hand; the built parts had it
                // cleared outside this step (2026-11-17: a rebuild from HEAD brought it back).
                // 2026-11-18 (everyitem or2-m002: Twin Dragon Greatshield 56490000 held 45 degrees low across the leg in guard):
                // DS3 draws a static mesh through its node's whole transform, rotation too, and the template's root node turns
                // the template's own vertices into the hand's frame (wp_a_2201: R(-1.14, 1.64, -0.28), its vertices lie 2.5 m
                // off and askew until turned). The DS2 vertices are already in the hand's frame (Frame above), so the mesh node
                // they hang on is reset to no turn and no offset: the 17 DS2 greatshields on wp_a_2201 had their long edge
                // turned toward the leg, and the parts on Rapier wp_a_0300 / wp_a_0920 (a quarter about the grip), wp_a_0406
                // (5 degrees) and wp_a_0811 (2 cm) were off by those templates' own turns. The dummies hang on other, unturned
                // nodes (Model_Dmy, Dummy_SFX, Dummy_Plan) and stay as the template has them.
                if (!skinned && fl.Nodes.Count > 0) { fl.Nodes[0].Translation = Vector3.Zero; fl.Nodes[0].Rotation = Vector3.Zero; }
                if (fist) Bounds(fl);
                file.Bytes = fl.Write();
                // paired template (DS2 twinblades on Sellsword Twinblades, 2026-11-17): DS3 draws file 201 in the left hand
                // and its moveset hits with that blade's dummies. A DS2 twinblade is one double-ended model held in the
                // middle (right hand, file 200), so the left blade is drawn as nothing (one zero-area triangle) and carries
                // the template's left-blade dummies stretched like the right ones: the left-hand swings still hit and
                // trail. A part whose template is no longer paired loses its 201.
                bnd.Files.RemoveAll(x => x.ID == 201);
                if (tLeft != null)
                {
                    // a fist or claw is worn on both hands: the left one is the right one mirrored, as DS3's own (Caestus
                    // wp_a_1101_1 = wp_a_1101 with z -> -z); a twinblade's left blade stays empty (see above)
                    var left = fist ? MirrorLeft(fl, tLeft, kx) : EmptyLeft(fl, tLeft, tLen, k);
                    bnd.Files.Add(new BinderFile(file.Flags, 201, LeftName(file.Name), left.Write()));
                    bnd.Files.Sort((a, b) => a.ID.CompareTo(b.ID));
                    if (suffix == "") paired++;
                }
                bnd.Write(path);
            }
            done++;
        }
        Console.WriteLine($"DS3 weapon dummies on {done} DS2 weapon models ({skipped} without a template model file), {turned} turned from DS2's frame to DS3's, {paired} with a left model (paired template)");
        File.WriteAllLines(Path.Combine(Program.BuildDir, "parts", "ds2-weapon-frames.tsv"), report);
        foreach (var u in unsure) Console.WriteLine("  unsure: " + u);
        return 0;
    }

    /// <summary>The template's blade length along -Y: its farthest dummy, not counting an SFX dummy (180-189) more than 5 cm
    /// past the model's far end. 2026-11-17: DS3's catalysts carry 185 well past the head (Sorcerer's Staff wp_a_1306:
    /// model to -0.533, head dummy 181 at -0.485, 185 at -1.300); taking 185 as the blade end shrank every DS2 staff's
    /// dummies to 37% of its length, so the head dummy 181 (where the cast glows and the sorcery leaves) sat a hand's width
    /// off the grip and 185 on the head. Hit and trail dummies past a template's model (Pike) still count, as before.</summary>
    static float BladeLength(FLVER2 t)
    {
        var ys = t.Meshes.SelectMany(m => m.Vertices).Select(v => v.Position.Y).ToList();
        float end = ys.Count > 0 ? ys.Min() - 0.05f : float.MinValue;
        var on = t.Dummies.Where(d => d.ReferenceID is < 180 or > 189 || d.Position.Y >= end).ToList();
        return -(on.Count > 0 ? on : t.Dummies).Min(d => d.Position.Y);
    }

    /// <summary>A template dummy's position on the DS2 part: on the handle (+Y) as it is; along the blade (-Y) stretched by
    /// <paramref name="k"/>, except an SFX dummy (180-189) past the blade length <paramref name="tLen"/> (catalyst 185, see
    /// <see cref="BladeLength"/>), which moves with the blade's end and keeps its distance beyond the tip.</summary>
    static Vector3 Stretch(FLVER.Dummy d, float tLen, float k)
    {
        var p = d.Position;
        if (p.Y >= 0) return p;
        if (d.ReferenceID is >= 180 and <= 189 && -p.Y > tLen + 0.001f) return new Vector3(p.X, p.Y + tLen - tLen * k, p.Z);
        return new Vector3(p.X, p.Y * k, p.Z);
    }

    /// <summary>The left blade's binder name, like vanilla's: ...\WP_A_1600.flver -> ...\WP_A_1600_1.flver (_L parts:
    /// WP_A_1600_L.flver -> WP_A_1600_1_L.flver).</summary>
    static string LeftName(string right)
    {
        string dir = right[..(right.LastIndexOf('\\') + 1)], stem = Path.GetFileNameWithoutExtension(right.Replace('\\', '/'));
        return stem.EndsWith("_L", StringComparison.OrdinalIgnoreCase) ? $"{dir}{stem[..^2]}_1{stem[^2..]}.flver" : $"{dir}{stem}_1.flver";
    }

    /// <summary>An invisible left blade for a one-model weapon on a paired template: the part's materials and layouts, the
    /// template left blade's nodes and dummies (stretched by <paramref name="k"/> along -Y as the right ones), one mesh
    /// holding a single zero-area triangle at the grip.</summary>
    static FLVER2 EmptyLeft(FLVER2 right, FLVER2 tLeft, float tLen, float k)
    {
        var src = right.Meshes[0];
        var v = new FLVER.Vertex(src.Vertices[0]) { Position = Vector3.Zero };
        var mesh = new FLVER2.Mesh
        {
            Dynamic = 0, MaterialIndex = src.MaterialIndex, NodeIndex = 0, BoneIndices = new(), FaceSets = new(),
            VertexBuffers = src.VertexBuffers.Select(b => new FLVER2.VertexBuffer(b.LayoutIndex)).ToList(),
            Vertices = new() { v, new FLVER.Vertex(v), new FLVER.Vertex(v) },
        };
        if (src.Dynamic != 0)   // a skinned part's first layout carries bone data: the static one is the part's other layout
            mesh.VertexBuffers = new() { new FLVER2.VertexBuffer(right.Meshes.FirstOrDefault(m => m.Dynamic == 0)?.VertexBuffers[0].LayoutIndex ?? 0) };
        foreach (var x in mesh.Vertices) { x.BoneWeights = new FLVER.VertexBoneWeights(); x.BoneIndices = new FLVER.VertexBoneIndices(); }
        foreach (var fs in src.FaceSets) mesh.FaceSets.Add(new FLVER2.FaceSet(fs.Flags, false, fs.CullBackfaces, fs.Unk06, new List<int> { 0, 1, 2 }));
        var left = new FLVER2
        {
            Header = new FLVER2.FLVERHeader
            {
                BigEndian = right.Header.BigEndian, Version = right.Header.Version, Unicode = right.Header.Unicode, Unk4A = right.Header.Unk4A,
                Unk4C = right.Header.Unk4C, Unk5C = right.Header.Unk5C, Unk5D = right.Header.Unk5D, Unk68 = right.Header.Unk68,
                BoundingBoxMin = right.Header.BoundingBoxMin, BoundingBoxMax = right.Header.BoundingBoxMax,
            },
            Nodes = tLeft.Nodes.Select(n => new FLVER.Node(n)).ToList(),
            Dummies = tLeft.Dummies.Select(d => new FLVER.Dummy
            {
                ReferenceID = d.ReferenceID, Position = Stretch(d, tLen, k),
                Forward = d.Forward, Upward = d.Upward, UseUpwardVector = d.UseUpwardVector, Color = d.Color,
                ParentBoneIndex = d.ParentBoneIndex, AttachBoneIndex = d.AttachBoneIndex, Flag1 = d.Flag1, Unk30 = d.Unk30, Unk34 = d.Unk34,
            }).ToList(),
            GXLists = right.GXLists, Materials = right.Materials, BufferLayouts = right.BufferLayouts, Meshes = new() { mesh },
        };
        left.Nodes[0].Name = right.Nodes[0].Name + "_1";
        return left;
    }

    /// <summary>
    /// DS2's fist frame (the name <see cref="Frame"/> gives it) -> DS3's is (x, y, z) -> (z, -x, -y). DS2 hangs a weapon on the hand by its dummy 1; on
    /// swords, daggers ... it points forward -X with up +Y, on every fist and claw (wp_3400-3530, 5660, 6430, 6440) forward
    /// -Y with up -X, so those models are built a quarter turn about Z from the swords: knuckles and claws toward -Z, the
    /// grip across X, the back of the hand toward -Y. DS3's fists lie knuckles and claws toward -X, the grip along Y and
    /// the back of the hand toward -Z (Caestus wp_a_1101, Claw wp_a_1100). Observed: DSR's Caestus WP_A_1000 is DS2's
    /// wp_3500 vertex for vertex under this map, DS3's Manikin Claws wp_a_1102 has DS2 wp_3430's extents under it.
    /// 2026-11-17 (everyitem, Bone Fist 41770000 / Claws / Malformed Claws held "as an object"): the DS2 fists and claws
    /// had been copied as they were, so in DS3 their knuckles faced the back of the hand and the claws stuck out of it
    /// sideways, in one hand only.
    /// </summary>
    const string FistFrameName = "-Y/-X";

    /// <summary>
    /// DS2's frame -> DS3's for one DS2 model, as a rotation (row-vector matrix: v' = v * M), and the DS2 frame's name.
    /// <para>DS2 hangs a weapon on the hand by its dummy 1, and builds each model around it: on swords, daggers, axes,
    /// spears, chimes and bows it points forward -X with up +Y (blade toward -Y, edge across Z), on fists and claws forward
    /// -Y with up -X (above), on staves and greatbows forward +X with up -Y (head toward +Y) ... DS3 and DSR build every
    /// weapon one way: grip along Y, blade toward -Y, edge and knuckles across X (dagger wp_a_0200 wide across X). So DS2's
    /// dummy 1 is brought onto the sword frame (forward -X, up +Y, snapped to the nearest axes) and the sword frame turned a
    /// quarter about Y, (x, y, z) -> (z, y, -x). Observed (2026-11-17, every DS1 model DS2 reuses): DSR's vanilla part is
    /// DS2's vertex for vertex under this map for daggers, swords, greatswords, katanas, axes, halberds, hammers, bows
    /// (sword frame: Dagger WP_A_0100, Broadsword 0301, Claymore 0602, Uchigatana 0502, Battle Axe 0700, Halberd 0802,
    /// Short Bow 1300; bow frame +X/-Y: Composite Bow 1401, Black Bow 1402; fists: Caestus 1000). Two DS1 reuses differ
    /// by a half turn about the grip (Rapier 0300: round; Sorcerer's Catalyst 0910 against DS2's Sorcerer's Staff, which
    /// faces its head the other way): the rule is kept for them. In game (everyitem mc04-m001): the unturned DS2
    /// Butcher's Knife showed the flat of the cleaver where a DS3 axe is edge-on.</para>
    /// <para>Shields hang on dummy 1 another way (it points along the arm, +Z, up +X on small and medium shields, -X on
    /// greatshields, and the shapes follow neither): DS2 builds every shield face toward -Z with its long end toward -Y,
    /// DS3 face toward -Z with its long end toward -X (Kite Shield wp_a_2011 -0.46 / +0.35, greatshields 2101-2130), so
    /// unturned DS2 kite shields and greatshields were held sideways in DS3's guard (everyitem v011). Shields turn a
    /// quarter about Z, (x, y, z) -> (y, -x, z): long end to -X, face kept.</para>
    /// <para>Then the plate leans as DS3's do (2026-12-03, everyitem ds3-shieldgrip: "the hand seems to glitch through
    /// some of the shields"). DS3 builds its shields with the face turned about the grip's Y so the plate runs away from the
    /// forearm toward the elbow (-X): the plate normal leans toward +X by a median 17.4 degrees over DS3's 47 shields
    /// (Kite Shield wp_a_2012, the medium template: 17.7) and 20.0 over its 15 greatshields; DSR's shields, which DS3 ships
    /// unchanged (Plank Shield), 11 and 19. Every DS2 shield stands flat in DS2's frame (normal within 2 degrees of -Z, all
    /// 84), so after the quarter turn its plate lay along the forearm 5 cm off the grip, where DS3's c0000 forearm reaches
    /// 5.5-6 cm toward the face at idle: 44 of the 74 ports DS3 items use cut into it (up to 38 mm; vanilla 2 of 66, DSR
    /// ports 0 of 17), and on 9 the forearm or hand stood in front of the face (with the node offsets below; after: 4 and 0).
    /// The lean (about Y through the grip, the origin) is DS3's class median, <see cref="ShieldLean"/> /
    /// <see cref="GreatshieldLean"/>: the elbow end moves out, the grip stays in the fist. GearPort's DS3 -> DS2 greatshield
    /// stand-up (3c5ed8f) is the inverse case.</para>
    /// </summary>
    static (Matrix4x4 Map, string Frame) Frame(FLVER2 source, bool shield, bool great = false, bool lean = true, float? degrees = null)
    {
        if (shield)
        {
            var quarter = Rows(new(0, -1, 0), new(1, 0, 0), new(0, 0, 1));
            if (!lean) return (quarter, "shield");
            float deg = degrees ?? (great ? GreatshieldLean : ShieldLean);
            float a = deg * MathF.PI / 180f;
            // about Y: (x, z) -> (x cos a - z sin a, x sin a + z cos a), so the face normal (0, 0, -1) -> (sin a, 0, -cos a)
            var leaned = Rows(new(MathF.Cos(a), 0, MathF.Sin(a)), new(0, 1, 0), new(-MathF.Sin(a), 0, MathF.Cos(a)));
            return (quarter * leaned, $"shield+lean{deg:0.##}");
        }
        var d = source.Dummies.FirstOrDefault(x => x.ReferenceID == 1);
        if (d == null) return (SwordToDs3, "none(sword)");
        Vector3 f = Snap(d.Forward), u = Snap(d.Upward);
        if (MathF.Abs(Vector3.Dot(f, u)) > 0.5f) return (SwordToDs3, "degenerate(sword)");
        var s = Vector3.Cross(f, u);
        // DS2 point -> sword frame: (-(v.f), v.u, -(v.s)); the matrix rows are the images of x, y, z
        var toSword = Rows(new(-f.X, u.X, -s.X), new(-f.Y, u.Y, -s.Y), new(-f.Z, u.Z, -s.Z));
        return (toSword * SwordToDs3, $"{Ax(d.Forward)}/{Ax(d.Upward)}");
    }

    /// <summary>DS3's plate lean in degrees (see <see cref="Frame"/>): the median over DS3's own shields (wepmotionCategory 48)
    /// and greatshields (47), measured as GearPort's shield-frame --plane on the vanilla parts.</summary>
    const float ShieldLean = 17f, GreatshieldLean = 20f;

    /// <summary>
    /// A DS2 shield's lean (2026-12-03, ds3-shieldgrip follow-up: the class lean put Pate's Shield's wrist bracket 23 mm into
    /// DS3's forearm, where the flat part had been clear): the class lean (<see cref="ShieldLean"/> / <see cref="GreatshieldLean"/>)
    /// and 7/8 .. none of it are each tried on the model as it will be drawn (DS2 node map, quarter turn, lean). A candidate
    /// must be no deeper (+0.5 mm) than the part as built before 2026-12-03 in any pose of the skin; of those, the least
    /// worst-pose depth wins, the larger lean on a tie; none qualifying keeps the old placement. Intrusion: the deepest point of the model's
    /// triangles (sampled every 6 mm) behind DS3's c0000 bare forearm skin at idle, Rules\ds3-forearm-skin.tsv (1156 forearm /
    /// hand / finger points with normals in the left weapon frame, from queue\ds3-shieldgrip's check: fc_m_0000 #09#/#10#/#11#
    /// skinned to a000_000000).
    /// </summary>
    static (Matrix4x4 Map, string Frame) ChooseLean(FLVER2 source, Matrix4x4[] nodeMap, bool great)
    {
        float full = great ? GreatshieldLean : ShieldLean;
        int poses = ForearmSkins.Value.Count;
        float[] Depths(Matrix4x4[] nodes, Matrix4x4 map) => ForearmSkins.Value.Select(s => ForearmIntrusion(source, nodes, map, s)).ToArray();
        // the part as built before 2026-12-03 (node rotation only, quarter turn, flat): no pose may come out deeper than that
        var oldNodes = source.Meshes.Select(m => NodeRotation(source, m)).ToArray();
        var old = Depths(oldNodes, Frame(source, true, great, lean: false).Map);
        var tried = new[] { 1f, 0.875f, 0.75f, 0.625f, 0.5f, 0.375f, 0.25f, 0.125f, 0f }.Select(f =>
        {
            var (map, frame) = Frame(source, true, great, degrees: full * f);
            var d = Depths(nodeMap, map);
            return (map, frame, d, worst: d.Max(), ok: Enumerable.Range(0, poses).All(i => d[i] <= Math.Max(old[i], 0.0005f) + 0.0005f));
        }).ToList();
        string Mm(float[] d) => string.Join("/", d.Select(x => $"{x * 1000:0}"));
        var fine = tried.Where(x => x.ok).ToList();
        if (fine.Count == 0)
            // every lean (with the node offset) is deeper than the old part somewhere: keep the old part's own placement
            return (Frame(source, true, great, lean: false).Map, $"shield (kept as before: every lean deeper somewhere; old {Mm(old)} mm)");
        float least = fine.Min(x => x.worst);
        var pick = fine.First(x => x.worst <= least + 0.0005f);
        return (pick.map, pick.frame + (pick.worst > 0 ? $" (forearm {Mm(pick.d)} mm, before {Mm(old)})" : ""));
    }

    /// <summary>The skin of Rules\ds3-forearm-skin.tsv, one list per pose (idle, and the wrist bent -20 / -10 / +20 degrees).</summary>
    static readonly Lazy<List<List<(Vector3 P, Vector3 N, bool Forearm)>>> ForearmSkins = new(() =>
        File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Rules", "ds3-forearm-skin.tsv")).Where(l => l.Length > 0 && !l.StartsWith('#'))
            .Select(l => l.Split('\t'))
            .GroupBy(c => c.Length > 7 ? c[7] : "idle")
            .Select(g => g.Select(c => { var f = c.Take(6).Select(x => float.Parse(x, System.Globalization.CultureInfo.InvariantCulture)).ToArray(); return (new Vector3(f[0], f[1], f[2]), new Vector3(f[3], f[4], f[5]), c.Length < 7 || c[6] == "forearm"); }).ToList())
            .ToList());

    /// <summary>The worst over the skin's poses of <see cref="ForearmIntrusion(FLVER2, Matrix4x4[], Matrix4x4, List{ValueTuple{Vector3, Vector3, bool}})"/>.</summary>
    static float ForearmIntrusion(FLVER2 source, Matrix4x4[] nodeMap, Matrix4x4 map) =>
        ForearmSkins.Value.Max(skin => ForearmIntrusion(source, nodeMap, map, skin));

    /// <summary>The deepest point (m) of the source's static triangles, each mesh through nodeMap[i] * map, behind the nearest
    /// skin point (within 4 cm) when that point is the forearm's (the hand closes round the grip in every shield, DS3's own
    /// too); 0 when clear.</summary>
    static float ForearmIntrusion(FLVER2 source, Matrix4x4[] nodeMap, Matrix4x4 map, List<(Vector3 P, Vector3 N, bool Forearm)> skin)
    {
        var lo = skin.Aggregate(new Vector3(float.MaxValue), (a, s) => Vector3.Min(a, s.P)) - new Vector3(0.04f);
        var hi = skin.Aggregate(new Vector3(float.MinValue), (a, s) => Vector3.Max(a, s.P)) + new Vector3(0.04f);
        float deepest = 0;
        for (int mi = 0; mi < source.Meshes.Count; mi++)
        {
            var mesh = source.Meshes[mi];
            if (mesh.Dynamic != 0 || mesh.FaceSets.Count == 0) continue;
            var m = (mi < nodeMap.Length ? nodeMap[mi] : Matrix4x4.Identity) * map;
            var pos = mesh.Vertices.Select(v => Vector3.Transform(v.Position, m)).ToArray();
            var fs = mesh.FaceSets.FirstOrDefault(f => f.Flags == FLVER2.FaceSet.FSFlags.None) ?? mesh.FaceSets[0];
            var idx = fs.Triangulate(allowPrimitiveRestarts: true, includeDegenerateFaces: false);
            for (int t = 0; t + 2 < idx.Count; t += 3)
            {
                Vector3 a = pos[idx[t]], b = pos[idx[t + 1]], c = pos[idx[t + 2]];
                var tmin = Vector3.Min(a, Vector3.Min(b, c)); var tmax = Vector3.Max(a, Vector3.Max(b, c));
                if (tmax.X < lo.X || tmax.Y < lo.Y || tmax.Z < lo.Z || tmin.X > hi.X || tmin.Y > hi.Y || tmin.Z > hi.Z) continue;
                float len = MathF.Max(Vector3.Distance(a, b), MathF.Max(Vector3.Distance(b, c), Vector3.Distance(a, c)));
                int n = Math.Clamp((int)MathF.Ceiling(len / 0.006f), 1, 200);
                for (int i = 0; i <= n; i++)
                    for (int j = 0; j <= n - i; j++)
                    {
                        var p = a + (float)i / n * (b - a) + (float)j / n * (c - a);
                        if (p.X < lo.X || p.Y < lo.Y || p.Z < lo.Z || p.X > hi.X || p.Y > hi.Y || p.Z > hi.Z) continue;
                        float best = 0.04f * 0.04f; int k = -1;
                        for (int s = 0; s < skin.Count; s++) { float d = Vector3.DistanceSquared(p, skin[s].P); if (d < best) { best = d; k = s; } }
                        if (k < 0 || !skin[k].Forearm) continue;
                        float depth = -Vector3.Dot(p - skin[k].P, skin[k].N);
                        if (depth > deepest) deepest = depth;
                    }
            }
        }
        return deepest;
    }

    /// <summary>DS2's sword frame -> DS3's: (x, y, z) -> (z, y, -x).</summary>
    static readonly Matrix4x4 SwordToDs3 = Rows(new(0, 0, -1), new(0, 1, 0), new(1, 0, 0));

    /// <summary>180 degrees about X: (x, y, z) -> (x, -y, -z), the staff rule's head turn.</summary>
    static readonly Matrix4x4 R180X = Rows(new(1, 0, 0), new(0, -1, 0), new(0, 0, -1));

    /// <summary>A rotation from the images of the X, Y and Z axes.</summary>
    static Matrix4x4 Rows(Vector3 x, Vector3 y, Vector3 z) => new(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, 0, 0, 0, 1);

    static Vector3 Snap(Vector3 v) { var a = Vector3.Abs(v); return a.X >= a.Y && a.X >= a.Z ? new(MathF.Sign(v.X), 0, 0) : a.Y >= a.Z ? new(0, MathF.Sign(v.Y), 0) : new(0, 0, MathF.Sign(v.Z)); }

    static string Ax(Vector3 v) { var s = Snap(v); return (s.X + s.Y + s.Z < 0 ? "-" : "+") + (s.X != 0 ? "X" : s.Y != 0 ? "Y" : "Z"); }

    static bool Same(Matrix4x4 a, Matrix4x4 b) =>
        MathF.Abs(a.M11 - b.M11) + MathF.Abs(a.M12 - b.M12) + MathF.Abs(a.M13 - b.M13) + MathF.Abs(a.M21 - b.M21) + MathF.Abs(a.M22 - b.M22)
        + MathF.Abs(a.M23 - b.M23) + MathF.Abs(a.M31 - b.M31) + MathF.Abs(a.M32 - b.M32) + MathF.Abs(a.M33 - b.M33) < 1e-3f;

    /// <summary>A map as "(x', y', z')" in the source's coordinates, e.g. (z, y, -x).</summary>
    static string MapName(Matrix4x4 m)
    {
        static string C(float a, float b, float c) => a > 0.5f ? "x" : a < -0.5f ? "-x" : b > 0.5f ? "y" : b < -0.5f ? "-y" : c > 0.5f ? "z" : c < -0.5f ? "-z" : "?";
        return $"({C(m.M11, m.M21, m.M31)}, {C(m.M12, m.M22, m.M32)}, {C(m.M13, m.M23, m.M33)})";
    }

    /// <summary>True when the template points its tip 100 along Y (5 cm or more) and the DS2 business end (cast point 200,
    /// else trail tip 161, 5 cm or more off the grip in the source) lands on the other side of the grip under
    /// <paramref name="map"/>: the staff rule (71be2a3, 077f721; Michael, run 22: "the upside down staffs is unique to ds2
    /// staffs in ds3"), now on the frame-turned model.</summary>
    static bool HeadOpposite(FLVER2 template, FLVER2 source, Matrix4x4 map)
    {
        var tip = template.Dummies.FirstOrDefault(d => d.ReferenceID == 100);
        if (tip == null || MathF.Abs(tip.Position.Y) < 0.05f) return false;
        var end = source.Dummies.FirstOrDefault(x => x.ReferenceID == 200 && MathF.Abs(x.Position.Y) > 0.05f)
                  ?? source.Dummies.FirstOrDefault(x => x.ReferenceID == 161 && MathF.Abs(x.Position.Y) > 0.05f);
        if (end == null) return false;
        float y = Vector3.Transform(end.Position, map).Y;
        return MathF.Abs(y) > 0.02f && MathF.Sign(y) != MathF.Sign(tip.Position.Y);
    }

    /// <summary>How the part's vertices stand against the DS2 source's (every vertex of every mesh, within 1 mm): "none"
    /// (as DS2 stores them), "head" (the old staff rule's half turn about X), "target" (each mesh through its node turn and
    /// <paramref name="target"/>), or null when none fits.</summary>
    static string? Current(FLVER2 part, FLVER2? source, Matrix4x4[] nodeTurn, Matrix4x4 target, Func<int, Matrix4x4>? unleaned = null)
    {
        if (source == null || part.Meshes.Count != source.Meshes.Count || part.Meshes.All(m => m.Vertices.Count == 0)) return null;
        bool Fits(Func<int, Matrix4x4> map)
        {
            for (int m = 0; m < part.Meshes.Count; m++)
            {
                var pv = part.Meshes[m].Vertices; var sv = source.Meshes[m].Vertices;
                if (pv.Count != sv.Count) return false;
                var c = map(m);
                for (int i = 0; i < pv.Count; i++) if (Vector3.Distance(pv[i].Position, Vector3.Transform(sv[i].Position, c)) > 1e-3f) return false;
            }
            return true;
        }
        return Fits(m => nodeTurn[m] * target) ? "target" : Fits(_ => Matrix4x4.Identity) ? "none" : Fits(_ => R180X) ? "head"
            : unleaned != null && Fits(unleaned) ? "unleaned" : null;
    }

    /// <summary>True when the DS2 model's stored header bounds are its static vertices moved by their mesh node's whole world
    /// transform (within 2 mm), and the raw vertices are not: DS2 draws such a model through its nodes (14 of 84 sd_ models;
    /// the other 65 have identity nodes, Loyce's sd_1290 / 1295 a quarter-turned one).</summary>
    static bool HeaderInNodeSpace(FLVER2 fl)
    {
        float Off(Func<FLVER2.Mesh, Matrix4x4> map)
        {
            var lo = new Vector3(float.MaxValue); var hi = new Vector3(float.MinValue);
            foreach (var m in fl.Meshes.Where(m => m.Dynamic == 0))
                foreach (var v in m.Vertices) { var q = Vector3.Transform(v.Position, map(m)); lo = Vector3.Min(lo, q); hi = Vector3.Max(hi, q); }
            return lo.X > hi.X ? float.MaxValue : Vector3.Distance(lo, fl.Header.BoundingBoxMin) + Vector3.Distance(hi, fl.Header.BoundingBoxMax);
        }
        return Off(m => NodeTransform(fl, m)) < 0.002f && Off(_ => Matrix4x4.Identity) >= 0.002f;
    }

    /// <summary>A static mesh's node world transform (its own and its parents', translation included); identity for a
    /// skinned mesh. Quarter turns are snapped as in <see cref="NodeRotation"/>.</summary>
    static Matrix4x4 NodeTransform(FLVER2 fl, FLVER2.Mesh mesh)
    {
        if (mesh.Dynamic != 0 || mesh.NodeIndex < 0 || mesh.NodeIndex >= fl.Nodes.Count) return Matrix4x4.Identity;
        var m = Matrix4x4.Identity;
        for (int i = mesh.NodeIndex, guard = 0; i >= 0 && i < fl.Nodes.Count && guard < 64; i = fl.Nodes[i].ParentIndex, guard++)
            m *= fl.Nodes[i].ComputeLocalTransform();
        var r = NodeRotation(fl, mesh);
        r.Translation = m.Translation;
        return r;
    }

    /// <summary>The rotation of a static mesh's node in the model (its own and its parents', without translation); a
    /// skinned mesh's vertices are already in the model's space: identity.</summary>
    static Matrix4x4 NodeRotation(FLVER2 fl, FLVER2.Mesh mesh)
    {
        if (mesh.Dynamic != 0 || mesh.NodeIndex < 0 || mesh.NodeIndex >= fl.Nodes.Count) return Matrix4x4.Identity;
        var m = Matrix4x4.Identity;
        for (int i = mesh.NodeIndex, guard = 0; i >= 0 && i < fl.Nodes.Count && guard < 64; i = fl.Nodes[i].ParentIndex, guard++)
        {
            var n = fl.Nodes[i];
            m *= Matrix4x4.CreateRotationX(n.Rotation.X) * Matrix4x4.CreateRotationZ(n.Rotation.Z) * Matrix4x4.CreateRotationY(n.Rotation.Y);
        }
        // snap a near quarter-turn matrix (the rotations are stored as floats: -1.5707964) to exact values
        static float S(float v) => MathF.Abs(v) < 1e-5f ? 0 : MathF.Abs(MathF.Abs(v) - 1) < 1e-5f ? MathF.Sign(v) : v;
        return new Matrix4x4(S(m.M11), S(m.M12), S(m.M13), 0, S(m.M21), S(m.M22), S(m.M23), 0, S(m.M31), S(m.M32), S(m.M33), 0, 0, 0, 0, 1);
    }

    /// <summary>The FLVER ds2-weapons converted from a DS2 binder: the one named like the binder, else the first; or null.</summary>
    static FLVER2? ConvertedSource(string? ds2Source)
    {
        if (ds2Source == null || !File.Exists(ds2Source)) return null;
        var flvs = BND4.Read(ds2Source).Files.Where(x => x.Name.EndsWith(".flv", StringComparison.OrdinalIgnoreCase)).ToList();
        if (flvs.Count == 0) return null;
        string own = Path.GetFileNameWithoutExtension(ds2Source);
        return FLVER2.Read((flvs.FirstOrDefault(x => Path.GetFileNameWithoutExtension(x.Name.Replace('\\', '/')).Equals(own, StringComparison.OrdinalIgnoreCase)) ?? flvs[0]).Bytes);
    }

    /// <summary>A rotation applied to a part: vertex positions, normals, tangents, bitangents, dummies, node translations and
    /// boxes (a skinned part's bones: unrotated or slightly posed, see <see cref="NearlyUnrotatedBones"/>, its bind pose turns with the
    /// vertices), then the header and mesh bounds. <paramref name="meshMap"/> gives each mesh's rotation (its own DS2 node
    /// turn included), <paramref name="m"/> the one for dummies and nodes.</summary>
    static void MapGeometry(FLVER2 fl, Func<int, Matrix4x4> meshMap, Matrix4x4 m)
    {
        Vector3 F(Vector3 v) => Vector3.Transform(v, m);
        for (int mi = 0; mi < fl.Meshes.Count; mi++)
        {
            var mm = meshMap(mi);
            // directions take the rotation alone (a shield's map can carry its DS2 node's offset, see HeaderInNodeSpace), and
            // are kept unit length: DS2's stored normals run up to ~1.01 long, and a turn that is not a quarter (the shield lean)
            // mixes them into a component past 1, which the byte encoding wraps to the other sign (Manikin Shield: z -1.006 ->
            // +1.008, faces lit from behind)
            Vector3 G(Vector3 v) { var t = Vector3.TransformNormal(v, mm); return t.LengthSquared() > 1e-12f ? Vector3.Normalize(t) : t; }
            Vector4 G4(Vector4 v) => new(G(new Vector3(v.X, v.Y, v.Z)), v.W);
            foreach (var v in fl.Meshes[mi].Vertices)
            {
                v.Position = Vector3.Transform(v.Position, mm);
                v.Normal = G(v.Normal);
                for (int i = 0; i < v.Tangents.Count; i++) v.Tangents[i] = G4(v.Tangents[i]);
                v.Bitangent = G4(v.Bitangent);
            }
        }
        foreach (var d in fl.Dummies) { d.Position = F(d.Position); d.Forward = F(d.Forward); d.Upward = F(d.Upward); }
        foreach (var n in fl.Nodes)
        {
            n.Translation = F(n.Translation);
            if (n.BoundingBoxMin.X <= n.BoundingBoxMax.X)
            {
                Vector3 a = F(n.BoundingBoxMin), b = F(n.BoundingBoxMax);
                (n.BoundingBoxMin, n.BoundingBoxMax) = (Vector3.Min(a, b), Vector3.Max(a, b));
            }
        }
        var all = fl.Meshes.SelectMany(x => x.Vertices).Select(v => v.Position).ToList();
        if (all.Count > 0) { fl.Header.BoundingBoxMin = all.Aggregate(Vector3.Min); fl.Header.BoundingBoxMax = all.Aggregate(Vector3.Max); }
        foreach (var mesh in fl.Meshes)
            if (mesh.BoundingBox != null && mesh.Vertices.Count > 0)
            {
                mesh.BoundingBox.Min = mesh.Vertices.Select(v => v.Position).Aggregate(Vector3.Min);
                mesh.BoundingBox.Max = mesh.Vertices.Select(v => v.Position).Aggregate(Vector3.Max);
            }
    }

    /// <summary>Header, mesh and root node bounds from the vertices.</summary>
    static void Bounds(FLVER2 fl)
    {
        var all = fl.Meshes.SelectMany(m => m.Vertices).Select(v => v.Position).ToList();
        if (all.Count == 0) return;
        fl.Header.BoundingBoxMin = all.Aggregate(Vector3.Min); fl.Header.BoundingBoxMax = all.Aggregate(Vector3.Max);
        foreach (var m in fl.Meshes)
            if (m.BoundingBox != null && m.Vertices.Count > 0)
            {
                m.BoundingBox.Min = m.Vertices.Select(v => v.Position).Aggregate(Vector3.Min);
                m.BoundingBox.Max = m.Vertices.Select(v => v.Position).Aggregate(Vector3.Max);
            }
        if (fl.Nodes.Count > 0) { fl.Nodes[0].BoundingBoxMin = fl.Header.BoundingBoxMin; fl.Nodes[0].BoundingBoxMax = fl.Header.BoundingBoxMax; }
    }

    /// <summary>How far a fist or claw reaches forward of the grip (-X): its farthest vertex.</summary>
    static float ReachX(FLVER2 fl)
    {
        var xs = fl.Meshes.SelectMany(m => m.Vertices).Select(v => v.Position.X).ToList();
        return xs.Count == 0 ? 0 : -xs.Min();
    }

    /// <summary>A fist template dummy on the part: forward of the grip (-X) stretched by <paramref name="kx"/>, else as it is.</summary>
    static Vector3 StretchX(Vector3 p, float kx) => p.X < 0 ? new Vector3(p.X * kx, p.Y, p.Z) : p;

    /// <summary>The left fist or claw: the right one mirrored (z -> -z: positions, normals, tangents with their handedness
    /// w, triangle winding), as DS3's own left fists are, with the template left model's nodes and dummies (stretched like
    /// the right ones).</summary>
    static FLVER2 MirrorLeft(FLVER2 right, FLVER2 tLeft, float kx)
    {
        var left = FLVER2.Read(right.Write());
        static Vector3 M3(Vector3 v) => new(v.X, v.Y, -v.Z);
        static Vector4 M4(Vector4 v) => new(v.X, v.Y, -v.Z, -v.W);
        foreach (var m in left.Meshes)
        {
            foreach (var v in m.Vertices)
            {
                v.Position = M3(v.Position); v.Normal = M3(v.Normal); v.Bitangent = M4(v.Bitangent);
                for (int i = 0; i < v.Tangents.Count; i++) v.Tangents[i] = M4(v.Tangents[i]);
            }
            foreach (var fs in m.FaceSets)
                for (int i = 0; i + 2 < fs.Indices.Count; i += 3) (fs.Indices[i + 1], fs.Indices[i + 2]) = (fs.Indices[i + 2], fs.Indices[i + 1]);
        }
        left.Nodes = tLeft.Nodes.Select(n => new FLVER.Node(n)).ToList();
        left.Nodes[0].Name = right.Nodes[0].Name + "_1";
        left.Dummies = tLeft.Dummies.Select(d => new FLVER.Dummy
        {
            ReferenceID = d.ReferenceID, Position = StretchX(d.Position, kx),
            Forward = d.Forward, Upward = d.Upward, UseUpwardVector = d.UseUpwardVector, Color = d.Color,
            ParentBoneIndex = d.ParentBoneIndex, AttachBoneIndex = d.AttachBoneIndex, Flag1 = d.Flag1, Unk30 = d.Unk30, Unk34 = d.Unk34,
        }).ToList();
        foreach (var m in left.Meshes) m.NodeIndex = 0;
        Bounds(left);
        return left;
    }

    /// <summary>The DS2 source's cast point 200 (catalysts), 5 cm or more off the grip, as in the source, or null.</summary>
    static Vector3? Cast200(string? ds2Source)
    {
        if (ds2Source == null || !File.Exists(ds2Source)) return null;
        var f = BND4.Read(ds2Source).Files.FirstOrDefault(x => x.Name.EndsWith(".flv", StringComparison.OrdinalIgnoreCase));
        return f == null ? null : FLVER2.Read(f.Bytes).Dummies.FirstOrDefault(x => x.ReferenceID == 200 && MathF.Abs(x.Position.Y) > 0.05f)?.Position;
    }


    /// <summary>True when every bone is unrotated but for a slight pose (under 0.05 rad, 3 degrees; DS2 bows: limbs bent by
    /// 0.0003-0.023) and unscaled (within 0.1%). Turned as unrotated, such a bind pose is off by that slight angle; DS3 never
    /// poses DS2's bones (no DS3 animation names them: Bow_Grip, Bow_UpperLimb01 ...), so the model draws as its vertices lie.</summary>
    static bool NearlyUnrotatedBones(FLVER2 fl) => fl.Nodes.All(n => MathF.Max(MathF.Abs(n.Rotation.X), MathF.Max(MathF.Abs(n.Rotation.Y), MathF.Abs(n.Rotation.Z))) < 0.05f && Vector3.Distance(n.Scale, Vector3.One) < 1e-3f);
}
