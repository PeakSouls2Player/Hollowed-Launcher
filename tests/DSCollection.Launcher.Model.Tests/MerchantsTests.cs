using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Npcs;

namespace DSCollection.Launcher.Model.Tests;

public class MerchantsTests
{
    static IEnumerable<string> BossIds(Game game) => File.ReadAllLines(DataFiles.FindUp(Path.Combine("data", "bosses", $"{Merchants.Key(game)}.tsv"))!)
        .Skip(1).Select(l => l.Split('\t')[0]).Where(id => id.Length > 0);

    [Theory]
    [InlineData(Game.Dsr, 24)]
    [InlineData(Game.Ds2, 24)]
    [InlineData(Game.Ds3, 10)]
    public void Every_listed_merchant_has_stock(Game game, int count)
    {
        var merchants = Merchants.For(game).Where(m => m.Services.Count == 0 || m.Stock.Count > 0).ToList();
        Assert.Equal(count, merchants.Count);
        Assert.All(merchants, m => Assert.NotEmpty(m.Stock));
        Assert.All(merchants.SelectMany(m => m.Stock), l => Assert.NotEqual(ItemCategory.Other, l.Category));
    }

    [Theory]
    [InlineData(Game.Dsr)]
    [InlineData(Game.Ds2)]
    [InlineData(Game.Ds3)]
    public void Unlocks_name_real_bosses(Game game)
    {
        var known = BossIds(game).ToHashSet();
        var unknown = Merchants.For(game).SelectMany(m => m.Stock).SelectMany(l => l.Bosses).Where(b => !known.Contains(b)).Distinct().ToList();
        Assert.Empty(unknown);
    }

    [Fact]
    public void Handmaid_lists_each_ash_as_its_own_tier()
    {
        var handmaid = Merchants.For(Game.Ds3).Single(m => m.Id == "shrine-handmaid");
        var tiers = handmaid.Tiers().Select(t => t.Title).ToList();
        Assert.Equal("", tiers[0]);
        Assert.Contains("After giving her the Mortician's Ashes", tiers);
        Assert.Contains("After giving her Greirat's Ashes", tiers);
        // Ember: 3 at 2,500 souls from the start (Handmaid's own price x 1.25).
        Assert.Contains(handmaid.Stock, l => l.Item == 500 && l.Price == 2500 && l.Stock == 3 && l.Unlock.Length == 0);
    }

    [Fact]
    public void Soul_trades_carry_the_soul_and_the_souls()
    {
        var straid = Merchants.For(Game.Ds2).Single(m => m.Id == "straid");
        // Flame Weapon: the Old Witch Soul and 10,000 souls.
        Assert.Contains(straid.Stock, l => l.Item == 33170000 && l.CostItem == 64300000 && l.Price == 10000);
        Assert.Equal("Boss soul trades", straid.Tiers().First(t => t.Lines.Any(l => l.Trade)).Title);
        var ludleth = Merchants.For(Game.Ds3).Single(m => m.Id == "ludleth");
        Assert.All(ludleth.Stock, l => Assert.True(l.Trade));
    }

    [Fact]
    public void Dsr_boss_armor_waits_for_the_boss()
    {
        var domhnall = Merchants.For(Game.Dsr).Single(m => m.Id == "domhnall");
        Assert.Contains(domhnall.Stock, l => l.Bosses.Contains("ornstein-and-smough") && l.Unlock.Contains("Ornstein"));
    }
}
