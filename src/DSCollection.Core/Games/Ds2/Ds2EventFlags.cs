namespace DSCollection.Core.Games.Ds2;

/// <summary>
/// Event flags and boss state in a DS2 SotFS world entry (USER_DATA0(10+slot), decrypted with the length prefix kept).
///
/// Flag id -> bit (the game's own rule; SoulSplitter's decompiled DS2 ReadEventFlag and Michael's SaveDev agree):
///   category = id / 10000, bit index = id % 10000, byte = bitIndex >> 3, mask = 0x80 >> (bitIndex &amp; 7) (MSB first).
/// In the save, only the GLOBAL categories 10 (flags 100000-109999) and 20 (200000-209999) are located: they are
/// two 1250-byte bit arrays at world +0x26D34 and +0x26D34+0x4E4 (Michael's SaveDev, found by diffing saves).
/// Map-local categories (ids of 7+ digits, e.g. 1010xxx for m10_10) live elsewhere in the world entry and are NOT
/// located yet, so <see cref="IsFlagSet"/> refuses them instead of guessing.
/// </summary>
public static class Ds2EventFlags
{
    /// <summary>Flag categories (id / 10000) whose storage in the save is known, in storage order.</summary>
    public static IReadOnlyList<int> LocatedCategories => Categories;
    static readonly int[] Categories = [10, 20];

    /// <summary>True if <paramref name="flagId"/> belongs to a category whose save location is known.</summary>
    public static bool IsLocated(int flagId) => flagId >= 0 && Array.IndexOf(Categories, flagId / 10000) >= 0;

    /// <summary>The byte offset in the world entry and the bit mask holding <paramref name="flagId"/>.</summary>
    /// <exception cref="NotSupportedException">The flag's category is not located in the save.</exception>
    public static (int Offset, byte Mask) Locate(int flagId)
    {
        int idx = flagId < 0 ? -1 : Array.IndexOf(Categories, flagId / 10000);
        if (idx < 0)
            throw new NotSupportedException(
                $"DS2 flag {flagId}: only global categories {string.Join("/", LocatedCategories)} (flags 100000-109999, 200000-209999) are located in the save; map-local flags are not decoded yet.");
        int bit = flagId % 10000;
        return (Ds2SaveLayout.FlagSection + idx * Ds2SaveLayout.FlagCategoryStride + (bit >> 3), (byte)(0x80 >> (bit & 7)));
    }

    /// <summary>Reads one event flag from a decrypted world entry (USER_DATA0(10+slot)).</summary>
    /// <param name="worldData">The decrypted world entry, length prefix included (as SL2Decryptor returns it).</param>
    /// <param name="flagId">Event flag id; must be in a located category (see <see cref="IsLocated"/>).</param>
    /// <exception cref="NotSupportedException">The flag's category is not located in the save.</exception>
    public static bool IsFlagSet(byte[] worldData, int flagId)
    {
        var (at, mask) = Locate(flagId);
        if (at >= worldData.Length) throw new ArgumentException($"world entry is only {worldData.Length} bytes", nameof(worldData));
        return (worldData[at] & mask) != 0;
    }

    /// <summary>Like <see cref="IsFlagSet"/> but returns false instead of throwing for an unlocated category.</summary>
    public static bool TryIsFlagSet(byte[] worldData, int flagId, out bool isSet)
    {
        isSet = false;
        if (!IsLocated(flagId)) return false;
        var (at, mask) = Locate(flagId);
        if (at >= worldData.Length) return false;
        isSet = (worldData[at] & mask) != 0;
        return true;
    }

    /// <summary>
    /// UNVERIFIED, single source: world-entry bytes that sl2-analyzer (darthdemono/sl2-analyzer, db_ds2/boss_flags.json,
    /// "verified by a 41-boss differential matrix" on their saves) reads as "this boss is dead in the current cycle"
    /// (byte != 0). Their offsets are quoted without the 4-byte length prefix; these include it (+4).
    /// Keys are boss ids from data/bosses/ds2.tsv. Only 6 of the 41 bosses are known. Not checked on Michael's saves
    /// (none of his DS2 characters has killed one of these bosses: all six bytes read 0).
    /// </summary>
    [Obsolete("These bytes are generator kill counts that resting and Bonfire Ascetics rewrite; use Ds2BossFlags.")]
    public static IReadOnlyDictionary<string, int> BossStateBytes { get; } = new Dictionary<string, int>
    {
        ["the-last-giant"] = 0x1862,
        ["executioners-chariot"] = 0x65CD,
        ["the-rotten"] = 0x70E0,
        ["giant-lord"] = 0xB33A,
        ["velstadt-the-royal-aegis"] = 0xDF7B,
        ["darklurker"] = 0x116C4,
    };

    /// <summary>Bosses whose <see cref="BossStateBytes"/> byte is non-zero. Unverified (see that table).</summary>
    [Obsolete("Use Ds2BossFlags.Read.")]
    public static IReadOnlyList<string> BossesFromStateBytes(byte[] worldData) =>
        [.. BossStateBytes.Where(kv => kv.Value < worldData.Length && worldData[kv.Value] != 0).Select(kv => kv.Key)];

    /// <summary>The bonfire table: ids (MapObjectBonfireParam row ids) and their levels (0 = unlit). Michael's layout.
    /// Empty if the ids are not strictly ascending (an empty slot's world entry holds garbage there).</summary>
    public static IReadOnlyList<(ushort Id, byte Level)> Bonfires(byte[] worldData)
    {
        var list = new List<(ushort, byte)>();
        if (worldData.Length < Ds2SaveLayout.BonfireLevels + Ds2SaveLayout.BonfireCapacity) return list;
        for (int i = 0; i < Ds2SaveLayout.BonfireCapacity; i++)
        {
            ushort id = BitConverter.ToUInt16(worldData, Ds2SaveLayout.BonfireTable + 2 * i);
            if (id == 0) break;
            // The game keeps the table sorted (Michael's SaveDev checks the same); anything else is not a bonfire table.
            if (list.Count > 0 && id <= list[^1].Item1) return [];
            list.Add((id, worldData[Ds2SaveLayout.BonfireLevels + i]));
        }
        return list;
    }
}
