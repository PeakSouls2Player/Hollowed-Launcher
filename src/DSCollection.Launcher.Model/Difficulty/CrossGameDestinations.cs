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
    /// stays a plain overlay.
    /// </summary>
    public static OverlaySettings Session(OverlaySettings overlay, PlayMode mode, Game game, int? syncSlot, string? menuStyleDir = null) =>
        mode == PlayMode.Classic ? overlay with { CrossMode = false, SharedSlot = null, MenuStyleDirectory = null }
            : overlay with
            {
                CrossMode = true,
                SharedSlot = syncSlot is int s && SaveSlots.IsValid(game, s) ? SaveSlots.MenuPosition(game, s) - 1 : null,
                MenuStyleDirectory = menuStyleDir,
            };

    /// <summary>The verdict on a picked bonfire: the bonfire to warp to, or why the trip lands at the last bonfire instead.</summary>
    public sealed record Pick(BonfireTier? Bonfire, string? Fallback);

    /// <summary>
    /// The bonfire a <c>travel &lt;game&gt; &lt;id&gt;</c> asks for. It is warped to only when the table knows it, the save
    /// has it lit and the boot can warp there (DS3 needs its lit flag); otherwise the game continues at the last bonfire
    /// and <see cref="Pick.Fallback"/> says why, for the player.
    /// </summary>
    /// <summary>
    /// Whether a pick that <see cref="Resolve"/> found lit in the character's save boots with no lit check in the game
    /// (BonfireBoot.LitFromSave). DS2 by default: its in-game lit read gives 0 for bonfires the save has lit (real run
    /// 2026-11-05: Far Fire 4650 reads level 0 while the raw warp lands there), DS3 and DSR keep the game's own check,
    /// which works. <paramref name="overrideValue"/> is DSC_XTRAVEL_RAW: "0" keeps the game's check everywhere, "1" skips
    /// it for DS2 and DSR (DS3 warps by its lit flag and always checks it).
    /// </summary>
    public static bool BootsWithoutLitCheck(Game game, string? overrideValue) => overrideValue switch
    {
        "0" => false,
        "1" => game is Game.Ds2 or Game.Dsr,
        _ => game == Game.Ds2,
    };

    public static Pick Resolve(TierTable table, Game game, int id, IReadOnlyCollection<int>? lit)
    {
        string realm = GameInfo.Of(game).Short;
        // No bonfire picked: the last bonfire, as any Travel. (DS3's row 0 is Firelink Shrine, so 0 is a bonfire there.)
        if (id < 0 || id == 0 && game != Game.Ds3) return new Pick(null, null);
        if (table.Bonfires.FirstOrDefault(b => b.Game == game && b.Id == id) is not { } bonfire)
            return new Pick(null, $"bonfire {id} is not one the Collection knows in {realm}; you continue at your last bonfire");
        if (lit != null && !lit.Contains(id))
            return new Pick(null, $"{bonfire.Name} is not lit for this character; you continue at your last bonfire");
        if (game == Game.Ds3 && bonfire.LitFlag == null)
            return new Pick(null, $"{bonfire.Name} cannot be warped to by the boot; you continue at your last bonfire");
        return new Pick(bonfire, null);
    }
}
