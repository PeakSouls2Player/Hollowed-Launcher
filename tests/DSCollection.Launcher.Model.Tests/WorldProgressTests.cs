using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Progress;
using DSCollection.Launcher.Model.Saves;

namespace DSCollection.Launcher.Model.Tests;

public class WorldProgressTests
{
    static LoadedCharacter Char(Game game, string[] bosses, params int[] lit) => new(new GameCharacter
    {
        Game = game, Slot = 0, Name = "T", SoulLevel = 20, Stats = [],
        BonfiresLit = lit, BossesDefeated = bosses,
    }, "x.sl2", null);

    [Theory]
    [InlineData(Game.Dsr)]
    [InlineData(Game.Ds2)]
    [InlineData(Game.Ds3)]
    public void A_new_character_has_everything_left(Game game)
    {
        var p = WorldProgress.Of(game, null);
        Assert.True(p.Bosses > 0);
        Assert.True(p.Bonfires > 0);
        Assert.Equal(p.Total, p.Left);
        Assert.Equal(0, p.Completion);
        Assert.Equal(0, p.AreasDone);
        Assert.Equal(Journey.JourneyAtlas.Default.Bosses(game).Count, p.Bosses);
    }

    [Fact]
    public void Lordran_lists_its_21_warp_bonfires()
    {
        var p = WorldProgress.Of(Game.Dsr, null);
        Assert.Equal(21, p.Bonfires);
        Assert.Equal(3, p.Area("Anor Londo")!.Bonfires.Count);
        Assert.Empty(p.Area("Undead Burg")!.Bonfires);
    }

    [Fact]
    public void Felled_lords_and_lit_bonfires_are_ticked_off_per_area()
    {
        // Firelink Shrine (200) and Sunlight Altar (205) lit, Bell Gargoyles felled: the Parish still has Andre's bonfire.
        var gargoyles = Journey.JourneyAtlas.Default.Bosses(Game.Dsr).First(b => b.Name.Contains("Gargoyle")).Id;
        var p = WorldProgress.Of(Game.Dsr, Char(Game.Dsr, [gargoyles], 1022960, 1012961));
        var parish = p.Area("Undead Parish")!;
        Assert.Equal(0, parish.BossesLeft);
        Assert.Equal(1, parish.BonfiresLeft);
        Assert.False(parish.Done);
        Assert.Equal("1 bonfire left", parish.Summary);
        Assert.True(p.Area("Firelink Shrine")!.Bonfires.All(b => b.Lit));
        Assert.Equal(2, p.BonfiresLit);
        Assert.Equal(1, p.BossesFelled);
        Assert.Equal(p.Total - 3, p.Left);
    }

    [Fact]
    public void An_area_with_everything_ticked_is_done()
    {
        var atlas = Journey.JourneyAtlas.Default;
        var all = WorldProgress.Of(Game.Ds3, null);
        var wall = all.Area("High Wall of Lothric")!;
        var c = Char(Game.Ds3, wall.Bosses.Select(b => b.Id).ToArray(), wall.Bonfires.Select(b => b.Bonfire.Id).ToArray());
        var p = WorldProgress.Of(Game.Ds3, c);
        Assert.True(p.Area("High Wall of Lothric")!.Done);
        Assert.Equal("Done", p.Area("High Wall of Lothric")!.Summary);
        Assert.Equal(1, p.AreasDone);
    }

    [Fact]
    public void Ds2_bosses_off_the_map_are_kept_in_their_own_area()
    {
        var p = WorldProgress.Of(Game.Ds2, null);
        var beyond = p.Areas.Last();
        Assert.Equal(WorldProgress.BeyondTheMap, beyond.Area);
        Assert.False(beyond.OnMap);
        Assert.NotEmpty(beyond.Bosses);
    }

    [Theory]
    [InlineData(0, 0, "")]
    [InlineData(1, 0, "1 lord left")]
    [InlineData(0, 3, "3 bonfires left")]
    [InlineData(2, 1, "2 lords and 1 bonfire left")]
    public void Left_text(int bosses, int bonfires, string text) => Assert.Equal(text, WorldProgress.LeftText(bosses, bonfires));
}
