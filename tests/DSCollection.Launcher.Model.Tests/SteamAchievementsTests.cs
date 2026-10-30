using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Journey;

namespace DSCollection.Launcher.Model.Tests;

public class SteamAchievementsTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("steam-test").FullName;

    public void Dispose() => Directory.Delete(_dir, true);

    static readonly JourneyAtlas Atlas = new(
        [
            new(Game.Dsr, "asylum-demon", "Asylum Demon", "Northern Undead Asylum", false, false, 0),
            new(Game.Dsr, "gwyn-lord-of-cinder", "Gwyn", "Kiln of the First Flame", false, false, 1),
        ], []);

    static readonly SteamAchievements Defs = new(SteamAchievements.Parse(
    [
        "game\tapi\ttitle\tdescription\tglobal_pct\trule\tnote",
        "dsr\tA0\tAll\td\t8.1\tall\t",
        "dsr\tA1\tLordran\td\t91.5\tboss:asylum-demon\t~ stand-in",
        "dsr\tA2\tEnding\td\t30\tending:gwyn-lord-of-cinder\t",
        "dsr\tA3\tEstus\td\t93\titem~:Estus Flask|boss:gwyn-lord-of-cinder\t",
        "dsr\tA4\tCrystal\td\t11\tdsr_infusion:1:5\t",
        "dsr\tA5\tCovenant\td\t20\t\tnot in the save",
    ]));

    static GameCharacter Dsr(string[]? bosses = null, InventoryItem[]? items = null, int ng = 0) => new()
    {
        Game = Game.Dsr, Slot = 1, Name = "Ash", SoulLevel = 10, Stats = [], Deaths = 0, PlayTimeSeconds = 60, NewGamePlus = ng,
        BossesDefeated = bosses ?? [], Inventory = items ?? [],
    };

    SteamAchievementState State(GameCharacter c, string api) =>
        Defs.Evaluate(Game.Dsr, SteamFacts.Of(c, null), Atlas, new Dictionary<string, DateTimeOffset>()).Single(s => s.Def.Api == api);

    [Fact]
    public void Rules_read_bosses_items_and_infusions()
    {
        var c = Dsr(["asylum-demon"], [new(ItemCategory.Goods, 200, 1, Name: "Estus Flask - Drained"), new(ItemCategory.Weapon, 212100, 1, Upgrade: 3)]);
        Assert.Equal(SteamStatus.Earned, State(c, "A1").Status);
        Assert.True(State(c, "A1").Def.StandIn);
        Assert.Equal(SteamStatus.Earned, State(c, "A3").Status);
        var crystal = State(c, "A4");
        Assert.Equal((SteamStatus.NotYet, 3L, 5L), (crystal.Status, crystal.Progress, crystal.Goal));
        Assert.Equal(SteamStatus.NotTracked, State(c, "A5").Status);
        Assert.Equal(SteamStatus.NotYet, State(c, "A2").Status);
        Assert.Equal(SteamStatus.Possible, State(Dsr(ng: 1), "A2").Status);
    }

    [Fact]
    public void Earned_ones_are_stamped_and_kept_when_the_item_is_gone()
    {
        var book = new JourneyBook(Path.Combine(_dir, "journey.json"), Atlas, new Achievements([]), Defs);
        book.Observe(Dsr(items: [new(ItemCategory.Goods, 200, 1, Name: "Estus Flask")]));
        var later = Dsr();
        Assert.Equal(SteamStatus.Earned, book.SteamStates(Game.Dsr, later).Single(s => s.Def.Api == "A3").Status);
        Assert.Contains("steam:dsr:A3", book.Journal.Unlocked.Keys);
    }

    [Fact]
    public void Shipped_list_has_every_game_and_names_real_bosses()
    {
        var all = SteamAchievements.Load();
        Assert.Equal(41, all.For(Game.Dsr).Count);
        Assert.Equal(38, all.For(Game.Ds2).Count);
        Assert.Equal(43, all.For(Game.Ds3).Count);
        var atlas = JourneyAtlas.Load();
        foreach (var d in all.All)
            foreach (var term in d.Rule.Split(['|', '&'], StringSplitOptions.RemoveEmptyEntries).Where(t => t.StartsWith("boss:") || t.StartsWith("ending:")))
                foreach (var id in term[(term.IndexOf(':') + 1)..].Split(','))
                    Assert.True(atlas.Boss(d.Game, id) != null, $"{d.Api}: unknown boss {id}");
    }
}
