using DSCollection.Core.Difficulty;
using DSCollection.Core.Games.Ds2;
using DSCollection.Core.Games.Ds3;
using DSCollection.Core.Model;

namespace DSCollection.Core.Tests.Difficulty;

public class TierTests
{
    [Theory]
    [InlineData(1, 1)]
    [InlineData(15, 1)]
    [InlineData(16, 2)]
    [InlineData(60, 6)]
    [InlineData(80, 7)]
    [InlineData(100, 8)]
    [InlineData(125, 9)]
    [InlineData(126, 10)]
    public void Level_bands(int level, int tier) => Assert.Equal(tier, CharacterTier.FromLevel(level));

    [Fact]
    public void Character_tier_takes_the_higher_of_level_and_weapon()
    {
        Assert.Equal(1, CharacterTier.Of(10, 0.1));
        Assert.Equal(9, CharacterTier.Of(10, 1.0)); // a twink with a maxed weapon is not tier 1
        Assert.Equal(10, CharacterTier.Of(130, 0.5));
    }

    [Theory]
    [InlineData(DifficultyPreset.Off, 2, 8, 2)]
    [InlineData(DifficultyPreset.Tiered, 2, 8, 2)]
    [InlineData(DifficultyPreset.Scaled, 2, 8, 7)]
    [InlineData(DifficultyPreset.Hard, 2, 8, 8)]
    [InlineData(DifficultyPreset.Scaled, 6, 2, 6)] // harder only: never lowered
    [InlineData(DifficultyPreset.Hard, 6, 2, 6)]
    public void Effective_tier(DifficultyPreset preset, int area, int character, int expected) =>
        Assert.Equal(expected, CharacterTier.Effective(area, character, preset));

    [Fact]
    public void Online_never_scales() => Assert.Equal(2, CharacterTier.Effective(2, 8, DifficultyPreset.Hard, online: true));

    [Fact]
    public void Banner_line_and_colours()
    {
        Assert.Equal("DIFFICULTY LEVEL III ZONE", TierStyle.BannerLine(3));
        Assert.Equal("#D4AF37", TierStyle.Colour(10));
        Assert.Equal("I", TierStyle.Numeral(0)); // clamped
    }

    [Fact]
    public void Best_upgrade_share_uses_the_games_maximum()
    {
        GameCharacter C(Game g, int up) => new()
        {
            Game = g, Slot = 0, Name = "t", SoulLevel = 1, Stats = [],
            Inventory = [new InventoryItem(ItemCategory.Weapon, 1, 1, up), new InventoryItem(ItemCategory.Armor, 2, 1, 9)],
        };
        Assert.Equal(1.0, CharacterTier.BestUpgradeShare(C(Game.Dsr, 15)));
        Assert.Equal(0.5, CharacterTier.BestUpgradeShare(C(Game.Ds3, 5)));
    }

    [Fact]
    public void Tables_load_and_every_bonfire_has_a_tiered_area()
    {
        var t = TierTable.Load();
        Assert.True(t.Areas.Count > 80);
        Assert.Contains(t.Areas, a => a.Game == Game.Ds2 && a.Area == "Heide's Tower of Flame");
        foreach (var b in t.Bonfires) Assert.Equal(t.TierOf(b.Game, b.Area), b.Tier);
        Assert.Equal(2, t.TierOf(Game.Ds3, "High Wall of Lothric"));
        Assert.All(t.Bonfires.Where(b => b.Game == Game.Ds3), b => Assert.NotNull(b.LitFlag));
        Assert.Equal(new[] { 1, 2 }, t.Filter(new HashSet<int> { 1, 2 }).Select(a => a.Tier).Distinct().ToArray());
    }

    // Michael's real saves (data/saves, gitignored): the Warrior "MWP" stands in High Wall with Tower on the Wall
    // (13000005) and High Wall (13000009) lit and the Vordt bonfire (13000002) not (save-ds3.md).
    [RealSaveFact("DS30000.sl2")]
    public void Ds3_real_save_lit_bonfires()
    {
        string? path = RealSaveFactAttribute.PathOf("DS30000.sl2");
        var mwp = new Ds3SaveReader().Read(path!).Single(c => c.Name == "MWP");
        var t = TierTable.Load();
        var names = mwp.BonfiresLit.Select(id => t.Bonfires.First(b => b.Game == Game.Ds3 && b.Id == id).Name).ToList();
        Assert.Contains("Tower on the Wall", names);
        Assert.DoesNotContain(t.Bonfires.Where(b => b.Game == Game.Ds3 && b.LitFlag == 13000002).Select(b => b.Id), mwp.BonfiresLit.Contains);
    }

    [RealSaveFact("DS2SOFS0000.sl2")]
    public void Ds2_real_save_lit_bonfires_are_known_bonfires()
    {
        string? path = RealSaveFactAttribute.PathOf("DS2SOFS0000.sl2");
        var t = TierTable.Load();
        var known = t.Bonfires.Where(b => b.Game == Game.Ds2).Select(b => b.Id).ToHashSet();
        // The save's table also holds ids 40050-48150 that MapObjectBonfireParam's row names do not cover (seen lit even on a
        // fresh character: 40250), so only most ids must be known bonfires.
        foreach (var c in new Ds2SaveReader().Read(path!).Where(c => c.BonfiresLit.Count >= 2))
        {
            Assert.True(c.BonfiresLit.Count(known.Contains) * 2 >= c.BonfiresLit.Count, $"{c.Name}: {string.Join(",", c.BonfiresLit)}");
        }
    }

}

/// <summary>Runs only when data/saves/&lt;name&gt; (Michael's real save, gitignored) is present.</summary>
public sealed class RealSaveFactAttribute : FactAttribute
{
    public RealSaveFactAttribute(string name)
    {
        if (PathOf(name) == null) Skip = $"data/saves/{name} (a real save, gitignored) is not present";
    }

    public static string? PathOf(string name)
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "DSCollection.slnx")))
                return File.Exists(Path.Combine(d.FullName, "data", "saves", name)) ? Path.Combine(d.FullName, "data", "saves", name) : null;
        return null;
    }
}
