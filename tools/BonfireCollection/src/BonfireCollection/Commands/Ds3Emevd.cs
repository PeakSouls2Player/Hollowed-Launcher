using SoulsFormats;

namespace BonfireCollection.Commands;

/// <summary>
/// ds3-emevd mAA_BB_00_00 [--class humanoid]: a DS1 map's event script as DS3's. DS3's instruction set is DS1's plus
/// trailing arguments (98 of the Asylum's 100 instructions keep bank/id/name; the other 2 are renames with the same
/// arguments), so each instruction keeps its bank/id, its DS1 arguments in order, and DS3's extra arguments are 0. Value rules (one ID plan):
/// - entity IDs: any 32-bit argument or event-initialisation argument in the DS1 map's entity range
///   (AABxxxx, e.g. 1810000-1819999) -> DS3 AABBxxxx (Ds3Nva.Ds3Entity);
/// - Force Animation Playback (2003[18]) animation IDs through Rules\anim-events-{class}.tsv (DS1 9000 -> 20000 ...);
/// - map-block event flags and event IDs renumbered into the slot's 1TTU5xxx block (MapIds.Flag), as the MSB does.
/// Parameter substitutions keep their byte offsets (DS3's extra arguments only come after DS1's).
/// Checks: every instruction known to DS3's EMEDF, DS1 argument bytes preserved apart from the rules, reads back.
/// </summary>
public static class Ds3Emevd
{
    public static int Run(string[] args)
    {
        string map = args[1], cls = "humanoid";
        for (int i = 2; i < args.Length; i++) if (args[i] == "--class") cls = args[++i];
        int area = int.Parse(map[1..3]), block = int.Parse(map[4..6]);
        int lo = area * 100000 + block * 10000, hi = lo + 9999;
        var d1 = new Emedf("ds1"); var d3 = new Emedf("ds3");
        var animMap = File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Rules", $"anim-events-{cls}.tsv")).Where(l => l.Length > 0 && !l.StartsWith('#'))
            .Select(l => l.Split('\t')).ToDictionary(c => int.Parse(c[0]), c => int.Parse(c[1]));
        var src = EMEVD.Read(Path.Combine(EmevdSurvey.DsrEvent, map + ".emevd.dcx"));
        var vanilla = EMEVD.Read(Path.Combine(Program.DataDir, "event", "m30_00_00_00.emevd.dcx"));
        var outE = new EMEVD(EMEVD.Game.DarkSouls3) { Format = vanilla.Format };
        var problems = new List<string>();
        int entities = 0, anims = 0, extended = 0, instrs = 0;

        string target = MapIds.Target(map);
        int flags = 0, mapsMoved = 0, cutscenes = 0;
        var dropParams = new HashSet<(long, int)>();
        bool CutsceneExists(int id) => File.Exists(Path.Combine(Program.DataDir, "remo", $"s{id / 1000000:00}_{id / 10000 % 100:00}_{id % 10000:0000}.remobnd.dcx"));
        int RemapInt(int v)
        {
            if (MapIds.IsEntity(v, map)) { entities++; return MapIds.Entity(v, map); }
            int f = MapIds.Flag(v, map); if (f != v) flags++;
            return f;
        }

        foreach (var e in src.Events)
        {
            // DS1 event IDs double as flags (an ended event's flag): renumbered with the map's flags (MapIds.Flag)
            var ne = new EMEVD.Event(e.ID / 10000 == 1000 + area * 10 + block ? MapIds.Flag((int)e.ID, map) : e.ID, e.RestBehavior);
            foreach (var ins in e.Instructions)
            {
                instrs++;
                if (!d3.ByKey.TryGetValue((ins.Bank, ins.ID), out var def3)) { problems.Add($"event {e.ID}: {ins.Bank}[{ins.ID}] unknown to DS3"); continue; }
                d1.ByKey.TryGetValue((ins.Bank, ins.ID), out var def1);
                byte[] a = ins.ArgData;
                byte[] outArgs;
                if (ins.Bank == 2000 && ins.ID == 0)
                {
                    // Initialize Event: slot, event id, then the event's own int arguments
                    outArgs = (byte[])a.Clone();
                    for (int o = 8; o + 4 <= outArgs.Length; o += 4) BitConverter.TryWriteBytes(outArgs.AsSpan(o), RemapInt(BitConverter.ToInt32(outArgs, o)));
                }
                else
                {
                    var off1 = def1 != null ? Emedf.Offsets(def1) : Array.Empty<int>();
                    var off3 = Emedf.Offsets(def3);
                    int len3 = def3.Args.Count == 0 ? 0 : off3[^1] + Emedf.Size(def3.Args[^1].Type);
                    len3 = (len3 + 3) / 4 * 4;
                    outArgs = new byte[Math.Max(len3, a.Length)];
                    Array.Copy(a, outArgs, a.Length);
                    if (def3.Args.Count > (def1?.Args.Count ?? 0)) extended++;
                    // map arguments (area, block bytes): the DS1 map -> its DS3 target map
                    int ai = def3.Args.FindIndex(x => x.Name.Contains("Area") && Emedf.Size(x.Type) == 1), bi = def3.Args.FindIndex(x => x.Name.Contains("Block") && Emedf.Size(x.Type) == 1);
                    if (ai >= 0 && bi >= 0 && ai < off1.Length && bi < off1.Length && off1[bi] < a.Length && a[off1[ai]] == area && a[off1[bi]] == block)
                    { outArgs[off3[ai]] = byte.Parse(target[1..3]); outArgs[off3[bi]] = byte.Parse(target[4..6]); mapsMoved++; }
                    for (int k = 0; k < def3.Args.Count && k < off1.Length; k++)
                    {
                        var arg = def3.Args[k];
                        if (Emedf.Size(arg.Type) != 4 || arg.Type == 6 || off1[k] + 4 > a.Length) continue;
                        int v = BitConverter.ToInt32(a, off1[k]);
                        int nv = RemapInt(v);
                        if (ins.Bank == 2003 && ins.ID == 18 && arg.Name.Contains("Animation") && animMap.TryGetValue(v, out int to)) { nv = to; anims++; }
                        BitConverter.TryWriteBytes(outArgs.AsSpan(off3[k]), nv);
                    }
                }
                // DS1 cutscenes (6-digit ids, no DS3 remobnd): DS3 waits forever for the missing cutscene on a black
                // screen (L1: the Asylum intro 180101 in event 0). The instruction is replaced in place (indices
                // and SKIP counts stay valid): a warp inside the built map becomes Warp Player to the same point,
                // anything else a 0-frame wait. Cutscenes come back with the remo port.
                if (ins.Bank == 2002 && !CutsceneExists(BitConverter.ToInt32(outArgs, 0)))
                {
                    var o3 = Emedf.Offsets(def3);
                    int pi = def3.Args.FindIndex(x => x.Name == "Point Entity ID"), ai = def3.Args.FindIndex(x => x.Name == "Area ID"), bi = def3.Args.FindIndex(x => x.Name == "Block ID");
                    bool hasParams = e.Parameters.Any(p => p.InstructionIndex == ne.Instructions.Count);
                    if (pi >= 0 && ai >= 0 && bi >= 0 && !hasParams && outArgs[o3[ai]] == byte.Parse(target[1..3]) && outArgs[o3[bi]] == byte.Parse(target[4..6]))
                    {
                        var warp = new byte[8]; warp[0] = outArgs[o3[ai]]; warp[1] = outArgs[o3[bi]];
                        BitConverter.TryWriteBytes(warp.AsSpan(4), BitConverter.ToInt32(outArgs, o3[pi]));
                        ne.Instructions.Add(new EMEVD.Instruction(2003, 14, warp) { Layer = ins.Layer });
                    }
                    else ne.Instructions.Add(new EMEVD.Instruction(1001, 1, new byte[4]) { Layer = ins.Layer });
                    cutscenes++;
                    dropParams.Add((e.ID, ne.Instructions.Count - 1));
                    continue;
                }
                ne.Instructions.Add(new EMEVD.Instruction(ins.Bank, ins.ID, outArgs) { Layer = ins.Layer });
            }
            foreach (var p in e.Parameters.Where(p => !dropParams.Contains((e.ID, (int)p.InstructionIndex)))) ne.Parameters.Add(new EMEVD.Parameter(p.InstructionIndex, p.TargetStartByte, p.SourceStartByte, p.ByteCount));
            outE.Events.Add(ne);
        }

        string outDir = Path.Combine(Program.BuildDir, "event"); Directory.CreateDirectory(outDir);
        string outPath = Path.Combine(outDir, $"{target}.emevd.dcx");
        outE.Write(outPath, new DCX.DcxDfltCompressionInfo(DCX.DfltCompressionPreset.DCX_DFLT_10000_44_9));
        var back = EMEVD.Read(outPath);
        if (back.Events.Count != src.Events.Count || back.Events.Sum(x => x.Instructions.Count) != instrs - problems.Count) problems.Add("doesn't read back");
        Console.WriteLine($"{map}.emevd: {src.Events.Count} events, {instrs} instructions ({extended} extended with DS3 defaults), {entities} entity IDs, {flags} event flags and {anims} animation IDs, {mapsMoved} map references remapped, {cutscenes} missing cutscenes replaced (built as {target}) -> {outPath}");
        foreach (var p in problems.Take(15)) Console.WriteLine("  " + p);
        return problems.Count > 0 ? 2 : 0;
    }
}
