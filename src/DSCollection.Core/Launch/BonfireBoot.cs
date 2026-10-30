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

    /// <summary>DS3 settings for booting to the bonfire with this lit flag.</summary>
    public static AutoBootSettings Ds3(AutoBootSettings settings, uint litFlag) =>
        settings with { WarpBonfire = Ds3EntityFromLitFlag(litFlag), WarpFlag = litFlag };
}
