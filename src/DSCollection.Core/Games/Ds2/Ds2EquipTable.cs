using L = DSCollection.Core.Games.Ds2.Ds2SaveLayout;

namespace DSCollection.Core.Games.Ds2;

public enum Ds2EquipKind { Hand, Armor, Ring, Ammo, Quick, Spell }

/// <summary>
/// One equip slot of a DS2 character: its u32 id in the equip-id array (character +0x190..+0x240) and its u16 position in the
/// equip index table (character +0x11E34), which holds the global inventory record index of the equipped record.
/// </summary>
/// <param name="Name">R1, L1, ..., Head, Ring1, Arrow1, Quick1, Spell1 ...</param>
/// <param name="IdOffset">Character-entry offset of the u32 id (ItemParam id; ArmorParam id for armor).</param>
/// <param name="TablePos">Position 0-41 in the index table.</param>
/// <param name="Piece">Hands: 0-2 (R1/L1 = 0 ...); armor: 0 head, 1 chest, 2 hands, 3 legs; otherwise the 0-based number.</param>
public sealed record Ds2EquipSlot(string Name, Ds2EquipKind Kind, int IdOffset, int TablePos, int Piece, bool Left = false)
{
    /// <summary>The id the game writes for an empty slot: bare hand 3400000, the naked "[Body]" armor row, otherwise -1.</summary>
    public uint EmptyId => Kind switch
    {
        Ds2EquipKind.Hand => L.BareHandId,
        Ds2EquipKind.Armor => (uint)(L.NakedArmorFirst + Piece),
        _ => 0xFFFFFFFF,
    };

    /// <summary>Ids that mean "empty" in a save: the game's own value, plus 0 / -1 (0 is seen on never-saved new characters of the sample save).</summary>
    public bool IsEmptyId(uint v) => v is 0 or 0xFFFFFFFF || v == EmptyId
        || (Kind == Ds2EquipKind.Armor && v is >= L.NakedArmorFirst and <= L.NakedArmorLast);

    /// <summary>The inventory record id that an equip id stands for (armor: ArmorParam id + 10,000,000).</summary>
    public int RecordId(uint equipId) => Kind == Ds2EquipKind.Armor ? (int)equipId + L.ArmorParamToItemParam : (int)equipId;

    /// <summary>The equip id to store for an inventory record id.</summary>
    public uint EquipId(int recordId) => Kind == Ds2EquipKind.Armor ? (uint)(recordId - L.ArmorParamToItemParam) : (uint)recordId;
}

/// <summary>
/// The 42 equip slots in index-table order, mapped to the equip-id array.
/// Observed on all 10 characters of Michael's save and the alfizari sample: every non-0xFFFF table entry points at an
/// inventory record whose id equals the slot's id-array value, and every 0xFFFF entry has an "empty" id. Note the hands:
/// the id array is L1 R1 L2 R2 L3 R3 (Ds2SaveLayout.EquipHands), the index table is R1 L1 R2 L2 R3 L3. The ring/ammo order
/// (rings at positions 10-13, ammo 14-17) was confirmed on the sample's Nele, who has two arrows and four rings equipped.
/// </summary>
public static class Ds2EquipTable
{
    public static IReadOnlyList<Ds2EquipSlot> Slots { get; } = Build();

    static Ds2EquipSlot[] Build()
    {
        var s = new List<Ds2EquipSlot>();
        for (int k = 0; k < 3; k++)
        {
            s.Add(new($"R{k + 1}", Ds2EquipKind.Hand, L.EquipHands + 8 * k + 4, s.Count, k));
            s.Add(new($"L{k + 1}", Ds2EquipKind.Hand, L.EquipHands + 8 * k, s.Count, k, Left: true));
        }
        string[] armor = ["Head", "Chest", "Hands", "Legs"];
        for (int k = 0; k < 4; k++) s.Add(new(armor[k], Ds2EquipKind.Armor, L.EquipArmor + 4 * k, s.Count, k));
        for (int k = 0; k < 4; k++) s.Add(new($"Ring{k + 1}", Ds2EquipKind.Ring, L.EquipRings + 4 * k, s.Count, k));
        string[] ammo = ["Arrow1", "Arrow2", "Bolt1", "Bolt2"];
        for (int k = 0; k < 4; k++) s.Add(new(ammo[k], Ds2EquipKind.Ammo, L.EquipAmmo + 4 * k, s.Count, k));
        for (int k = 0; k < 10; k++) s.Add(new($"Quick{k + 1}", Ds2EquipKind.Quick, L.EquipQuickItems + 4 * k, s.Count, k));
        for (int k = 0; k < L.EquipSpellCount; k++) s.Add(new($"Spell{k + 1}", Ds2EquipKind.Spell, L.EquipSpells + 4 * k, s.Count, k));
        if (s.Count != L.EquipIndexCount) throw new InvalidOperationException("equip table size");
        return [.. s];
    }

    public static Ds2EquipSlot Right(int k) => Slots[2 * k];
    public static Ds2EquipSlot Left(int k) => Slots[2 * k + 1];
    public static Ds2EquipSlot Armor(int piece) => Slots[6 + piece];
    public static Ds2EquipSlot Ring(int k) => Slots[10 + k];
    /// <summary>Ammo slot k: 0-1 arrows, 2-3 bolts.</summary>
    public static Ds2EquipSlot Ammo(int k) => Slots[14 + k];

    /// <summary>Byte offset of a global record index (main list 0..3838, key list 0x0F00 + k), or -1 if outside both lists.</summary>
    public static int RecordOffset(int globalIndex)
    {
        if (globalIndex is >= 0 and < L.InventoryCapacity) return L.InventoryStart + L.RecordSize * globalIndex;
        int k = globalIndex - L.KeyIndexBase;
        if (k is >= 0 and < L.KeyInventoryCapacity) return L.KeyInventoryStart + L.RecordSize * k;
        return -1;
    }

    public static int GlobalIndex(bool keyList, int position) => keyList ? L.KeyIndexBase + position : position;
}
