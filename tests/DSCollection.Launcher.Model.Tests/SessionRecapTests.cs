using DSCollection.Core.Difficulty;
using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Journey;
using DSCollection.Launcher.Model.Launch;
using DSCollection.Launcher.Model.Launch.Classic;

namespace DSCollection.Launcher.Model.Tests;

public class SessionRecapTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("recap-test").FullName;
    DateTimeOffset _now = new(2026, 10, 30, 12, 0, 0, TimeSpan.Zero);

    public void Dispose() => Directory.Delete(_dir, true);

    static readonly JourneyAtlas Atlas = new(
        [
            new(Game.Ds3, "iudex-gundyr", "Iudex Gundyr", "Cemetery of Ash", false, false, 0),
            new(Game.Ds3, "vordt-of-the-boreal-valley", "Vordt of the Boreal Valley", "High Wall of Lothric", false, false, 1),
        ],
        [
            new BonfireTier(Game.Ds3, 0, null, "Firelink Shrine", "Firelink Shrine", 1),
            new BonfireTier(Game.Ds3, 6, null, "High Wall of Lothric", "High Wall of Lothric", 2),
        ]);

    string FilePath => Path.Combine(_dir, "recap.json");
    SessionRecaps Recaps() => new(FilePath, Atlas) { Now = () => _now };

    static GameCharacter Ds3(int? play, int? deaths, long souls = 0, long? memory = 0, int sl = 10, string[]? bosses = null, int[]? bonfires = null, string name = "Ash", int slot = 0) => new()
    {
        Game = Game.Ds3, Slot = slot, Name = name, SoulLevel = sl, Stats = [], Souls = souls, SoulMemory = memory, Deaths = deaths,
        PlayTimeSeconds = play, BossesDefeated = bosses ?? [], BonfiresLit = bonfires ?? [],
    };

    static GameCharacter Dsr(int play, long souls, int sl) => new()
    {
        Game = Game.Dsr, Slot = 0, Name = "Ash", SoulLevel = sl, Stats = [], Souls = souls, SoulMemory = null, Deaths = 0, PlayTimeSeconds = play,
    };

    [Fact]
    public void A_trip_is_the_difference_between_the_save_before_and_after()
    {
        var r = Recaps();
        r.Leave(Ds3(1000, 4, memory: 10_000, sl: 20, bosses: ["iudex-gundyr"], bonfires: [0]));
        _now = _now.AddHours(1);
        var recap = r.Return(Ds3(1000 + 3300, 9, memory: 25_500, sl: 23, bosses: ["iudex-gundyr", "vordt-of-the-boreal-valley"], bonfires: [0, 6, 99]));

        Assert.NotNull(recap);
        Assert.Equal(3300, recap.PlaySeconds);
        Assert.Equal(15_500, recap.Souls);
        Assert.False(recap.SoulsEstimated);
        Assert.Equal(20, recap.LevelFrom);
        Assert.Equal(23, recap.LevelTo);
        Assert.Equal(3, recap.Levels);
        Assert.Equal(5, recap.Deaths);
        Assert.Equal(["Vordt of the Boreal Valley"], recap.Bosses);
        Assert.Equal(["High Wall of Lothric"], recap.Bonfires);
        Assert.Equal(2, recap.BonfiresLit);
        Assert.Empty(r.Away());
        Assert.Single(r.Unseen());
    }

    [Fact]
    public void Unseen_recaps_and_trips_away_survive_a_restart()
    {
        var r = Recaps();
        r.Leave(Ds3(100, 0));
        // The launcher closed while the game ran: the next one still knows where the character went.
        var again = Recaps();
        Assert.Equal([Game.Ds3], again.Away());
        Assert.NotNull(again.Return(Ds3(700, 1)));
        Assert.Single(Recaps().Unseen());
        Recaps().MarkSeen();
        Assert.Empty(Recaps().Unseen());
    }

    [Fact]
    public void Nothing_happened_means_no_card()
    {
        var r = Recaps();
        r.Leave(Ds3(100, 2, memory: 50));
        Assert.Null(r.Return(Ds3(100, 2, memory: 50)));
        Assert.Empty(r.Unseen());
        Assert.Empty(r.Away());
    }

    [Fact]
    public void Back_without_leaving_means_no_card()
    {
        Assert.Null(Recaps().Return(Ds3(500, 3)));
    }

    [Fact]
    public void Another_character_or_an_older_save_is_not_counted()
    {
        var r = Recaps();
        r.Leave(Ds3(1000, 5));
        Assert.Null(r.Return(Ds3(2000, 6, name: "Other")));
        r.Leave(Ds3(1000, 5));
        Assert.Null(r.Return(Ds3(400, 5)));
        Assert.Empty(r.Unseen());
    }

    [Fact]
    public void Without_soul_memory_souls_are_estimated_from_souls_held_and_levels_bought()
    {
        var r = Recaps();
        r.Leave(Dsr(100, 1000, 20));
        var recap = r.Return(Dsr(900, 300, 21))!;
        Assert.True(recap.SoulsEstimated);
        Assert.Equal(JourneyBook.LevelCost(Game.Dsr, 20, 21), recap.Souls);
    }

    [Fact]
    public void A_save_without_play_time_uses_the_time_away()
    {
        var r = Recaps();
        r.Leave(Ds3(null, 0, memory: 0));
        _now = _now.AddMinutes(25);
        var recap = r.Return(Ds3(null, 2, memory: 0))!;
        Assert.Equal(25 * 60, recap.PlaySeconds);
        Assert.Equal(2, recap.Deaths);
    }

    [Fact]
    public void Only_achievements_earned_since_leaving_are_kept()
    {
        var r = Recaps();
        r.Leave(Ds3(100, 0));
        var recap = r.Return(Ds3(200, 0), [(_now.AddDays(-1), "Old"), (_now.AddSeconds(5), "New"), (_now.AddSeconds(6), "New")])!;
        Assert.Equal(["New"], recap.Achievements);
    }

    [Fact]
    public void Only_the_newest_trips_are_kept_unseen()
    {
        var r = Recaps();
        var start = _now;
        for (int i = 0; i < SessionRecaps.MaxUnseen + 3; i++)
        {
            _now = start.AddMinutes(i);
            r.Leave(Ds3(100 * i, i));
            r.Return(Ds3(100 * i + 50, i + 1));
        }
        var unseen = r.Unseen();
        Assert.Equal(SessionRecaps.MaxUnseen, unseen.Count);
        Assert.Equal(start.AddMinutes(3), unseen[0].Left);
    }

    [Fact]
    public void An_unreadable_file_starts_again()
    {
        File.WriteAllText(FilePath, "{ not json");
        var r = Recaps();
        Assert.Empty(r.Unseen());
        r.Leave(Ds3(1, 0));
        Assert.Equal([Game.Ds3], Recaps().Away());
    }

    [Fact]
    public async Task The_step_records_the_trip_start_and_skips_Classic()
    {
        var r = Recaps();
        var step = new RecapBaselineStep(r, _ => Ds3(10, 0));
        var classic = await step.RunAsync(new LaunchRequest(Game.Ds3, null, null, null, PlayMode.Classic), default);
        Assert.True(classic.Ok);
        Assert.Empty(r.Away());
        var cross = await step.RunAsync(new LaunchRequest(Game.Ds3, null, null, null, PlayMode.Collection), default);
        Assert.True(cross.Ok);
        Assert.Equal([Game.Ds3], r.Away());
    }

    [Fact]
    public async Task The_step_never_aborts_a_launch()
    {
        var step = new RecapBaselineStep(Recaps(), _ => throw new IOException("locked"));
        var result = await step.RunAsync(new LaunchRequest(Game.Ds3, null, null, null, PlayMode.Collection), default);
        Assert.True(result.Ok);
    }
}
