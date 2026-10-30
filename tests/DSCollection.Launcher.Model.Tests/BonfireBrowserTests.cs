using DSCollection.Core.Difficulty;
using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Difficulty;
using DSCollection.Launcher.Model.Saves;

namespace DSCollection.Launcher.Model.Tests;

public class BonfireBrowserTests
{
    static readonly BonfireBrowser Browser = new();

    static LoadedCharacter Ds3(int weaponUpgrade, params int[] lit) => new(new GameCharacter
    {
        Game = Game.Ds3, Slot = 0, Name = "T", SoulLevel = 20, Stats = [],
        Inventory = [new InventoryItem(ItemCategory.Weapon, 2010000, 1, weaponUpgrade)],
        BonfiresLit = lit,
    }, "x.sl2", null);

    [Fact]
    public void Lit_bonfires_show_under_their_area()
    {
        var c = Ds3(0, 6, 8); // High Wall of Lothric, Tower on the Wall
        var rows = Browser.Rows(g => g == Game.Ds3 ? c : null, 1, DifficultyPreset.Off, game: Game.Ds3, litOnly: true);
        var high = Assert.Single(rows);
        Assert.Equal("High Wall of Lothric", high.Area);
        Assert.Equal(2, high.LitCount);
        Assert.Equal(2, high.EffectiveTier);
    }

    [Fact]
    public void Tier_filter_spans_all_three_games()
    {
        var rows = Browser.Rows(_ => null, 1, DifficultyPreset.Off, tiers: new HashSet<int> { 3 });
        Assert.All(rows, r => Assert.Equal(3, r.EffectiveTier));
        Assert.Equal(3, rows.Select(r => r.Game).Distinct().Count());
        Assert.Contains(rows, r => r.Game == Game.Dsr && !r.BonfiresKnown); // DSR bonfires are not decoded yet
    }

    [Fact]
    public void Scaled_lifts_outgrown_areas_to_one_below_the_character()
    {
        var rows = Browser.Rows(_ => null, 6, DifficultyPreset.Scaled, game: Game.Ds2);
        Assert.Equal(5, rows.Single(r => r.Area == "Forest of Fallen Giants").EffectiveTier);
        Assert.Equal(7, rows.Single(r => r.Area == "Aldia's Keep").EffectiveTier); // already harder: unchanged
    }

    [Fact]
    public void A_maxed_weapon_raises_the_character_tier() =>
        Assert.Equal(9, BonfireBrowser.TierOf(g => g == Game.Ds3 ? Ds3(10) : null).Tier);
}
