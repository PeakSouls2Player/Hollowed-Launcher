using DSCollection.Launcher.Model.Inventory;
using SoulsFormats;

namespace DSCollection.Launcher.Model.Models;

/// <summary>
/// DS3 items as DSR draws them: GearPort's tables (GearPort\out\dsr\armor.tsv, weapons.tsv) give each DS3 row its DSR
/// row and model, and DSR's own EquipParamProtector (GameParam, with the paramdefs from the install) gives the
/// armor's hiding flags. Rows are looked up by DS3 id, so <see cref="Ds3CharacterAssembler"/> can draw DSR's body
/// from the same loadout.
/// </summary>
public sealed class DsrModelTable : IPartTable
{
    readonly Dictionary<int, ArmorModel> _dsrArmor = new();
    readonly Dictionary<int, (int DsrId, int Model, SlotKind Slot)> _armorMap = new();
    readonly Dictionary<int, int> _weaponModels = new();

    public string Source { get; }

    /// <param name="gameParam">DSR's param\GameParam\GameParam.parambnd.dcx.</param>
    /// <param name="paramdefBnd">DSR's paramdef\paramdef.paramdefbnd.dcx.</param>
    /// <param name="gearPortDsr">GearPort\out\dsr, with armor.tsv and weapons.tsv.</param>
    public DsrModelTable(string gameParam, string paramdefBnd, string gearPortDsr)
    {
        Source = Path.GetFileName(gameParam);
        var def = BND3.Read(paramdefBnd).Files.Select(f => PARAMDEF.Read(f.Bytes)).First(d => d.ParamType == "EQUIP_PARAM_PROTECTOR_ST");
        var file = BND3.Read(gameParam).Files.FirstOrDefault(f => f.Name.EndsWith("EquipParamProtector.param", StringComparison.OrdinalIgnoreCase))
                   ?? throw new InvalidDataException($"{Source} has no EquipParamProtector");
        var param = PARAM.Read(file.Bytes);
        param.ApplyParamdef(def);
        foreach (var row in param.Rows)
        {
            int Int(string field) => row[field] is { } c ? Convert.ToInt32(c.Value) : 0;
            SlotKind? slot = Int("headEquip") != 0 ? SlotKind.Head : Int("bodyEquip") != 0 ? SlotKind.Chest
                : Int("armEquip") != 0 ? SlotKind.Hands : Int("legEquip") != 0 ? SlotKind.Legs : null;
            if (slot is not SlotKind s) continue;
            // DSR's invisibleFlagNN hide the #NN# meshes, as DS3's MaskNN do.
            var hidden = new HashSet<int>();
            foreach (var c in row.Cells)
                if (c.Def.InternalName.StartsWith("invisibleFlag") && int.TryParse(c.Def.InternalName.AsSpan(13), out int g) && Convert.ToInt32(c.Value) != 0)
                    hidden.Add(g);
            _dsrArmor.TryAdd(row.ID, new ArmorModel(row.ID, s, Int("equipModelId"), Int("equipModelGender"), hidden));
        }

        foreach (var r in Tsv(Path.Combine(gearPortDsr, "armor.tsv")))
            if (int.TryParse(r.GetValueOrDefault("ds3Id"), out int id) && int.TryParse(r.GetValueOrDefault("dsrId"), out int dsr)
                && int.TryParse(r.GetValueOrDefault("dsrModel"), out int model) && int.TryParse(r.GetValueOrDefault("slot"), out int slot))
                _armorMap[id] = (dsr, model, (SlotKind)Math.Clamp(slot + (int)SlotKind.Head, (int)SlotKind.Head, (int)SlotKind.Legs));
        foreach (var r in Tsv(Path.Combine(gearPortDsr, "weapons.tsv")))
        {
            if (!int.TryParse(r.GetValueOrDefault("ds3Id"), out int id)) continue;
            if (int.TryParse(r.GetValueOrDefault("dsrModel"), out int model)) _weaponModels[id] = model;
            if (!r.GetValueOrDefault("how", "").StartsWith("same", StringComparison.OrdinalIgnoreCase)) _converted.Add(id);
            // The DS3 row's own category and stance, as GearPort read them.
            if (int.TryParse(r.GetValueOrDefault("ds3Cat"), out int cat) && int.TryParse(r.GetValueOrDefault("ds3Motion"), out int motion))
                _kinds[id] = IPartTable.Kind(cat, motion);
        }
    }

    public ArmorModel? Armor(int ds3Id)
    {
        if (!_armorMap.TryGetValue(ds3Id, out var m)) return null;
        // The ported rows exist in GameParam only once GearPort's DSR files are installed; draw the model anyway.
        var row = _dsrArmor.GetValueOrDefault(m.DsrId);
        return new ArmorModel(ds3Id, row?.Slot ?? m.Slot, m.Model, row?.Gender ?? 0, row?.HiddenGroups ?? new HashSet<int>());
    }

    public ArmorModel? Bare(SlotKind slot) => slot switch
    {
        SlotKind.Head => _dsrArmor.GetValueOrDefault(900000),
        SlotKind.Chest => _dsrArmor.GetValueOrDefault(901000),
        SlotKind.Hands => _dsrArmor.GetValueOrDefault(902000),
        SlotKind.Legs => _dsrArmor.GetValueOrDefault(903000),
        _ => null,
    };

    readonly Dictionary<int, HeldKind> _kinds = new();
    readonly HashSet<int> _converted = new();

    /// <summary>The weapon's DSR model is GearPort's re-encoding of DS3's own (see <see cref="Ds2GearMap.IsConverted"/>).</summary>
    public bool IsConverted(int ds3Id) => _converted.Contains(ds3Id) || _converted.Contains(ds3Id / 10000 * 10000);

    public HeldKind WeaponKind(int ds3Id) =>
        _kinds.TryGetValue(ds3Id, out var k) || _kinds.TryGetValue(ds3Id / 10000 * 10000, out k) ? k : HeldKind.Unknown;

    public int? WeaponModel(int ds3Id) =>
        _weaponModels.TryGetValue(ds3Id, out int m) || _weaponModels.TryGetValue(ds3Id / 10000 * 10000, out m) ? m : null;

    static IEnumerable<Dictionary<string, string>> Tsv(string path)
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
