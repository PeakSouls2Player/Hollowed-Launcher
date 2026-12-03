using DSCollection.Core.Model;
using DSCollection.Core.Saves;
using DSCollection.Launcher.Model.Inventory;

namespace DSCollection.Launcher.Model.Tests.Inventory;

public class LiveEquipSlotsTests
{
    [Theory]
    // DS3: L1 R1 L2 R2 L3 R3 at 0-5, head chest hands legs at 12-15, rings at 17-20 (inv_apply.cpp takes these).
    [InlineData(Game.Ds3, SlotKind.RightHand, 0, 1)]
    [InlineData(Game.Ds3, SlotKind.LeftHand, 0, 0)]
    [InlineData(Game.Ds3, SlotKind.RightHand, 2, 5)]
    [InlineData(Game.Ds3, SlotKind.LeftHand, 2, 4)]
    [InlineData(Game.Ds3, SlotKind.Head, 0, 12)]
    [InlineData(Game.Ds3, SlotKind.Legs, 0, 15)]
    [InlineData(Game.Ds3, SlotKind.Ring, 0, 17)]
    [InlineData(Game.Ds3, SlotKind.Ring, 3, 20)]
    // DSR: L1 R1 L2 R2 at 0-3, armour at 8-11, rings at 13-14.
    [InlineData(Game.Dsr, SlotKind.RightHand, 1, 3)]
    [InlineData(Game.Dsr, SlotKind.Chest, 0, 9)]
    [InlineData(Game.Dsr, SlotKind.Ring, 1, 14)]
    // DS2: hands 0-5, armour 6-9, rings 16-19.
    [InlineData(Game.Ds2, SlotKind.LeftHand, 1, 2)]
    [InlineData(Game.Ds2, SlotKind.Hands, 0, 8)]
    [InlineData(Game.Ds2, SlotKind.Ring, 0, 16)]
    [InlineData(Game.Ds2, SlotKind.Ring, 3, 19)]
    public void Slot_numbers_match_the_DLL(Game game, SlotKind kind, int index, int expected) =>
        Assert.Equal(expected, LiveEquipSlots.IndexOf(game, new EquipSlot(kind, index)));

    [Theory]
    [InlineData(Game.Dsr, SlotKind.RightHand, 2)]  // DSR has two hand slots a side
    [InlineData(Game.Dsr, SlotKind.Ring, 2)]       // and two rings
    [InlineData(Game.Ds3, SlotKind.Spell, 0)]      // spells are not set from the launcher
    [InlineData(Game.Ds3, SlotKind.Ring, 4)]
    public void Slots_the_game_does_not_take_have_no_number(Game game, SlotKind kind, int index) =>
        Assert.Null(LiveEquipSlots.IndexOf(game, new EquipSlot(kind, index)));

    [Fact]
    public void Ds3_numbers_read_back_as_the_same_slot_in_the_live_loadout()
    {
        // Each slot gets its own weapon / armour / ring id; the live reader must put it back in the slot that set it.
        var ids = Enumerable.Repeat(0xFFFFFFFFu, LiveEquipment.Ds3Slots).ToArray();
        var marks = new Dictionary<EquipSlot, int>();
        int next = 1;
        foreach (var slot in SlotLayout.For(Game.Ds3, null).Where(s => s.Kind != SlotKind.Spell))
        {
            int id = 2_000_000 + 1000 * next++;
            ids[LiveEquipSlots.IndexOf(Game.Ds3, slot)!.Value] = (uint)id;
            marks[slot] = id;
        }
        var gear = LiveEquipment.ToLoadout(Game.Ds3, ids)!;
        foreach (var (slot, id) in marks)
        {
            int? read = slot.Kind switch
            {
                SlotKind.RightHand => gear.RightHand[slot.Index],
                SlotKind.LeftHand => gear.LeftHand[slot.Index],
                SlotKind.Head => gear.Head,
                SlotKind.Chest => gear.Chest,
                SlotKind.Hands => gear.Hands,
                SlotKind.Legs => gear.Legs,
                _ => gear.Rings[slot.Index],
            };
            Assert.Equal(id, read);
        }
    }
}
