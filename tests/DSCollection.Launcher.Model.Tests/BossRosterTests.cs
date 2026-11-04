using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Pvp;
using Loadout = DSCollection.Launcher.Model.Pvp.Loadout;

namespace DSCollection.Launcher.Model.Tests;

public class BossRosterTests
{
    // Michael 2026-10-30: solo bosses only, nothing built on scripted sequences.
    static readonly string[] Banned =
    [
        "abyss-watchers", "deacons-of-the-deep", "twin-princes", "demon-prince", "champions-gravetender", "sister-friede",
        "curse-rotted-greatwood", "high-lord-wolnir", "ancient-wyvern",
    ];

    [Fact]
    public void Roster_loads_the_ds3_bosses()
    {
        Assert.Equal(13, BossRoster.Of(Game.Ds3).Count());
        Assert.Contains(Game.Ds3, BossRoster.PlayableGames);
    }

    [Fact]
    public void Roster_keeps_to_the_solo_rule()
    {
        Assert.DoesNotContain(BossRoster.All, b => Banned.Contains(b.BossId));
    }

    [Fact]
    public void Every_boss_is_on_its_games_boss_list()
    {
        foreach (var game in BossRoster.PlayableGames)
        {
            var list = File.ReadAllLines(DataFiles.FindUp(Path.Combine("data", "bosses", BossRoster.GameKey(game) + ".tsv"))!)
                .Skip(1).Select(l => l.Split('\t')[0]).ToHashSet();
            Assert.Empty(BossRoster.Of(game).Where(b => !list.Contains(b.BossId)).Select(b => b.BossId));
        }
    }

    [Fact]
    public void Ids_round_trip_and_are_unique()
    {
        Assert.Equal(BossRoster.All.Count, BossRoster.All.Select(b => b.Id).Distinct().Count());
        foreach (var b in BossRoster.All) Assert.Same(b, BossRoster.ById(b.Id));
        Assert.Null(BossRoster.ById("ds3:nobody"));
        Assert.Null(BossRoster.ById(null));
    }

    [Fact]
    public void Damage_is_scaled_and_bars_stay_in_range()
    {
        foreach (var b in BossRoster.All)
        {
            Assert.InRange(b.DamageScale, 0.1f, 1.5f);
            Assert.InRange(b.PoiseBar, 0, 1);
            Assert.InRange(b.SpeedBar, 0, 1);
            Assert.InRange(b.MovesBar, 0, 1);
            Assert.False(string.IsNullOrWhiteSpace(b.Blurb));
        }
    }
}

public class BossModeLobbyTests
{
    static LobbyPlayer P(string id, int team, Loadout l, bool host = false) => new(id, id, team, l, true, host, 5, 120, 30);

    [Fact]
    public void Boss_modes_are_on_both_mode_tables_and_a_playlist()
    {
        var bossModes = MatchModes.All.Where(m => m.Bosses).ToList();
        Assert.NotEmpty(bossModes);
        foreach (var m in bossModes)
        {
            Assert.True(DSCollection.Core.Online.PvpModeSizes.IsBossMode(m.Id));
            Assert.Equal(m.TeamSizes, DSCollection.Core.Online.PvpModeSizes.Teams[m.Id]);
        }
        Assert.Contains(MatchModes.Playlists, p => p.Modes.All(m => m.Bosses));
    }

    [Fact]
    public void Boss_lobbies_take_only_bosses_and_others_take_none()
    {
        var boss = new Loadout(null, BossRoster.Of(Game.Ds3).First().Id);
        var bossRules = new LobbySettings { ModeId = "boss-duel" };
        Assert.True(bossRules.Allows(boss));
        Assert.False(bossRules.Allows(Loadout.Own));
        Assert.False(bossRules.Allows(new Loadout(PresetClasses.All[0].Id)));
        Assert.False(new LobbySettings().Allows(boss));
        Assert.False(bossRules.Allows(new Loadout(null, "ds3:nobody")));

        var lobby = new Lobby("ABCDEF", bossRules, [P("me", 0, boss, host: true), P("you", 1, new Loadout(null, BossRoster.Of(Game.Ds3).Last().Id))], LobbyPhase.Gathering, "me");
        Assert.Null(lobby.StartBlocker());
    }

    [Fact]
    public void Boss_ticket_names_the_npc_hp_and_scale()
    {
        var boss = BossRoster.ById("ds3:iudex-gundyr")!;
        var arena = new Arena("t", "T", "P", "Dark Souls III", 'L', "", "m41_00_00_00", "t", [new ArenaSpawn(4101990, 0, 0, 0, 0)], null);
        var plan = new MatchPlan("m1", arena, arena.Spawns[0], "h", true, 0, new Loadout(null, boss.Id), new LobbySettings { ModeId = "boss-duel" });
        string text = BossMatchCharacter.Ticket(plan, boss);
        Assert.Contains("npc_id=511000", text);
        Assert.Contains("hp=2000", text);
        Assert.Contains("damage_scale=1.091", text);
        Assert.Contains("spawn_entity=4101990", text);

        var dir = Path.Combine(Path.GetTempPath(), "bossticket-" + Guid.NewGuid().ToString("N"));
        var character = new BossMatchCharacter(dir);
        Assert.True(character.Handles(plan.Loadout));
        Assert.False(character.Handles(Loadout.Own));
        character.PrepareAsync(plan, CancellationToken.None).GetAwaiter().GetResult();
        Assert.Equal(text, File.ReadAllText(character.TicketPath));
        Directory.Delete(dir, true);
        Assert.Throws<InvalidOperationException>(() => character.PrepareAsync(plan with { Rules = new LobbySettings() }, CancellationToken.None).GetAwaiter().GetResult());
    }
}

public class BossArenaTests
{
    [Fact]
    public void Boss_modes_rotate_only_boss_arenas_and_the_rest_never_do()
    {
        var boss = MatchModes.Playlists.Single(p => p.Id == "bosses");
        Assert.NotEmpty(boss.Arenas);
        Assert.All(boss.Arenas, a => Assert.True(a.ForBosses));
        Assert.All(MatchModes.Playlists.Where(p => p.Id != "bosses"), p => Assert.All(p.Arenas, a => Assert.False(a.ForBosses)));
        Assert.All(ArenaCatalog.All.Where(a => a.ForBosses), a => Assert.Equal("ds3", a.BossGame));
    }

    [Fact]
    public void A_boss_arena_blocks_a_normal_lobby_and_the_other_way_round()
    {
        var gundyr = new Loadout(null, "ds3:iudex-gundyr");
        LobbyPlayer P(string id, int team, Loadout l, bool host = false) => new(id, id, team, l, true, host, 5, 120, 30);
        var bossLobby = new Lobby("A", new LobbySettings { ModeId = "boss-duel", ArenaId = "um-round-plaza" }, [P("a", 0, gundyr, true), P("b", 1, gundyr)], LobbyPhase.Gathering, "a");
        Assert.Equal("Boss Mode plays in the boss arenas.", bossLobby.StartBlocker());
        Assert.Null((bossLobby with { Settings = bossLobby.Settings with { ArenaId = "boss-ds3-kiln" } }).StartBlocker());
        var duel = new Lobby("B", new LobbySettings { ArenaId = "boss-ds3-kiln" }, [P("a", 0, Loadout.Own, true), P("b", 1, Loadout.Own)], LobbyPhase.Gathering, "a");
        Assert.Equal("Boss arenas are for Boss Mode only.", duel.StartBlocker());
    }
}
