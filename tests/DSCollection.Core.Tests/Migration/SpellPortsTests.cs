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

    /// <summary>DS3 3513000 Morbid Temptation and 3750000 Dorris Swarm are cut (Magic rows without a goods row, so no catalog
    /// row); GearPort ported both to DSR and DS2. Each is a catalog row of its own, found by its DS2 / DSR id (2026-11-04: DS2 kits
    /// had carried them under another spell's key).</summary>
    [Theory]
    [InlineData("morbid-temptation", 32345000, 5130)]
    [InlineData("dorris-swarm", 32405000, 5270)]
    public void PortsOfCutSpellsAreRowsOfTheirOwn(string key, int ds2, int dsr)
    {
        var it = C[key];
        Assert.NotNull(it);
        Assert.True(SpellPorts.IsPortOnly(it!));
        Assert.Equal(CatalogCategory.Spell, it!.Category);
        Assert.Equal(ds2, it.Ds2Mod.Id);
        Assert.Equal(dsr, it.DsrMod.Id);
        Assert.Equal(key, C.Find(Game.Ds2, ItemCategory.Spell, ds2)?.Item.Key);
        Assert.Equal(key, C.Find(Game.Dsr, ItemCategory.Spell, dsr)?.Item.Key);
    }

    /// <summary>The first port of each (row, game) is that row's mod id there; later ports of the same row and game, and
    /// ports keyed "-" (a source spell with no catalog row), are listed for the writers but attached to no row.</summary>
    [Fact]
    public void EveryPortIsAttached()
    {
        Assert.NotEmpty(SpellPorts.All);
        var seen = new HashSet<(string, Game)>();
        foreach (var p in SpellPorts.All)
        {
            Assert.True(SpellPorts.Contains(p.Game, p.Id));
            if (p.Key == "-") continue;
            var it = C[p.Key];
            Assert.NotNull(it);
            // a port of a cut source spell is a row of its own (SpellPorts.Attach): no id in the source game
            Assert.True(it!.For(p.SourceGame).Present || SpellPorts.IsPortOnly(it), $"{p.Key}: no {p.SourceGame} row");
            if (!seen.Add((p.Key, p.Game)) || it.For(p.Game).Present) continue;
            Assert.Equal(p.Id, it.ModFor(p.Game).Id);
        }
    }

    [Fact]
    public void PortsStayOutOfTheGeneratedCatalog()
    {
        var text = ItemCatalog.ToTsv([C["pursuers"]!]);
        Assert.DoesNotContain("4007000", text);
    }
}
