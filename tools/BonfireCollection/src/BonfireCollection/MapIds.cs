namespace BonfireCollection;

/// <summary>
/// The map part of the ID plan (Rules\map-ids.tsv): which DS3 map ID each DS1 map is built as. DS3 1.15.2 only loads
/// map IDs its exe knows (fixed name tables; m18 is not one: travel there loads forever and no file is ever asked
/// for), so until we patch that list, DS1 maps take the slots of DS3's online-only arenas (m46/m47/m53/m54), which
/// are never used offline. Entity IDs and event flags follow the target map:
/// - entity: DS1 AABxxxx -> DS3 TTUxxxx, 7 digits like DS1 (vanilla bonfires: 3001950 = m30_00, 3411951 = m34_01; the
///   game finds an entity's map from these digits, 8-digit IDs made travel load forever), local part kept;
/// - flag: DS1 1AABxxxx (map flag block) -> DS3 1TTUxxxx; other flags (global, item, NPC) are kept.
/// </summary>
public static class MapIds
{
    /// <summary>
    /// The "lit" flag a DS2 bonfire k of slot mAA_BB registers and its travel row checks. Every vanilla Register Bonfire
    /// flag lies in 1TTU0000..1TTU0009 (m30: 13000009/3/5/8, m40: 14000000/1/3); ours were 1TTU5950+k and 13005950+k and
    /// never stayed lit in game (relight loop, 2026-10-28/29). A/B (2026-10-29): bonfires 0-9 use the vanilla-style
    /// 1TTU000k, the rest keep 1TTU5950+k, so one in-game test tells whether the range is the cause.
    /// </summary>
    public static int BonfireFlag(int area, int block, int k) => (1000 + area * 10 + block) * 10000 + (k < 10 ? k : 5950 + k);
    static Dictionary<string, string>? map;

    static Dictionary<string, string> Map => map ??= File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Rules", "map-ids.tsv"))
        .Where(l => l.Length > 0 && !l.StartsWith('#')).Select(l => l.Split('\t')).ToDictionary(c => c[0], c => c[1]);

    public static string Target(string ds1Map) => Map.TryGetValue(ds1Map, out var t) ? t : ds1Map;

    /// <summary>The area-name text ID our collisions show on arrival (DS3 collision MapNameID -> item msg "地名" FMG):
    /// 9TTU per slot (m53_00 -> 9530; the field is a 16-bit short, vanilla uses 3015/5300). With -1 DS3 showed the
    /// arena slot's own name (Majula said "Dragon Ruins"). ds3-travel writes the text (Rules\travel.tsv names).</summary>
    public static short PlaceName(string target) => (short)(9000 + int.Parse(target[1..3]) * 10 + int.Parse(target[4..6]));

    static (int Area, int Block) Parts(string m) => (int.Parse(m[1..3]), int.Parse(m[4..6]));

    public static int Entity(int ds1, string ds1Map)
    {
        if (ds1 <= 0) return ds1;
        var (a1, b1) = Parts(ds1Map);
        if (ds1 / 10000 != a1 * 10 + b1) return ds1;                 // not this map's entity range
        var (a, b) = Parts(Target(ds1Map));
        return a * 100000 + b * 10000 + ds1 % 10000;
    }

    public static bool IsEntity(int v, string ds1Map) { var (a1, b1) = Parts(ds1Map); return v > 0 && v / 10000 == a1 * 10 + b1; }

    /// <summary>
    /// A DS1 map-block flag (1AABxxxx, also the DS1 event IDs, which double as flags) in the target slot. The arena
    /// slots only have the 1TTU5xxx flag block (vanilla m46/m53 use 14605300/15305300; 1TTU0xxx flags are not
    /// stored, which left Majula's bonfire unusable), so every distinct map flag the DS1 map uses (its EMEVD event IDs
    /// and 32-bit arguments, its MSB ObjAct flags) is renumbered compactly from 1TTU5400 in sorted order: the same
    /// table for ds3-emevd and ds3-msb.
    /// </summary>
    public static int Flag(int ds1, string ds1Map)
    {
        var (a1, b1) = Parts(ds1Map);
        int block = 1000 + a1 * 10 + b1;                              // 1AAB
        if (ds1 / 10000 != block) return ds1;
        var table = FlagTable(ds1Map);
        if (!table.TryGetValue(ds1, out int idx)) throw new InvalidOperationException($"flag {ds1} not in {ds1Map}'s flag table");
        var (a, b) = Parts(Target(ds1Map));
        return (1000 + a * 10 + b) * 10000 + 5400 + idx;
    }

    static readonly Dictionary<string, Dictionary<int, int>> flagTables = new();

    static Dictionary<int, int> FlagTable(string ds1Map)
    {
        if (flagTables.TryGetValue(ds1Map, out var t)) return t;
        var (a1, b1) = Parts(ds1Map);
        int block = 1000 + a1 * 10 + b1;
        var used = new SortedSet<int>();
        var emevd = SoulsFormats.EMEVD.Read(Path.Combine(Commands.EmevdSurvey.DsrEvent, ds1Map + ".emevd.dcx"));
        foreach (var e in emevd.Events)
        {
            if (e.ID / 10000 == block) used.Add((int)e.ID);
            foreach (var ins in e.Instructions)
                for (int o = 0; o + 4 <= ins.ArgData.Length; o += 4) { int v = BitConverter.ToInt32(ins.ArgData, o); if (v / 10000 == block) used.Add(v); }
        }
        var msb = SoulsFormats.MSB1.Read(Path.Combine(Commands.Ds1Collision.DsrMap, "MapStudio", ds1Map + ".msb"));
        foreach (var oa in msb.Events.ObjActs) if (oa.EventFlagID / 10000 == block) used.Add(oa.EventFlagID);
        if (used.Count > 600) throw new InvalidOperationException($"{ds1Map}: {used.Count} map flags don't fit 1TTU5400-5999");
        t = used.Select((v, i) => (v, i)).ToDictionary(x => x.v, x => x.i);
        flagTables[ds1Map] = t;
        return t;
    }
}
