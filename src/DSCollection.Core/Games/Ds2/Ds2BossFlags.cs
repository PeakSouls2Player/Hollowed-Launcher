namespace DSCollection.Core.Games.Ds2;

/// <summary>Where one DS2 SotFS boss fight leaves its defeat in the world entry. All three ids come from the
/// fight's BossBattleParam row (fields 0x10 killed flag, 0x14 once-killed flag, 0x18 event value id).</summary>
/// <param name="BossId">Key into data/bosses/ds2.tsv.</param>
/// <param name="BattleParamRow">BossBattleParam row id.</param>
/// <param name="OnceKilledFlag">Global event flag 100950-101080 (category 10), set on the first kill; survives a Bonfire Ascetic.</param>
/// <param name="DefeatValueId">Global event value: u32 kill count at <see cref="Ds2BossFlags.EventValues"/> + 4 * id.
/// 4 * id equals SoulSplitter's in-memory kill-counter offset for all 41 bosses.</param>
/// <param name="MapKilledFlag">Map-local flag A BB LLLLLL (map m(A*10)_BB, local L); set while the boss is gone
/// from its arena, cleared by a Bonfire Ascetic.</param>
public sealed record Ds2BossSaveRecord(string BossId, int BattleParamRow, int OnceKilledFlag, int DefeatValueId, int MapKilledFlag)
{
    /// <summary>Map id as stored in the per-map records: (AA &lt;&lt; 24) | (BB &lt;&lt; 16).</summary>
    public uint MapId => (uint)(MapKilledFlag / 100_000_000 * 10) << 24 | (uint)(MapKilledFlag / 1_000_000 % 100) << 16;
    /// <summary>Local index of <see cref="MapKilledFlag"/> inside its map (only values below 200 are stored).</summary>
    public int MapLocal => MapKilledFlag % 1_000_000;
}

/// <summary>State of one boss read from a world entry.</summary>
/// <param name="Defeated">Once-killed flag set or kill count &gt; 0: killed at least once (this cycle; NG+ behaviour unverified).</param>
/// <param name="KillCount">u32 kill count; the two save copies must agree, else null.</param>
/// <param name="CurrentlyDead">Map-local killed flag; false after a Bonfire Ascetic. Null if the map's record was not found.</param>
public sealed record Ds2BossState(string BossId, bool Defeated, bool OnceKilledFlag, int? KillCount, bool? CurrentlyDead);

/// <summary>
/// Boss defeats in a DS2 SotFS world entry (USER_DATA0(10+slot), decrypted with the 4-byte length prefix kept).
/// Evidence (docs/research, bosses thread 2026-10-29): rule from Hapfel1/er-save-manager (facts only, its license is
/// source-available) incl. a test with bytes the game wrote for a Last Giant kill; all three records agree for all 41
/// bosses on alfizari's third-party NG+2 sample (14 defeated, 27 not). NOT yet checked on Michael's saves (no kills).
/// Replaces <see cref="Ds2EventFlags.BossStateBytes"/>: those six bytes are generator kill counts that rest and
/// Bonfire Ascetics rewrite.
/// </summary>
public static class Ds2BossFlags
{
    /// <summary>u32[] global event values (kill counters).</summary>
    public const int EventValues = 0x27B18;
    /// <summary>Second copy of the flag array and event values, this many bytes later.</summary>
    public const int MirrorDistance = 0x604C;
    /// <summary>Map-local killed flags: 25 bytes (local ids 0-199) per per-map record, in record order.</summary>
    public const int MapFlags = 0x276FC, MapFlagBytes = 25;
    /// <summary>Per-map generator records: u32 mapId, u32 count, 8 bytes, u16 generatorIds[256], u8 killCounts[256].</summary>
    public const int MapRecords = 0x24, MapRecordStride = 0xB10, MapRecordMax = 64;

    public static IReadOnlyList<Ds2BossSaveRecord> Bosses { get; } =
    [
        new("the-last-giant", 1010010, 100971, 31, 110000081),
        new("the-pursuer", 1010000, 100968, 28, 110000086),
        new("dragonrider", 1031000, 100959, 19, 131000081),
        new("old-dragonslayer", 1031010, 100960, 20, 131000086),
        new("flexile-sentry", 1018000, 100961, 21, 118000081),
        new("ruin-sentinels", 1016000, 100962, 22, 116000081),
        new("the-lost-sinner", 1016010, 100963, 23, 116000086),
        new("belfry-gargoyles", 1016020, 101001, 42, 116000091),
        new("skeleton-lords", 1023000, 100954, 14, 123000086),
        new("executioners-chariot", 1023010, 100953, 13, 123000081),
        new("covetous-demon", 1017000, 100955, 15, 117000081),
        new("mytha-the-baneful-queen", 1017010, 100956, 16, 117000091),
        new("smelter-demon", 1019000, 100964, 24, 119000081),
        new("old-iron-king", 1019010, 100952, 12, 119000086),
        new("scorpioness-najka", 1032000, 100957, 17, 132000081),
        new("royal-rat-authority", 1033000, 100967, 27, 133000081),
        new("prowling-magus-and-congregation", 1014010, 101000, 41, 114000096),
        new("the-dukes-dear-freja", 1014000, 100951, 11, 114000081),
        new("royal-rat-vanguard", 1034000, 100965, 25, 134000081),
        new("the-rotten", 1025000, 100966, 26, 125000081),
        new("twin-dragonriders", 1021000, 100980, 40, 221000081),
        new("looking-glass-knight", 1021010, 100958, 18, 221000086),
        new("demon-of-song", 2011000, 100950, 10, 211000081),
        new("velstadt-the-royal-aegis", 2024000, 100975, 35, 224000081),
        new("vendrick", 2024010, 100978, 38, 224000086),
        new("guardian-dragon", 1015000, 100970, 30, 115000081),
        new("ancient-dragon", 1027000, 100977, 37, 127000081),
        new("giant-lord", 2010000, 100972, 32, 210000081),
        new("throne-watcher-and-defender", 1021020, 100974, 34, 221000091),
        new("nashandra", 1021030, 100973, 33, 221000096),
        new("aldia-scholar-of-the-first-sin", 1021040, 101080, 70, 221000006),
        new("darklurker", 4003000, 100979, 39, 403000081),
        new("elana-the-squalid-queen", 5030000, 101050, 50, 535000081),
        new("sinh-the-slumbering-dragon", 5030030, 101051, 53, 535000096),
        new("graverobber-varg-and-cerah", 5030020, 101053, 61, 535000091),
        new("fume-knight", 5036000, 101061, 51, 536000081),
        new("sir-alonne", 5036010, 101062, 62, 536000086),
        new("blue-smelter-demon", 5036020, 101063, 63, 536000091),
        new("aava-the-kings-pet", 5037030, 101071, 52, 537000081),
        new("burnt-ivory-king", 5037000, 101070, 65, 537000086),
        new("lud-and-zallen", 5037010, 101072, 66, 537000091),
    ];

    /// <summary>Map ids of the per-map records in save order. Stops at a 0 id or one with non-zero low 16 bits.</summary>
    public static IReadOnlyList<uint> MapRecordOrder(byte[] world)
    {
        var ids = new List<uint>();
        for (int i = 0; i < MapRecordMax; i++)
        {
            int at = MapRecords + i * MapRecordStride;
            if (at + 4 > world.Length) break;
            uint id = BitConverter.ToUInt32(world, at);
            if (id == 0 || (id & 0xFFFF) != 0) break;
            ids.Add(id);
        }
        return ids;
    }

    static bool Bit(byte[] d, int at, byte mask) => at < d.Length && (d[at] & mask) != 0;

    /// <summary>Boss states, or an empty list when the world entry has no per-map records (an unused slot holds
    /// garbage there that would read as every boss defeated; seen on Michael's DS2 save, slots 5-10).</summary>
    public static IReadOnlyList<Ds2BossState> Read(byte[] world)
    {
        var order = MapRecordOrder(world);
        if (order.Count == 0) return [];
        var list = new List<Ds2BossState>(Bosses.Count);
        foreach (var b in Bosses)
        {
            var (at, mask) = Ds2EventFlags.Locate(b.OnceKilledFlag);
            bool once = Bit(world, at, mask) || Bit(world, at + MirrorDistance, mask);
            int v = EventValues + 4 * b.DefeatValueId;
            int? count = null;
            if (v + MirrorDistance + 4 <= world.Length)
            {
                uint c1 = BitConverter.ToUInt32(world, v), c2 = BitConverter.ToUInt32(world, v + MirrorDistance);
                if (c1 == c2 && c1 < 1_000_000) count = (int)c1;
            }
            bool? current = null;
            int r = order.ToList().IndexOf(b.MapId);
            if (r >= 0 && b.MapLocal < MapFlagBytes * 8)
                current = Bit(world, MapFlags + MapFlagBytes * r + b.MapLocal / 8, (byte)(0x80 >> (b.MapLocal & 7)));
            list.Add(new Ds2BossState(b.BossId, once || count > 0, once, count, current));
        }
        return list;
    }
}
