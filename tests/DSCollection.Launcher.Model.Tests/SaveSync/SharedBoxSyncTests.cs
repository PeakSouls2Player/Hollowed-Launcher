using DSCollection.Core.Migration;
using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Inventory;
using DSCollection.Launcher.Model.Launch;
using Xunit.Abstractions;

namespace DSCollection.Launcher.Model.Tests.SaveSync;

/// <summary>
/// The shared Bottomless Box through the real launch step and the real DS3 writer, on a copy of Michael's
/// BonfireCollection.sl2: what goes in the box leaves the save at the next launch, and comes back when taken out.
/// </summary>
public sealed class SharedBoxSyncTests(ITestOutputHelper output) : IDisposable
{
    readonly SaveSyncFixture _f = new();
    public void Dispose() => _f.Dispose();

    static int Count(GameCharacter c, ItemCategory cat, int id) =>
        c.Inventory.Where(i => !i.InStorage && i.Category == cat && i.Id == id).Sum(i => cat is ItemCategory.Goods or ItemCategory.Ammo ? i.Quantity : 1);

    async Task Launch(int slot)
    {
        var write = _f.LauncherWriteStep();
        var current = _f.Slot(Game.Ds3, _f.Ds3, slot);
        var r = await write.RunAsync(new LaunchRequest(Game.Ds3, _f.Ds3, slot, current.Equipped), default);
        foreach (var n in write.LastReport!.Notes) output.WriteLine($"   note: {n}");
        Assert.True(r.Ok, r.Message);
    }

    [SavesFact]
    public async Task What_goes_in_the_box_leaves_the_save_and_comes_back_when_taken_out()
    {
        // The first DS3 character of the copy becomes the master (imported and written back as it is).
        int slot = MigrationSaves.Read(Game.Ds3, _f.Ds3).OrderBy(c => c.Slot).First(c => c.Inventory.Count > 20).Slot;
        await Launch(slot);
        var master = _f.Store.Load()!;
        var link = master.Links[Game.Ds3];
        var equipped = master.Loadout.AllUids().ToHashSet();
        var weapon = link.WrittenItems.First(w => w.Category == ItemCategory.Weapon && !equipped.Contains(w.Uid) && w.Id != 110000);
        var stack = link.WrittenItems.First(w => w.Category == ItemCategory.Goods && w.Quantity >= 3 && w.Units == 1 && !equipped.Contains(w.Uid));
        var before = _f.Slot(Game.Ds3, _f.Ds3, slot);
        int weapons0 = Count(before, ItemCategory.Weapon, weapon.Id), stack0 = Count(before, ItemCategory.Goods, stack.Id);
        output.WriteLine($"weapon {weapon.Key} {weapon.Id} x{weapons0}, stack {stack.Key} {stack.Id} x{stack0}");

        var box = new SharedBoxService(_f.Store);
        Assert.True(box.Deposit(weapon.Uid).Ok);
        Assert.True(box.Deposit(stack.Uid, 2).Ok);
        Assert.Equal(2, box.Load().Items.Count);

        await Launch(slot);
        var after = _f.Slot(Game.Ds3, _f.Ds3, slot);
        Assert.Equal(weapons0 - 1, Count(after, ItemCategory.Weapon, weapon.Id));
        Assert.Equal(stack0 - 2, Count(after, ItemCategory.Goods, stack.Id));
        var m2 = _f.Store.Load()!;
        Assert.True(m2.Item(weapon.Uid)!.InBox);
        Assert.Equal(2, SharedBox.Contents(m2).Where(e => e.Key == stack.Key).Sum(e => e.Quantity));
        Assert.Equal(master.Inventory.Where(e => e.Key == stack.Key).Sum(e => e.Quantity), m2.Inventory.Where(e => e.Key == stack.Key).Sum(e => e.Quantity));

        // Out again: back in the save at the next launch, nothing lost or doubled.
        foreach (var e in SharedBox.Contents(m2)) Assert.True(box.Withdraw(e.Uid).Ok);
        await Launch(slot);
        var back = _f.Slot(Game.Ds3, _f.Ds3, slot);
        Assert.Equal(weapons0, Count(back, ItemCategory.Weapon, weapon.Id));
        Assert.Equal(stack0, Count(back, ItemCategory.Goods, stack.Id));
        Assert.Empty(SharedBox.Contents(_f.Store.Load()!));
        _f.AssertRealSavesUnchanged();
    }
}
