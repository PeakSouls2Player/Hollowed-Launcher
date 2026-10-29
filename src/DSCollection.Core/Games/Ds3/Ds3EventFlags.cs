namespace DSCollection.Core.Games.Ds3;

/// <summary>
/// DS3 event flags in a decrypted character slot (USER_DATA000-009, length prefix included).
///
/// Storage: the flag bits are the slot's directory section 0x38 (u32 offset at slot+0x38, u32 size at slot+0x3C).
/// Its first 4 bytes are a prefix; the flag area starts at offset+4. The area is a sequence of 1280-byte blocks; a
/// block holds 10 groups of 128 bytes; a group holds 1000 flags as 32 little-endian u32 words, lowest flag in the
/// most significant bit. This is the save image of SprjEventFlagMan's per-world-block flag pages (SoulSplitter
/// DarkSouls3.ReadEventFlag: 0xA8 bytes = 10 page pointers per world block, (id%1000)>>5 word, mask 1&lt;&lt;(31-id%32)).
///
/// Flag id -> bit:
///   block = 0 for global flags 0-9999, else MapBlocks[id / 10000] (map flags 1AAB0000-1AAB9999, AA = map, B = block)
///   group = (id / 1000) % 10,  n = id % 1000
///   word  = flagArea + block*1280 + group*128 + (n / 32)*4
///   byte  = word + 3 - (n % 32) / 8,  mask = 0x80 >> (n % 8)
///
/// Verified on Michael's saves: block 0 (flag 50, the NG-cycle flag, set in every slot), block 18 (Iudex Gundyr
/// 14000800 set where the slot holds the Coiled Sword / 3000 souls, bonfire flags 14000000-14000002 match the lit
/// bonfires) and block 3 (High Wall bonfires 13000005/13000009 lit, Vordt bonfire 13000002 not, on the slot standing in
/// High Wall). The other map block numbers come from er-save-manager (games/DS3/slot.py) and are unverified here.
/// The flag area is 166 blocks; blocks after 25 hold other id ranges (e.g. 5xxxxxxx item pickups) that this class
/// does not map, so <see cref="TryIsFlagSet(byte[], int)"/> returns null for them.
/// </summary>
public static class Ds3EventFlags
{
    public const int BlockBytes = 1280;
    public const int GroupBytes = 128;
    public const int GlobalLimit = 10000;

    /// <summary>Map key (flag id / 10000) to block index.</summary>
    public static readonly IReadOnlyDictionary<int, int> MapBlocks = new Dictionary<int, int>
    {
        [1300] = 3,  // m30_00 High Wall of Lothric          (verified on save)
        [1301] = 4,  // m30_01 Lothric Castle
        [1310] = 5,  // m31_00 Undead Settlement
        [1320] = 7,  // m32_00 Archdragon Peak
        [1330] = 9,  // m33_00 Road of Sacrifices, Farron Keep
        [1341] = 11, // m34_01 Grand Archives
        [1350] = 12, // m35_00 Cathedral of the Deep
        [1370] = 15, // m37_00 Irithyll, Anor Londo
        [1380] = 16, // m38_00 Catacombs, Smouldering Lake
        [1390] = 17, // m39_00 Irithyll Dungeon, Profaned Capital
        [1400] = 18, // m40_00 Cemetery of Ash, Firelink Shrine, Untended Graves (verified on save)
        [1410] = 19, // m41_00 Kiln of the First Flame
        [1450] = 20, // m45_00 Painted World of Ariandel
        [1500] = 23, // m50_00 The Dreg Heap
        [1510] = 24, // m51_00 The Ringed City
        [1511] = 25, // m51_01 Filianore's Rest
    };

    /// <summary>Blocks whose mapping was confirmed against Michael's saves.</summary>
    public static readonly IReadOnlySet<int> VerifiedBlocks = new HashSet<int> { 0, 3, 18 };

    /// <summary>Block index for a flag id, or null when the id is outside the mapped ranges.</summary>
    public static int? BlockOf(int flagId)
    {
        if (flagId < 0) return null;
        if (flagId < GlobalLimit) return 0;
        return MapBlocks.TryGetValue(flagId / 10000, out int b) ? b : null;
    }

    /// <summary>Byte offset (relative to the start of the flag area) and bit mask of a flag, or null if unmapped.</summary>
    public static (int ByteOffset, byte Mask)? BitPosition(int flagId)
    {
        if (BlockOf(flagId) is not int block) return null;
        int group = flagId / 1000 % 10;
        int n = flagId % 1000;
        int word = block * BlockBytes + group * GroupBytes + n / 32 * 4;
        return (word + 3 - n % 32 / 8, (byte)(0x80 >> (n % 8)));
    }

    /// <summary>Start and length of the flag area in a slot, from directory section 0x38.</summary>
    public static (int Start, int Length) FlagArea(byte[] slotData)
    {
        if (slotData.Length < 0x60) throw new InvalidDataException("slot is too short for a section directory");
        var (off, size) = Ds3SlotLayout.Dir(slotData, Ds3SlotLayout.DirEventFlags);
        if (off <= 0 || size <= 4 || (long)off + size > slotData.Length)
            throw new InvalidDataException($"event flag section (0x{off:X}, 0x{size:X}) does not fit the slot");
        return (off + 4, size - 4);
    }

    /// <summary>Whether <paramref name="flagId"/> is set in a decrypted slot, or null if the id's block is not mapped.</summary>
    public static bool? TryIsFlagSet(byte[] slotData, int flagId)
    {
        if (BitPosition(flagId) is not { } pos) return null;
        var (rel, mask) = pos;
        var (start, len) = FlagArea(slotData);
        if (rel >= len) return null;
        return (slotData[start + rel] & mask) != 0;
    }

    /// <summary>Whether <paramref name="flagId"/> is set. Throws <see cref="ArgumentOutOfRangeException"/> for unmapped ids.</summary>
    public static bool IsFlagSet(byte[] slotData, int flagId) =>
        TryIsFlagSet(slotData, flagId) ?? throw new ArgumentOutOfRangeException(nameof(flagId), flagId,
            "DS3 flag id is outside the mapped blocks (0-9999 and map flags 1AAB0000-1AAB9999 of the maps in MapBlocks)");
}
