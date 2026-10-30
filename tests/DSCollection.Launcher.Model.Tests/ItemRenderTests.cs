using DSCollection.Launcher.Model.Inventory;

namespace DSCollection.Launcher.Model.Tests;

public class ItemRenderTests
{
    [Theory]
    [InlineData(OwnedCategory.Weapons)]
    [InlineData(OwnedCategory.Shields)]
    [InlineData(OwnedCategory.Catalysts)]
    [InlineData(OwnedCategory.Head)]
    [InlineData(OwnedCategory.Chest)]
    [InlineData(OwnedCategory.Hands)]
    [InlineData(OwnedCategory.Legs)]
    public void Equipment_has_a_render(OwnedCategory category) => Assert.True(ItemRender.HasRender(category));

    [Theory]
    [InlineData(OwnedCategory.Rings)]
    [InlineData(OwnedCategory.Spells)]
    [InlineData(OwnedCategory.Consumables)]
    [InlineData(OwnedCategory.Upgrades)]
    [InlineData(OwnedCategory.KeyItems)]
    [InlineData(OwnedCategory.Ammo)]
    [InlineData(OwnedCategory.Other)]
    public void Everything_else_has_none(OwnedCategory category) => Assert.False(ItemRender.HasRender(category));

    [Fact]
    public void Every_category_is_decided() =>
        Assert.Equal(7, Enum.GetValues<OwnedCategory>().Count(ItemRender.HasRender));
}
