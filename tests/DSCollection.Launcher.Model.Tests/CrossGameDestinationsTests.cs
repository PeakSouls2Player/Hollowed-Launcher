using DSCollection.Core.Difficulty;
using DSCollection.Core.Launch;
using DSCollection.Core.Model;
using DSCollection.Core.Overlay;
using DSCollection.Launcher.Model.Difficulty;
using DSCollection.Launcher.Model.Launch.Classic;

namespace DSCollection.Launcher.Model.Tests;

/// <summary>
/// Cross-game travel from inside a game: the lit bonfires the overlay lists, and a picked (game, id) back to the bonfire
/// the boot warps to, with the ids bonfire boot uses (data/difficulty/bonfires.tsv).
/// </summary>
public class CrossGameDestinationsTests
{
    static readonly TierTable Table = TierTable.Load();

    [Fact]
    public void The_list_holds_only_lit_bonfires_of_every_game_by_their_boot_ids()
    {
        var lit = new Dictionary<Game, int[]>
        {
            [Game.Dsr] = [1022960],          // Firelink Shrine (entity id)
            [Game.Ds2] = [4650, 999999],     // Far Fire (MapObjectBonfireParam id); an id the table lacks is left out
            [Game.Ds3] = [0],                // Firelink Shrine (BonfireWarpParam row 0)
        };
        var list = CrossGameDestinations.From(Table, g => lit.GetValueOrDefault(g));

        Assert.Equal(3, list.Count);
        Assert.Contains(list, d => d is { Game: Game.Dsr, Id: 1022960, Name: "Firelink Shrine" });
        Assert.Contains(list, d => d is { Game: Game.Ds2, Id: 4650, Name: "Far Fire" });
        Assert.Contains(list, d => d is { Game: Game.Ds3, Id: 0, Name: "Firelink Shrine" });
        Assert.Empty(CrossGameDestinations.From(Table, _ => null));
    }

    [Fact]
    public void A_lit_bonfire_resolves_to_the_warp_the_boot_writes()
    {
        var ds2 = CrossGameDestinations.Resolve(Table, Game.Ds2, 4650, [4650]);
        Assert.Null(ds2.Fallback);
        Assert.Equal("Far Fire", ds2.Bonfire!.Name);
        Assert.Contains("warp_bonfire = 4650", BonfireBoot.Ds2(AutoBootSettings.DefaultFor(Game.Ds2), ds2.Bonfire.Id).ToIni());

        var dsr = CrossGameDestinations.Resolve(Table, Game.Dsr, 1022960, [1022960]);
        // DSR lists the save's id (entity + 1000); the boot warps to the entity.
        Assert.Contains("warp_bonfire = 1021960\r\n", BonfireBoot.DsrFromSaveId(AutoBootSettings.DefaultFor(Game.Dsr), dsr.Bonfire!.Id).ToIni());

        // DS3 warps by the bonfire's lit flag (the boot turns it into the entity id).
        var ds3 = CrossGameDestinations.Resolve(Table, Game.Ds3, 0, [0]);
        Assert.Equal(14000000, ds3.Bonfire!.LitFlag);
        Assert.Equal(4002950, BonfireBoot.Ds3EntityFromLitFlag((uint)ds3.Bonfire.LitFlag!.Value));
    }

    [Theory]
    [InlineData(Game.Ds2, null, false)]  // the default: every game keeps its own lit check (DS2 included: it is right)
    [InlineData(Game.Dsr, null, false)]
    [InlineData(Game.Ds3, null, false)]
    [InlineData(Game.Ds2, "0", false)]   // DSC_XTRAVEL_RAW=0: the same as unset
    [InlineData(Game.Ds2, "1", true)]    // DSC_XTRAVEL_RAW=1: no in-game check for DS2 and DSR
    [InlineData(Game.Dsr, "1", true)]
    [InlineData(Game.Ds3, "1", false)]   // DS3 warps by its lit flag and always checks it
    [InlineData(Game.Ds2, "yes", false)] // anything else is the default
    public void Only_DSC_XTRAVEL_RAW_1_skips_the_games_lit_check(Game game, string? env, bool raw) =>
        Assert.Equal(raw, CrossGameDestinations.BootsWithoutLitCheck(game, env));

    [Fact]
    public void Ds2_far_fire_boots_raw_only_on_request_and_unlit_never_gets_a_warp()
    {
        var lit = CrossGameDestinations.Resolve(Table, Game.Ds2, 4650, [4650]);
        Assert.False(CrossGameDestinations.BootsWithoutLitCheck(Game.Ds2, null));
        Assert.True(CrossGameDestinations.BootsWithoutLitCheck(Game.Ds2, "1"));
        Assert.Contains("warp_bonfire = 4650\r\nwarp_raw = 1\r\n",
            BonfireBoot.LitFromSave(AutoBootSettings.DefaultFor(Game.Ds2), Game.Ds2, lit.Bonfire!.Id).ToIni());
        // Unlit: Resolve gives no bonfire (the launcher toasts and goes to the last bonfire), so no raw warp is built.
        Assert.Null(CrossGameDestinations.Resolve(Table, Game.Ds2, 4650, [2650]).Bonfire);
    }

    [Fact]
    public void An_unlit_or_unknown_bonfire_is_refused_and_the_player_stays_put()
    {
        var unlit = CrossGameDestinations.Resolve(Table, Game.Ds2, 4650, []);
        Assert.Null(unlit.Bonfire);
        Assert.True(unlit.Refused);
        Assert.Contains("Far Fire is not lit", unlit.Fallback);
        Assert.Contains("you stay where you are", unlit.Fallback);

        var unknown = CrossGameDestinations.Resolve(Table, Game.Dsr, 1234567, [1234567]);
        Assert.True(unknown.Refused);
        Assert.Contains("not one the Collection knows", unknown.Fallback);

        // A lit, known bonfire is no refusal.
        Assert.False(CrossGameDestinations.Resolve(Table, Game.Ds2, 4650, [4650]).Refused);

        // No bonfire picked (id 0 outside DS3's table is "the realm"): not refused, the trip goes to the last bonfire.
        var none = CrossGameDestinations.Resolve(Table, Game.Ds2, 0, [4650]);
        Assert.Null(none.Bonfire);
        Assert.Null(none.Fallback);
        Assert.False(none.Refused);
    }

    [Fact]
    public void Only_a_Collection_boot_tells_the_game_it_holds_the_shared_character()
    {
        var overlay = new OverlaySettings { Enabled = true };

        // DS3 slot 0 and DSR slot 6 (the sync records' numbering) are load-screen places 0 and 5.
        var ds3 = CrossGameDestinations.Session(overlay, PlayMode.Collection, Game.Ds3, 0);
        Assert.Contains("cross_mode = 1\r\nshared_slot = 0\r\n", ds3.ToIniSection());
        var dsr = CrossGameDestinations.Session(overlay, PlayMode.Collection, Game.Dsr, 6);
        Assert.Equal(5, dsr.SharedSlot);

        // No sync record yet (or a slot the game does not have): the flag alone, the game relies on it.
        var unknown = CrossGameDestinations.Session(overlay, PlayMode.Collection, Game.Ds2, 0);
        Assert.True(unknown.CrossMode);
        Assert.Null(unknown.SharedSlot);
        Assert.DoesNotContain("shared_slot", unknown.ToIniSection());

        // The games' menu looks for the pages.
        var styled = CrossGameDestinations.Session(overlay, PlayMode.Collection, Game.Ds3, 0, @"C:\cache\menu-style");
        Assert.Contains("menu_style_dir = C:\\cache\\menu-style\r\n", styled.ToIniSection());

        // A trip's boot (warp to the picked bonfire) keeps them: the pages show again on arrival.
        var warpBoot = BonfireBoot.Ds2(AutoBootSettings.DefaultFor(Game.Ds2) with
        {
            Overlay = CrossGameDestinations.Session(overlay, PlayMode.Collection, Game.Ds2, 5),
        }, 4650).ToIni();
        Assert.Contains("warp_bonfire = 4650", warpBoot);
        Assert.Contains("cross_mode = 1\r\nshared_slot = 4\r\n", warpBoot);

        // Classic plays the games' own characters: no pages, but still each game's menu look (the search and Codex prompts).
        var classic = CrossGameDestinations.Session(overlay, PlayMode.Classic, Game.Ds3, 0, @"C:\cache\menu-style");
        Assert.DoesNotContain("cross_mode", classic.ToIniSection());
        Assert.Contains(@"menu_style_dir = C:\cache\menu-style", classic.ToIniSection());
        Assert.DoesNotContain("cross_mode", overlay.ToIniSection());
    }

    /// <summary>
    /// The travel table and bonfire boot agree on every DSR and DS2 bonfire: each table id turns into a warp the boot
    /// accepts. DSR's table id is the save's (entity + 1000): Firelink Shrine 1022960 warps to entity 1021960, the id
    /// <c>dsc boot</c>, BonfireBoot and HubMap name. Sending the table id as is (1022960) was the 2026-11-04 bug.
    /// </summary>
    [Fact]
    public void Every_dsr_and_ds2_table_id_turns_into_a_warp_the_boot_accepts()
    {
        var dsr = Table.Bonfires.Where(b => b.Game == Game.Dsr).ToList();
        var ds2 = Table.Bonfires.Where(b => b.Game == Game.Ds2).ToList();
        Assert.NotEmpty(dsr);
        Assert.NotEmpty(ds2);
        foreach (var b in dsr)
        {
            var ini = BonfireBoot.DsrFromSaveId(AutoBootSettings.DefaultFor(Game.Dsr), b.Id).ToIni();
            Assert.Contains($"warp_bonfire = {b.Id - 1000}\r\n", ini);
            Assert.InRange((b.Id - 1000) % 10_000, 1950, 1969); // a DSR bonfire entity: m..1950 + n
        }
        Assert.Equal(1021960, BonfireBoot.DsrEntityFromSaveId(dsr.Single(b => b.Name == "Firelink Shrine").Id));
        foreach (var b in ds2)
            Assert.Contains($"warp_bonfire = {b.Id}\r\n", BonfireBoot.Ds2(AutoBootSettings.DefaultFor(Game.Ds2), b.Id).ToIni());
    }

    /// <summary>
    /// A Home / Continue launch warps to the SHARED character's last bonfire in the form the save holds it (2026-11-06: MP's
    /// DSR slot 6 held 1021960, the entity id a boot warp leaves; slot 1, the roster's character, held 1012962), and the
    /// same bonfire names the loading screen.
    /// </summary>
    [Fact]
    public void Home_launch_warps_to_the_shared_characters_last_bonfire_in_either_dsr_id_form()
    {
        // DSR, the form resting leaves (entity + 1000) and the form a boot warp leaves (the entity id).
        Assert.Equal(1022960, CrossGameDestinations.TableIdOfLastBonfire(Table, Game.Dsr, 1022960));
        Assert.Equal(1022960, CrossGameDestinations.TableIdOfLastBonfire(Table, Game.Dsr, 1021960));
        var firelink = CrossGameDestinations.HomeWarp(Table, Game.Dsr, 1021960);
        Assert.NotNull(firelink);
        Assert.Equal("Firelink Shrine", firelink!.Name);
        // The warp the boot gets is the entity, Firelink's object 1021960, whichever form the save held.
        Assert.Contains("warp_bonfire = 1021960\r\n", BonfireBoot.DsrFromSaveId(AutoBootSettings.DefaultFor(Game.Dsr), firelink.Id).ToIni());
        Assert.Equal(1021960, BonfireBoot.DsrEntityFromSaveId(CrossGameDestinations.HomeWarp(Table, Game.Dsr, 1022960)!.Id));
        // A DSR bonfire outside the warp menu (Undead Burg, 1012962, slot 1's): no warp, the game loads where the save stands.
        Assert.Null(CrossGameDestinations.TableIdOfLastBonfire(Table, Game.Dsr, 1012962));
        Assert.Null(CrossGameDestinations.HomeWarp(Table, Game.Dsr, 1012962));
        // DS2 keeps the table's id.
        Assert.Equal("Far Fire", CrossGameDestinations.HomeWarp(Table, Game.Ds2, 4650)!.Name);
        Assert.Null(CrossGameDestinations.HomeWarp(Table, Game.Ds2, 4649));
        // DS3 loads at its bonfire already: never a Home warp; no last bonfire: none.
        Assert.Null(CrossGameDestinations.HomeWarp(Table, Game.Ds3, 0));
        Assert.Null(CrossGameDestinations.HomeWarp(Table, Game.Dsr, null));
    }
}
