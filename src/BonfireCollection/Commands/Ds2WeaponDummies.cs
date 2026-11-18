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
/// <para>Orientation (run 22, 2026-11-16, Michael: "the upside down staffs is unique to ds2 staffs in ds3"): DS2 models some
/// weapons head-up (+Y: its staves and some chimes, cast point 200 at +0.48..+1.04) where DS3's template of the class points
/// its tip dummy 100 along -Y, so those were held upside down. A rigid model whose DS2 business end (cast point 200, else
/// trail tip 161, read from the DS2 source) lies on the other side of the grip from the template's tip 100 is turned 180
/// degrees about X (y, z -> -y, -z: a rotation, so winding and handedness stay) before its dummies are placed. Whips are
/// never turned. A skinned model is turned when none of its bones is rotated (2026-11-17, Sunset Staff: rings and sphere
/// on bones): its bone positions turn with the vertices, so the bind pose still matches them; with a rotated bone it is
/// left as it is. Rerunnable: the part's far ends are compared with the source's.</para>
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
        // DS3 models whose template is a fist or claw (wepmotionCategory 42: Caestus, Claw ...), see FistMap
        var fistClass = new HashSet<int>();
        foreach (var r in ds2.Params["WeaponParam"].Rows.OrderBy(r => r.ID))
        {
            int model = Convert.ToInt32(r["weaponModelId"]!.Value), type = Convert.ToInt32(r["weaponTypeId"]!.Value);
            string kind = type is >= 410 and <= 469 or >= 580 and <= 589 ? "shield" : "weapon";
            if (!models.TryGetValue((kind, model), out int ds3) || templateOf.ContainsKey(ds3)) continue;
            typeOf[ds3] = type;
            var t = types.FirstOrDefault(x => type >= x.From && type <= x.To);
            var row = t.Template == 0 ? null : ew.Rows.FirstOrDefault(x => x.ID == t.Template);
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
        int done = 0, skipped = 0, turned = 0, paired = 0, fists = 0;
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
                string? srcPath = sourceOf.TryGetValue(ds3, out var src) ? Ds2Source(src) : null;
                // whips (DS2 types 70-79) are left as they are: their chain is not a rigid head-and-handle (checked in game first)
                bool whip = typeOf.TryGetValue(ds3, out int wt) && wt is >= 70 and <= 79;
                if (!whip && (fl.Meshes.All(m => m.Dynamic == 0) || UnrotatedBones(fl)) && NeedsTurn(t, fl, srcPath))
                {
                    Turn(fl);
                    if (suffix == "") turned++;
                }
                // fists and claws (2026-11-17, Michael: "the bone fists should look like they're being worn"): see FistMap
                bool fist = fistClass.Contains(ds3) && fl.Meshes.All(m => m.Dynamic == 0) && FistFrame(srcPath);
                if (fist && !FistTurned(fl, srcPath))
                {
                    MapGeometry(fl, FistMap);
                    if (suffix == "") fists++;
                }
                // blade lengths along -Y from the grip: template = its farthest dummy, DS2 = trail tip 161 / model end. The first
                // run reads 161 off the part (ds2-weapons keeps DS2's dummies); a rerun, after the template's dummies replaced it,
                // reads it from the DS2 source (turned with the part), so a rerun places the dummies as the first run did.
                float tLen = BladeLength(t);
                float? tipY = fl.Dummies.FirstOrDefault(d => d.ReferenceID == 161)?.Position.Y;
                if (tipY == null && Tip161(srcPath) is float s161) tipY = IsTurned(fl, srcPath) ? -s161 : s161;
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
                    var cast = IsTurned(fl, srcPath) ? new Vector3(c200.X, -c200.Y, -c200.Z) : c200;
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
                // cleared outside this step (2026-11-17: a rebuild from HEAD brought it back)
                if (!skinned && fl.Nodes.Count > 0 && fl.Nodes[0].Translation.Length() > 0.1f) fl.Nodes[0].Translation = Vector3.Zero;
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
        Console.WriteLine($"DS3 weapon dummies on {done} DS2 weapon models ({skipped} without a template model file), {turned} turned to the template's tip, {fists} fists/claws turned from DS2's fist frame, {paired} with a left model (paired template)");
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
    /// DS2's fist frame -> DS3's: (x, y, z) -> (z, -x, -y), a rotation. DS2 hangs a weapon on the hand by its dummy 1; on
    /// swords, daggers ... it points forward -X with up +Y, on every fist and claw (wp_3400-3530, 5660, 6430, 6440) forward
    /// -Y with up -X, so those models are built a quarter turn about Z from the swords: knuckles and claws toward -Z, the
    /// grip across X, the back of the hand toward -Y. DS3's fists lie knuckles and claws toward -X, the grip along Y and
    /// the back of the hand toward -Z (Caestus wp_a_1101, Claw wp_a_1100). Observed: DSR's Caestus WP_A_1000 is DS2's
    /// wp_3500 vertex for vertex under this map, DS3's Manikin Claws wp_a_1102 has DS2 wp_3430's extents under it.
    /// 2026-11-17 (everyitem, Bone Fist 41770000 / Claws / Malformed Claws held "as an object"): the DS2 fists and claws
    /// had been copied as they were, so in DS3 their knuckles faced the back of the hand and the claws stuck out of it
    /// sideways, in one hand only.
    /// </summary>
    static Vector3 FistMap(Vector3 v) => new(v.Z, -v.X, -v.Y);

    /// <summary>True when the DS2 source's dummy 1 (the attach point) is in the fist frame (forward -Y, up -X, snapped to the
    /// nearest axes).</summary>
    static bool FistFrame(string? ds2Source)
    {
        var d = ConvertedSource(ds2Source)?.Dummies.FirstOrDefault(x => x.ReferenceID == 1);
        if (d == null) return false;
        static Vector3 Snap(Vector3 v) { var a = Vector3.Abs(v); return a.X >= a.Y && a.X >= a.Z ? new(MathF.Sign(v.X), 0, 0) : a.Y >= a.Z ? new(0, MathF.Sign(v.Y), 0) : new(0, 0, MathF.Sign(v.Z)); }
        return Snap(d.Forward) == -Vector3.UnitY && Snap(d.Upward) == -Vector3.UnitX;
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

    /// <summary>True when the part's vertices are the DS2 source's under <see cref="FistMap"/> (rerunnable: a part turned by
    /// an earlier run is not turned again). Compared on the first mesh's vertex farthest from the grip.</summary>
    static bool FistTurned(FLVER2 part, string? ds2Source)
    {
        var src = ConvertedSource(ds2Source);
        if (src == null || src.Meshes.Count == 0 || part.Meshes.Count == 0 || src.Meshes[0].Vertices.Count != part.Meshes[0].Vertices.Count || part.Meshes[0].Vertices.Count == 0) return false;
        var sv = src.Meshes[0].Vertices;
        int i = Enumerable.Range(0, sv.Count).MaxBy(j => sv[j].Position.Length());
        Vector3 s = sv[i].Position, v = part.Meshes[0].Vertices[i].Position;
        return Vector3.Distance(v, FistMap(s)) < 1e-4f && Vector3.Distance(v, s) > 1e-4f;
    }

    /// <summary>A rotation applied to a static part: vertex positions, normals, tangents, bitangents, dummies, then the
    /// bounds (<see cref="Bounds"/>).</summary>
    static void MapGeometry(FLVER2 fl, Func<Vector3, Vector3> f)
    {
        Vector4 F4(Vector4 v) { var r = f(new Vector3(v.X, v.Y, v.Z)); return new Vector4(r, v.W); }
        foreach (var m in fl.Meshes)
            foreach (var v in m.Vertices)
            {
                v.Position = f(v.Position);
                v.Normal = f(v.Normal);
                for (int i = 0; i < v.Tangents.Count; i++) v.Tangents[i] = F4(v.Tangents[i]);
                v.Bitangent = F4(v.Bitangent);
            }
        foreach (var d in fl.Dummies) { d.Position = f(d.Position); d.Forward = f(d.Forward); d.Upward = f(d.Upward); }
        Bounds(fl);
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

    /// <summary>The DS2 business end's Y (cast point 200, else trail tip 161, 5 cm or more off the grip) and the source
    /// model's vertex Y range, or null.</summary>
    static (float End, float MinY, float MaxY)? Source(string? ds2Source)
    {
        if (ds2Source == null || !File.Exists(ds2Source)) return null;
        var f = BND4.Read(ds2Source).Files.FirstOrDefault(x => x.Name.EndsWith(".flv", StringComparison.OrdinalIgnoreCase));
        if (f == null) return null;
        var fl = FLVER2.Read(f.Bytes);
        var end = fl.Dummies.FirstOrDefault(x => x.ReferenceID == 200 && MathF.Abs(x.Position.Y) > 0.05f)
                  ?? fl.Dummies.FirstOrDefault(x => x.ReferenceID == 161 && MathF.Abs(x.Position.Y) > 0.05f);
        var ys = fl.Meshes.SelectMany(m => m.Vertices).Select(v => v.Position.Y).ToList();
        return end == null || ys.Count == 0 ? null : (end.Position.Y, ys.Min(), ys.Max());
    }

    /// <summary>The DS2 source's cast point 200 (catalysts), 5 cm or more off the grip, as in the source, or null.</summary>
    static Vector3? Cast200(string? ds2Source)
    {
        if (ds2Source == null || !File.Exists(ds2Source)) return null;
        var f = BND4.Read(ds2Source).Files.FirstOrDefault(x => x.Name.EndsWith(".flv", StringComparison.OrdinalIgnoreCase));
        return f == null ? null : FLVER2.Read(f.Bytes).Dummies.FirstOrDefault(x => x.ReferenceID == 200 && MathF.Abs(x.Position.Y) > 0.05f)?.Position;
    }

    /// <summary>The DS2 source's trail tip 161 Y, or null.</summary>
    static float? Tip161(string? ds2Source)
    {
        if (ds2Source == null || !File.Exists(ds2Source)) return null;
        var f = BND4.Read(ds2Source).Files.FirstOrDefault(x => x.Name.EndsWith(".flv", StringComparison.OrdinalIgnoreCase));
        return f == null ? null : FLVER2.Read(f.Bytes).Dummies.FirstOrDefault(x => x.ReferenceID == 161)?.Position.Y;
    }

    /// <summary>True when the part is the DS2 source turned 180 degrees rather than as it is: by one vertex (the first
    /// mesh's vertex farthest off the grip, same order as ds2-weapons wrote it) compared with the source's, else by the
    /// vertex Y range. 2026-11-17: the Y range alone cannot tell a symmetric model (Twinblade, Curved Twinblade: -1.33 to
    /// +1.33) turned from not, so every rerun turned it again.</summary>
    static bool IsTurned(FLVER2 part, string? ds2Source)
    {
        if (ds2Source == null || !File.Exists(ds2Source)) return false;
        var flvs = BND4.Read(ds2Source).Files.Where(x => x.Name.EndsWith(".flv", StringComparison.OrdinalIgnoreCase)).ToList();
        var f = flvs.FirstOrDefault();
        if (f == null) return false;
        // the FLVER ds2-weapons converted: the one named like the binder, else the first
        string own = Path.GetFileNameWithoutExtension(ds2Source);
        var conv = FLVER2.Read((flvs.FirstOrDefault(x => Path.GetFileNameWithoutExtension(x.Name.Replace('\\', '/')).Equals(own, StringComparison.OrdinalIgnoreCase)) ?? f).Bytes);
        if (conv.Meshes.Count > 0 && part.Meshes.Count > 0 && conv.Meshes[0].Vertices.Count == part.Meshes[0].Vertices.Count && conv.Meshes[0].Vertices.Count > 0)
        {
            var sv = conv.Meshes[0].Vertices;
            int i = Enumerable.Range(0, sv.Count).MaxBy(j => MathF.Abs(sv[j].Position.Y) + MathF.Abs(sv[j].Position.Z));
            Vector3 s = sv[i].Position, v = part.Meshes[0].Vertices[i].Position;
            float dSame = Vector3.Distance(v, s), dTurned = Vector3.Distance(v, new Vector3(s.X, -s.Y, -s.Z));
            if (MathF.Min(dSame, dTurned) < 0.001f && MathF.Abs(dSame - dTurned) > 0.001f) return dTurned < dSame;
        }
        var sys = FLVER2.Read(f.Bytes).Meshes.SelectMany(m => m.Vertices).Select(v => v.Position.Y).ToList();
        var ys = part.Meshes.SelectMany(m => m.Vertices).Select(v => v.Position.Y).ToList();
        if (sys.Count == 0 || ys.Count == 0) return false;
        float asSource = MathF.Abs(ys.Min() - sys.Min()) + MathF.Abs(ys.Max() - sys.Max()), asTurned = MathF.Abs(ys.Min() + sys.Max()) + MathF.Abs(ys.Max() + sys.Min());
        return asTurned < asSource;
    }

    /// <summary>True when the part points its DS2 business end away from the template's tip 100 and is not turned yet
    /// (<see cref="IsTurned"/>).</summary>
    static bool NeedsTurn(FLVER2 template, FLVER2 part, string? ds2Source)
    {
        var tip = template.Dummies.FirstOrDefault(d => d.ReferenceID == 100);
        if (tip == null || MathF.Abs(tip.Position.Y) < 0.05f || Source(ds2Source) is not { } s || MathF.Sign(s.End) == MathF.Sign(tip.Position.Y))
            return false;
        return part.Meshes.Any(m => m.Vertices.Count > 0) && !IsTurned(part, ds2Source);
    }

    /// <summary>True when no bone of the model is rotated or scaled (so turning the bone translations turns the skeleton).</summary>
    static bool UnrotatedBones(FLVER2 fl) => fl.Nodes.All(n => n.Rotation.Length() < 1e-4f && Vector3.Distance(n.Scale, Vector3.One) < 1e-4f);

    /// <summary>180 degrees about X: (x, y, z) -> (x, -y, -z) for positions, normals, tangents, bitangents and dummies.</summary>
    static void Turn(FLVER2 fl)
    {
        static Vector3 R3(Vector3 v) => new(v.X, -v.Y, -v.Z);
        static Vector4 R4(Vector4 v) => new(v.X, -v.Y, -v.Z, v.W);
        foreach (var m in fl.Meshes)
            foreach (var v in m.Vertices)
            {
                v.Position = R3(v.Position);
                v.Normal = R3(v.Normal);
                for (int i = 0; i < v.Tangents.Count; i++) v.Tangents[i] = R4(v.Tangents[i]);
                v.Bitangent = R4(v.Bitangent);
            }
        foreach (var d in fl.Dummies) { d.Position = R3(d.Position); d.Forward = R3(d.Forward); d.Upward = R3(d.Upward); }
        // bones (skinned models, all unrotated: see UnrotatedBones): a bone's place is the sum of its and its parents'
        // translations, so turning each translation turns the bind pose with the vertices
        foreach (var n in fl.Nodes)
        {
            n.Translation = R3(n.Translation);
            if (n.BoundingBoxMin.X <= n.BoundingBoxMax.X)
            {
                Vector3 a = R3(n.BoundingBoxMin), b = R3(n.BoundingBoxMax);
                (n.BoundingBoxMin, n.BoundingBoxMax) = (Vector3.Min(a, b), Vector3.Max(a, b));
            }
        }
        var all = fl.Meshes.SelectMany(m => m.Vertices).Select(v => v.Position).ToList();
        if (all.Count > 0) { fl.Header.BoundingBoxMin = all.Aggregate(Vector3.Min); fl.Header.BoundingBoxMax = all.Aggregate(Vector3.Max); }
        foreach (var m in fl.Meshes)
            if (m.BoundingBox != null && m.Vertices.Count > 0)
            {
                m.BoundingBox.Min = m.Vertices.Select(v => v.Position).Aggregate(Vector3.Min);
                m.BoundingBox.Max = m.Vertices.Select(v => v.Position).Aggregate(Vector3.Max);
            }
    }
}
