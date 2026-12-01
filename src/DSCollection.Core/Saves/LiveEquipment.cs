using DSCollection.Core.Games.Ds2;
using DSCollection.Core.Games.Ds3;
using DSCollection.Core.Games.Dsr;
using DSCollection.Core.Model;

namespace DSCollection.Core.Saves;

/// <summary>
/// Turns the equip ids the in-game DLL reads from the running game's memory (overlay "equip" message, dscboot
/// equip_live.h) into a <see cref="Loadout"/> with the same rules each save reader uses for the save's own copy of them:
/// empty hands (fists) and naked pieces are null, DSR weapons lose the upgrade digits (row ids), DS3 ids lose the type
/// nibble, DS2 armour is an ItemParam id. Spells are not in the message: <paramref name="spells"/> (the save's) is kept.
/// </summary>
public static class LiveEquipment
{
    static readonly Lazy<DsrItemNames> DsrNames = new(() => new DsrItemNames());

    public const int DsrSlots = 20, Ds3Slots = 22, Ds2Slots = 20;

    /// <summary>Null when the message has too few ids for the game.</summary>
    public static Loadout? ToLoadout(Game game, IReadOnlyList<uint> ids, int?[]? spells = null, DsrItemNames? dsrNames = null) => game switch
    {
        Game.Dsr when ids.Count >= DsrSlots => Dsr(ids, spells ?? [], dsrNames ?? DsrNames.Value),
        Game.Ds3 when ids.Count >= Ds3Slots => Ds3(ids, spells ?? []),
        Game.Ds2 when ids.Count >= Ds2Slots => Ds2(ids, spells ?? []),
        _ => null,
    };

    // DsrSaveReader.ReadLoadout: L1 R1 L2 R2 at 0-3, head chest hands legs at 8-11, rings at 13-14.
    static Loadout Dsr(IReadOnlyList<uint> ids, int?[] spells, DsrItemNames names)
    {
        int? Id(int k, char kind)
        {
            int v = (int)ids[k];
            if (v == -1 || v == 0) return null;
            if (kind == 'w' && v == DsrSaveLayout.FistsId) return null;
            if (kind == 'a' && v is >= DsrSaveLayout.NakedArmorFirst and <= DsrSaveLayout.NakedArmorLast) return null;
            uint type = kind switch { 'w' => DsrSaveLayout.TypeWeapon, 'a' => DsrSaveLayout.TypeArmor, _ => DsrSaveLayout.TypeRing };
            return names.Decode(type, v).RowId;
        }
        return new Loadout([Id(1, 'w'), Id(3, 'w')], [Id(0, 'w'), Id(2, 'w')],
            Id(8, 'a'), Id(9, 'a'), Id(10, 'a'), Id(11, 'a'), [Id(13, 'r'), Id(14, 'r')], spells);
    }

    // Ds3SaveReader: L1 R1 L2 R2 L3 R3 at 0-5, head chest hands legs at 12-15, rings at 17-20.
    static Loadout Ds3(IReadOnlyList<uint> ids, int?[] spells)
    {
        int? Eq(int k)
        {
            uint id = ids[k];
            if (id == 0xFFFFFFFF || id == 0) return null;
            int v = (int)(id & 0x0FFFFFFF);
            if (v == Ds3ItemNames.FistsId || v is >= Ds3ItemNames.BareArmorFirst and <= Ds3ItemNames.BareArmorLast && v % 1000 == 0) return null;
            return v;
        }
        return new Loadout([Eq(1), Eq(3), Eq(5)], [Eq(0), Eq(2), Eq(4)], Eq(12), Eq(13), Eq(14), Eq(15),
            [Eq(17), Eq(18), Eq(19), Eq(20)], spells);
    }

    // Memory records: hands L1 R1 L2 R2 L3 R3 at 0-5, head chest arms legs at 6-9, ammo at 10-11, 12-15 unknown,
    // rings 1-4 at 16-19 (real DS2 memory read 2026-11-18). Armour may be held as the
    // ArmorParam id (the save's, 11M-14M) or the ItemParam id (+10M); either reads as the ItemParam id.
    static Loadout Ds2(IReadOnlyList<uint> ids, int?[] spells)
    {
        int? Hand(int k)
        {
            int v = (int)ids[k];
            if (v is 0 or -1 || v == Ds2SaveLayout.BareHandId) return null;
            return Ds2ItemNames.Categorize(v) is ItemCategory.Weapon ? v : null;
        }
        int? Armor(int k)
        {
            int v = (int)ids[k];
            if (v is >= 11_000_000 and < 20_000_000) v += Ds2SaveLayout.ArmorParamToItemParam;
            if (v - Ds2SaveLayout.ArmorParamToItemParam is >= Ds2SaveLayout.NakedArmorFirst and <= Ds2SaveLayout.NakedArmorLast) return null;
            return Ds2ItemNames.Categorize(v) == ItemCategory.Armor ? v : null;
        }
        int? Ring(int k)
        {
            int v = (int)ids[k];
            return Ds2ItemNames.Categorize(v) == ItemCategory.Ring ? v : null;
        }
        return new Loadout([Hand(1), Hand(3), Hand(5)], [Hand(0), Hand(2), Hand(4)],
            Armor(6), Armor(7), Armor(8), Armor(9), [Ring(16), Ring(17), Ring(18), Ring(19)], spells);
    }

    /// <summary>Same equipment (spells aside, which the message does not carry).</summary>
    public static bool SameGear(Loadout? a, Loadout? b) =>
        a != null && b != null && a.RightHand.SequenceEqual(b.RightHand) && a.LeftHand.SequenceEqual(b.LeftHand) && a.Head == b.Head &&
        a.Chest == b.Chest && a.Hands == b.Hands && a.Legs == b.Legs && a.Rings.SequenceEqual(b.Rings);
}
