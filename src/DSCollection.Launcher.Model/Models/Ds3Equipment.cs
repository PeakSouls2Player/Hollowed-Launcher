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

public sealed record AssembledCharacter(IReadOnlyList<PlacedPart> Parts, IReadOnlyList<string> Notes);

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

    /// <param name="dataDirs">Unpacked DS3 folders holding parts\ and chr\, searched in order (mod build first).</param>
    public Ds3CharacterAssembler(IReadOnlyList<string> dataDirs, Ds3ModelTable table)
    {
        _dataDirs = dataDirs;
        _table = table;
        _skeleton = new(() => Find("chr", "c0000.chrbnd.dcx") is { } p ? Skeleton.ReadChrbnd(p) : null);
    }

    public Ds3ModelTable Table => _table;

    /// <summary>
    /// Body and head parts under the armor, in DS3's facegen split: FC_M_0000 is the whole bare body (in mask groups),
    /// FG_A_0100 the face, FG_A_1500/1600 the eyes, FG_A_20xx eyebrows, HR_A_xxxx hair. Helmets hide them through masks.
    /// A part that is not found is skipped.
    /// </summary>
    public IReadOnlyList<string> BodyParts { get; set; } = ["FC_M_0000", "FG_A_0100", "FG_A_1500", "FG_A_1600", "FG_A_2001", "HR_A_0001"];

    public AssembledCharacter Assemble(int? head, int? chest, int? hands, int? legs, int? rightWeapon, int? leftWeapon, Pose? pose = null)
    {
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

        var parts = new List<PlacedPart>();
        void Add(string role, PartModel? model, Matrix4x4 transform, bool skin = true)
        {
            if (model == null) return;
            var visible = Enumerable.Range(0, model.Meshes.Count).Where(i => model.Meshes[i].MaskGroup < 0 || !hidden.Contains(model.Meshes[i].MaskGroup)).ToList();
            var meshes = visible.Select(i =>
            {
                var m = model.Meshes[i];
                if (!skin || deltas.Count == 0) return m;
                var (p, n, t) = Pose.Skin(m, model.NodeNames, deltas);
                return m with { Positions = p, Normals = n, Tangents = t };
            }).ToList();
            parts.Add(new PlacedPart(role, model, transform, visible, meshes));
        }

        foreach (var body in BodyParts)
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
            Add(role, model, at, skin: false);
        }
        return new AssembledCharacter(parts, notes);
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
        Dictionary<string, byte[]>? extra = null;
        if (File.Exists(lowPath))
        {
            try
            {
                extra = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
                foreach (var f in BND4.Read(lowPath).Files.Where(f => f.Name.EndsWith(".tpf", StringComparison.OrdinalIgnoreCase)))
                    foreach (var t in TPF.Read(f.Bytes).Textures) extra.TryAdd(t.Name.ToLowerInvariant(), t.Bytes);
            }
            catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException or NotSupportedException) { extra = null; }
        }
        try { return PartModel.ReadPartsbnd(path, extra); }
        catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException or NotSupportedException or IndexOutOfRangeException) { return null; }
    });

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
