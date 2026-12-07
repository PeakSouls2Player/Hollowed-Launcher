namespace Lordran.Tools.Build.Events;

/// <summary>
/// DS1 event flags → DS2 event flags (docs/translation-rules.md §1). Session 9 (track npcflags): every DS1 flag lands in
/// storage DS2 really has (<see cref="Ds2FlagStore"/>, read from the executable) with DS1's lifetime:
///  - **F1 persistent DS1 flags** (globals 0..9999, global item flags 5000nnnn, map flags 1AABnnnn except 5nnn, map item
///    5AABnnnn, ObjAct 6AABnnnn, talk 7AABnnnn) → a bit of DS2's **global blocks 10 / 20** (flags 100000..109999 /
///    200000..209999: saved, visible from every map, as DS1's flags are) from the append-only slot table
///    <see cref="FlagSlots"/> (`Mappings/ds1-flag-slots.tsv`), in runs no vanilla script, param or engine constant uses.
///    DS1's lifetime offline and for the host; **online DS2 keeps these blocks per player** (Ds2FlagStore.Syncs = false:
///    a guest's write is dropped, the host's doesn't reach guests) while vanilla's own world progress sits in synced map
///    blocks: open (NOTES U-coop), no other DS2 storage is both persistent for every DS1 map and synced. The table puts
///    DS1 flags one by one: a DS1 event value (2003:31/32/42/43, 3:12/3:20, 2007:12 over consecutive flags) must be
///    translated bit by bit through this rule (5 value groups straddle two pool runs; `flag-survey ds1` lists them);
///  - **F2 temporary DS1 flags** (1AAB5000..1AAB5999, DS1 resets them whenever the map loads: rule T1) → the **map-slot
///    block (k = 1) of the DS2 map hosting that DS1 map** first: P·10^6 + 10000 + slot (P = <see cref="Ds2FlagStore.Prefix"/>,
///    200 bits, not touched by DS2's rest), then overflow into the reset block k = 2 (P·10^6 + 20000 + slot − 200, also
///    zeroed by DS2's world reset at a rest: a different lifetime from k = 1; only lists over 200 reach it: none of the
///    ported maps, m12_01 207 and m13_00 202 when ported, U); the map's translated event 0 clears them at every load
///    (EmevdTranslator T1), so neither the save nor a slot eviction can leave one set. The blocks exist while that DS2
///    map is among the last 3 loaded maps (Ds2FlagStore); a vanilla map with the same prefix (Things Betwixt for m19_02)
///    shares them then, so temporary slots must stay off its flags (flag-check);
///  - **F3 restart requests** (rule R9, 2003:8 Restart of event id + slot) → the same temporary list (slot after the T rows);
///  - DS1 flags missing from the table, and temporary flags of a DS1 map no DS2 map hosts, have no rule (null): the
///    callers report them instead of writing a flag DS2 would drop.
/// Before (sessions 7-9): prefix·10^6 + nnnn (101xxxxxx Asylum, 142xxxxxx Firelink, 109xxxxxx globals): DS2 has blocks of
/// only 200 flags per map, so every id with nnnn ≥ 200 and every 109/14x id read 0 and dropped writes (run s9-12: Oscar's
/// 101700050 did not stick and his second talk replayed the first meeting).
/// <see cref="Map"/> translates only the given map's own flags (and globals), as the event translator expects;
/// <see cref="Any"/> takes a flag of any DS1 map (talk translator, NPC porter).
/// </summary>
public static class FlagRules
{
    /// <summary>DS1 map (mAA_BB) → the DS2 map its content is built into (MapBuilder.Options: Asylum m18_01 → m18_01,
    /// Firelink m10_02 → m19_02). Temporary flags live in the host's blocks; several DS1 maps in one DS2 map share its
    /// 400 temporary bits in this order. Add a line when a DS1 map is ported.</summary>
    public static readonly Dictionary<string, string> Host = new()
    {
        ["m18_01"] = "m18_01_00_00",
        ["m10_02"] = "m19_02_00_00",
    };

    /// <summary>"AAB" (flag digits 2-4) of a DS1 map: m18_01 → "181".</summary>
    static string Aab(string ds1Map) => ds1Map.Substring(1, 2) + ds1Map.Substring(4, 2)[1..];

    static bool IsGlobal(int flag) => flag is >= 0 and < 10000 || flag is >= 50_000_000 and < 50_010_000;

    public static int? Map(string ds1Map, int flag)
    {
        if (IsGlobal(flag)) return Persistent(flag);
        string s = flag.ToString();
        if (s.Length != 8 || s.Substring(1, 3) != Aab(ds1Map)) return null;
        return FlagSlots.IsTemporary(flag) ? Temporary(flag) : Persistent(flag);
    }

    /// <summary>A DS1 flag of any DS1 map (talk translator, NPC porter): globals as <see cref="Map"/>, map flags by their own AAB.</summary>
    public static int? Any(int flag)
    {
        if (IsGlobal(flag)) return Persistent(flag);
        return FlagSlots.IsTemporary(flag) ? Temporary(flag) : Persistent(flag);
    }

    /// <summary>Rule F3: the DS2 flag of the restart request of DS1 event <paramref name="ds1EventFlag"/> (id + slot).</summary>
    public static int? Restart(string ds1Map, int ds1EventFlag) =>
        FlagSlots.Current.Restart.TryGetValue(ds1EventFlag, out int slot) ? TempId(FlagSlots.Aab(ds1EventFlag) ?? Aab(ds1Map), slot) : null;

    /// <summary>Every temporary DS2 flag (F2 and F3) of a DS1 map's list: what its translated event 0 clears at load
    /// (rule T1), whichever script (event or talk) uses them.</summary>
    public static IEnumerable<int> TemporaryIds(string ds1Map)
    {
        string aab = Aab(ds1Map);
        var t = FlagSlots.Current;
        foreach (var (f, slot) in t.Temp.Concat(t.Restart))
            if (FlagSlots.Aab(f) == aab && TempId(aab, slot) is int id) yield return id;
    }

    static int? Persistent(int flag) => FlagSlots.Current.Global.TryGetValue(flag, out int g) ? g : null;

    static int? Temporary(int flag) => FlagSlots.Current.Temp.TryGetValue(flag, out int slot) ? TempId(FlagSlots.Aab(flag)!, slot) : null;

    /// <summary>Slot of a DS1 map's temporary list → DS2 flag in its host's k = 1 block (slots 0..199), then k = 2 (200..399).</summary>
    static int? TempId(string aab, int slot)
    {
        string ds1Map = $"m{aab[..2]}_0{aab[2]}";
        if (!Host.TryGetValue(ds1Map, out var ds2Map)) return null;
        int s = slot;
        foreach (var (m, h) in Host) // earlier DS1 maps hosted by the same DS2 map come first
        {
            if (m == ds1Map) break;
            if (h == ds2Map) s += FlagSlots.Current.TempCount.GetValueOrDefault(Aab(m));
        }
        if (s < Ds2FlagStore.MapBlockFlags) return Ds2FlagStore.MapBlockBase(ds2Map, 1) + s;
        if (s < 2 * Ds2FlagStore.MapBlockFlags) return Ds2FlagStore.MapBlockBase(ds2Map, 2) + s - Ds2FlagStore.MapBlockFlags;
        return null;
    }

    /// <summary>The DS2 map whose blocks hold a DS2 flag this rule made (temporary ones), or null for global ones.</summary>
    public static string? HostOf(long ds2Flag)
    {
        foreach (var h in Host.Values.Distinct())
            if (Ds2FlagStore.Lookup(ds2Flag, [h]) is Ds2FlagStore.Kind.MapReset or Ds2FlagStore.Kind.MapSlot) return h;
        return null;
    }
}
