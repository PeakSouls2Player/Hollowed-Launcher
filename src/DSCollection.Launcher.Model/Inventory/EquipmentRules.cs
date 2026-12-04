using DSCollection.Core.Model;
using Migration = DSCollection.Core.Migration;

namespace DSCollection.Launcher.Model.Inventory;

/// <summary>
/// Which inventory item fits which slot. Armor pieces are told apart by their param row id:
/// DSR and vanilla DS3 put the piece in the thousands digit (Catarina Helm 10000, Armor 11000, Gauntlets 12000,
/// Leggings 13000; DS3 Elite Knight 72000000..72003000), DS2 in the last digit (Elite Knight 11060100..11060103).
/// The DS2-in-DS3 rows of Bonfire Collection (120000000+) do not follow either rule, so their slot comes from
/// data/ref/ds2-armor-rows.tsv (column "slot": 0 head, 1 chest, 2 hands, 3 legs).
/// </summary>
public sealed class EquipmentRules
{
    readonly Dictionary<int, SlotKind> _ds3ModArmor;

    public EquipmentRules(string? ds2ArmorRowsTsv = null)
    {
        _ds3ModArmor = LoadModArmor(ds2ArmorRowsTsv ?? DataFiles.FindUp(Path.Combine("data", "ref", "ds2-armor-rows.tsv")));
    }

    public bool ModArmorLoaded => _ds3ModArmor.Count > 0;

    public bool Fits(Game game, EquipSlot slot, InventoryItem item) => slot.Kind switch
    {
        SlotKind.RightHand or SlotKind.LeftHand => item.Category == ItemCategory.Weapon,
        SlotKind.Ring => item.Category == ItemCategory.Ring,
        SlotKind.Spell => item.Category == ItemCategory.Spell,
        _ => item.Category == ItemCategory.Armor && ArmorSlot(game, item.Id) == slot.Kind,
    };

    public SlotKind? ArmorSlot(Game game, int id) => ArmorSlot(game, id, 0);

    SlotKind? ArmorSlot(Game game, int id, int depth)
    {
        if (game == Game.Ds3 && _ds3ModArmor.TryGetValue(id, out var mod)) return mod;
        // A GearPort armour port (data/items/gear-ports.tsv) is numbered in a run of its own: DSR's Smough set in DS3 is
        // 110175000..110178000, so its thousands digit is not the piece. The piece is its source row's, by the source's rule.
        if (depth == 0 && Migration.GearPorts.Get(game, id) is { IsArmor: true } port && port.SourceGame != game
            && ArmorSlot(port.SourceGame, port.SourceId, depth + 1) is SlotKind ported) return ported;
        int piece = game == Game.Ds2 ? id % 10 : id / 1000 % 10;
        return piece switch
        {
            0 => SlotKind.Head,
            1 => SlotKind.Chest,
            2 => SlotKind.Hands,
            3 => SlotKind.Legs,
            _ => null,
        };
    }

    static Dictionary<int, SlotKind> LoadModArmor(string? path)
    {
        var map = new Dictionary<int, SlotKind>();
        if (path == null || !File.Exists(path)) return map;
        foreach (var line in File.ReadLines(path))
        {
            if (line.Length == 0 || line[0] == '#') continue;
            var c = line.Split('\t');
            if (c.Length < 3 || !int.TryParse(c[1], out int row) || !int.TryParse(c[2], out int slot)) continue;
            SlotKind? kind = slot switch { 0 => SlotKind.Head, 1 => SlotKind.Chest, 2 => SlotKind.Hands, 3 => SlotKind.Legs, _ => null };
            if (kind is SlotKind k) map[row] = k;
        }
        return map;
    }
}
