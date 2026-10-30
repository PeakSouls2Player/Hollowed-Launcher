using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Npcs;

namespace DSCollection.Launcher.Model.Tests;

public class MerchantFilterTests
{
    static bool AllOpen(ShopLine _) => true;

    [Theory]
    [InlineData(Game.Dsr)]
    [InlineData(Game.Ds2)]
    [InlineData(Game.Ds3)]
    public void Every_ware_has_a_kind_from_the_table(Game game)
    {
        var kinds = File.ReadLines(DataFiles.FindUp(Path.Combine("data", "npcs", "ware-kinds.tsv"))!)
            .Where(l => l.StartsWith(Merchants.Key(game) + "\t")).Select(l => l.Split('\t')).Select(f => (f[1], int.Parse(f[2]))).ToHashSet();
        var shops = File.ReadLines(DataFiles.FindUp(Path.Combine("data", "npcs", $"shops-{Merchants.Key(game)}.tsv"))!)
            .Skip(1).Where(l => !l.StartsWith('#')).Select(l => l.Split('\t')).Select(f => (f[2], int.Parse(f[3])));
        Assert.All(shops, w => Assert.Contains(w, kinds));
        Assert.All(File.ReadLines(DataFiles.FindUp(Path.Combine("data", "npcs", "ware-kinds.tsv"))!).Skip(1).Where(l => !l.StartsWith('#')),
            l => Assert.NotNull(Merchants.KindOf(l.Split('\t')[3])));
    }

    [Fact]
    public void Rings_and_spells_find_the_right_merchants()
    {
        var dsr = Merchants.For(Game.Dsr);
        var rings = new MerchantFilter(new HashSet<GoodsGroup> { GoodsGroup.Rings }, new HashSet<ServiceKind>());
        Assert.Contains(dsr, m => m.Id == "crestfallen-merchant" && rings.Matches(m, AllOpen));
        Assert.DoesNotContain(dsr, m => m.Id == "andre" && rings.Matches(m, AllOpen));
        var spells = MerchantFilter.Parse("spells");
        Assert.True(spells.Matches(dsr.Single(m => m.Id == "griggs"), AllOpen));
        Assert.True(spells.Matches(dsr.Single(m => m.Id == "laurentius"), AllOpen));
        Assert.False(spells.Matches(dsr.Single(m => m.Id == "andre"), AllOpen));
        // Griggs's are sorceries, Laurentius's pyromancies.
        Assert.All(dsr.Single(m => m.Id == "griggs").Stock.Where(l => MerchantFilter.IsSpell(l.Kind)), l => Assert.Equal(WareKind.Sorcery, l.Kind));
        Assert.All(dsr.Single(m => m.Id == "laurentius").Stock.Where(l => MerchantFilter.IsSpell(l.Kind)), l => Assert.Equal(WareKind.Pyromancy, l.Kind));
    }

    [Fact]
    public void Chips_are_or_and_nothing_selected_matches_all()
    {
        var ds2 = Merchants.For(Game.Ds2);
        Assert.All(ds2, m => Assert.True(MerchantFilter.None.Matches(m, AllOpen)));
        var rings = MerchantFilter.Parse("rings").Goods.Count;
        Assert.Equal(1, rings);
        int ringsOnly = ds2.Count(m => MerchantFilter.Parse("rings").Matches(m, AllOpen));
        int spellsOnly = ds2.Count(m => MerchantFilter.Parse("spells").Matches(m, AllOpen));
        int either = ds2.Count(m => MerchantFilter.Parse("rings,spells").Matches(m, AllOpen));
        Assert.True(either >= Math.Max(ringsOnly, spellsOnly) && either <= ringsOnly + spellsOnly);
    }

    [Fact]
    public void Shields_catalysts_and_ammo_part_from_weapons()
    {
        var ds3 = Merchants.For(Game.Ds3);
        var handmaid = ds3.Single(m => m.Id == "shrine-handmaid");
        Assert.Contains(handmaid.Stock, l => l.Kind == WareKind.Ammo);
        Assert.Contains(handmaid.Stock, l => l.Kind == WareKind.Shield);
        Assert.Contains(handmaid.Stock, l => l.Kind == WareKind.Talisman);
        Assert.Contains(GoodsGroup.Catalysts, handmaid.Groups);
        // DS2 sells arrows as goods; they still count as ammo.
        Assert.True(MerchantFilter.Offers(Merchants.For(Game.Ds2).Single(m => m.Id == "melentia"), GoodsGroup.Ammo, AllOpen)
                    || Merchants.For(Game.Ds2).Any(m => MerchantFilter.Offers(m, GoodsGroup.Ammo, AllOpen)));
    }

    [Theory]
    [InlineData(Game.Dsr, "andre", "+15")]
    [InlineData(Game.Ds2, "lenigrast", "+10")]
    [InlineData(Game.Ds2, "mcduff", "+10")]
    [InlineData(Game.Ds3, "andre", "+10")]
    public void Smiths_reinforce_to_their_limit(Game game, string id, string max)
    {
        var smith = Merchants.For(game).Single(m => m.Id == id);
        Assert.Equal(max, smith.Services.Single(s => s.Kind == ServiceKind.Reinforce).Max);
        Assert.True(MerchantFilter.Parse("reinforce").Matches(smith, AllOpen));
    }

    [Fact]
    public void Service_only_npcs_are_listed()
    {
        var andre = Merchants.For(Game.Ds3).Single(m => m.Id == "andre");
        Assert.Empty(andre.Stock);
        Assert.Contains(andre.Services, s => s.Kind == ServiceKind.Infuse && s.Needs.SequenceEqual([2103, 2104, 2105, 2106]));
        Assert.Contains(Merchants.For(Game.Ds2), m => m.Id == "emerald-herald" && m.Services.Any(s => s.Kind == ServiceKind.Level));
        Assert.Contains(Merchants.For(Game.Ds3), m => m.Id == "fire-keeper" && m.Services.Any(s => s.Kind == ServiceKind.Level));
        Assert.Contains(Merchants.For(Game.Dsr), m => m.Id == "anastacia" && m.Services.Any(s => s.Kind == ServiceKind.Estus));
    }

    [Theory]
    [InlineData(Game.Dsr)]
    [InlineData(Game.Ds2)]
    [InlineData(Game.Ds3)]
    public void Services_name_real_npcs_and_bosses(Game game)
    {
        var bosses = File.ReadAllLines(DataFiles.FindUp(Path.Combine("data", "bosses", $"{Merchants.Key(game)}.tsv"))!)
            .Skip(1).Select(l => l.Split('\t')[0]).ToHashSet();
        var ids = Merchants.For(game).Select(m => m.Id).ToHashSet();
        var rows = File.ReadLines(DataFiles.FindUp(Path.Combine("data", "npcs", "services.tsv"))!)
            .Where(l => l.StartsWith(Merchants.Key(game) + "\t")).Select(l => l.Split('\t')).ToList();
        Assert.NotEmpty(rows);
        Assert.All(rows, f => Assert.Contains(f[1], ids));
        Assert.All(rows, f => Assert.NotNull(Merchants.ServiceOf(f[2])));
        Assert.All(Merchants.For(game).SelectMany(m => m.Services).SelectMany(s => s.Bosses), b => Assert.Contains(b, bosses));
    }

    [Fact]
    public void Locked_stock_can_be_left_out()
    {
        var ludleth = Merchants.For(Game.Ds3).Single(m => m.Id == "ludleth");
        var trades = new MerchantFilter(new HashSet<GoodsGroup> { GoodsGroup.Trades }, new HashSet<ServiceKind>(), IncludeLocked: false);
        Assert.False(trades.Matches(ludleth, _ => false));
        Assert.True(trades with { IncludeLocked = true } is var all && all.Matches(ludleth, _ => false));
        var reasons = MerchantFilter.Parse("reinforce,infuse").Reasons(Merchants.For(Game.Dsr).Single(m => m.Id == "andre"), AllOpen).ToList();
        Assert.Contains(("Reinforce +15", 0), reasons);
    }
}
