using DSCollection.Core.Migration;
using DSCollection.Core.Model;

namespace DSCollection.Core.Tests.Migration;

public class SpellPortsTests
{
    static ItemCatalog C => TestData.Catalog;

    [Fact]
    public void PortsBecomeModIdsAndReadBack()
    {
        // DS1 Pursuers: DS3 only through GearPort's port 4007000 (spell-ports.tsv).
        var pursuers = C["pursuers"]!;
        Assert.False(pursuers.Ds3.Present);
        Assert.Equal(4007000, pursuers.Ds3Mod.Id);
        Assert.Equal(MappingSource.ModGearPort, pursuers.Ds3Mod.Source);
        Assert.True(pursuers.Ds3Mod.IsMod);
        Assert.Equal("pursuers", C.Find(Game.Ds3, ItemCategory.Spell, 4007000)?.Item.Key);
    }

    [Fact]
    public void EveryPortIsAttached()
    {
        Assert.NotEmpty(SpellPorts.All);
        foreach (var p in SpellPorts.All)
        {
            var it = C[p.Key];
            Assert.NotNull(it);
            Assert.Equal(p.Id, it!.ModFor(p.Game).Id);
            Assert.True(it.For(p.SourceGame).Present, $"{p.Key}: no {p.SourceGame} row");
        }
    }

    [Fact]
    public void PortsStayOutOfTheGeneratedCatalog()
    {
        var text = ItemCatalog.ToTsv([C["pursuers"]!]);
        Assert.DoesNotContain("4007000", text);
    }
}
