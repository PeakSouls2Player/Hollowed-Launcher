using DSCollection.Core.Model;
using DSCollection.Core.Overlay;
using DSCollection.Core.Saves;

namespace DSCollection.Core.Tests.Saves;

/// <summary>The overlay's "equip" message (dscboot equip_live.h) read with the save readers' own rules.</summary>
public sealed class LiveEquipmentTests
{
    const uint E = 0xFFFFFFFF;

    [Fact]
    public void The_message_parses_into_raw_ids()
    {
        var e = Assert.IsType<OverlayEvent.Equipped>(OverlayProtocol.Parse("equip\tdsr\t1,2,4294967295\r"));
        Assert.Equal(Game.Dsr, e.Game);
        Assert.Equal([1u, 2u, E], e.Ids);
        Assert.Null(OverlayProtocol.Parse("equip\tdsr\t"));
        Assert.Null(OverlayProtocol.Parse("equip\tdsr\t1,x"));
        Assert.Null(OverlayProtocol.Parse("equip\tps5\t1"));
    }

    [Fact]
    public void Dsr_ids_in_the_saves_order_read_as_the_reader_reads_them()
    {
        // L1 shield, R1 Longsword +5, L2/R2 fists, no ammo, head, chest, naked hands, legs, hair, ring 1, none, Estus.
        uint[] ids = [1400000, 801005, 900000, 900000, E, E, E, E, 290000, 291000, 902000, 293000, 3200, 100, E, 201, E, E, E, E];
        var lo = LiveEquipment.ToLoadout(Game.Dsr, ids, [3000])!;
        Assert.Equal([801000, null], lo.RightHand);   // the upgrade digits go, as in DsrSaveReader
        Assert.Equal([1400000, null], lo.LeftHand);
        Assert.Equal(290000, lo.Head);
        Assert.Equal(291000, lo.Chest);
        Assert.Null(lo.Hands);
        Assert.Equal(293000, lo.Legs);
        Assert.Equal([100, null], lo.Rings);
        Assert.Equal([3000], lo.Spells);
        Assert.Null(LiveEquipment.ToLoadout(Game.Dsr, ids[..10]));
    }

    [Fact]
    public void Ds3_ids_lose_the_type_nibble_and_bare_slots_are_empty()
    {
        var ids = Enumerable.Repeat(E, 22).ToArray();
        ids[0] = 0x00000000 | 1450000;   // L1 shield
        ids[1] = 110000;                 // R1 fists
        ids[3] = 2000000;                // R2
        ids[12] = 0x10000000 | 1000000;  // head
        ids[13] = 0x10000000 | 901000;   // bare chest
        ids[14] = 0x10000000 | 1002000;
        ids[15] = 0x10000000 | 903000;   // bare legs
        ids[17] = 0x20000000 | 20000;    // ring 1
        var lo = LiveEquipment.ToLoadout(Game.Ds3, ids)!;
        Assert.Equal([null, 2000000, null], lo.RightHand);
        Assert.Equal([1450000, null, null], lo.LeftHand);
        Assert.Equal(1000000, lo.Head);
        Assert.Null(lo.Chest);
        Assert.Equal(1002000, lo.Hands);
        Assert.Null(lo.Legs);
        Assert.Equal([20000, null, null, null], lo.Rings);
    }

    [Fact]
    public void Ds2_armour_reads_as_the_item_id_whichever_way_memory_holds_it()
    {
        // L1 R1 L2 R2 L3 R3, head chest arms legs, 2 ammo, 4 unknown, rings 1-4 (16-19)
        uint[] ids = [11000000, 1000000, 3400000, 3400000, 3400000, 3400000, 11010100, 21010101, 11001102, 21001103, 0, 0, E, E, E, E, 40010000, 0, E, 40020000];
        var lo = LiveEquipment.ToLoadout(Game.Ds2, ids)!;
        Assert.Equal([1000000, null, null], lo.RightHand);
        Assert.Equal([11000000, null, null], lo.LeftHand);   // a shield (11M) in a hand stays a shield
        Assert.Equal(21010100, lo.Head);                      // ArmorParam id + 10M
        Assert.Equal(21010101, lo.Chest);                     // already the ItemParam id
        Assert.Null(lo.Hands);                                // naked, as ArmorParam
        Assert.Null(lo.Legs);                                 // naked, as ItemParam
        Assert.Equal([40010000, null, null, 40020000], lo.Rings);
    }

    [Fact]
    public void SameGear_ignores_spells()
    {
        var a = new Loadout([1, null], [2, null], 3, 4, 5, 6, [7, null], [8]);
        Assert.True(LiveEquipment.SameGear(a, a with { Spells = [] }));
        Assert.False(LiveEquipment.SameGear(a, a with { Head = 9 }));
        Assert.False(LiveEquipment.SameGear(a, null));
    }
}
