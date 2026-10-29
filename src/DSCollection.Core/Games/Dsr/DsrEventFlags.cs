using L = DSCollection.Core.Games.Dsr.DsrSaveLayout;

namespace DSCollection.Core.Games.Dsr;

/// <summary>Where the world-state block (deaths counter + event-flag region) was found in one character entry.</summary>
/// <param name="Deaths">Offset of the u32 death counter (length prefix included).</param>
/// <param name="EventFlags">Offset of the event-flag region (= Deaths + 0x11).</param>
/// <param name="Pattern1">DSRSave's "pattern1" anchor, or null if absent.</param>
/// <param name="Notes">Disagreements found while locating (empty when the struct search and pattern1 agree).</param>
public sealed record DsrWorldBlock(int Deaths, int EventFlags, int? Pattern1, IReadOnlyList<string> Notes);

/// <summary>
/// Event flags in a decrypted DSR character entry (<see cref="DsrSaveFile.Character"/>, length prefix included).
///
/// Flag id -> bit is the game's own addressing as DSR-Gadget (JKAnderson, DSRHook.getEventFlagOffset) implements it
/// for process memory, and sl2-analyzer reuses for the save:
///   write the id as 8 digits G AAA S NNN (group, area, section, number);
///   regionOffset = groupBase[G] + areaIndex[AAA] * 0x500 + S * 128 + (NNN - NNN % 32) / 8;
///   the flag is bit (0x80000000 &gt;&gt; (NNN % 32)) of the little-endian u32 at regionOffset.
/// Short ids (e.g. 2 = Gaping Dragon) are the same rule with leading zeros: group 0, area 000.
///
/// Where the region sits in the save is NOT fixed. sl2-analyzer publishes data offset 127721, but on the one real
/// third-party save checked (docs/research/save-dsr.md) the region is 0x9C bytes earlier. The region always starts 0x11
/// bytes after the death counter, which is followed by 0xFFFFFFFF, a u32, and 2048 (sl2-analyzer; real save agrees), so
/// <see cref="FindWorldBlock"/> searches for that struct and cross-checks it against DSRSave's "pattern1" anchor.
/// On that real save the group-0 flag 16 (Asylum Demon) reads set at region byte 1, matching the Big Pilgrim's Key and
/// 2000+ souls in the same save, and the other short boss ids read clear. Group-1 ids were not set on that save.
/// DSRSave's npc_data.json bits for Quelaag (9), O&amp;S (12), Gwyndolin (11510900) and Artorias (11210001) reproduce
/// this addressing from the same base, so group 0 is stored contiguously before group 1.
/// </summary>
public static class DsrEventFlags
{
    static readonly Dictionary<int, int> GroupBase = new() { [0] = 0x00000, [1] = 0x00500, [5] = 0x05F00, [6] = 0x0B900, [7] = 0x11300 };

    static readonly Dictionary<int, int> AreaIndex = new()
    {
        [000] = 0, [100] = 1, [101] = 2, [102] = 3, [110] = 4, [120] = 5, [121] = 6, [130] = 7, [131] = 8,
        [132] = 9, [140] = 10, [141] = 11, [150] = 12, [151] = 13, [160] = 14, [170] = 15, [180] = 16, [181] = 17,
    };

    /// <summary>True if the id decodes under DSR-Gadget's tables (8 digits or fewer, known group and area).</summary>
    public static bool IsAddressable(int flagId) => TryRegionOffset(flagId, out _, out _);

    /// <summary>The published (memory) addressing: byte offset inside the flag region and the u32 mask.</summary>
    public static bool TryRegionOffset(int flagId, out int offset, out uint mask)
    {
        offset = 0; mask = 0;
        if (flagId < 0 || flagId > 99_999_999) return false;
        int group = flagId / 10_000_000;
        int area = flagId / 10_000 % 1000;
        int section = flagId / 1000 % 10;
        int number = flagId % 1000;
        if (!GroupBase.TryGetValue(group, out int g) || !AreaIndex.TryGetValue(area, out int a)) return false;
        offset = g + a * 0x500 + section * 128 + (number - number % 32) / 8;
        mask = 0x80000000u >> (number % 32);
        return true;
    }

    /// <summary>
    /// Finds the deaths counter / event-flag block. Candidates are offsets in +0x1E000..+0x21000 holding
    /// [u32][0xFFFFFFFF][u32][2048]; with several, the one at pattern1 + 0x42 wins. Returns null when none is found
    /// (or several and pattern1 cannot decide): callers then report no deaths and no bosses rather than guess.
    /// </summary>
    public static DsrWorldBlock? FindWorldBlock(byte[] slotData)
    {
        var notes = new List<string>();
        int? p1 = FindPattern1(slotData);
        var hits = new List<int>();
        int end = Math.Min(L.WorldSearchEnd, slotData.Length - L.DeathsMarkerDelta - 4);
        for (int o = L.WorldSearchStart; o <= end; o++)
            if (DsrSaveFile.U32(slotData, o + L.DeathsSentinelDelta) == 0xFFFFFFFF && DsrSaveFile.U32(slotData, o + L.DeathsMarkerDelta) == L.DeathsMarker)
                hits.Add(o);
        int deaths;
        if (hits.Count == 1) deaths = hits[0];
        else if (hits.Count > 1 && p1 != null && hits.Contains(p1.Value + L.Pattern1ToDeaths))
        {
            deaths = p1.Value + L.Pattern1ToDeaths;
            notes.Add($"{hits.Count} [deaths][FFFFFFFF][..][2048] candidates; took the one at pattern1 + 0x{L.Pattern1ToDeaths:X}");
        }
        else return null;
        if (p1 == null) notes.Add("DSRSave's pattern1 anchor not found, so the deaths/event-flag position has no second check");
        else if (p1.Value + L.Pattern1ToDeaths != deaths)
            notes.Add($"deaths struct at +0x{deaths:X} but pattern1 + 0x{L.Pattern1ToDeaths:X} = +0x{p1.Value + L.Pattern1ToDeaths:X}: the two locators disagree");
        if (deaths != L.Sl2AnalyzerDeaths)
            notes.Add($"world block at +0x{deaths:X}, not sl2-analyzer's fixed +0x{L.Sl2AnalyzerDeaths:X} (it moves between saves)");
        return new DsrWorldBlock(deaths, deaths + L.DeathsToEventFlags, p1, notes);
    }

    /// <summary>DSRSave's pattern1: the LAST FFFFFFFF 00000000 FFFFFFFF 00000000 in its search window, or null.</summary>
    public static int? FindPattern1(byte[] slotData)
    {
        var pat = L.Pattern1;
        int lastStart = Math.Min(L.Pattern1SearchEnd - pat.Length + 1, slotData.Length - pat.Length);
        for (int o = lastStart; o >= L.Pattern1SearchStart; o--)
            if (slotData.AsSpan(o, pat.Length).SequenceEqual(pat)) return o;
        return null;
    }

    /// <summary>Absolute byte offset in the decrypted character entry, and the bit mask within that byte.</summary>
    /// <param name="regionBase"><see cref="DsrWorldBlock.EventFlags"/> of the entry.</param>
    /// <exception cref="ArgumentException">The id's group or area is not in DSR-Gadget's tables.</exception>
    public static (int Offset, byte Mask) Locate(int flagId, int regionBase)
    {
        if (!TryRegionOffset(flagId, out int off, out uint mask))
            throw new ArgumentException($"DSR flag {flagId}: group/area not in DSR-Gadget's addressing tables", nameof(flagId));
        int bit = System.Numerics.BitOperations.Log2(mask); // 31 - NNN%32
        return (regionBase + off + bit / 8, (byte)(1 << (bit % 8)));
    }

    /// <summary>
    /// Reads one event flag from a decrypted DSR character entry (length prefix included), locating the region first.
    /// Throws ArgumentException for an unaddressable id and InvalidDataException when the region cannot be located.
    /// </summary>
    public static bool IsFlagSet(byte[] slotData, int flagId)
    {
        var block = FindWorldBlock(slotData) ?? throw new InvalidDataException("DSR event-flag region not found (no [deaths][FFFFFFFF][..][2048] struct)");
        return IsFlagSet(slotData, flagId, block.EventFlags);
    }

    /// <summary>Reads one event flag given the region base from <see cref="FindWorldBlock"/>.</summary>
    public static bool IsFlagSet(byte[] slotData, int flagId, int regionBase)
    {
        var (at, mask) = Locate(flagId, regionBase);
        if (at >= slotData.Length) throw new ArgumentException($"slot entry is only {slotData.Length} bytes", nameof(slotData));
        return (slotData[at] & mask) != 0;
    }

    /// <summary>Like <see cref="IsFlagSet(byte[], int, int)"/> but returns false instead of throwing for an unaddressable id or short entry.</summary>
    public static bool TryIsFlagSet(byte[] slotData, int flagId, int regionBase, out bool isSet)
    {
        isSet = false;
        if (!TryRegionOffset(flagId, out _, out _)) return false;
        var (at, mask) = Locate(flagId, regionBase);
        if (at < 0 || at >= slotData.Length) return false;
        isSet = (slotData[at] & mask) != 0;
        return true;
    }

    /// <summary>
    /// sl2-analyzer's guard: the real region is overwhelmingly zero. NOTE: on the real save this guard did NOT catch a
    /// region base 0x9C bytes off (density 0.0014 there), so it only rejects gross mislocation; the struct search in
    /// <see cref="FindWorldBlock"/> is what actually places the region.
    /// </summary>
    public static bool RegionLooksSane(byte[] slotData, int regionBase, out double density)
    {
        density = double.NaN;
        int span = L.EventFlagRegionSanitySpan;
        if (regionBase < 0 || regionBase + span > slotData.Length) return false;
        long bits = 0;
        foreach (byte b in slotData.AsSpan(regionBase, span)) bits += System.Numerics.BitOperations.PopCount(b);
        density = bits / (span * 8.0);
        return density <= L.EventFlagRegionMaxDensity;
    }
}
