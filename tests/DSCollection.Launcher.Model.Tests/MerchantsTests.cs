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

    [Theory]
    [InlineData(Game.Dsr)]
    [InlineData(Game.Ds2)]
    [InlineData(Game.Ds3)]
    public void Every_merchant_stands_in_a_listed_area(Game game)
    {
        var areas = Merchants.Areas(game);
        Assert.NotEmpty(areas);
        Assert.All(Merchants.For(game), m => Assert.True(Merchants.PlaceOf(m).Order < areas.Count, $"{m.Id}: {m.Where}"));
    }

    [Fact]
    public void Place_splits_area_detail_and_where_they_move()
    {
        string[] areas = ["Firelink Shrine", "Undead Burg", "Undead Parish", "Lower Undead Burg", "The Lost Bastille", "The Abyss"];
        Assert.Equal(new MerchantPlace("Lower Undead Burg", 3, "", "Firelink Shrine"), Merchants.Place("Lower Undead Burg, then Firelink Shrine", areas));
        Assert.Equal(new MerchantPlace("Undead Burg", 1, "Past the first bonfire", ""), Merchants.Place("Undead Burg, past the first bonfire", areas));
        Assert.Equal(new MerchantPlace("Undead Parish", 2, "Belfry", ""), Merchants.Place("Undead Parish belfry", areas));
        Assert.Equal(new MerchantPlace("The Lost Bastille", 4, "Servants' Quarters", ""), Merchants.Place("Lost Bastille, Servants' Quarters", areas));
        Assert.Equal(new MerchantPlace("The Abyss", 5, "Below New Londo", ""), Merchants.Place("The Abyss, below New Londo", areas));
        Assert.Equal(new MerchantPlace("Nowhere Known", int.MaxValue, "Up a tree", ""), Merchants.Place("Nowhere Known, up a tree", areas));
    }

    [Fact]
    public void Filter_summary_names_the_active_filters()
    {
        Assert.Equal("All merchants", MerchantFilter.None.Summary);
        Assert.Equal("Rings · Reinforce", MerchantFilter.Parse("reinforce,rings").Summary);
        Assert.Equal("Rings · unlocked only", MerchantFilter.Parse("rings,locked=0").Summary);
    }
}
