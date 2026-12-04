using System.Collections.Concurrent;
using System.Numerics;
using DSCollection.Launcher.Model.Inventory;
using SoulsFormats;

namespace DSCollection.Launcher.Model.Models;

/// <summary>An armor row's model: which parts file and which mask groups of the other parts it hides.</summary>
public sealed record ArmorModel(int Id, SlotKind Slot, int ModelId, int Gender, IReadOnlySet<int> HiddenGroups);

/// <summary>Where a game's armor and weapon models come from: model ids and hiding rules per item row.</summary>
public interface IPartTable
{
    /// <summary>Where the rows were read from, for notes.</summary>
    string Source { get; }
    ArmorModel? Armor(int id);
    /// <summary>The bare row of a slot: no model (or the bare model 0), but its masks pick the bare skin.</summary>
    ArmorModel? Bare(SlotKind slot);
    int? WeaponModel(int id);
    /// <summary>What a weapon row is held as (sword, shield, greatshield, catalyst, bow), for its grip. Unknown when the table cannot tell.</summary>
    HeldKind WeaponKind(int id) => HeldKind.Unknown;

    /// <summary>
    /// The kind from a weapon row's own fields, the same in DS3 and DSR: weaponCategory 12 a shield (wepmotionCategory 47
    /// its greatshield stance), 8 a catalyst (staff, chime, talisman, flame), 10 and 11 a bow or crossbow.
    /// </summary>
    public static HeldKind Kind(int weaponCategory, int motion) => weaponCategory switch
    {
        12 => motion == 47 ? HeldKind.Greatshield : HeldKind.Shield,
        8 => HeldKind.Catalyst,
        10 or 11 => HeldKind.Bow,
        _ => HeldKind.Weapon,
    };
}

/// <summary>
/// DS3 armor and weapon model ids, read from a regulation (Data0.bdt) with the Smithbox/Paramdex layouts in
/// data/ref/paramdefs/DS3. With Bonfire Collection's regulation this also covers the DS2 rows (40000000+, 120000000+).
/// </summary>
public sealed class Ds3ModelTable : IPartTable
{
    readonly Dictionary<int, ArmorModel> _armor = new();
    readonly Dictionary<int, int> _weapons = new();
    readonly Dictionary<int, HeldKind> _kinds = new();

    public string Regulation { get; }
    public string Source => Path.GetFileName(Regulation);
    public int ArmorRows => _armor.Count;
    public int WeaponRows => _weapons.Count;

    public Ds3ModelTable(string regulation, string? paramdefDir = null)
    {
        Regulation = regulation;
        paramdefDir ??= DataFiles.FindUp(Path.Combine("data", "ref", "paramdefs", "DS3"))
                        ?? throw new DirectoryNotFoundException("data/ref/paramdefs/DS3 not found");
        var reg = SoulsFormats.Cryptography.RegulationDecryptor.DecryptDS3Regulation(regulation);
        PARAM Load(string name)
        {
            var file = reg.Files.FirstOrDefault(f => f.Name.EndsWith(name + ".param", StringComparison.OrdinalIgnoreCase))
                       ?? throw new InvalidDataException($"{Path.GetFileName(regulation)} has no {name}");
            var p = PARAM.Read(file.Bytes);
            p.ApplyParamdef(PARAMDEF.XmlDeserialize(Path.Combine(paramdefDir, name + ".xml")));
            return p;
        }

        foreach (var row in Load("EquipParamProtector").Rows)
        {
            int Int(string field) => row[field] is { } c ? Convert.ToInt32(c.Value) : 0;
            SlotKind? slot = Int("headEquip") != 0 ? SlotKind.Head : Int("bodyEquip") != 0 ? SlotKind.Chest
                : Int("armEquip") != 0 ? SlotKind.Hands : Int("legEquip") != 0 ? SlotKind.Legs : null;
            if (slot is not SlotKind s) continue;
            var hidden = new HashSet<int>();
            for (int i = 0; i < 98; i++)
                if (row[$"Mask{i:D2}"] is { } c && Convert.ToInt32(c.Value) != 0) hidden.Add(i);
            _armor.TryAdd(row.ID, new ArmorModel(row.ID, s, Int("equipModelId"), Int("equipModelGender"), hidden));
        }
        foreach (var row in Load("EquipParamWeapon").Rows)
        {
            if (row["equipModelId"] is { } c) _weapons.TryAdd(row.ID, Convert.ToInt32(c.Value));
            if (row["weaponCategory"] is { } cat && row["wepmotionCategory"] is { } motion)
                _kinds.TryAdd(row.ID, IPartTable.Kind(Convert.ToInt32(cat.Value), Convert.ToInt32(motion.Value)));
        }
        // The creator's slider ranges, for shaping faces (FaceGenControls). Optional.
        if (reg.Files.FirstOrDefault(f => f.Name.EndsWith("FaceRangeParam.param", StringComparison.OrdinalIgnoreCase)) is { } range)
            FaceRanges = FaceGenControls.ReadRanges(range.Bytes.ToArray());
    }

    /// <summary>FaceRangeParam's minimum and maximum rows (every FaceParam byte's range), or null when the regulation has none.</summary>
    public (float[] Min, float[] Max)? FaceRanges { get; }

    public ArmorModel? Armor(int id) => _armor.GetValueOrDefault(id);

    /// <summary>The bare row of a slot (DS3 900000 head .. 903000 legs): no model, but its masks pick the bare skin.</summary>
    public ArmorModel? Bare(SlotKind slot) => slot switch
    {
        SlotKind.Head => Armor(900000),
        SlotKind.Chest => Armor(901000),
        SlotKind.Hands => Armor(902000),
        SlotKind.Legs => Armor(903000),
        _ => null,
    };

    /// <summary>
    /// A weapon id is base row + infusion * 100 + level; the infused row exists, the level does not. Tries the id,
    /// the infused row, then the base row.
    /// </summary>
    public int? WeaponModel(int id)
    {
        foreach (int row in new[] { id, id - id % 100, id - id % 10000 })
            if (_weapons.TryGetValue(row, out int m)) return m;
        return null;
    }

    public HeldKind WeaponKind(int id)
    {
        foreach (int row in new[] { id, id - id % 100, id - id % 10000 })
            if (_kinds.TryGetValue(row, out var k)) return k;
        return HeldKind.Unknown;
    }
}

/// <summary>
/// One part placed on the character: the model, where it goes, which of its meshes show, and those meshes in the
/// character's pose (<see cref="Meshes"/>[i] is the posed copy of Model.Meshes[VisibleMeshes[i]]).
/// </summary>
public sealed record PlacedPart(string Role, PartModel Model, Matrix4x4 Transform, IReadOnlyList<int> VisibleMeshes, IReadOnlyList<PartMesh> Meshes);

/// <param name="Look">The face and colours the character was built with (null: the default look).</param>
public sealed record AssembledCharacter(IReadOnlyList<PlacedPart> Parts, IReadOnlyList<string> Notes, Appearance? Look = null);

/// <summary>
/// Builds the DS3 character for the preview: face/body skin, the four armor parts and the active weapon in each
/// hand, in bind pose. Masks follow DS3: each armor row's MaskNN hides every mesh of every part whose material is
/// tagged #NN#; an empty slot uses its bare row's masks. Thread-safe; parts are cached by file.
/// </summary>
public sealed class Ds3CharacterAssembler
{
    readonly IReadOnlyList<string> _dataDirs;
    readonly IPartTable _table;
    readonly string _skeletonFile;
    readonly ConcurrentDictionary<string, PartModel?> _cache = new(StringComparer.OrdinalIgnoreCase);
    readonly Lazy<Skeleton?> _skeleton;
    readonly Lazy<IReadOnlyDictionary<string, byte[]>> _commonBody;
    readonly Lazy<IReadOnlyDictionary<string, byte[]>> _sysTex;
    readonly Lazy<HashSet<string>?> _mtds;

    /// <param name="dataDirs">Unpacked DS3 folders holding parts\ and chr\, searched in order (mod build first).</param>
    /// <param name="skeletonFile">The player's chr binder in chr\ (DS3 and DSR both use c0000.chrbnd.dcx).</param>
    public Ds3CharacterAssembler(IReadOnlyList<string> dataDirs, IPartTable table, string skeletonFile = "c0000.chrbnd.dcx")
    {
        _dataDirs = dataDirs;
        _table = table;
        _skeletonFile = skeletonFile;
        _skeleton = new(() =>
        {
            if (Find("chr", _skeletonFile) is { } p) return Skeleton.ReadChrbnd(p);
            // The game's own file missing (an unpack cleaned up): the skeleton shipped with the launcher, so figures are still
            // posed. Without one every figure drew in its bind pose (arms held out) on Home and the Character page.
            MissingSkeleton = $"chr\\{_skeletonFile} not found: the launcher's own copy of the skeleton is used";
            return FallbackSkeleton is { } name ? Skeleton.Embedded(name) : null;
        });
        _commonBody = new(ReadCommonBody);
        _sysTex = new(() => ReadTpfs("other", "systex.tpf.dcx"));
        _mtds = new(ReadMtdList);
        _faceGen = new(() => table is Ds3ModelTable t && Find("facegen", "facegen.fgbnd.dcx") is { } fg ? FaceGenControls.Read(fg, t.FaceRanges) : null);
        _faceSkin = new(() => Find("facegen", "facegen.fgbnd.dcx") is { } fg ? FaceGenSkin.ReadDs3(fg) : null);
    }

    readonly Lazy<FaceGenControls?> _faceGen;
    readonly Lazy<FaceGenSkin?> _faceSkin;
    readonly FaceMorphCache _morphs = new();

    /// <summary>DS3's FaceGen controls (si.ctl and the slider ranges), or null when this game's data has none (DSR, DS2).</summary>
    public FaceGenControls? FaceGen => _faceGen.Value;

    /// <summary>The FaceGen coefficients of a look's sliders, or null to draw the parts' own mean face.</summary>
    (float[] Sym, float[] Asym)? FaceShape(Appearance? look) =>
        look?.Coefficients is { Length: > 0 } c ? (c, look.AsymCoefficients ?? [])
        : look?.Sliders is { Length: > 0 } s && FaceGen is { } fg ? fg.Solve(s) : null;

    /// <summary>FaceGen's texture model from DS3's facegen.fgbnd, for skin tones given as FaceGen coefficients (DSR, DS2) when DSR's own is not at hand.</summary>
    public FaceGenSkin? FaceSkin => DsrFace?.Skin ?? _faceSkin.Value;

    /// <summary>
    /// DSR's FaceGen head (<see cref="DsrFaceGen"/>): a body part named <see cref="DsrFaceGen.PartName"/> is drawn as it,
    /// reshaped with the look's FaceGen coefficients. Null for DS3's parts.
    /// </summary>
    public DsrFaceGen? DsrFace { get; init; }

    public IPartTable Table => _table;

    /// <summary>The launcher's own copy of this body's skeleton (Skeleton.Embedded), used when the game's file is missing.</summary>
    public string? FallbackSkeleton { get; init; }

    /// <summary>Set when the game's skeleton file was missing (a note for the stage's status line); null otherwise.</summary>
    public string? MissingSkeleton { get; private set; }

    /// <summary>Draw model 0 of a slot (DSR's bare body parts BD_M_0000 and so on) instead of nothing.</summary>
    public bool DrawModelZero { get; set; }

    /// <summary>The rest pose used when Assemble is given none.</summary>
    public Pose RestPose { get; set; } = Pose.Ds3Idle;

    /// <summary>The player skeleton (bind pose), or null when chr\ has none.</summary>
    public Skeleton? Skeleton => _skeleton.Value;

    /// <summary>
    /// Body and head parts under the armor, in DS3's facegen split: FC_M_0000 is the whole bare body (in mask groups),
    /// FG_A_0100 the face, FG_A_1500/1600 the eyes, FG_A_20xx eyebrows, HR_A_xxxx hair. Helmets hide them through masks.
    /// A part that is not found is skipped.
    /// </summary>
    public IReadOnlyList<string> BodyParts { get; set; } = ["FC_M_0000", "FG_A_0100", "FG_A_1500", "FG_A_1600", "FG_A_2001", "HR_A_0001"];

    /// <param name="deltas">Bone moves to skin with instead of <paramref name="pose"/>'s own (see <see cref="BodyFit"/>);
    /// the pose still gives the weapon grips.</param>
    public AssembledCharacter Assemble(int? head, int? chest, int? hands, int? legs, int? rightWeapon, int? leftWeapon, Pose? pose = null,
        Appearance? look = null, IReadOnlyDictionary<string, Matrix4x4>? deltas = null, IEnumerable<int>? alsoHidden = null)
    {
        IReadOnlyList<string> bodyParts = look?.Parts ?? (look != null ? [look.Body, .. look.HeadParts()] : BodyParts);
        bool female = look?.Female == true;
        pose = Holding(pose ?? RestPose, rightWeapon, leftWeapon);
        var skeleton = _skeleton.Value;
        // An empty hand keeps the clip's own hand; one holding a weapon turns to its grip (PoseHands).
        // Deltas from the caller: DS3's figure fitted to another game's skeleton (FittedCharacterAssembler).
        bool fitted = deltas != null && _table is Ds3ModelTable;
        if (deltas == null && skeleton != null) deltas = Solve(pose, Holds(rightWeapon), Holds(leftWeapon));
        deltas ??= new Dictionary<string, Matrix4x4>();
        var notes = new List<string>();
        var armor = new List<ArmorModel>();
        foreach (var (slot, id) in new[] { (SlotKind.Head, head), (SlotKind.Chest, chest), (SlotKind.Hands, hands), (SlotKind.Legs, legs) })
        {
            var a = id is int v ? _table.Armor(v) : null;
            if (id is int missing && a == null) notes.Add($"{slot}: armor row {missing} is not in {_table.Source}");
            // A piece whose part has no mesh hides only what the bare slot hides: DS3's Dragon Arms and Dragon Legs (am_m_0100,
            // lg_m_0100) are empty, the whole dragon being in the Dragon Body's part, and their rows took the arms and legs away.
            if (a is { ModelId: not 0 } && _table is Ds3ModelTable && Gendered(PrefixOf(slot), a.ModelId, female) is { Meshes.Count: 0 }
                && _table.Bare(slot) is { } bareRow)
            {
                notes.Add($"{slot}: model {a.ModelId} has no mesh; the bare slot is shown");
                a = a with { HiddenGroups = bareRow.HiddenGroups };
            }
            if ((a ?? _table.Bare(slot)) is { } use) armor.Add(use);
        }
        // alsoHidden: groups another worn part hides (DSR's hairstyle row hides its own scalp group).
        var hidden = new HashSet<int>(armor.SelectMany(a => a.HiddenGroups).Concat(alsoHidden ?? []));
        var helm = armor.FirstOrDefault(a => a.Slot == SlotKind.Head && a.ModelId != 0) is { } h ? LoadHelm(h, female) : null;
        // DS3's own helms keep their rows as the game has them: under Black Knight Helm (open below the brow guard) and
        // Silver Knight Helm the game hides the mouth and chin, and shows the shell's dark inside where the preview drew skin.
        if (helm != null && !(_table is Ds3ModelTable && !MadeForOtherBody(helm))) UncoverFace(hidden, armor, helm, bodyParts);
        // The same for a chest piece that leaves skin bare where its row hides it (DS3's Desert Pyromancer Garb, a short
        // top whose row hides the whole torso: the midriff drew as a see-through gap). DS3's own rows only.
        if (_table is Ds3ModelTable && armor.FirstOrDefault(a => a.Slot == SlotKind.Chest && a.ModelId != 0) is { } chestRow
            && Gendered("BD", chestRow.ModelId, female) is { } chestPart)
            Uncover(hidden, armor, SlotKind.Chest, chestPart, bodyParts.Where(b => b.StartsWith("FC", StringComparison.OrdinalIgnoreCase)).ToList());
        // A piece made for another game's body (Bonfire Collection's DS2 ports: DS2's *_d diffuse maps) has a row whose masks
        // were not written for DS3's body: Raime's Leggings hide the calves but not the trousers' thighs, which drew through the
        // leggings in patches (and on DS2's and DSR's tabs too, where DS3's whole figure is fitted). Each body group such a piece
        // covers is hidden, as DS3's own rows hide what their piece covers. DS3's own rows are left as the game has them, and
        // helmets too: a face group runs from brow to chin, and a cap over half of it took the whole face away.
        if (_table is Ds3ModelTable)
            foreach (var a in armor.Where(a => a.ModelId != 0 && a.Slot != SlotKind.Head))
                if (Gendered(PrefixOf(a.Slot), a.ModelId, female) is { } piece && MadeForOtherBody(piece))
                    HideCovered(hidden, piece, bodyParts, a.Slot == SlotKind.Legs ? HideCoveredLegShare : HideCoveredShare);
        // Such a piece's row also hides DS3's skin where the piece carries its own baked skin instead (the Xanthous Overcoat:
        // the elbows and the waist, drawn by its BD_body_M). That skin ended in a lighter, thicker cuff on DS3's forearm and
        // a flat sheet over the belly. Those groups are shown again unless the piece's cloth covers them nearly whole
        // (HideCovered), less the triangles the cloth covers (CutUnderPorts), and the baked skin on them goes (BakedSkin.Trim).
        var reshown = new HashSet<int>();
        if (_table is Ds3ModelTable)
        {
            var ports = armor.Where(a => a.ModelId != 0 && a.Slot != SlotKind.Head && BakedPort(a) != null).ToList();
            var byOthers = armor.Except(ports).SelectMany(a => a.HiddenGroups).Concat(alsoHidden ?? []).ToHashSet();
            foreach (var g in ports.SelectMany(a => a.HiddenGroups))
                if (!byOthers.Contains(g) && hidden.Remove(g)) reshown.Add(g);
            foreach (var a in ports)
            {
                var before = new HashSet<int>(hidden);
                HideCovered(hidden, BakedPort(a)!, bodyParts, a.Slot == SlotKind.Legs ? HideCoveredLegShare : HideCoveredShare, solidOnly: true);
                reshown.ExceptWith(hidden.Except(before));
            }
        }
        PartModel? BakedPort(ArmorModel a) => Gendered(PrefixOf(a.Slot), a.ModelId, female) is { } p && MadeForOtherBody(p)
            && p.Meshes.Any(m => m.Material < p.Materials.Count && p.Materials[m.Material].Albedo is string al && BakedSkin.IsAlbedo(al, onDs3Body: true))
            ? p : null;

        var parts = new List<PlacedPart>();
        var shape = FaceShape(look);
        void Add(string role, PartModel? model, Matrix4x4 transform, bool skin = true, FaceMorph? morph = null)
        {
            if (model == null) return;
            var visible = Enumerable.Range(0, model.Meshes.Count)
                .Where(i => (model.Meshes[i].MaskGroup < 0 || !hidden.Contains(model.Meshes[i].MaskGroup)) && !IsBodyHair(model, model.Meshes[i])
                    && GameDraws(model, model.Meshes[i]))
                .ToList();
            // A piece made for DS2's skeleton (Bonfire Collection's ports) has its chest on Spine1, DS2's chest and DS3's
            // mid-spine. On DS3's own body the game skins it so; fitted to another body, DS3's mid-spine rides its lower
            // spine, squeezed to the shorter trunk, and the Xanthous Overcoat's collar sank below DS3's neck on DSR's tab:
            // there it goes with the chest, as DS3's own pieces do (all of them chest-weighted on Spine2).
            var names = fitted && MadeForOtherBody(model)
                ? model.NodeNames.Select(n => n == "Spine1" ? "Spine2" : n).ToList() : model.NodeNames;
            var meshes = visible.Select(i =>
            {
                var m = model.Meshes[i];
                // The face sculpt first, in bind pose, as the game does before skinning.
                if (morph != null && shape is { } fs) m = morph.Apply(i, m, fs.Sym, fs.Asym);
                if (!skin || deltas.Count == 0) return m;
                var (p, n, t) = Pose.Skin(m, names, deltas, model.NodeParents);
                return m with { Positions = p, Normals = n, Tangents = t };
            }).ToList();
            parts.Add(new PlacedPart(role, model, transform, visible, meshes));
        }

        foreach (var body in bodyParts)
        {
            // DSR's FaceGen head comes already reshaped (its morphs are in FaceGen.fgbnd, not in the part file).
            if (DsrFace != null && body.Equals(DsrFaceGen.PartName, StringComparison.OrdinalIgnoreCase))
            {
                Add("Face", DsrFace.For(look?.Coefficients, female), Matrix4x4.Identity);
                continue;
            }
            var model = LoadPart(body);
            // FaceGen parts (face, eyes, brows, beard) carry their own morphs; hair and the body do not.
            var morph = shape != null && model != null && body.StartsWith("FG_", StringComparison.OrdinalIgnoreCase)
                && Find("parts", body.ToLowerInvariant() + ".partsbnd.dcx") is { } file ? _morphs.Get(file, model) : null;
            Add(body.StartsWith("FC", StringComparison.OrdinalIgnoreCase) ? "Face" : body, model, Matrix4x4.Identity, morph: morph);
        }
        foreach (var a in armor)
        {
            if (a.ModelId == 0 && !DrawModelZero) continue;
            string prefix = a.Slot switch { SlotKind.Head => "HD", SlotKind.Chest => "BD", SlotKind.Hands => "AM", _ => "LG" };
            PartModel? Load(int id) => Gendered(prefix, id, female);
            var model = Load(a.ModelId);
            if (model == null)
            {
                notes.Add($"{a.Slot}: no parts file for model {prefix}_*_{a.ModelId:D4}");
                // Show the bare body there rather than a hole.
                if (a.ModelId != 0 && DrawModelZero && _table.Bare(a.Slot) is { } bare && bare.ModelId != a.ModelId) model = Load(bare.ModelId);
            }
            Add(a.Slot.ToString(), model, Matrix4x4.Identity);
        }

        if (MissingSkeleton != null) notes.Add(MissingSkeleton);
        if (skeleton == null) notes.Add($"chr\\{_skeletonFile} not found and no built-in skeleton: drawn unposed");
        if (pose.HidesWeapons) rightWeapon = leftWeapon = null;
        foreach (var (role, id, bone) in new[] { ("RightWeapon", rightWeapon, "R_Weapon"), ("LeftWeapon", leftWeapon, "L_Weapon") })
        {
            if (id is not int wid) continue;
            if (_table.WeaponModel(wid) is not int modelId) { notes.Add($"{role}: weapon row {wid} has no model id"); continue; }
            var model = LoadPart($"WP_A_{modelId:D4}");
            if (model == null) { notes.Add($"{role}: no parts file WP_A_{modelId:D4}"); continue; }
            // Another game's tables (DSR's GearPort ports): a malformed port is left to the caller's fallback, DS3's own model fitted.
            if (_table is not Ds3ModelTable && model.IsMalformedHeldItem) { notes.Add($"{role}: WP_A_{modelId:D4} is malformed (reaches {model.Reach():0.0} m from the grip)"); continue; }
            // Drawn, but offered to the caller's fallback (DS3's own model, when it has one).
            if (_table is DsrModelTable dsr && dsr.IsConverted(wid)) notes.Add($"{role}: WP_A_{modelId:D4} is GearPort's conversion of Dark Souls III's model");
            var at = skeleton?[bone] is { } bind ? bind * (deltas.TryGetValue(bone, out var d) ? d : Matrix4x4.Identity) : Matrix4x4.Identity;
            // The bind skeleton's hands are open and turned for a T-pose; the pose says how the weapon is really held.
            if (pose.Grips.TryGetValue(bone, out var grip))
            {
                grip.Translation = at.Translation;
                at = grip;
            }
            // DS2's shields are modelled in a frame of their own (forearm along -Y; greatshields facing -Y): into DS3's first.
            if (role == "LeftWeapon" && Pose.Ds2ShieldTurn(model.Name, model) is { } turn) at = turn * at;
            // A long weapon held forward and down rests its tip on the ground rather than running through it.
            at = Pose.RestOnFloor(at, model);
            Add(role, model, at, skin: false);
        }
        if (reshown.Count > 0) CutUnderPorts(parts, reshown);
        // Ported baked skin lying on DS3's own shown skin goes, whichever way it faces (DropBakedNear).
        if (_table is Ds3ModelTable && parts.Any(p => p.Role is "Chest" or "Hands" or "Legs" && MadeForOtherBody(p.Model) && p.Meshes.Any(m => IsBakedIn(p, m))))
            DropBakedNear(parts, parts.Where(p => p.Role == "Face").SelectMany(p => p.Meshes
                .Where(m => m.Material < p.Model.Materials.Count && p.Model.Materials[m.Material].Mtd.Contains("ChrCustom_Skin", StringComparison.OrdinalIgnoreCase))
                .Select(m => (p.Transform, m))));
        // Ported armour's own bare skin only where the character's skin is not shown (BakedSkin).
        return new AssembledCharacter(BakedSkin.Trim(parts), notes, WithFaceMap(look));
    }

    /// <summary><paramref name="pose"/> holding these weapon rows the way their kinds are held (<see cref="Pose.Holding"/>).</summary>
    public Pose Holding(Pose pose, int? rightWeapon, int? leftWeapon) => pose.Holding(
        rightWeapon is int r ? _table.WeaponKind(r) : HeldKind.Unknown, leftWeapon is int l ? _table.WeaponKind(l) : HeldKind.Unknown);

    readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte[]?> _faceMaps = new();

    /// <summary>
    /// The look with its face's own colour map (<see cref="FaceGenSkin.Map"/>): from the FaceGen texture coefficients DSR
    /// and DS2 keep (relative to the skin colour, which already holds their overall tone), or DS3's texture sliders.
    /// </summary>
    Appearance? WithFaceMap(Appearance? look)
    {
        if (look == null || look.FaceMap != null || FaceSkin is not { MapSize: > 0 } skin) return look;
        // Over a mean face that is the skin itself (DSR's own), the map is the face's colour as it is; over DS3's grey mean, relative.
        bool relative = look.TextureCoefficients is { Length: > 0 } && !skin.MeanIsSkin;
        float[]? tex = relative ? look.TextureCoefficients : look.Sliders is { Length: > 0 } s && FaceGen is { } fg ? fg.SolveTexture(s) : null;
        if (tex == null || tex.All(c => MathF.Abs(c) < 1e-4f)) return look;
        string key = (relative ? "r" : "s") + string.Join(',', tex.Select(c => MathF.Round(c, 3)));
        var map = _faceMaps.GetOrAdd(key, _ => skin.Map(tex, relative));
        if (_faceMaps.Count > 64) _faceMaps.Clear();
        return map == null ? look : look with { FaceMap = map };
    }

    /// <summary>
    /// The body's bone moves for a pose with these hands: an empty hand keeps the clip's own hand (PoseHands.ForHands), and on
    /// the standing idle an empty arm hangs nearer the body, the elbow a little bent (PoseHands.Relax). Pieces fitted from
    /// another game (BodyFit) take the same moves, or their sleeves stood off DS3's relaxed arms. Empty without a skeleton.
    /// </summary>
    public IReadOnlyDictionary<string, Matrix4x4> Solve(Pose pose, bool rightHolds, bool leftHolds)
    {
        if (_skeleton.Value is not { } skeleton) return new Dictionary<string, Matrix4x4>();
        var solved = pose.ForHands(rightHolds, leftHolds).Solve(skeleton);
        if (!IsStandingIdle(pose)) return solved;
        var relaxed = new Dictionary<string, Matrix4x4>(solved);
        PoseHands.Relax(relaxed, skeleton, !rightHolds, !leftHolds);
        return relaxed;
    }

    /// <summary>DS3's standing idle, on DS3's skeleton or carried over to DS2's or DSR's (Ds3IdleOnDs2 ...): the pose an empty arm relaxes in.</summary>
    public static bool IsStandingIdle(Pose pose) => pose.Name.StartsWith(Pose.Ds3Idle.Name, StringComparison.Ordinal) && !pose.HidesWeapons;

    /// <summary>Whether a weapon row will be drawn in a hand (it has a model and its part file is there).</summary>
    public bool Holds(int? weapon) => weapon is int w && _table.WeaponModel(w) is int model && LoadPart($"WP_A_{model:D4}") != null;

    PartModel? LoadHelm(ArmorModel a, bool female = false) => Gendered("HD", a.ModelId, female);

    /// <summary>An armor part in the wearer's cut: a man's _M_ first, a woman's _F_ first, then the shared _A_ and the other.</summary>
    PartModel? Gendered(string prefix, int id, bool female) => female
        ? LoadPart($"{prefix}_F_{id:D4}") ?? LoadPart($"{prefix}_A_{id:D4}") ?? LoadPart($"{prefix}_M_{id:D4}")
        : LoadPart($"{prefix}_M_{id:D4}") ?? LoadPart($"{prefix}_A_{id:D4}") ?? LoadPart($"{prefix}_F_{id:D4}");

    /// <summary>
    /// Shows again the face and head skin that only the helmet hides but that the helmet does not actually cover.
    /// Some rows (open helms, caps, many of Bonfire Collection's DS2 ports) hide the whole face, which leaves an empty
    /// hole or a hat floating over nothing. A mask group counts as covered when most of its points, looking straight
    /// out from the skin, hit the helmet within a hand's width. Hair stays hidden: it pokes through helmets.
    /// </summary>
    void UncoverFace(HashSet<int> hidden, IReadOnlyList<ArmorModel> armor, PartModel helm, IReadOnlyList<string> bodyParts) =>
        Uncover(hidden, armor, SlotKind.Head, helm, bodyParts);

    /// <summary>
    /// Shows again the body skin that only <paramref name="slot"/>'s row hides but that its part does not cover (see
    /// <see cref="UncoverFace"/>).
    /// </summary>
    void Uncover(HashSet<int> hidden, IReadOnlyList<ArmorModel> armor, SlotKind slot, PartModel piece, IReadOnlyList<string> bodyParts)
    {
        var byHead = armor.Where(a => a.Slot == slot).SelectMany(a => a.HiddenGroups)
            .Except(armor.Where(a => a.Slot != slot).SelectMany(a => a.HiddenGroups)).ToHashSet();
        var cover = new HelmCover(piece, m => GameDraws(piece, m));
        if (byHead.Count == 0 || cover.IsEmpty) return;
        // A group goes by its skin, which counts as covered where it stands out through the helmet too (see HelmCover.Covers).
        // Eyes, brows and lashes go with it: they sit inside the head, where the far side of an open helm lies just behind
        // them (Cale's Helm's cheek guards took its upper face away, leaving a black hole).
        var samples = new Dictionary<int, (List<(Vector3 P, Vector3 N)> Skin, List<(Vector3 P, Vector3 N)> Other)>();
        foreach (var name in bodyParts.Where(b => !b.StartsWith("HR", StringComparison.OrdinalIgnoreCase)))
        {
            if (LoadPart(name) is not { } part) continue;
            foreach (var m in part.Meshes)
            {
                if (!byHead.Contains(m.MaskGroup) || IsBodyHair(part, m)) continue;
                var lists = samples.TryGetValue(m.MaskGroup, out var l) ? l : samples[m.MaskGroup] = ([], []);
                bool skin = m.Material < part.Materials.Count && part.Materials[m.Material].Mtd.Contains("ChrCustom_Skin", StringComparison.OrdinalIgnoreCase);
                (skin ? lists.Skin : lists.Other).AddRange(HelmCover.Sample(m));
            }
        }
        foreach (var (group, (skin, other)) in samples)
            if (skin.Count > 0 ? !cover.Covers(skin, inside: true) : other.Count > 0 && !cover.Covers(other))
                hidden.Remove(group);
    }

    /// <summary>
    /// The body's meshes in <paramref name="groups"/> (shown again under a ported piece with baked skin) less the triangles
    /// the ported pieces' cloth covers (<see cref="BakedSkin.HideUnder"/>): the skin shows where the piece leaves it bare and
    /// doesn't poke through the cloth.
    /// </summary>
    /// <summary>
    /// A cut-out mesh of a ported piece (its material named _Alp: fishnet, straps on a card, frayed hems), mostly see-through.
    /// Counted as cover, the Lion Warrior Skirt's net over the thighs hid DS3's thighs and left holes on DSR's body.
    /// </summary>
    static bool SeeThrough(PartModel p, PartMesh m) => m.Material < p.Materials.Count
        && (p.Materials[m.Material].Name.Contains("_Alp", StringComparison.OrdinalIgnoreCase) || p.Materials[m.Material].Mtd.Contains("_Alp", StringComparison.OrdinalIgnoreCase));

    static void CutUnderPorts(List<PlacedPart> parts, IReadOnlySet<int> groups)
    {
        bool Baked(PlacedPart p, PartMesh m) => m.Material < p.Model.Materials.Count
            && p.Model.Materials[m.Material].Albedo is string a && BakedSkin.IsAlbedo(a, onDs3Body: true);
        var cover = parts.Where(p => p.Role is "Chest" or "Hands" or "Legs" && MadeForOtherBody(p.Model))
            .Select(p =>
            {
                var keep = Enumerable.Range(0, p.Meshes.Count).Where(k => !Baked(p, p.Meshes[k]) && !SeeThrough(p.Model, p.Meshes[k])).ToList();
                return p with { VisibleMeshes = keep.Select(k => p.VisibleMeshes[k]).ToList(), Meshes = keep.Select(k => p.Meshes[k]).ToList() };
            }).Where(p => p.Meshes.Count > 0).ToList();
        if (cover.Count == 0) return;
        for (int i = 0; i < parts.Count; i++)
        {
            var p = parts[i];
            if (p.Role != "Face") continue;
            var cut = Enumerable.Range(0, p.Meshes.Count).Where(k => groups.Contains(p.Meshes[k].MaskGroup)).ToList();
            if (cut.Count == 0) continue;
            var sub = p with { VisibleMeshes = cut.Select(k => p.VisibleMeshes[k]).ToList(), Meshes = cut.Select(k => p.Meshes[k]).ToList() };
            var left = BakedSkin.HideUnder(sub, cover);
            var after = new Dictionary<int, PartMesh>();
            if (left != null) for (int j = 0; j < left.Meshes.Count; j++) after[left.VisibleMeshes[j]] = left.Meshes[j];
            var visible = new List<int>();
            var meshes = new List<PartMesh>();
            for (int k = 0; k < p.Meshes.Count; k++)
            {
                if (!cut.Contains(k)) { visible.Add(p.VisibleMeshes[k]); meshes.Add(p.Meshes[k]); }
                else if (after.TryGetValue(p.VisibleMeshes[k], out var m)) { visible.Add(p.VisibleMeshes[k]); meshes.Add(m); }
            }
            parts[i] = p with { VisibleMeshes = visible, Meshes = meshes };
            // The piece's baked skin over those groups goes, under the cloth's edge too, where DS3's skin is cut away beneath
            // (BakedSkin.Trim keeps it there): a salmon rim stood out round the elbow below the sleeve.
            DropBakedNear(parts, sub.Meshes.Select(m => (p.Transform, m)));
        }
    }

    /// <summary>
    /// Takes out of the ported pieces' baked skin every triangle whose corners all lie within <see cref="BakedReach"/> of
    /// <paramref name="skin"/> (DS3's own skin): there DS3's skin is the character's, and the baked copy only stood off it in
    /// lighter patches (the Xanthous Overcoat's neck flaps beside the collar, which <see cref="BakedSkin.Trim"/>'s rays
    /// along the normal missed: the collar lay between them and the neck).
    /// </summary>
    static void DropBakedNear(List<PlacedPart> parts, IEnumerable<(Matrix4x4 Transform, PartMesh Mesh)> skin)
    {
        var near = new Dictionary<(int, int, int), List<Vector3>>();
        (int, int, int) Cell(Vector3 v) => ((int)MathF.Floor(v.X / BakedReach), (int)MathF.Floor(v.Y / BakedReach), (int)MathF.Floor(v.Z / BakedReach));
        foreach (var (tr, m) in skin)
            for (int v = 0; v < m.VertexCount; v++)
            {
                var at = Vector3.Transform(new Vector3(m.Positions[v * 3], m.Positions[v * 3 + 1], m.Positions[v * 3 + 2]), tr);
                var c = Cell(at);
                if (!near.TryGetValue(c, out var l)) near[c] = l = [];
                l.Add(at);
            }
        if (near.Count == 0) return;
        bool Over(Vector3 at)
        {
            var (x, y, z) = Cell(at);
            for (int dx = -1; dx <= 1; dx++) for (int dy = -1; dy <= 1; dy++) for (int dz = -1; dz <= 1; dz++)
                if (near.TryGetValue((x + dx, y + dy, z + dz), out var l) && l.Any(q => Vector3.DistanceSquared(q, at) < BakedReach * BakedReach)) return true;
            return false;
        }
        for (int j = 0; j < parts.Count; j++)
        {
            var q = parts[j];
            if (q.Role is not ("Chest" or "Hands" or "Legs") || !MadeForOtherBody(q.Model)) continue;
            var qv = new List<int>();
            var qm = new List<PartMesh>();
            for (int k = 0; k < q.Meshes.Count; k++)
            {
                var m = q.Meshes[k];
                if (IsBakedIn(q, m))
                {
                    var kept = new List<int>(m.Indices.Length);
                    for (int t = 0; t + 2 < m.Indices.Length; t += 3)
                    {
                        Vector3 Corner(int c) => Vector3.Transform(new Vector3(m.Positions[c * 3], m.Positions[c * 3 + 1], m.Positions[c * 3 + 2]), q.Transform);
                        if (!(Over(Corner(m.Indices[t])) && Over(Corner(m.Indices[t + 1])) && Over(Corner(m.Indices[t + 2]))))
                            kept.AddRange([m.Indices[t], m.Indices[t + 1], m.Indices[t + 2]]);
                    }
                    if (kept.Count == 0) continue;
                    if (kept.Count < m.Indices.Length) m = m with { Indices = kept.ToArray() };
                }
                qv.Add(q.VisibleMeshes[k]);
                qm.Add(m);
            }
            parts[j] = q with { VisibleMeshes = qv, Meshes = qm };
        }
    }

    static bool IsBakedIn(PlacedPart p, PartMesh m) => m.Material < p.Model.Materials.Count
        && p.Model.Materials[m.Material].Albedo is string a && BakedSkin.IsAlbedo(a, onDs3Body: true);

    /// <summary>How near DS3's skin (of a group shown again under a port) the port's baked skin goes (CutUnderPorts).</summary>
    const float BakedReach = 0.05f;

    static string PrefixOf(SlotKind slot) => slot switch { SlotKind.Head => "HD", SlotKind.Chest => "BD", SlotKind.Hands => "AM", _ => "LG" };

    /// <summary>
    /// A piece modelled for another game's body: Bonfire Collection's DS3 rows of DS2 armour keep DS2's diffuse maps
    /// (*_d; DS3's own are *_a). All 429 of them in the regulation do, none of DS3's 365 own pieces.
    /// </summary>
    internal static bool MadeForOtherBody(PartModel piece) =>
        piece.Materials.Any(m => m.Albedo?.EndsWith("_d", StringComparison.OrdinalIgnoreCase) == true);

    /// <summary>
    /// Hides each body group <paramref name="piece"/> covers nearly whole (<see cref="HelmCover.Covers"/>, at
    /// <see cref="HideCoveredShare"/> of its points), the skin baked into the piece left out of the cover: DS3's own skin
    /// stays where that is all the piece has there.
    /// </summary>
    void HideCovered(HashSet<int> hidden, PartModel piece, IReadOnlyList<string> bodyParts, float share, bool solidOnly = false)
    {
        var cover = new HelmCover(piece, m => GameDraws(piece, m) && !(solidOnly && SeeThrough(piece, m)) && !(m.Material < piece.Materials.Count
            && piece.Materials[m.Material].Albedo is string a && BakedSkin.IsAlbedo(a, onDs3Body: true)));
        if (cover.IsEmpty) return;
        var samples = new Dictionary<int, List<(Vector3 P, Vector3 N)>>();
        foreach (var name in bodyParts.Where(b => !b.StartsWith("HR", StringComparison.OrdinalIgnoreCase)))
        {
            if (LoadPart(name) is not { } part) continue;
            foreach (var m in part.Meshes)
            {
                if (m.MaskGroup < 0 || hidden.Contains(m.MaskGroup) || IsBodyHair(part, m)) continue;
                var list = samples.TryGetValue(m.MaskGroup, out var l) ? l : samples[m.MaskGroup] = [];
                list.AddRange(HelmCover.Sample(m));
            }
        }
        foreach (var (group, points) in samples)
            if (points.Count > 0 && cover.Covers(points, share, inside: true, facing: false)) hidden.Add(group);
    }

    /// <summary>How much of a body group a ported piece must cover for the group to be hidden under it: nearly all, so no
    /// skin that shows beside the piece goes with it.</summary>
    const float HideCoveredShare = 0.85f;

    /// <summary>The same for leg pieces, a little lower: trousers wrap the leg, and what the rays miss of a thigh group is the
    /// crease between the legs, out of sight. Drakeblood Leggings cover 84% of the thigh skin, which drew through above the knee.</summary>
    const float HideCoveredLegShare = 0.8f;

    /// <summary>The bare body's body-hair overlay (FC parts' ChrCustom_Hair meshes): an alpha layer drawn over the skin.</summary>
    internal static bool IsBodyHair(PartModel part, PartMesh mesh) =>
        part.Name.StartsWith("fc_", StringComparison.OrdinalIgnoreCase) && mesh.Material < part.Materials.Count
        && part.Materials[mesh.Material].Mtd.Contains("ChrCustom_Hair", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Whether the game has the mesh's material shader. DS3's Black Witch Hat (hd_m_8250 / hd_f_8250) still carries six
    /// cloth meshes from DS2 whose MTDs (N:\FRPG2\...\P[Cloth][Ibl]_Alp_1bit.mtd, P[Ibl][DSB].mtd) are not in DS3's
    /// mtd\allmaterialbnd.mtdbnd.dcx, and their texture is in no DS3 file: the game draws no veil, the preview drew a
    /// flat beige one. True for every mesh when the data has no material list (DS2 folders, tests without mtd\).
    /// </summary>
    internal bool GameDraws(PartModel part, PartMesh mesh) =>
        _mtds.Value is not { } mtds || mesh.Material >= part.Materials.Count || mtds.Contains(part.Materials[mesh.Material].MtdFile);

    /// <summary>
    /// The MTD file names of the first material binder in the data folders, in search order: DS3's
    /// mtd\allmaterialbnd.mtdbnd.dcx, DSR's mtd\Mtd.mtdbnd(.dcx) (a full list of DSR's materials, which GearPort's DSR
    /// parts also use). Null when there is none.
    /// </summary>
    HashSet<string>? ReadMtdList()
    {
        foreach (var dir in _dataDirs)
            foreach (var file in new[] { "allmaterialbnd.mtdbnd.dcx", "Mtd.mtdbnd.dcx", "Mtd.mtdbnd" })
            {
                string path = Path.Combine(dir, "mtd", file);
                if (!File.Exists(path)) continue;
                try
                {
                    var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var f in PartModel.ReadBinder(path).Files)
                        names.Add(f.Name[(f.Name.LastIndexOfAny(['\\', '/']) + 1)..]);
                    if (names.Count > 0) return names;
                }
                catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException or NotSupportedException or IOException) { }
            }
        return null;
    }

    /// <summary>The part file of one armor piece or weapon (DS3 row), for item icons and item previews. Null when it has none.</summary>
    public PartModel? ItemPart(DSCollection.Core.Model.ItemCategory category, int ds3Row)
    {
        if (category == DSCollection.Core.Model.ItemCategory.Weapon)
            return _table.WeaponModel(ds3Row) is int w ? LoadPart($"WP_A_{w:D4}") : null;
        if (category != DSCollection.Core.Model.ItemCategory.Armor || _table.Armor(ds3Row) is not { ModelId: > 0 } a) return null;
        string prefix = a.Slot switch { SlotKind.Head => "HD", SlotKind.Chest => "BD", SlotKind.Hands => "AM", _ => "LG" };
        return LoadPart($"{prefix}_M_{a.ModelId:D4}") ?? LoadPart($"{prefix}_A_{a.ModelId:D4}") ?? LoadPart($"{prefix}_F_{a.ModelId:D4}");
    }

    public PartModel? LoadPart(string name) => _cache.GetOrAdd(name.ToUpperInvariant(), n =>
    {
        string? path = Find("parts", n.ToLowerInvariant() + ".partsbnd.dcx");
        if (path == null) return null;
        // Low-detail "_l" parts can carry the textures the full part leaves out (faces do this).
        string lowPath = path.Replace(".partsbnd.dcx", "_l.partsbnd.dcx", StringComparison.OrdinalIgnoreCase);
        var extra = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        if (File.Exists(lowPath))
        {
            try
            {
                foreach (var f in PartModel.ReadBinder(lowPath).Files.Where(f => f.Name.EndsWith(".tpf", StringComparison.OrdinalIgnoreCase)))
                    foreach (var t in TPF.Read(f.Bytes).Textures) extra.TryAdd(t.Name.ToLowerInvariant(), t.Bytes);
            }
            catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException or NotSupportedException) { extra.Clear(); }
        }
        // Skin, underwear and body-hair textures of the bare body and face live in parts\common_body.tpf (DS3) or
        // parts\Common_Body.tpf (DSR).
        foreach (var (k, v) in _commonBody.Value) extra.TryAdd(k, v);
        // Chainmail layers and visor holes (Hawkwood's helm, Lion Knight Albert's chest) use DS3's shared other\systex.tpf.
        // Only those: its SYSTEX_Dummy* maps are placeholders the game swaps at run time (SYSTEX_DummyBurn_em, in nearly
        // every armor's emissive slot, is the burning effect and drew orange streaks on Creighton's cloak).
        foreach (var (k, v) in _sysTex.Value)
            if (k.StartsWith("chainmail", StringComparison.OrdinalIgnoreCase) || k.StartsWith("holeblack", StringComparison.OrdinalIgnoreCase))
                extra.TryAdd(k, v);
        // Rigid meshes (no bone weights) keep their vertices in their node's space, as in map pieces: DS3's Dagger sits
        // 0.89 m down its root node, DSR's Greatsword of Artorias on a node turned a quarter round.
        // Except Bonfire's DS2 shield ports, whose vertices are already in place (Pose.IsDs2ShieldPort).
        bool placed = !Pose.IsDs2ShieldPort(Path.GetFileName(path).Split('.')[0]);
        try { return PartModel.ReadPartsbnd(path, extra, rigidInModelSpace: placed, rigidBoneInNormalW: placed); }
        catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException or NotSupportedException or IndexOutOfRangeException) { return null; }
    });

    IReadOnlyDictionary<string, byte[]> ReadCommonBody() =>
        ReadTpfs("parts", "common_body.tpf.dcx", "common_body_m.tpf.dcx", "Common_Body.tpf", "Common_Body_M.tpf");

    /// <summary>The textures of every one of these .tpf files found in <paramref name="folder"/>.</summary>
    IReadOnlyDictionary<string, byte[]> ReadTpfs(string folder, params string[] files)
    {
        var textures = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in files)
        {
            if (Find(folder, file) is not { } path) continue;
            try
            {
                foreach (var t in TPF.Read(path).Textures) textures.TryAdd(t.Name.ToLowerInvariant(), t.Bytes);
            }
            catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException or NotSupportedException) { }
        }
        return textures;
    }

    string? Find(string folder, string file)
    {
        // DS3's files are lower case, DSR's upper case; on a case-sensitive file system try both.
        foreach (var dir in _dataDirs)
            foreach (var name in new[] { file, file.ToUpperInvariant().Replace(".PARTSBND.DCX", ".partsbnd.dcx").Replace(".TPF", ".tpf") })
            {
                string p = Path.Combine(dir, folder, name);
                if (File.Exists(p)) return p;
            }
        return null;
    }
}
