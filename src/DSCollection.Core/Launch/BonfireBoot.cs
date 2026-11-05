using DSCollection.Core.Model;

namespace DSCollection.Core.Launch;

/// <summary>
/// Ids for booting straight to a bonfire (<see cref="AutoBootSettings.WarpBonfire"/>). DS3 lists its bonfires by
/// BonfireWarpParam row and lit flag (data/difficulty/bonfires.tsv); the warp wants the bonfire's entity id.
/// </summary>
public static class BonfireBoot
{
    /// <summary>
    /// DS3: the bonfire entity id for a BonfireWarpParam lit flag. The flag 1MMM000N belongs to the entity MMM2950 + N
    /// (Firelink Shrine 14000000 to 4002950); this held for 77 of the 78 vanilla rows against the ids in a DS3 1.15
    /// cheat table. The exception is High Wall of Lothric, flag 13000009, which the table lists as 3002950.
    /// Not verified in game beyond the bonfires named in docs/research/autoboot.md.
    /// </summary>
    public static int Ds3EntityFromLitFlag(uint litFlag)
    {
        if (litFlag == 13000009) return 3002950;
        if (litFlag < 10_000_000 || litFlag > 19_999_999 || litFlag % 10_000 >= 10)
            throw new ArgumentOutOfRangeException(nameof(litFlag), litFlag, "Not a DS3 bonfire lit flag.");
        var map = (int)(litFlag / 10_000 % 1_000);
        return map * 10_000 + 2950 + (int)(litFlag % 10);
    }

    /// <summary>
    /// DSR settings for booting to a bonfire by its id, the entity id the game keeps as the last bonfire
    /// (Firelink Shrine 1021960, Undead Asylum Courtyard 1811960). The DLL checks the bonfire is lit in the game's
    /// own bonfire list first. Vanilla DSR only allows travel once the Lordvessel is placed; this does not check that.
    /// </summary>
    public static AutoBootSettings Dsr(AutoBootSettings settings, int bonfireId)
    {
        if (bonfireId < 1_000_000 || bonfireId > 1_999_999 || bonfireId % 10_000 < 1950)
            throw new ArgumentOutOfRangeException(nameof(bonfireId), bonfireId, "Not a DSR bonfire id.");
        return settings with { WarpBonfire = bonfireId, WarpFlag = null };
    }

    /// <summary>
    /// DSR: the bonfire's entity id for the id its save keeps (and data/difficulty/bonfires.tsv lists), which is the
    /// entity id + 1000 (Firelink Shrine 1022960 to 1021960; MapAtlas, OverlayEvent.Where).
    /// </summary>
    public static int DsrEntityFromSaveId(int saveId) => saveId - 1000;

    /// <summary>DSR settings for booting to the bonfire the save (or bonfires.tsv) lists by this id.</summary>
    public static AutoBootSettings DsrFromSaveId(AutoBootSettings settings, int saveId) =>
        Dsr(settings, DsrEntityFromSaveId(saveId));

    /// <summary>
    /// DS2 settings for booting to a bonfire by its id (MapObjectBonfireParam, as in data/difficulty/bonfires.tsv:
    /// The Far Fire 4650). The DLL checks the bonfire's level in the game's table is above 0 first.
    /// </summary>
    public static AutoBootSettings Ds2(AutoBootSettings settings, int bonfireId)
    {
        if (bonfireId <= 0 || bonfireId > ushort.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(bonfireId), bonfireId, "Not a DS2 bonfire id.");
        return settings with { WarpBonfire = bonfireId, WarpFlag = null };
    }

    /// <summary>
    /// Settings for warping to a raw spawn entity with no lit check (arenas). DS3: the warp point entity Lua_Warp
    /// takes (a bonfire's own is its entity minus 1000, Firelink 4001950). DSR and DS2: a bonfire id, unchecked.
    /// </summary>
    public static AutoBootSettings Raw(AutoBootSettings settings, int entity)
    {
        if (entity <= 0) throw new ArgumentOutOfRangeException(nameof(entity), entity, "Not an entity id.");
        return settings with { WarpBonfire = entity, WarpFlag = null, WarpRaw = true };
    }

    /// <summary>
    /// DS2 or DSR: the bonfire is known lit from the character's save (a cross-travel pick the launcher resolved), so the
    /// boot warps there with no lit check of its own (<see cref="Raw"/>). For when the game's table reads 0 at world
    /// entry though the save has it lit (real run 2026-11-04: Far Fire 4650). Off unless asked for.
    /// <paramref name="saveId"/> is the save's id (bonfires.tsv): DS2 the bonfire id, DSR the entity id + 1000.
    /// </summary>
    public static AutoBootSettings LitFromSave(AutoBootSettings settings, Game game, int saveId) => game switch
    {
        Game.Ds2 => Raw(Ds2(settings, saveId), saveId),
        Game.Dsr => Raw(DsrFromSaveId(settings, saveId), DsrEntityFromSaveId(saveId)),
        _ => throw new ArgumentOutOfRangeException(nameof(game), game, "Only DS2 and DSR warp by bonfire id."),
    };

    /// <summary>DS3 settings for booting to the bonfire with this lit flag.</summary>
    public static AutoBootSettings Ds3(AutoBootSettings settings, uint litFlag) =>
        settings with { WarpBonfire = Ds3EntityFromLitFlag(litFlag), WarpFlag = litFlag };
}
