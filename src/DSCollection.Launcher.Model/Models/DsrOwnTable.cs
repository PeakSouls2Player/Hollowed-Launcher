using DSCollection.Launcher.Model.Inventory;
using SoulsFormats;

namespace DSCollection.Launcher.Model.Models;

/// <summary>
/// DSR's own armor and weapon rows to DSR's own part models (EquipParamProtector / EquipParamWeapon equipModelId),
/// for drawing a DSR item or NPC as DSR itself does: the Codex's DS1 item pages and armoured NPCs. Unlike
/// <see cref="DsrModelTable"/>, which looks DS3 rows up through GearPort's ports, ids here are DSR's.
/// </summary>
public sealed class DsrOwnTable : IPartTable
{
    readonly Dictionary<int, ArmorModel> _armor = new();
    readonly Dictionary<int, ArmorModel> _hair = new();
    const int HairCategory = 4;
    readonly Dictionary<int, int> _weapons = new();

    public string Source { get; }

    /// <param name="gameParam">DSR's param\GameParam\GameParam.parambnd.dcx.</param>
    /// <param name="paramdefBnd">DSR's paramdef\paramdef.paramdefbnd.dcx.</param>
    public DsrOwnTable(string gameParam, string paramdefBnd)
    {
        Source = Path.GetFileName(gameParam);
        var defs = BND3.Read(paramdefBnd).Files.Select(f => PARAMDEF.Read(f.Bytes)).ToList();
        var files = BND3.Read(gameParam).Files;
        PARAM Read(string name, string type)
        {
            var file = files.FirstOrDefault(f => f.Name.EndsWith(name + ".param", StringComparison.OrdinalIgnoreCase))
                       ?? throw new InvalidDataException($"{Source} has no {name}");
            var p = PARAM.Read(file.Bytes);
            p.ApplyParamdef(defs.First(d => d.ParamType == type));
            return p;
        }
        foreach (var row in Read("EquipParamProtector", "EQUIP_PARAM_PROTECTOR_ST").Rows)
        {
            int Int(string field) => row[field] is { } c ? Convert.ToInt32(c.Value) : 0;
            SlotKind? slot = Int("headEquip") != 0 ? SlotKind.Head : Int("bodyEquip") != 0 ? SlotKind.Chest
                : Int("armEquip") != 0 ? SlotKind.Hands : Int("legEquip") != 0 ? SlotKind.Legs : null;
            var hidden = new HashSet<int>();
            foreach (var c in row.Cells)
                if (c.Def.InternalName.StartsWith("invisibleFlag") && int.TryParse(c.Def.InternalName.AsSpan(13), out int g) && Convert.ToInt32(c.Value) != 0)
                    hidden.Add(g);
            // Hairstyles are protector rows too (equipModelCategory 4, ids 1000 + 100i for men, 3000 + 100i for women): the
            // save keeps the hair as an equipped part, whose model is HR_M_00nn / HR_F_00nn.
            if (Int("equipModelCategory") == HairCategory) _hair.TryAdd(row.ID, new ArmorModel(row.ID, SlotKind.Head, Int("equipModelId"), Int("equipModelGender"), hidden));
            if (slot is not SlotKind s) continue;
            _armor.TryAdd(row.ID, new ArmorModel(row.ID, s, Int("equipModelId"), Int("equipModelGender"), hidden));
        }
        foreach (var row in Read("EquipParamWeapon", "EQUIP_PARAM_WEAPON_ST").Rows)
        {
            if (row["equipModelId"] is { } c) _weapons.TryAdd(row.ID, Convert.ToInt32(c.Value));
            if (row["weaponCategory"] is { } cat && row["wepmotionCategory"] is { } motion)
                _kinds.TryAdd(row.ID, IPartTable.Kind(Convert.ToInt32(cat.Value), Convert.ToInt32(motion.Value)));
        }
    }

    /// <summary>A protector row; upgraded rows (+1 .. +10) fall back to their base row.</summary>
    public ArmorModel? Armor(int id) => _armor.GetValueOrDefault(id) ?? _armor.GetValueOrDefault(id - id % 1000);

    /// <summary>A hairstyle row (DsrLook.Hair): its HR_ model number and the groups it hides; null when the id is not one.</summary>
    public ArmorModel? Hair(int id) => _hair.GetValueOrDefault(id);

    public ArmorModel? Bare(SlotKind slot) => slot switch
    {
        SlotKind.Head => _armor.GetValueOrDefault(900000),
        SlotKind.Chest => _armor.GetValueOrDefault(901000),
        SlotKind.Hands => _armor.GetValueOrDefault(902000),
        SlotKind.Legs => _armor.GetValueOrDefault(903000),
        _ => null,
    };

    /// <summary>A weapon row's model; upgraded and infused rows fall back to the base row.</summary>
    readonly Dictionary<int, HeldKind> _kinds = new();

    /// <summary>A weapon row's kind (DSR's own weaponCategory and wepmotionCategory); upgraded rows fall back as <see cref="WeaponModel"/> does.</summary>
    public HeldKind WeaponKind(int id) =>
        _kinds.TryGetValue(id, out var k) || _kinds.TryGetValue(id - id % 100, out k) || _kinds.TryGetValue(id - id % 1000, out k) ? k : HeldKind.Unknown;

    public int? WeaponModel(int id) =>
        _weapons.TryGetValue(id, out int m) || _weapons.TryGetValue(id - id % 100, out m) || _weapons.TryGetValue(id - id % 1000, out m) ? m : null;
}
