using DSCollection.Core.Games.Ds2;

namespace DSCollection.Core.Tests.Writers;

/// <summary>DS2 files each inventory record by its item type on load, so the writer's key-list choice must follow the
/// regulation's ItemTypeParam (data/ref/ds2-key-items.tsv). MASTER crashed when two Echoes key items sat in the main list.</summary>
public class Ds2KeyListTests
{
    [Fact]
    public void KeyItemTableIsPresent() => Assert.NotNull(Ds2SaveWriter.KeyItemIds);

    [Theory]
    [InlineData(52_371_000, true)]  // Binoculars (Echoes): key-typed, not in the old key.json list
    [InlineData(52_220_000, true)]  // Silver Pendant (Echoes)
    [InlineData(50_600_000, true)]  // a vanilla key
    [InlineData(51_020_000, false)] // spice: main list
    [InlineData(51_000_000, false)] // in the old key.json list, but typed as a consumable
    public void RegulationTypeDecidesTheList(int id, bool key)
    {
        Assert.Equal(key, Ds2SaveWriter.GoesToKeyList(id, null));
        Assert.Equal(key, Ds2SaveWriter.GoesToKeyList(id, !key)); // a save that holds it elsewhere does not override the type
    }
}
