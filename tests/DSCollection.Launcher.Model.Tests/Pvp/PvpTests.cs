using DSCollection.Launcher.Model.Pvp;

namespace DSCollection.Launcher.Model.Tests.Pvp;

/// <summary>The PvP lobby model: modes, arenas, presets, seating and the offline preview flow.</summary>
public sealed class PvpTests
{
    [Fact]
    public void Modes_cover_teams_and_free_for_all_and_flag_the_engine_limit()
    {
        Assert.Equal(["duel", "2v2", "3v3", "4v4", "2v2v2", "3v3v3", "2v2v2v2", "ffa4", "ffa5", "ffa6", "ffa7", "ffa8", "boss-duel", "boss-2v2"], MatchModes.All.Select(m => m.Id));
        Assert.Equal(["4v4", "3v3v3", "2v2v2v2", "ffa7", "ffa8"], MatchModes.All.Where(m => m.NeedsEnginePatch).Select(m => m.Id));
        Assert.Equal("2v2v2", MatchModes.ById("2v2v2").Short);
        Assert.Equal("FFA · 6", MatchModes.ById("ffa6").Short);
        Assert.All(MatchModes.Playlists.SelectMany(p => p.Modes), m => Assert.False(m.NeedsEnginePatch));
    }

    [Fact]
    public void Server_mode_table_matches_the_launcher_modes()
    {
        Assert.Equal(MatchModes.All.Select(m => m.Id).Order(), DSCollection.Core.Online.PvpModeSizes.Teams.Keys.Order());
        Assert.All(MatchModes.All, m =>
        {
            Assert.Equal(m.TeamSizes, DSCollection.Core.Online.PvpModeSizes.Teams[m.Id]);
            Assert.Equal(m.FreeForAll, DSCollection.Core.Online.PvpModeSizes.IsFreeForAll(m.Id));
        });
        Assert.Equal(MatchMode.EngineLimit, DSCollection.Core.Online.PvpModeSizes.EngineLimit);
    }

    [Fact]
    public void Teams_get_phantom_colours_and_free_for_all_sees_everyone_red()
    {
        var mode = MatchModes.ById("2v2v2v2");
        Assert.Equal([PhantomAura.Blue, PhantomAura.Red, PhantomAura.Gold, PhantomAura.Purple], Enumerable.Range(0, 4).Select(t => mode.AuraOf(t)));
        var ffa = MatchModes.ById("ffa5");
        Assert.Equal(PhantomAura.White, ffa.AuraOf(2, viewerTeam: 2));
        Assert.Equal(PhantomAura.Red, ffa.AuraOf(3, viewerTeam: 2));
    }

    [Fact]
    public void Every_preset_is_soul_level_120()
    {
        Assert.All(PresetClasses.All, p => Assert.Equal(120, p.Level));
        Assert.Equal(PresetClasses.All.Count, PresetClasses.All.Select(p => p.Id).Distinct().Count());
    }

    [Fact]
    public void Arena_catalog_reads_the_built_arenas_with_their_text_and_previews()
    {
        var all = ArenaCatalog.All;
        Assert.Equal(13, all.Count(a => !a.ForBosses));   // 8 DS3 + 5 DS1 (0cb1204, dbbf9df, d7ea56b, 643c74d)
        Assert.Equal(["boss-ds3-kiln", "boss-ds3-summit"], all.Where(a => a.ForBosses).Select(a => a.Id));
        Assert.Equal("um-round-plaza", all[0].Id);
        Assert.All(all, a => { Assert.True(a.Spawns.Count >= 2); Assert.NotNull(a.PreviewPath); Assert.NotEmpty(a.Blurb); });
        Assert.Equal(5401990, ArenaCatalog.ById("um-round-plaza")!.SpawnFor(0).Entity);
        Assert.Equal(5401991, ArenaCatalog.ById("um-round-plaza")!.SpawnFor(3).Entity);
    }

    [Fact]
    public void Lobby_start_blocker_names_what_is_missing()
    {
        static LobbyPlayer P(string id, int team, bool ready = true, bool host = false, Loadout? l = null) => new(id, id, team, l ?? Loadout.Own, ready, host, 5, 100, 20);
        var rules = new LobbySettings { ModeId = "2v2" };
        var lobby = new Lobby("ABCDEF", rules, [P("me", 0, host: true), P("b", 1)], LobbyPhase.Gathering, "me");
        Assert.Equal("Teams are not full yet.", lobby.StartBlocker());
        lobby = lobby with { Players = [.. lobby.Players, P("c", 0), P("d", 1, ready: false)] };
        Assert.Equal("Waiting for d to ready up.", lobby.StartBlocker());
        lobby = lobby with { Settings = rules with { Loadouts = LoadoutRule.PresetsOnly } };
        Assert.Equal("me's loadout is not allowed in this lobby.", lobby.StartBlocker());
        lobby = lobby with { Settings = rules, Players = lobby.Players.Select(p => p with { Ready = true }).ToList() };
        Assert.Null(lobby.StartBlocker());
        Assert.Contains("session-size patch", (lobby with { Settings = rules with { ModeId = "4v4" } }).StartBlocker());
    }

    [Fact]
    public void Reseat_keeps_teams_where_they_fit_and_fills_the_rest()
    {
        static LobbyPlayer P(string id, int team) => new(id, id, team, Loadout.Own, true, id == "a", 5, 100, 20);
        var players = new[] { P("a", 0), P("b", 1), P("c", 1), P("d", 1) };
        var duel = Lobby.Reseat(players, MatchModes.Duel);
        Assert.Equal([0, 1, -1, -1], duel.Select(p => p.Team));
        var three = Lobby.Reseat(players, MatchModes.ById("2v2v2"));
        Assert.Equal([0, 1, 1, 0], three.Select(p => p.Team));
        var ffa = Lobby.Reseat(players, MatchModes.ById("ffa4"));
        Assert.Equal([0, 1, 2, 3], ffa.Select(p => p.Team));
    }

    [Fact]
    public void Preview_quick_match_finds_players_counts_down_and_loads()
    {
        using var pvp = new PreviewPvpService("Me", 5, 120, autoTick: false);
        pvp.QuickMatch(MatchModes.Playlists[1], Loadout.Own);
        Assert.Equal(PvpStage.Searching, pvp.Stage);
        for (int i = 0; i < 60 && pvp.Stage == PvpStage.Searching; i++) pvp.Tick();
        Assert.Equal(PvpStage.InLobby, pvp.Stage);
        Assert.Equal(LobbyPhase.Countdown, pvp.Lobby!.Phase);
        Assert.True(pvp.Lobby.Full);
        for (int i = 0; i < 30 && pvp.Stage != PvpStage.Loading; i++) pvp.Tick();
        Assert.Equal(PvpStage.Loading, pvp.Stage);
        Assert.NotNull(pvp.Load!.Arena);
        for (int i = 0; i < 60 && pvp.Stage == PvpStage.Loading; i++) pvp.Tick();
        Assert.Equal(PvpStage.InLobby, pvp.Stage);
        Assert.Equal(LobbyPhase.Gathering, pvp.Lobby!.Phase);
    }

    [Fact]
    public void Preview_custom_lobby_fills_readies_and_the_host_starts()
    {
        using var pvp = new PreviewPvpService("Me", 5, 120, autoTick: false);
        pvp.CreateLobby(new LobbySettings { ModeId = "2v2", ArenaId = "ds3-pontiff" }, new Loadout("knight"));
        Assert.True(pvp.Lobby!.IsHost);
        for (int i = 0; i < 80 && pvp.Lobby!.StartBlocker() is not null; i++) pvp.Tick();
        Assert.Null(pvp.Lobby!.StartBlocker());
        pvp.ChangeSettings(pvp.Lobby.Settings with { ModeId = "duel" });
        Assert.Equal(2, pvp.Lobby!.Players.Count);
        Assert.NotNull(pvp.Lobby.StartBlocker());  // changed rules: the others ready up again
        for (int i = 0; i < 40 && pvp.Lobby!.StartBlocker() is not null; i++) pvp.Tick();
        pvp.Start();
        Assert.Equal(LobbyPhase.Countdown, pvp.Lobby!.Phase);
        for (int i = 0; i < 30 && pvp.Stage != PvpStage.Loading; i++) pvp.Tick();
        Assert.Equal("ds3-pontiff", pvp.Load!.Arena!.Id);
        pvp.CancelLoad();
        Assert.Equal(PvpStage.InLobby, pvp.Stage);
    }

    [Fact]
    public void Preview_join_needs_a_six_letter_code_and_seats_you_on_an_open_team()
    {
        using var pvp = new PreviewPvpService("Me", 5, 120, autoTick: false);
        Assert.False(pvp.JoinLobby("ABC", Loadout.Own));
        Assert.True(pvp.JoinLobby("abc234", Loadout.Own));
        Assert.Equal("ABC234", pvp.Lobby!.Code);
        Assert.False(pvp.Lobby.IsHost);
        Assert.Equal(0, pvp.Lobby.Local!.Team);
    }
}

/// <summary>The lobby stage's looks: presets resolve to DS3 rows, stand-ins carry one.</summary>
public sealed class PlayerLookTests
{
    [Fact]
    public void Every_preset_resolves_its_gear_to_ds3_rows()
    {
        var catalog = DSCollection.Core.Migration.ItemCatalog.Default!;
        foreach (var preset in PresetClasses.All)
        {
            var look = PlayerLook.OfPreset(preset, catalog);
            Assert.NotNull(look.Chest);
            Assert.NotNull(look.Right);
            Assert.NotNull(look.Left);
            Assert.Equal(preset.ArmorPieces[0].Length > 0, look.Head is not null);
        }
        Assert.Equal(new PlayerLook(75000000, 75001000, 75002000, 75003000, 6040000, 21130000), PlayerLook.OfPreset(PresetClasses.ById("brute")!, catalog));
    }

    [Fact]
    public void Slug_matches_catalog_keys() => Assert.Equal("court-sorcerers-staff", PlayerLook.Slug("Court Sorcerer's Staff"));

    [Fact]
    public void Preview_players_carry_a_look_and_presets_change_yours()
    {
        using var pvp = new PreviewPvpService("Me", 5, 120, autoTick: false);
        pvp.CreateLobby(new LobbySettings { ModeId = "2v2" }, Loadout.Own);
        Assert.Null(pvp.Lobby!.Local!.Look);
        pvp.SetLocalLook(new PlayerLook(1, 2, 3, 4, 5, 6));
        Assert.Equal(1, pvp.Lobby!.Local!.Look!.Head);
        pvp.SetLoadout(new Loadout("brute"));
        Assert.Equal(75000000, pvp.Lobby!.Local!.Look!.Head);
        for (int i = 0; i < 20; i++) pvp.Tick();
        Assert.All(pvp.Lobby!.Players.Where(p => p.Id != "local"), p => Assert.NotNull(p.Look));
    }
}
