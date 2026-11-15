using DSCollection.Core.Difficulty;
using DSCollection.Core.Model;
using DSCollection.Core.Overlay;
using DSCollection.Core.Saves;
using DSCollection.Launcher.Model.Launch.Classic;

namespace DSCollection.Launcher.Model.Difficulty;

/// <summary>
/// The bonfires a player can travel to from inside a game: the lit ones of all three games, as the overlay's
/// <c>dest</c> lines carry them, and the way back from a picked <c>(game, id)</c> to the bonfire the boot warps to.
/// Ids are the saves' (data/difficulty/bonfires.tsv): DS3 the BonfireWarpParam row, DS2 the MapObjectBonfireParam id
/// (Far Fire 4650), DSR the bonfire's entity id + 1000 (Firelink Shrine 1022960; the boot warps to entity 1021960,
/// <see cref="DSCollection.Core.Launch.BonfireBoot.DsrFromSaveId"/>).
/// </summary>
public static class CrossGameDestinations
{
    static readonly Game[] PlayOrder = [Game.Dsr, Game.Ds2, Game.Ds3];

    /// <summary>Every lit bonfire of the three games, in each game's table order (area by area).</summary>
    public static IReadOnlyList<OverlayDestination> From(TierTable table, Func<Game, IReadOnlyCollection<int>?> lit)
    {
        var list = new List<OverlayDestination>();
        foreach (var game in PlayOrder)
        {
            if (lit(game) is not { Count: > 0 } ids) continue;
            var set = ids as IReadOnlySet<int> ?? ids.ToHashSet();
            foreach (var b in table.Bonfires.Where(b => b.Game == game && set.Contains(b.Id)))
                list.Add(new OverlayDestination(game, b.Id, b.Name, b.Area, b.Tier));
        }
        return list;
    }

    /// <summary>
    /// The boot's [overlay] for a game: Collection play marks the shared character's session, with its slot (the sync
    /// record's, as a 0-based load-screen place) when known, and the games' menu looks for the travel pages. Classic play
    /// stays a plain overlay; it still gets the menu looks, for the search and Codex prompts drawn in each game's own style.
    /// </summary>
    public static OverlaySettings Session(OverlaySettings overlay, PlayMode mode, Game game, int? syncSlot, string? menuStyleDir = null) =>
        mode == PlayMode.Classic ? overlay with { CrossMode = false, SharedSlot = null, MenuStyleDirectory = menuStyleDir }
            : overlay with
            {
                CrossMode = true,
                SharedSlot = syncSlot is int s && SaveSlots.IsValid(game, s) ? SaveSlots.MenuPosition(game, s) - 1 : null,
                MenuStyleDirectory = menuStyleDir,
            };

    /// <summary>
    /// The verdict on a picked bonfire: the bonfire to warp to; or, when <see cref="Refused"/>, why there is no trip at all
    /// (the player stays in the game they are in, the overlay shows <see cref="Fallback"/>); or neither (no bonfire was
    /// picked: the trip goes to the target's last bonfire).
    /// </summary>
    public sealed record Pick(BonfireTier? Bonfire, string? Fallback)
    {
        public bool Refused => Bonfire == null && Fallback != null;
    }

    /// <summary>
    /// Whether a pick that <see cref="Resolve"/> found lit in the save boots with no lit check in the game
    /// (BonfireBoot.LitFromSave). Never by default: every game's own check is right (2026-11-05: DS2's "level 0" for Far
    /// Fire matched the game's "Light bonfire" prompt; the launcher had read another slot's lit list). <paramref
    /// name="overrideValue"/> is DSC_XTRAVEL_RAW, for tests: "1" skips the check for DS2 and DSR (DS3 warps by its lit
    /// flag and always checks it); anything else keeps it.
    /// </summary>
    public static bool BootsWithoutLitCheck(Game game, string? overrideValue) =>
        overrideValue == "1" && game is Game.Ds2 or Game.Dsr;

    /// <summary>
    /// The bonfire a <c>travel &lt;game&gt; &lt;id&gt;</c> asks for. It is warped to only when the table knows it, the save
    /// has it lit and the boot can warp there (DS3 needs its lit flag); otherwise the pick is <see cref="Pick.Refused"/>:
    /// no save, no quit, the player stays put and <see cref="Pick.Fallback"/> says why (coordinator 2026-11-05: a refused
    /// pick must not cost the player their game).
    /// </summary>
    public static Pick Resolve(TierTable table, Game game, int id, IReadOnlyCollection<int>? lit)
    {
        string realm = GameInfo.Of(game).Short;
        // No bonfire picked: the last bonfire, as any Travel. (DS3's row 0 is Firelink Shrine, so 0 is a bonfire there.)
        if (id < 0 || id == 0 && game != Game.Ds3) return new Pick(null, null);
        if (table.Bonfires.FirstOrDefault(b => b.Game == game && b.Id == id) is not { } bonfire)
            return new Pick(null, $"bonfire {id} is not one the Collection knows in {realm}; you stay where you are");
        if (lit != null && !lit.Contains(id))
            return new Pick(null, $"{bonfire.Name} is not lit for this character; you stay where you are");
        if (game == Game.Ds3 && bonfire.LitFlag == null)
            return new Pick(null, $"{bonfire.Name} cannot be warped to by the boot; you stay where you are");
        return new Pick(bonfire, null);
    }

    /// <summary>
    /// The table id of a save's last-bonfire value. DSR keeps the bonfire's entity id + 1000 when the player rests (Undead
    /// Burg: 1012962 for bonfire object 1011962), but after a boot warp it holds the bare entity id it was warped with
    /// (MP's slot 6 on 2026-11-06: 1021960, Firelink's object); either form gives the table's id. DS2 keeps the table's id.
    /// Null when the table does not list the bonfire (DSR's bonfires outside its warp menu).
    /// </summary>
    public static int? TableIdOfLastBonfire(TierTable table, Game game, int? saved)
    {
        if (saved is not int id || game == Game.Ds3) return null;
        bool Known(int x) => table.Bonfires.Any(b => b.Game == game && b.Id == x);
        if (Known(id)) return id;
        if (game == Game.Dsr && Known(id + 1000)) return id + 1000;
        return null;
    }

    /// <summary>
    /// The bonfire a Home / Continue launch in Collection play warps to: the shared character's last bonfire (the slot the
    /// trip boots, not the roster's: on 2026-11-06 the launcher named DSR slot 1's Undead Parish while it booted MP in slot 6),
    /// for DSR and DS2, where the boot warps by bonfire id; the same bonfire then names the destination on the loading
    /// screen. Null (no warp; the game loads where the save stands) when it is not a bonfire the table lists, or for DS3,
    /// which loads at its bonfire already and warps by lit flag. No lit check here: the player rested there, and the
    /// game's own check runs at the warp.
    /// </summary>
    public static BonfireTier? HomeWarp(TierTable table, Game game, int? lastBonfire) =>
        game is Game.Dsr or Game.Ds2 && TableIdOfLastBonfire(table, game, lastBonfire) is int id
            ? table.Bonfires.First(b => b.Game == game && b.Id == id)
            : null;
}
