using DSCollection.Core.Games.Ds2;

namespace DSCollection.Core.Tests.Writers;

/// <summary>DS2 files each inventory record by its item type on load, so the writer's key-list choice must follow the
/// regulation's ItemTypeParam (data/ref/ds2-item-types.tsv, the Collection's DS2 pack). MASTER crashed when two Echoes key
/// items sat in the main list.</summary>
public class Ds2KeyListTests
{
    [Fact]
    public void KeyItemTableIsPresent()
    {
        Assert.NotNull(Ds2ItemTypes.Table);
        Assert.NotNull(Ds2SaveWriter.KeyItemIds);
        Assert.Equal(Ds2ItemTypes.Table!.Count(x => x.Value == Ds2ItemTypes.KeyCate), Ds2SaveWriter.KeyItemIds!.Count);
    }

    [Theory]
    [InlineData(50_600_000, true)]  // a vanilla key
    [InlineData(63_000_000, true)]  // a gesture: key pool
    [InlineData(51_020_000, false)] // spice: main list
    [InlineData(51_000_000, false)] // in the old key.json list, but typed as a consumable
    public void RegulationTypeDecidesTheList(int id, bool key)
    {
        Assert.Equal(key, Ds2SaveWriter.GoesToKeyList(id, null));
        Assert.Equal(key, Ds2SaveWriter.GoesToKeyList(id, !key)); // a save that holds it elsewhere does not override the type
    }

    [Theory]
    [InlineData(52_109_000)] // Eye of Death (Echoes)
    [InlineData(52_384_000)] // Peculiar Doll (Echoes)
    [InlineData(43_100_000)] // an Echoes DS1 ring
    public void EchoesKeyItemsAreNotInTheCollectionsDs2(int id)
    {
        Assert.False(Ds2ItemTypes.InGame(id));
        Assert.Null(Ds2ItemTypes.IsKey(id));
        Assert.False(Ds2SaveWriter.IsModRange(Model.ItemCategory.Goods, id));
    }

    [Theory]
    [InlineData(52_371_000)] // Binoculars: an Echoes key item, now a GearPort goods row of the Collection pack (2026-11-10)
    [InlineData(52_220_000)] // Silver Pendant
    [InlineData(56_712_000)] // Soul of Champion Gundyr
    public void GearPortGoodsAreMainListItemsOfTheCollectionsDs2(int id)
    {
        Assert.True(Ds2ItemTypes.InGame(id));
        Assert.False(Ds2ItemTypes.IsKey(id));
        Assert.False(Ds2SaveWriter.GoesToKeyList(id, null));
    }
}
