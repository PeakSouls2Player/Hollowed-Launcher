using DSCollection.Core.Model;
using DSCollection.Core.Saves;

namespace DSCollection.Core.Tests.Saves;

/// <summary>A fact that runs only when the Echoes of Lordran test saves (Michael's 2026-10-02 backup) are on this PC.</summary>
public sealed class TestSavesFactAttribute : FactAttribute
{
    public TestSavesFactAttribute()
    {
        if (!Directory.Exists(HumanityTests.Backup)) Skip = $"{HumanityTests.Backup} is not present";
    }
}

/// <summary>HumanityReader on the 2026-10-02 backup of Michael's saves (read-only) and on the state's own rules.</summary>
public sealed class HumanityTests
{
    public const string Backup = @"C:\Modding\EchoesOfLordran\workspace\saves-backup\20261002-131543";

    static readonly SaveReaders Readers = new();

    static List<(GameCharacter C, HumanityState? H)> Read(string relative, Game game)
    {
        Assert.True(SaveFiles.TryDetect(Path.Combine(Backup, relative), out var save, out var error, game), error);
        return Readers.ReadAll(save!).Select(c => (c, HumanityReader.Read(save!, c))).ToList();
    }

    [TestSavesFact]
    public void Dsr_only_MIKEBTC_is_human_and_the_menu_agrees()
    {
        var all = Read(@"dsr\DRAKS0005.sl2", Game.Dsr);
        Assert.NotEmpty(all);
        foreach (var (c, h) in all)
        {
            Assert.NotNull(h);
            Assert.Equal(c.Name == "MIKEBTC", h!.IsHuman);
            Assert.Equal(0, h.Humanity);
            Assert.DoesNotContain(h.Notes, n => n.StartsWith("load-menu record says"));
            Assert.Equal(h.IsHuman ? "Human · Humanity 0" : "Hollow · Humanity 0", h.Label);
        }
    }

    [TestSavesFact]
    public void Ds2_MIKE_reads_hollowing_zero()
    {
        var (c, h) = Assert.Single(Read(@"ds2s\DS2SOFS0000.sl2", Game.Ds2), x => x.C.Name == "MIKE");
        Assert.NotNull(h);
        Assert.True(h!.IsHuman);
        Assert.Equal(0, h.HollowLevel);
        Assert.Equal(0, h.Hollowing);
    }

    [TestSavesFact]
    public void Ds3_unembered_without_the_Dark_Sigil_is_level_zero()
    {
        var all = Read(@"ds3\DS30000.sl2", Game.Ds3);
        var (c, h) = Assert.Single(all);
        Assert.NotNull(h);
        Assert.False(h!.IsEmbered());
        Assert.Equal(0, h.HollowLevel);
        Assert.Equal("Unembered", h.Label);
        Assert.Equal(0, h.Hollowing);
    }

    [Theory]
    [InlineData(Game.Ds2, 0, "Human", 0.0)]
    [InlineData(Game.Ds2, 5, "Hollow · Hollowing 5", 0.5)]
    [InlineData(Game.Ds2, 40, "Hollow · Hollowing 40", 1.0)]
    [InlineData(Game.Ds3, 15, "Unembered · Hollowing 15", 1.0)]
    public void Labels_and_hollowing_follow_the_level(Game game, int level, string label, double hollowing)
    {
        var h = new HumanityState(game, level == 0 && game == Game.Ds2, level, null, []);
        Assert.Equal(label, h.Label);
        Assert.Equal(hollowing, h.Hollowing, 3);
    }

    [Fact]
    public void Embered_DS3_looks_living_at_any_level()
    {
        var h = new HumanityState(Game.Ds3, true, 12, null, []);
        Assert.Equal("Embered · Hollowing 12", h.Label);
        Assert.Equal(0, h.Hollowing);
    }
}

static class HumanityStateTestExtensions
{
    public static bool IsEmbered(this HumanityState h) => h.Game == Game.Ds3 && h.IsHuman;
}
