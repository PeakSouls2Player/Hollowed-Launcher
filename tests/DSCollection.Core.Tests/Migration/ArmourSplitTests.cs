using DSCollection.Core.Migration;
using DSCollection.Core.Model;
using static DSCollection.Core.Tests.Migration.TestData;

namespace DSCollection.Core.Tests.Migration;

/// <summary>Same-named armour is each game's own item (Michael 2026-11-08: DS1, DS2 and DS3 Knight armour are three sets).</summary>
public class ArmourSplitTests
{
    static ItemCatalog C => Catalog;

    [Fact]
    public void NoArmourRowHasVanillaPiecesInTwoGames()
    {
        foreach (var it in C.Items.Where(i => i.Category == CatalogCategory.Armor))
            Assert.True(ItemCatalog.AllGames.Count(g => it.For(g).Present) <= 1, it.Key);
        Assert.Equal(390000, C["knight-helm-dsr"]!.Dsr.Id);
        Assert.Equal(21050100, C["knight-helm-ds2"]!.Ds2.Id);
        Assert.Equal(19500000, C["knight-helm-ds3"]!.Ds3.Id);
        Assert.Null(C["knight-helm"]);
        // Bonfire Collection's DS3 row of DS2 Knight Helm belongs to the DS2 version
        Assert.Equal(MappingSource.ModBonfire, C["knight-helm-ds2"]!.Ds3Mod.Source);
        Assert.False(C["knight-helm-ds3"]!.Ds3Mod.Present);
    }

    [Fact]
    public void OldKeysAreReKeyedByTheGameTheEntryWasReadFrom()
    {
        Assert.Equal("knight-helm-ds2", ItemCatalogUpgrade.CurrentKey(C, "knight-helm", Game.Ds2));
        Assert.Equal("knight-helm-ds3", ItemCatalogUpgrade.CurrentKey(C, "knight-helm", Game.Ds3));
        Assert.Equal("knight-helm-dsr", ItemCatalogUpgrade.CurrentKey(C, "knight-helm", null));
    }

    [Fact]
    public void Ds3KnightHelmIsNotWrittenAsDs1KnightHelm()
    {
        // DS3 Knight Helm has no DSR version of its own (GearPort mapped it to DSR's Knight Helm instead of porting it):
        // it waits in the DSR stash, and DSR's Knight Helm is never written in its place.
        var ds3 = Character(Game.Ds3, 0, "Knight", [new InventoryItem(ItemCategory.Armor, 19500000, 1)]);
        var ch = M.Import(ds3, Game.Ds3, "Knight");
        var (p, r) = M.Plan(ch, Game.Dsr, 1, Character(Game.Dsr, 1, "Warrior", []), new MigrationOptions { TargetClass = "Warrior" });
        Assert.True(r.Ok, string.Join("; ", r.Problems));
        Assert.DoesNotContain(p.Items!, i => i.Category == ItemCategory.Armor && i.Id == 390000);
        Assert.Contains(r.Vaulted, v => v.Key == "knight-helm-ds3");
    }
}
