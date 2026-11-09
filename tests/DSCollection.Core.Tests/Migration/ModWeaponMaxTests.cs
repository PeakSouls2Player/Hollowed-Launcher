using DSCollection.Core.Migration;
using DSCollection.Core.Model;
using Xunit;

namespace DSCollection.Core.Tests.Migration;

public class ModWeaponMaxTests
{
    [Fact]
    public void EveryModWeaponRowHasItsMaximum()
    {
        // Every Bonfire Collection DS2 weapon row in DS3 and every GearPort weapon port has a maximum level, so carried
        // weapons keep their level instead of dropping to +0.
        foreach (var line in File.ReadLines(Common.RepoPaths.FindUp("data/ref/ds2-weapon-rows.tsv", Common.RepoPaths.Kind.File)!))
        {
            if (line.StartsWith('#')) continue;
            int row = int.Parse(line.Split('\t')[1]);
            Assert.True(ModWeaponMax.Get(Game.Ds3, row) is > 0, $"DS3 {row}");
        }
        foreach (var p in GearPorts.All.Where(p => !p.IsArmor && p.Game != Game.Dsr))
            Assert.True(ModWeaponMax.Get(p.Game, p.Id) is >= 0, $"{p.Game} {p.Id} {p.Name}");
    }

    [Fact]
    public void MaximaComeFromTheCollectionParams()
    {
        Assert.Equal(10, ModWeaponMax.Get(Game.Ds3, 40020000)); // Mytha's Bent Blade, Bonfire row
        Assert.Equal(5, ModWeaponMax.Get(Game.Ds3, 60000000));  // Ghost Blade, GearPort DS1 port
        Assert.Equal(15, ModWeaponMax.Get(Game.Dsr, 7500000));  // Mytha's Bent Blade, GearPort DSR port (Dagger template)
        Assert.Equal(5, ModWeaponMax.Get(Game.Dsr, 7511000));   // Possessed Armor Sword, cloned from Crystal Straight Sword (+5)
        Assert.Equal(5, ModWeaponMax.Get(Game.Ds2, 7102000));   // Ghost Blade, GearPort DS2 port
        Assert.Equal(10, ModWeaponMax.Get(Game.Ds3, 14010000)); // Short Bow, vanilla: +10 (the old row-name rule guessed +5)
        Assert.Equal(0, ModWeaponMax.Get(Game.Ds3, 11040000));  // Dark Hand cannot be reinforced
    }
}
