using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Models;

namespace DSCollection.Launcher.Model.Tests;

/// <summary>Bonfire Collection's DS3 rows of DS2 items lead back to the DS2 item, so DS2's body draws DS2's own model.</summary>
public class PreviewItemMapTests
{
    [Fact]
    public void A_ds3_port_of_a_ds2_item_maps_back_to_it()
    {
        var map = new PreviewItemMap(RefDir());
        // Lion Warrior Helm: DS2 ArmorParam 13081100 is Bonfire's DS3 row 120261000 (data/ref/ds2-armor-rows.tsv).
        Assert.Equal(120261000, map.ToDs3(Game.Ds2, ItemCategory.Armor, 13081100, null));
        Assert.Equal(13081100, map.Ds3ToDs2(ItemCategory.Armor, 120261000));
        // A weapon by its base row: Dagger 1000000 is DS3 row 40000000, upgraded (+5) or not.
        Assert.Equal(1000000, map.Ds3ToDs2(ItemCategory.Weapon, 40000005));
        // DS3's own items (Gundyr's Armor) have no DS2 original.
        Assert.Null(map.Ds3ToDs2(ItemCategory.Armor, 64001000));
    }

    static string RefDir([System.Runtime.CompilerServices.CallerFilePath] string here = "")
    {
        for (var d = new DirectoryInfo(Path.GetDirectoryName(here)!); d != null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "data", "ref", "ds2-armor-rows.tsv"))) return Path.Combine(d.FullName, "data", "ref");
        throw new FileNotFoundException("data/ref/ds2-armor-rows.tsv");
    }
}
