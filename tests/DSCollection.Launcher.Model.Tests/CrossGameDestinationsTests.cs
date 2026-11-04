using DSCollection.Core.Difficulty;
using DSCollection.Core.Launch;
using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Difficulty;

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
        Assert.Contains("warp_bonfire = 1022960", BonfireBoot.Dsr(AutoBootSettings.DefaultFor(Game.Dsr), dsr.Bonfire!.Id).ToIni());

        // DS3 warps by the bonfire's lit flag (the boot turns it into the entity id).
        var ds3 = CrossGameDestinations.Resolve(Table, Game.Ds3, 0, [0]);
        Assert.Equal(14000000, ds3.Bonfire!.LitFlag);
        Assert.Equal(4002950, BonfireBoot.Ds3EntityFromLitFlag((uint)ds3.Bonfire.LitFlag!.Value));
    }

    [Fact]
    public void An_unlit_or_unknown_bonfire_lands_at_the_last_bonfire_and_says_why()
    {
        var unlit = CrossGameDestinations.Resolve(Table, Game.Ds2, 4650, []);
        Assert.Null(unlit.Bonfire);
        Assert.Contains("Far Fire is not lit", unlit.Fallback);

        var unknown = CrossGameDestinations.Resolve(Table, Game.Dsr, 1234567, [1234567]);
        Assert.Null(unknown.Bonfire);
        Assert.Contains("not one the Collection knows", unknown.Fallback);

        // No bonfire picked (id 0 outside DS3's table is "the realm"): the last bonfire, nothing to say.
        var none = CrossGameDestinations.Resolve(Table, Game.Ds2, 0, [4650]);
        Assert.Null(none.Bonfire);
        Assert.Null(none.Fallback);
    }
}
