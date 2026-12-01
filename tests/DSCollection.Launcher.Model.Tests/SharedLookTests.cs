using DSCollection.Core.Migration;
using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Saves;
using Xunit;

namespace DSCollection.Launcher.Model.Tests;

public sealed class SharedLookTests
{
    // Michael's MASTER on 2026-12-01: DS3 slot 3 still wore Mask of the Sealer and no chest; the shared loadout (changed in
    // DSR) is the DS3 Knight Helm and Smough's Armor, written into DS3 as a port.
    static GameCharacter Ds3Slot(int slot = 3, string name = "MASTER") => new()
    {
        Game = Game.Ds3, Slot = slot, Name = name, SoulLevel = 802, Stats = [],
        Equipped = new Loadout([42510010, null, null], [null, null, null], 110028000, null, null, null, [null, null, null, null], [9001]),
    };

    static LauncherCharacter Master()
    {
        var m = new LauncherCharacter { Name = "MASTER" };
        m.Inventory.Add(new LauncherItem { Uid = 435, Key = "knight-helm-ds3", Native = new NativeState { Game = Game.Ds3, Id = 19500000 } });
        m.Inventory.Add(new LauncherItem { Uid = 245, Key = "smoughs-armor-dsr", Native = new NativeState { Game = Game.Dsr, Id = 81000 } });
        m.Inventory.Add(new LauncherItem { Uid = 500, Key = "demons-great-hammer", Native = new NativeState { Game = Game.Dsr, Id = 852000 } });
        m.Inventory.Add(new LauncherItem { Uid = 600, Key = "dagger", Native = new NativeState { Game = Game.Ds3, Id = 1000000 } });
        m.Loadout = new LauncherLoadout { Head = 435, Chest = 245, RightHand = [500, 600, null], LeftHand = [null, null, null] };
        m.Links[Game.Ds3] = new GameLink
        {
            Slot = 3,
            WrittenItems =
            [
                new WrittenItem { Uid = 435, Category = ItemCategory.Armor, Id = 19500000 },
                new WrittenItem { Uid = 245, Category = ItemCategory.Armor, Id = 110176000 },
            ],
        };
        return m;
    }

    [Fact]
    public void The_masters_slot_wears_the_shared_loadout_with_the_ids_written_into_that_game()
    {
        var worn = SharedLook.Wearing(Ds3Slot(), Master()).Equipped!;
        Assert.Equal(19500000, worn.Head);
        Assert.Equal(110176000, worn.Chest);   // the DSR armour's DS3 port
        Assert.Null(worn.RightHand[0]);          // a DSR item never written into DS3: empty, as the next write would leave it
        Assert.Equal(1000000, worn.RightHand[1]); // a DS3 item got since: its own id
        Assert.Equal(4, worn.Rings.Length);
        Assert.Equal([9001], worn.Spells);       // spells stay the slot's own
    }

    [Fact]
    public void Another_slot_or_no_master_is_left_as_the_save_has_it()
    {
        var other = Ds3Slot(slot: 0, name: "MP");
        Assert.Same(other, SharedLook.Wearing(other, Master()));
        var sameSlotOtherName = Ds3Slot(name: "MWP");
        Assert.Same(sameSlotOtherName, SharedLook.Wearing(sameSlotOtherName, Master()));
        var slot = Ds3Slot();
        Assert.Same(slot, SharedLook.Wearing(slot, null));
    }

    [Fact]
    public void An_item_in_the_Bottomless_Box_is_not_worn()
    {
        var m = Master();
        m.Item(435)!.InBox = true;
        Assert.Null(SharedLook.Wearing(Ds3Slot(), m).Equipped!.Head);
    }
}
