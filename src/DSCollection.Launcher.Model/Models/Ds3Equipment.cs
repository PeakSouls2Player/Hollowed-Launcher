using System.Collections.Concurrent;
using System.Numerics;
using DSCollection.Launcher.Model.Inventory;
using SoulsFormats;

namespace DSCollection.Launcher.Model.Models;

/// <summary>An armor row's model: which parts file and which mask groups of the other parts it hides.</summary>
public sealed record ArmorModel(int Id, SlotKind Slot, int ModelId, int Gender, IReadOnlySet<int> HiddenGroups);

/// <summary>
/// DS3 armor and weapon model ids, read from a regulation (Data0.bdt) with the Smithbox/Paramdex layouts in
/// data/ref/paramdefs/DS3. With Bonfire Collection's regulation this also covers the DS2 rows (40000000+, 80000000+).
/// </summary>
public sealed class Ds3ModelTable
{
    readonly Dictionary<int, ArmorModel> _armor = new();
    readonly Dictionary<int, int> _weapons = new();

    public string Regulation { get; }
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
            if (row["equipModelId"] is { } c) _weapons.TryAdd(row.ID, Convert.ToInt32(c.Value));
    }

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
    readonly Ds3ModelTable _table;
    readonly ConcurrentDictionary<string, PartModel?> _cache = new(StringComparer.OrdinalIgnoreCase);
    readonly Lazy<Skeleton?> _skeleton;
    readonly Lazy<IReadOnlyDictionary<string, byte[]>> _commonBody;

    /// <param name="dataDirs">Unpacked DS3 folders holding parts\ and chr\, searched in order (mod build first).</param>
    public Ds3CharacterAssembler(IReadOnlyList<string> dataDirs, Ds3ModelTable table)
    {
        _dataDirs = dataDirs;
        _table = table;
        _skeleton = new(() => Find("chr", "c0000.chrbnd.dcx") is { } p ? Skeleton.ReadChrbnd(p) : null);
        _commonBody = new(ReadCommonBody);
    }

    public Ds3ModelTable Table => _table;

    /// <summary>
    /// Body and head parts under the armor, in DS3's facegen split: FC_M_0000 is the whole bare body (in mask groups),
    /// FG_A_0100 the face, FG_A_1500/1600 the eyes, FG_A_20xx eyebrows, HR_A_xxxx hair. Helmets hide them through masks.
    /// A part that is not found is skipped.
    /// </summary>
    public IReadOnlyList<string> BodyParts { get; set; } = ["FC_M_0000", "FG_A_0100", "FG_A_1500", "FG_A_1600", "FG_A_2001", "HR_A_0001"];

    public AssembledCharacter Assemble(int? head, int? chest, int? hands, int? legs, int? rightWeapon, int? leftWeapon, Pose? pose = null,
        Appearance? look = null)
    {
        IReadOnlyList<string> bodyParts = look != null ? ["FC_M_0000", .. look.HeadParts()] : BodyParts;
        pose ??= Pose.Rest;
        var skeleton = _skeleton.Value;
        var deltas = skeleton != null ? pose.Solve(skeleton) : new Dictionary<string, Matrix4x4>();
        var notes = new List<string>();
        var armor = new List<ArmorModel>();
        foreach (var (slot, id) in new[] { (SlotKind.Head, head), (SlotKind.Chest, chest), (SlotKind.Hands, hands), (SlotKind.Legs, legs) })
        {
            var a = id is int v ? _table.Armor(v) : null;
            if (id is int missing && a == null) notes.Add($"{slot}: armor row {missing} is not in {Path.GetFileName(_table.Regulation)}");
            if ((a ?? _table.Bare(slot)) is { } use) armor.Add(use);
        }
        var hidden = new HashSet<int>(armor.SelectMany(a => a.HiddenGroups));
        var helm = armor.FirstOrDefault(a => a.Slot == SlotKind.Head && a.ModelId != 0) is { } h ? LoadHelm(h) : null;
        if (helm != null) UncoverFace(hidden, armor, helm, bodyParts);

        var parts = new List<PlacedPart>();
        void Add(string role, PartModel? model, Matrix4x4 transform, bool skin = true)
        {
            if (model == null) return;
            var visible = Enumerable.Range(0, model.Meshes.Count)
                .Where(i => (model.Meshes[i].MaskGroup < 0 || !hidden.Contains(model.Meshes[i].MaskGroup)) && !IsBodyHair(model, model.Meshes[i]))
                .ToList();
            var meshes = visible.Select(i =>
            {
                var m = model.Meshes[i];
                if (!skin || deltas.Count == 0) return m;
                var (p, n, t) = Pose.Skin(m, model.NodeNames, deltas);
                return m with { Positions = p, Normals = n, Tangents = t };
            }).ToList();
            parts.Add(new PlacedPart(role, model, transform, visible, meshes));
        }

        foreach (var body in bodyParts)
            Add(body.StartsWith("FC", StringComparison.OrdinalIgnoreCase) ? "Face" : body, LoadPart(body), Matrix4x4.Identity);
        foreach (var a in armor)
        {
            if (a.ModelId == 0) continue;
            string prefix = a.Slot switch { SlotKind.Head => "HD", SlotKind.Chest => "BD", SlotKind.Hands => "AM", _ => "LG" };
            var model = LoadPart($"{prefix}_M_{a.ModelId:D4}") ?? LoadPart($"{prefix}_A_{a.ModelId:D4}") ?? LoadPart($"{prefix}_F_{a.ModelId:D4}");
            if (model == null) notes.Add($"{a.Slot}: no parts file for model {prefix}_*_{a.ModelId:D4}");
            Add(a.Slot.ToString(), model, Matrix4x4.Identity);
        }

        if (skeleton == null && (rightWeapon ?? leftWeapon) != null) notes.Add("chr\\c0000.chrbnd.dcx not found: weapons are placed at the origin");
        foreach (var (role, id, bone) in new[] { ("RightWeapon", rightWeapon, "R_Weapon"), ("LeftWeapon", leftWeapon, "L_Weapon") })
        {
            if (id is not int wid) continue;
            if (_table.WeaponModel(wid) is not int modelId) { notes.Add($"{role}: weapon row {wid} has no model id"); continue; }
            var model = LoadPart($"WP_A_{modelId:D4}");
            if (model == null) { notes.Add($"{role}: no parts file WP_A_{modelId:D4}"); continue; }
            var at = skeleton?[bone] is { } bind ? bind * (deltas.TryGetValue(bone, out var d) ? d : Matrix4x4.Identity) : Matrix4x4.Identity;
            // The bind skeleton's hands are open and turned for a T-pose; the pose says how the weapon is really held.
            if (pose.Grips.TryGetValue(bone, out var grip))
            {
                grip.Translation = at.Translation;
                at = grip;
            }
            Add(role, model, at, skin: false);
        }
        return new AssembledCharacter(parts, notes, look);
    }

    PartModel? LoadHelm(ArmorModel a) => LoadPart($"HD_M_{a.ModelId:D4}") ?? LoadPart($"HD_A_{a.ModelId:D4}") ?? LoadPart($"HD_F_{a.ModelId:D4}");

    /// <summary>
    /// Shows again the face and head skin that only the helmet hides but that the helmet does not actually cover.
    /// Some rows (open helms, caps, many of Bonfire Collection's DS2 ports) hide the whole face, which leaves an empty
    /// hole or a hat floating over nothing. A mask group counts as covered when most of its points, looking straight
    /// out from the skin, hit the helmet within a hand's width. Hair stays hidden: it pokes through helmets.
    /// </summary>
    void UncoverFace(HashSet<int> hidden, IReadOnlyList<ArmorModel> armor, PartModel helm, IReadOnlyList<string> bodyParts)
    {
        var byHead = armor.Where(a => a.Slot == SlotKind.Head).SelectMany(a => a.HiddenGroups)
            .Except(armor.Where(a => a.Slot != SlotKind.Head).SelectMany(a => a.HiddenGroups)).ToHashSet();
        if (byHead.Count == 0) return;
        var tris = new List<(Vector3 A, Vector3 B, Vector3 C)>();
        foreach (var m in helm.Meshes)
            for (int i = 0; i + 2 < m.Indices.Length; i += 3)
                tris.Add((At(m, m.Indices[i]), At(m, m.Indices[i + 1]), At(m, m.Indices[i + 2])));
        if (tris.Count == 0) return;

        var samples = new Dictionary<int, List<(Vector3 P, Vector3 N)>>();
        foreach (var name in bodyParts.Where(b => !b.StartsWith("HR", StringComparison.OrdinalIgnoreCase)))
        {
            if (LoadPart(name) is not { } part) continue;
            foreach (var m in part.Meshes)
            {
                if (!byHead.Contains(m.MaskGroup) || IsBodyHair(part, m)) continue;
                var list = samples.TryGetValue(m.MaskGroup, out var l) ? l : samples[m.MaskGroup] = [];
                int step = Math.Max(1, m.VertexCount / 60);
                for (int v = 0; v < m.VertexCount; v += step)
                {
                    var n = new Vector3(m.Normals[v * 3], m.Normals[v * 3 + 1], m.Normals[v * 3 + 2]);
                    if (n.LengthSquared() > 0) list.Add((At(m, v), Vector3.Normalize(n)));
                }
            }
        }
        foreach (var (group, points) in samples)
        {
            if (points.Count == 0) continue;
            int covered = points.Count(p => tris.Any(t => Hit(p.P + p.N * 0.002f, p.N, t.A, t.B, t.C, 0.12f)));
            if (covered < points.Count * 0.6f) hidden.Remove(group);
        }
    }

    /// <summary>The bare body's body-hair overlay (FC parts' ChrCustom_Hair meshes): an alpha layer drawn over the skin.</summary>
    internal static bool IsBodyHair(PartModel part, PartMesh mesh) =>
        part.Name.StartsWith("fc_", StringComparison.OrdinalIgnoreCase) && mesh.Material < part.Materials.Count
        && part.Materials[mesh.Material].Mtd.Contains("ChrCustom_Hair", StringComparison.OrdinalIgnoreCase);

    static Vector3 At(PartMesh m, int v) => new(m.Positions[v * 3], m.Positions[v * 3 + 1], m.Positions[v * 3 + 2]);

    static bool Hit(Vector3 origin, Vector3 dir, Vector3 a, Vector3 b, Vector3 c, float maxDistance)
    {
        var e1 = b - a;
        var e2 = c - a;
        var p = Vector3.Cross(dir, e2);
        float det = Vector3.Dot(e1, p);
        if (MathF.Abs(det) < 1e-9f) return false;
        float inv = 1f / det;
        var s = origin - a;
        float u = Vector3.Dot(s, p) * inv;
        if (u < 0 || u > 1) return false;
        var q = Vector3.Cross(s, e1);
        float v = Vector3.Dot(dir, q) * inv;
        if (v < 0 || u + v > 1) return false;
        float t = Vector3.Dot(e2, q) * inv;
        return t > 0 && t < maxDistance;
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
                foreach (var f in BND4.Read(lowPath).Files.Where(f => f.Name.EndsWith(".tpf", StringComparison.OrdinalIgnoreCase)))
                    foreach (var t in TPF.Read(f.Bytes).Textures) extra.TryAdd(t.Name.ToLowerInvariant(), t.Bytes);
            }
            catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException or NotSupportedException) { extra.Clear(); }
        }
        // Skin, underwear and body-hair textures of the bare body and face live in parts\common_body.tpf.
        if (n.StartsWith("FC_") || n.StartsWith("FG_") || n.StartsWith("HR_"))
            foreach (var (k, v) in _commonBody.Value) extra.TryAdd(k, v);
        try { return PartModel.ReadPartsbnd(path, extra); }
        catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException or NotSupportedException or IndexOutOfRangeException) { return null; }
    });

    IReadOnlyDictionary<string, byte[]> ReadCommonBody()
    {
        var textures = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in new[] { "common_body.tpf.dcx", "common_body_m.tpf.dcx" })
        {
            if (Find("parts", file) is not { } path) continue;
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
        foreach (var dir in _dataDirs)
        {
            string p = Path.Combine(dir, folder, file);
            if (File.Exists(p)) return p;
        }
        return null;
    }
}
