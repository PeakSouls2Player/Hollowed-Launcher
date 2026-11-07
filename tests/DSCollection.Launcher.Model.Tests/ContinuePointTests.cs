using DSCollection.Core.Difficulty;
using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Journey;

namespace DSCollection.Launcher.Model.Tests;

public class ContinuePointTests
{
    static readonly DateTimeOffset Now = new(2026, 10, 30, 18, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Nothing_to_continue_before_any_play()
    {
        var journal = new JourneyJournal();
        Assert.Null(ContinuePoint.Latest(journal));
        journal.World(Game.Ds3);  // seen, never played since
        Assert.Null(ContinuePoint.Latest(journal));
    }

    [Fact]
    public void The_world_played_last_wins()
    {
        var journal = new JourneyJournal();
        journal.World(Game.Ds3).LastPlayed = Now.AddHours(-5);
        journal.World(Game.Ds2).LastPlayed = Now.AddMinutes(-30);
        journal.World(Game.Dsr).LastPlayed = Now.AddDays(-2);
        Assert.Equal(new ContinuePoint(Game.Ds2, Now.AddMinutes(-30)), ContinuePoint.Latest(journal));
    }

    [Fact]
    public void Survives_the_journal_file()
    {
        var journal = new JourneyJournal();
        journal.World(Game.Dsr).LastPlayed = Now;
        Assert.Equal(Game.Dsr, ContinuePoint.Latest(JourneyJournal.FromJson(journal.ToJson()))?.Game);
    }

    [Fact]
    public void Names_ds2_and_dsr_bonfires_not_ds3()
    {
        var atlas = new JourneyAtlas([],
        [
            new BonfireTier(Game.Ds2, 4650, null, "Far Fire", "Majula", 1),
            new BonfireTier(Game.Dsr, 1022960, null, "Firelink Shrine", "Firelink Shrine", 1),
            new BonfireTier(Game.Ds3, 0, null, "Firelink Shrine", "Firelink Shrine", 1),
        ]);
        Assert.Equal("Far Fire", ContinuePoint.BonfireName(Game.Ds2, 4650, atlas));
        Assert.Null(ContinuePoint.BonfireName(Game.Ds2, 40250, atlas));
        Assert.Null(ContinuePoint.BonfireName(Game.Ds2, null, atlas));
        Assert.Null(ContinuePoint.BonfireName(Game.Ds3, 0, atlas));
        // DSR: the rested form (entity + 1000) and the boot-warp form (the bare entity, MP's slot 6 on 2026-11-06).
        Assert.Equal("Firelink Shrine", ContinuePoint.BonfireName(Game.Dsr, 1022960, atlas));
        Assert.Equal("Firelink Shrine", ContinuePoint.BonfireName(Game.Dsr, 1021960, atlas));
        Assert.Null(ContinuePoint.BonfireName(Game.Dsr, 1011962, atlas));
        Assert.Null(ContinuePoint.BonfireName(Game.Dsr, null, atlas));
    }

    [Fact]
    public void Names_dsr_firelink_from_the_shipped_table_in_either_id_form()
    {
        Assert.Equal("Firelink Shrine", ContinuePoint.BonfireName(Game.Dsr, 1021960, JourneyAtlas.Default));
        Assert.Equal("Firelink Shrine", ContinuePoint.BonfireName(Game.Dsr, 1022960, JourneyAtlas.Default));
    }

    [Theory]
    [InlineData(30, "just now")]
    [InlineData(25 * 60, "25 minutes ago")]
    [InlineData(80 * 60, "an hour ago")]
    [InlineData(3 * 3600 + 100, "3 hours ago")]
    [InlineData(30 * 3600, "yesterday")]
    [InlineData(4 * 86400 + 10, "4 days ago")]
    public void Ago_reads_like_a_person(int seconds, string expected) =>
        Assert.Equal(expected, ContinuePoint.Ago(Now.AddSeconds(-seconds), Now));
}
