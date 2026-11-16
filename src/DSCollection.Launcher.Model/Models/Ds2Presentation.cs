using System.Collections.Concurrent;
using System.Numerics;
using DSCollection.Launcher.Model.Inventory;
using SoulsFormats;

namespace DSCollection.Launcher.Model.Models;

/// <summary>
/// Which DS2 model shows a DS3 armor piece or weapon, from GearPort's tables (GearPort\out\ds3-to-ds2-armor.tsv and
/// ds3-to-ds2-weapons.tsv). Items DS2 already has keep DS2's own model; the rest use GearPort's converted models.
/// </summary>
public sealed class Ds2GearMap
{
    readonly Dictionary<int, int> _armor = new();
    readonly Dictionary<int, int> _itemModel = new();

    /// <summary>The ArmorParam model of a DS2 armour item GearPort ported (by DS2 ItemParam id), or null for DS2's own items.</summary>
    public int? PortedItemModel(int ds2ItemId) => _itemModel.TryGetValue(ds2ItemId, out int m) ? m : null;
    readonly Dictionary<int, (bool Shield, int[] Models)> _weapons = new();

    public Ds2GearMap(string gearPortOut)
    {
        foreach (var r in Rows(Path.Combine(gearPortOut, "ds3-to-ds2-armor.tsv")))
            if (int.TryParse(r["ds3Id"], out int id) && int.TryParse(r["ds2Model"], out int model)) _armor[id] = model;
        // The model each ported DS2 armour item really uses (its ArmorParam modelId), from port-ds2-armor's own log: a DS3 piece
        // with no mesh in DS3 (Dragon Arms/Legs, Man Serpent's Mask) is DS2's bare body 1001, not the model number its id
        // carries (am_3400, lg_3438 never exist).
        foreach (var r in Rows(Path.Combine(gearPortOut, "ds2", "armor.tsv")))
            if (r.GetValueOrDefault("result") == "ok" && int.TryParse(r.GetValueOrDefault("ds2Model"), out int model))
            {
                if (int.TryParse(r.GetValueOrDefault("ds2Item"), out int item)) _itemModel[item] = model;
                if (int.TryParse(r.GetValueOrDefault("ds3Id"), out int id)) _armor[id] = model;
            }
        foreach (var r in Rows(Path.Combine(gearPortOut, "ds3-to-ds2-weapons.tsv")))
        {
            if (!int.TryParse(r["ds3Id"], out int id)) continue;
            int.TryParse(r.GetValueOrDefault("ds2Model"), out int ported);
            int.TryParse(r.GetValueOrDefault("templateModel"), out int template);
            // "same weapon in DS2" items have no converted model: DS2's own one is the item.
            bool same = r.GetValueOrDefault("how", "").StartsWith("same", StringComparison.OrdinalIgnoreCase);
            int[] models = (same ? new[] { template, ported } : new[] { ported, template }).Where(m => m > 0).ToArray();
            if (!same) _converted.Add(id);
            _weapons[id] = (r.GetValueOrDefault("kind") == "shield", models);
            string type = r.GetValueOrDefault("ds2TypeName", "");
            _kinds[id] = r.GetValueOrDefault("kind") switch
            {
                "shield" => type.StartsWith("Greatshield", StringComparison.OrdinalIgnoreCase) ? HeldKind.Greatshield : HeldKind.Shield,
                "catalyst" => HeldKind.Catalyst,
                "ranged" => HeldKind.Bow,
                _ => HeldKind.Weapon,
            };
        }
    }

    readonly Dictionary<int, HeldKind> _kinds = new();
    readonly HashSet<int> _converted = new();

    /// <summary>
    /// The weapon's DS2 model is GearPort's re-encoding of DS3's own model (DS2 has no version of it). Those lose their
    /// nodes' offsets and scale (Astora's Straight Sword drew its rivets as a disc at the hand, the Giant Door Shield
    /// metres away); weapons are not skinned, so DS3's own model fitted to the body is the faithful one when it has one.
    /// </summary>
    public bool IsConverted(int ds3Id) => _converted.Contains(ds3Id) || _converted.Contains(ds3Id / 10000 * 10000);

    /// <summary>What a DS3 weapon row is held as on DS2's body (GearPort's kind and DS2 weapon type); upgrades use their base row.</summary>
    public HeldKind Kind(int ds3Id) =>
        _kinds.TryGetValue(ds3Id, out var k) || _kinds.TryGetValue(ds3Id / 10000 * 10000, out k) ? k : HeldKind.Unknown;

    public int ArmorCount => _armor.Count;
    public int WeaponCount => _weapons.Count;

    /// <summary>The DS2 parts model of a DS3 armor row.</summary>
    public int? Armor(int ds3Id) => _armor.TryGetValue(ds3Id, out int m) ? m : null;

    /// <summary>The DS2 parts models (best first) of a DS3 weapon row; upgrades and infusions use their base row.</summary>
    public (bool Shield, int[] Models)? Weapon(int ds3Id) =>
        _weapons.TryGetValue(ds3Id, out var w) || _weapons.TryGetValue(ds3Id / 10000 * 10000, out w) ? w : null;

    static IEnumerable<Dictionary<string, string>> Rows(string path)
    {
        if (!File.Exists(path)) yield break;
        string[]? header = null;
        foreach (var line in File.ReadLines(path))
        {
            if (line.Length == 0 || line.StartsWith('#')) continue;
            var cells = line.Split('\t');
            if (header == null) { header = cells; continue; }
            var row = new Dictionary<string, string>();
            for (int i = 0; i < header.Length && i < cells.Length; i++) row[header[i]] = cells[i];
            yield return row;
        }
    }
}

/// <summary>
/// The same character drawn on DS2's body: DS2's skeleton (model\chr\c0001.bnd), bare body parts (model 1001), a stock
/// NPC face, and the DS2 version of each DS3 item. Search folders are DS2 "model" folders (GearPort's pack first).
/// </summary>
public sealed class Ds2CharacterAssembler
{
    const int Bare = 1001;
    readonly IReadOnlyList<string> _modelDirs;
    readonly Ds2GearMap _map;

    /// <summary>GearPort's DS3 → DS2 tables this assembler draws ported pieces from.</summary>
    public Ds2GearMap Map => _map;
    readonly ConcurrentDictionary<string, PartModel?> _cache = new(StringComparer.OrdinalIgnoreCase);
    readonly Lazy<Skeleton?> _skeleton;
    readonly Lazy<IReadOnlyDictionary<string, byte[]>> _common;

    public Ds2CharacterAssembler(IReadOnlyList<string> modelDirs, Ds2GearMap map)
    {
        _modelDirs = modelDirs;
        _map = map;
        // The game's file, else the launcher's own copy (data\ref\skeletons\ds2-c0001.tsv): never an unposed figure.
        _skeleton = new(() => Find("chr", "c0001.bnd") is { } p ? Skeleton.ReadChrbnd(p) : Skeleton.Embedded("ds2-c0001"));
        _common = new(ReadCommon);
    }

    /// <summary>DS2's player skeleton (model\chr\c0001.bnd), or null when it is not found.</summary>
    public Skeleton? Skeleton => _skeleton.Value;

    /// <summary>The NPC head drawn for the character (face, eyes, brows, beard and hair in one DS2 part).</summary>
    public string Face { get; set; } = "FC_8100_M";

    /// <summary>DS2's FaceGen head for a player's own look (<see cref="Assemble"/>'s playerHead); null: the stock face.</summary>
    public Ds2FaceGen? FaceGen { get; init; }

    /// <summary>The stock face for a woman (DS2's female preset head).</summary>
    public string FemaleFace { get; set; } = "FC_8120_F";

    /// <summary>The pose used when <see cref="Assemble"/> is given none.</summary>
    public Pose RestPose { get; set; } = Pose.Ds2Rest;

    /// <param name="rightShield">With <paramref name="modelNumbers"/>: the hand's number is a shield's (sd_*), not a weapon's.</param>
    /// <param name="leftShield">As <paramref name="rightShield"/>, for the left hand.</param>
    /// <param name="modelNumbers">The ids are DS2's own part model numbers (hd_XXXX_m, wp_XXXX_m: an NPC's gear, the
    /// Bosses page's armoured humans), not DS3 items to look up in GearPort's table.</param>
    /// <param name="female">The _f parts and bare body (Rosabeth's dress is only bd_7630_f), each falling back to _m.</param>
    /// <param name="faceId">An NPC's own face part number (fc_7630_f), instead of <see cref="Face"/>.</param>
    public AssembledCharacter Assemble(int? head, int? chest, int? hands, int? legs, int? rightWeapon, int? leftWeapon, Pose? pose = null,
        Appearance? look = null, bool modelNumbers = false, bool female = false, int? faceId = null, Ds2Head? playerHead = null,
        bool rightShield = false, bool leftShield = false)
    {
        if (playerHead != null) female = playerHead.Female;
        string sex = female ? "f" : "m";
        PartModel? Gendered(string folder, string prefix, int model) =>
            LoadPart(folder, $"{prefix}_{model:D4}_{sex}") ?? (female ? LoadPart(folder, $"{prefix}_{model:D4}_m") : null);
        // Each hand closed around what it holds: an NPC's own model numbers tell by their folder (a weapon, else a shield).
        HeldKind KindOf(int? id) => id is not int v ? HeldKind.Unknown
            : !modelNumbers ? _map.Kind(v)
            : (v == rightWeapon && rightShield || v == leftWeapon && leftShield) && LoadPart("shield", $"sd_{v:D4}_m") != null ? HeldKind.Shield
            : LoadPart("weapon", $"wp_{v:D4}_m") != null ? HeldKind.Weapon : LoadPart("shield", $"sd_{v:D4}_m") != null ? HeldKind.Shield : HeldKind.Unknown;
        pose = (pose ?? RestPose).Holding(KindOf(rightWeapon), KindOf(leftWeapon));
        var skeleton = _skeleton.Value;
        var deltas = Solve(pose, rightWeapon != null, leftWeapon != null);
        var notes = new List<string>();
        var parts = new List<PlacedPart>();
        void Add(string role, PartModel model, Matrix4x4 transform, Func<PartMesh, bool>? keep = null, bool skin = true)
        {
            var visible = Enumerable.Range(0, model.Meshes.Count).Where(i => keep?.Invoke(model.Meshes[i]) ?? true).ToList();
            var meshes = visible.Select(i =>
            {
                var m = model.Meshes[i];
                if (!skin || deltas.Count == 0) return m;
                var (p, n, t) = Pose.Skin(m, model.NodeNames, deltas, model.NodeParents);
                return m with { Positions = p, Normals = n, Tangents = t };
            }).ToList();
            parts.Add(new PlacedPart(role, model, transform, visible, meshes));
        }

        PartModel? helm = null;
        foreach (var (slot, id, folder, prefix) in new[]
                 {
                     (SlotKind.Head, head, "head", "hd"), (SlotKind.Chest, chest, "body", "bd"),
                     (SlotKind.Hands, hands, "arm", "am"), (SlotKind.Legs, legs, "leg", "lg"),
                 })
        {
            int? model = id is int v ? modelNumbers ? v : _map.Armor(v) : null;
            if (id is int missing && model == null) notes.Add($"{slot}: no DS2 version of armor {missing} in GearPort's table");
            var part = model is int m ? Gendered(folder, prefix, m) : null;
            // the bare model on the head is no part at all (DS2 has no hd_1001: the face and hair are the bare head)
            if (model is int mm && part == null && !(mm == Bare && slot == SlotKind.Head)) notes.Add($"{slot}: {prefix}_{mm:D4}_{sex}.bnd not found");
            if (part == null && slot != SlotKind.Head) part = Gendered(folder, prefix, Bare);
            if (part == null) continue;
            if (slot == SlotKind.Head) helm = part;
            Add(slot.ToString(), part, Matrix4x4.Identity);
        }

        // A player's own head (DS2's FaceGen face, hair, brows, eyes, beard). Under a helmet DS2 keeps the head's skin and hides
        // the hair: hiding whole skin meshes the helmet mostly covers took the back of the head with it (a hole at MIKE's nape
        // under his hat, the hairline stubble hanging in the air).
        if (playerHead != null && FaceGen?.For(playerHead) is { Count: > 0 } own)
        {
            foreach (var p in own)
                Add("Face", p, Matrix4x4.Identity, m => helm == null || !IsHair(p, m));
        }
        // An NPC's own face, else the stock one (a woman's for a woman).
        else if (((faceId is int npc ? Gendered("face", "fc", npc) : null)
                  ?? (female ? LoadPart("face", FemaleFace) : null) ?? LoadPart("face", Face)) is { } face)
        {
            // Hair always goes under a helmet; the rest of the head shows where the helmet leaves it bare.
            var cover = helm != null ? new HelmCover(helm) : null;
            Add("Face", face, Matrix4x4.Identity, m =>
            {
                if (cover == null) return true;
                if (IsHair(face, m)) return false;
                return !cover.Covers(HelmCover.Sample(m).ToList());
            });
        }
        else notes.Add($"{Face}.bnd not found");

        if (pose.HidesWeapons) rightWeapon = leftWeapon = null;
        foreach (var (role, id, bone) in new[] { ("RightWeapon", rightWeapon, "R_Weapon"), ("LeftWeapon", leftWeapon, "L_Weapon") })
        {
            if (id is not int wid) continue;
            // A part number names a weapon or a shield; DS2 reuses numbers across the two folders (1290: a sword and Loyce's shield).
            if ((modelNumbers ? (role == "RightWeapon" ? rightShield : leftShield, [wid]) : _map.Weapon(wid)) is not { } w) { notes.Add($"{role}: no DS2 version of weapon {wid}"); continue; }
            var model = w.Models.Select(m => w.Shield
                    ? LoadPart("shield", $"sd_{m:D4}_m") ?? LoadPart("weapon", $"wp_{m:D4}_m")
                    : LoadPart("weapon", $"wp_{m:D4}_m") ?? LoadPart("shield", $"sd_{m:D4}_m"))
                .FirstOrDefault(m => m != null);
            if (model == null) { notes.Add($"{role}: no DS2 parts file for weapon {wid}"); continue; }
            // A malformed port is left to the caller's fallback (DS3's own model fitted to this body).
            if (!modelNumbers && model.IsMalformedHeldItem) { notes.Add($"{role}: DS2 part {model.Name} is malformed (reaches {model.Reach():0.0} m from the grip)"); continue; }
            // Drawn, but offered to the caller's fallback (DS3's own model, when it has one): see Ds2GearMap.IsConverted.
            if (!modelNumbers && _map.IsConverted(wid)) notes.Add($"{role}: {model.Name} is GearPort's conversion of Dark Souls III's model");
            var at = skeleton?[bone] is { } bind ? bind * (deltas.TryGetValue(bone, out var d) ? d : Matrix4x4.Identity) : Matrix4x4.Identity;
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
        return new AssembledCharacter(parts, notes, look);
    }

    /// <summary>
    /// DS2's body's bone moves for a pose with these hands: an empty hand keeps the clip's hand, and on the standing idle an
    /// empty arm hangs nearer the body (PoseHands.Relax). Pieces fitted to this body take the same moves. Empty without a skeleton.
    /// </summary>
    public IReadOnlyDictionary<string, Matrix4x4> Solve(Pose pose, bool rightHolds, bool leftHolds)
    {
        if (_skeleton.Value is not { } skeleton) return new Dictionary<string, Matrix4x4>();
        var solved = pose.ForHands(rightHolds, leftHolds).Solve(skeleton);
        if (!Ds3CharacterAssembler.IsStandingIdle(pose)) return solved;
        var relaxed = new Dictionary<string, Matrix4x4>(solved);
        PoseHands.Relax(relaxed, skeleton, !rightHolds, !leftHolds);
        return relaxed;
    }

    static bool IsHair(PartModel part, PartMesh mesh) =>
        mesh.Material < part.Materials.Count && part.Materials[mesh.Material].Mtd.Contains("[Hair]", StringComparison.OrdinalIgnoreCase)
        && !part.Materials[mesh.Material].Mtd.Contains("[decal]", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Whether a DS2 item id is a shield's (DS2 numbers its shields 11,000,000 to 11,999,999). Its part number alone cannot
    /// tell: DS2 reuses numbers across its weapon and shield folders, so Loyce Shield (11290000) drew wp_1290, a sword.
    /// </summary>
    public static bool IsShieldItem(int ds2ItemId) => ds2ItemId is >= 11_000_000 and < 12_000_000;
    public PartModel? LoadPart(string folder, string name) => _cache.GetOrAdd(folder + "/" + name, _ =>
    {
        if (Find(Path.Combine("parts", folder), name.ToLowerInvariant() + ".bnd") is not { } path) return null;
        // Rigid meshes keep their vertices in their node's space (see Ds3CharacterAssembler.LoadPart).
        // Except Bonfire's DS2 shield ports (Pose.IsDs2ShieldPort); DS2's own sd_* files are placed by their nodes.
        bool placed = !Pose.IsDs2ShieldPort(Path.GetFileName(path).Split('.')[0]);
        try { return PartModel.ReadPartsbnd(path, _common.Value, rigidInModelSpace: placed, rigidBoneInNormalW: placed); }
        catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException or NotSupportedException or IndexOutOfRangeException) { return null; }
    });

    // Bare skin and shared textures (BD_1001_M_1_d and the like) live in parts\common.commonbnd.dcx.
    IReadOnlyDictionary<string, byte[]> ReadCommon()
    {
        var textures = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        if (Find("parts", "common.commonbnd.dcx") is not { } path) return textures;
        try
        {
            foreach (var f in BND4.Read(path).Files.Where(f => f.Name.EndsWith(".tpf", StringComparison.OrdinalIgnoreCase)))
                foreach (var t in TPF.Read(f.Bytes).Textures) textures.TryAdd(t.Name.ToLowerInvariant(), t.Bytes);
        }
        catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException or NotSupportedException) { }
        return textures;
    }

    string? Find(string folder, string file)
    {
        foreach (var dir in _modelDirs)
        {
            string p = Path.Combine(dir, folder, file);
            if (File.Exists(p)) return p;
        }
        return null;
    }
}
