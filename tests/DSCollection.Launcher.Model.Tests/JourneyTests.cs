using DSCollection.Core.Difficulty;
using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Journey;

namespace DSCollection.Launcher.Model.Tests;

public class JourneyTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("journey-test").FullName;
    DateTimeOffset _now = new(2026, 10, 30, 12, 0, 0, TimeSpan.Zero);

    public void Dispose() => Directory.Delete(_dir, true);

    static readonly JourneyAtlas Atlas = new(
        [
            new(Game.Ds3, "iudex-gundyr", "Iudex Gundyr", "Cemetery of Ash", false, false, 0),
            new(Game.Ds3, "vordt-of-the-boreal-valley", "Vordt of the Boreal Valley", "High Wall of Lothric", false, false, 1),
            new(Game.Ds3, "sister-friede", "Sister Friede", "Painted World of Ariandel", true, true, 2),
            new(Game.Dsr, "asylum-demon", "Asylum Demon", "Northern Undead Asylum", false, false, 0),
            new(Game.Ds2, "the-last-giant", "The Last Giant", "Forest of Fallen Giants", false, false, 0),
        ],
        [
            new BonfireTier(Game.Ds3, 0, null, "Firelink Shrine", "Firelink Shrine", 1),
            new BonfireTier(Game.Ds3, 6, null, "High Wall of Lothric", "High Wall of Lothric", 2),
            new BonfireTier(Game.Ds3, 8, null, "Tower on the Wall", "High Wall of Lothric", 2),
        ]);

    static readonly Achievements Defs = new(Achievements.Parse(
    [
        "id\tgroup\ttitle\tdescription\tkind\ttarget\tparam",
        "first-steps\ttrilogy\tFirst steps\td\tbosses\t3\tdsr:asylum-demon ds2:the-last-giant ds3:iudex-gundyr",
        "lothric-main\tlothric\tMain\td\tworld_main\t1\tds3",
        "death-1\tjourney\tFirst death\td\tdeaths\t1\t",
        "flawless-1\tjourney\tClean\td\tflawless\t1\t",
        "worlds-2\tjourney\tTwo worlds\td\tworlds\t2\t",
    ]));

    JourneyBook Book() => new(Path.Combine(_dir, "journey.json"), Atlas, Defs) { Now = () => _now };

    static GameCharacter Ds3(int play, int deaths, long souls = 0, long? memory = 0, int sl = 10, string[]? bosses = null, int[]? bonfires = null, string name = "Ash", int slot = 0) => new()
    {
        Game = Game.Ds3, Slot = slot, Name = name, SoulLevel = sl, Stats = [], Souls = souls, SoulMemory = memory, Deaths = deaths,
        PlayTimeSeconds = play, BossesDefeated = bosses ?? [], BonfiresLit = bonfires ?? [],
    };

    [Fact]
    public void First_read_carries_in_the_saves_history_without_an_area()
    {
        var book = Book();
        var ev = book.Observe(Ds3(3600, 12, memory: 5000, bosses: ["iudex-gundyr"], bonfires: [0]));
        Assert.Equal(JourneyEventKind.Began, ev[0].Kind);
        var t = book.Totals(Game.Ds3);
        Assert.Equal(3600, t.PlaySeconds);
        Assert.Equal(12, t.Deaths);
        Assert.Equal(5000, t.SoulsEarned);
        Assert.Equal(1, t.BossesFelled);
        Assert.Equal(0, t.Sessions);
        Assert.Empty(book.DeathsByArea());
        Assert.Equal(12, book.CarriedDeaths());
        Assert.Contains(ev, e => e.Kind == JourneyEventKind.Achievement && e.Ref == "death-1");
    }

    [Fact]
    public void Session_deaths_go_to_the_lord_felled_in_that_session()
    {
        var book = Book();
        book.Observe(Ds3(600, 0, bosses: ["iudex-gundyr"], bonfires: [0]));
        _now = _now.AddHours(1);
        var ev = book.Observe(Ds3(4200, 7, memory: 9000, bosses: ["iudex-gundyr", "vordt-of-the-boreal-valley"], bonfires: [0, 6, 8]));

        Assert.Contains(ev, e => e.Kind == JourneyEventKind.Session && e.Text.Contains("7 deaths") && e.Text.Contains("9,000 souls"));
        var boss = Assert.Single(ev, e => e.Kind == JourneyEventKind.Boss);
        Assert.Equal("vordt-of-the-boreal-valley", boss.Ref);
        Assert.Equal(7, boss.Value);
        var area = Assert.Single(book.DeathsByArea());
        Assert.Equal(("High Wall of Lothric", 7), (area.Area, area.Deaths));
        Assert.Equal(7, Assert.Single(book.HardestBosses()).Deaths);
        Assert.Equal(1, book.Totals(Game.Ds3).Sessions);
    }

    [Fact]
    public void Deaths_without_progress_go_to_the_frontier_and_a_clean_kill_is_flawless()
    {
        var book = Book();
        book.Observe(Ds3(600, 0, bonfires: [0, 6]));
        book.Observe(Ds3(1200, 4, bonfires: [0, 6]));
        Assert.Equal(4, book.DeathsByArea().Single(a => a.Area == "High Wall of Lothric").Deaths);
        var ev = book.Observe(Ds3(1500, 4, bosses: ["vordt-of-the-boreal-valley"], bonfires: [0, 6]));
        var boss = Assert.Single(ev, e => e.Kind == JourneyEventKind.Boss);
        Assert.Contains("without a death", boss.Text);
        Assert.Contains(ev, e => e.Ref == "flawless-1");
        Assert.True(book.HardestBosses().Single().Flawless);
        Assert.Equal(4, book.HardestBosses().Single().Deaths); // the area's earlier deaths still count against it
    }

    [Fact]
    public void A_sync_write_is_not_counted_as_souls_earned()
    {
        var book = Book();
        book.Observe(Ds3(600, 0, souls: 100, memory: 100, sl: 10));
        // The launcher writes the master into the save: souls and level jump, soul memory too (DS2's writer raises it).
        var ev = book.Observe(Ds3(600, 0, souls: 50_000, memory: 60_000, sl: 40), ObserveMode.AfterSync);
        Assert.DoesNotContain(ev, e => e.Kind is JourneyEventKind.Session or JourneyEventKind.Level);
        Assert.Equal(100, book.Totals(Game.Ds3).SoulsEarned);
        book.Observe(Ds3(900, 0, souls: 52_000, memory: 62_000, sl: 40));
        Assert.Equal(2100, book.Totals(Game.Ds3).SoulsEarned);
    }

    [Fact]
    public void A_restored_or_replaced_save_starts_a_new_baseline_without_negative_counts()
    {
        var book = Book();
        book.Observe(Ds3(5000, 20));
        var ev = book.Observe(Ds3(3000, 10));
        Assert.Equal(JourneyEventKind.Restored, Assert.Single(ev, e => e.Kind != JourneyEventKind.Achievement).Kind);
        Assert.Equal(20, book.Totals(Game.Ds3).Deaths);
        book.Observe(Ds3(3600, 13));
        Assert.Equal(23, book.Totals(Game.Ds3).Deaths);
        var other = book.Observe(Ds3(10, 0, name: "Other"));
        Assert.Contains("now holds Other", other[0].Text);
        Assert.Equal(23, book.Totals(Game.Ds3).Deaths);
    }

    [Fact]
    public void Cross_game_achievement_tracks_progress_and_survives_a_reload()
    {
        var book = Book();
        book.Observe(Ds3(600, 0, bosses: ["iudex-gundyr"]));
        var first = book.AchievementStates().Single(a => a.Def.Id == "first-steps");
        Assert.Equal((1L, 3L), (first.Progress, first.Goal));
        book.Observe(new GameCharacter { Game = Game.Dsr, Slot = 1, Name = "Ash", SoulLevel = 5, Stats = [], PlayTimeSeconds = 100, Deaths = 0, BossesDefeated = ["asylum-demon"] });
        var ev = book.Observe(new GameCharacter { Game = Game.Ds2, Slot = 1, Name = "Ash", SoulLevel = 5, Stats = [], PlayTimeSeconds = 100, Deaths = 0, BossesDefeated = ["the-last-giant"] });
        Assert.Contains(ev, e => e.Ref == "first-steps");
        book.Save();

        var again = Book();
        Assert.True(again.AchievementStates().Single(a => a.Def.Id == "first-steps").Unlocked);
        Assert.Equal(3, again.Trilogy().BossesFelled);
        // Lothric's required lords: 2 of 2 in this atlas.
        Assert.Equal((1L, 2L), again.AchievementStates().Single(a => a.Def.Id == "lothric-main") is var m ? (m.Progress, m.Goal) : default);
    }

    [Fact]
    public void Worlds_count_sessions_not_carried_history()
    {
        var book = Book();
        book.Observe(Ds3(600, 0));
        book.Observe(new GameCharacter { Game = Game.Dsr, Slot = 1, Name = "Ash", SoulLevel = 5, Stats = [], PlayTimeSeconds = 100, Deaths = 0 });
        Assert.False(book.AchievementStates().Single(a => a.Def.Id == "worlds-2").Unlocked);
        book.Observe(Ds3(700, 0));
        book.Observe(new GameCharacter { Game = Game.Dsr, Slot = 1, Name = "Ash", SoulLevel = 5, Stats = [], PlayTimeSeconds = 200, Deaths = 0 });
        Assert.True(book.AchievementStates().Single(a => a.Def.Id == "worlds-2").Unlocked);
    }

    [Fact]
    public void Lords_that_appear_without_play_time_are_not_session_kills()
    {
        // e.g. a reader update that can now see DS2's boss flags.
        var book = Book();
        book.Observe(Ds3(600, 3));
        var ev = book.Observe(Ds3(600, 3, bosses: ["iudex-gundyr"]));
        Assert.DoesNotContain(ev, e => e.Kind is JourneyEventKind.Boss or JourneyEventKind.Session || e.Ref == "flawless-1");
        Assert.Equal(1, book.Totals(Game.Ds3).BossesFelled);
        Assert.Empty(book.HardestBosses());
    }

    [Fact]
    public void Play_by_day_sums_sessions_per_world_and_closest_achievements_rank_by_progress()
    {
        var book = Book();
        var seen = new List<JourneyEvent>();
        book.Recorded += seen.AddRange;
        book.Observe(Ds3(600, 0));
        _now = _now.AddHours(1);
        book.Observe(Ds3(1800, 0, bosses: ["iudex-gundyr"]));
        _now = _now.AddDays(1);
        book.Observe(Ds3(2400, 1));
        var days = book.PlayByDay(3, DateOnly.FromDateTime(_now.LocalDateTime));
        Assert.Equal(3, days.Count);
        Assert.Equal(1200, days[1].Seconds[Game.Ds3]);
        Assert.Equal(600, days[2].Total);
        Assert.Equal(0, days[0].Total);
        Assert.Contains(seen, e => e.Kind == JourneyEventKind.Achievement && e.Ref == "death-1");
        var closest = book.ClosestAchievements(5);
        Assert.Equal("lothric-main", closest[0].Def.Id); // 1 of 2
        Assert.DoesNotContain(closest, a => a.Unlocked);
    }

    [Fact]
    public void Dsr_souls_are_estimated_from_souls_held_and_levels_bought()
    {
        var book = Book();
        var c = new GameCharacter { Game = Game.Dsr, Slot = 1, Name = "Ash", SoulLevel = 20, Stats = [], Souls = 1000, PlayTimeSeconds = 100, Deaths = 0 };
        book.Observe(c);
        book.Observe(c with { SoulLevel = 21, Souls = 500, PlayTimeSeconds = 400 });
        var t = book.Totals(Game.Dsr);
        Assert.True(t.SoulsEstimated);
        Assert.Equal(JourneyBook.LevelCost(Game.Dsr, 20, 21), t.SoulsEarned);
    }

    [Fact]
    public void Shipped_achievements_parse_and_name_real_bosses()
    {
        var defs = Achievements.Load();
        Assert.True(defs.All.Count >= 40);
        Assert.Equal(defs.All.Count, defs.All.Select(d => d.Id).Distinct().Count());
        var atlas = JourneyAtlas.Load();
        Assert.Equal(92, atlas.TotalBosses);
        foreach (var d in defs.All.Where(d => d.Kind == "bosses"))
        {
            Assert.Equal(d.Target, d.BossList.Count);
            Assert.All(d.BossList, b => Assert.NotNull(atlas.Boss(b.Game, b.Boss)));
        }
        Assert.All(defs.All, d => Assert.True(Achievements.Measure(d, new JourneyJournal(), atlas).Goal > 0, d.Id));
    }
}
