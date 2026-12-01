using DSCollection.Core.Migration;
using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Inventory;
using DSCollection.Launcher.Model.Items;
using DSCollection.Launcher.Model.Launch;

namespace DSCollection.Launcher.Model.Tests;

/// <summary>data/items/item-tiers.tsv and its lookup (tools/ItemTiers), and item favorites kept with the shared character.</summary>
public class ItemTiersTests
{
    static ItemTiers Tiers => ItemTiers.Default ?? throw new InvalidOperationException("data/items/item-tiers.tsv missing");

    [Fact]
    public void TableCoversAllThreeGames()
    {
        Assert.True(Tiers.Count > 2500);
        foreach (var g in new[] { Game.Dsr, Game.Ds2, Game.Ds3 })
            Assert.NotNull(Tiers.Lookup(g, ItemCategory.Goods, g == Game.Ds2 ? 60010000 : 240)); // a common consumable each
    }

    [Theory]
    // DSR Soul of Quelaag: a boss soul, Quelaag's Domain (tier 5)
    [InlineData(Game.Dsr, ItemCategory.Goods, 700, 5, ItemRarity.Boss)]
    // DS3 Lothric Knight Sword +3 (level in the id) finds its base row: a High Wall drop
    [InlineData(Game.Ds3, ItemCategory.Weapon, 2060503, 2, null)]
    public void KnownItems(Game game, ItemCategory cat, int id, int tier, ItemRarity? rarity)
    {
        var t = Tiers.Lookup(game, cat, id);
        Assert.NotNull(t);
        Assert.Equal(tier, t!.Tier);
        if (rarity is ItemRarity r) Assert.Equal(r, t.Rarity);
    }

    [Fact]
    public void EveryRowIsInRange()
    {
        var path = DataFiles.FindUp(Path.Combine("data", "items", "item-tiers.tsv"))!;
        foreach (var line in File.ReadLines(path).Where(l => !l.StartsWith('#') && !l.StartsWith("game\t")))
        {
            var p = line.Split('\t');
            Assert.InRange(int.Parse(p[3]), 1, 10);
            Assert.True(Enum.TryParse<ItemRarity>(p[4], out _), line);
        }
    }

    [Fact]
    public void FavoritesAreKeptWithTheCharacter()
    {
        string dir = Path.Combine(Path.GetTempPath(), "dsc-fav-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new CharacterStore(dir);
            var favs = new ItemFavorites(store);
            var dagger = new InventoryItem(ItemCategory.Weapon, 100000, 1);
            string key = favs.KeyOf(Game.Dsr, dagger);
            Assert.False(favs.Set(key, true));          // no shared character yet: nowhere to keep it
            Assert.NotNull(favs.Problem);
            store.Save(new LauncherCharacter { Name = "Ashen" });
            Assert.True(favs.Toggle(key));
            Assert.True(new ItemFavorites(store).IsFavorite(Game.Dsr, dagger));
            Assert.Equal([key], store.Load()!.Favorites!);
            Assert.True(favs.Toggle(key));
            Assert.Null(store.Load()!.Favorites);
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }
}
