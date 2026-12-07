using System.Globalization;
using System.Numerics;
using Lordran.Tools.Build.Events;
using SoulsFormats;

namespace Lordran.Tools.Commands;

/// <summary>
/// Session 9 (track nestfix): the offline event simulator (<see cref="EventSim"/>).
///   event-sim lint PACK MAP [GROUP…]                       rule G1 (transitions the gate never steps) + rule G2
///                                                          (registering states re-entered within one run)
///   event-sim lint-files ESD…                              G2 census of event ESD files (vanilla: data\ds2\ezstate)
///   event-sim lint-translate MAP [--all-chr]               G1 + G2 over the translator's output (no pack)
///   event-sim run PACK MAP --groups G,G [--spot N=X,Y,Z]… [--flag F=V]… [--reverse] [--trace] [--no-records] -- STEP…
///   event-sim nests PACK [--trace] [--reverse] [--no-records]   the nest scenarios with checks (Firelink 11020020/21,
///                                                          Asylum 11810150) and the courtyard fog 11810090
/// Steps: 'spot NAME' | 'pos X Y Z' | 'press' | 'sleep S' | 'frames N' | 'shot NAME' | 'reload' | 'flag ID V'.
/// --no-records = the first fix pass's model without DS2's per-run records (comparison only).
/// </summary>
public static class EventSimCommand
{
    public static int Run(string[] args)
    {
        if (args.Length < 3) { Console.Error.WriteLine("usage: event-sim lint|lint-files|lint-translate|run|nests …"); return 1; }
        switch (args[1])
        {
            case "lint":
            {
                var esd = ESD.Read(Path.Combine(args[2], "gamedata", "ezstate", $"event_{args[3]}.esd"));
                var only = args.Length > 4 ? args.Skip(4).Select(long.Parse).ToHashSet() : null;
                var p = EventSim.Lint(esd.StateGroups, only);
                var r = EventSim.Revisits(esd.StateGroups, only);
                foreach (var l in p.Concat(r)) Console.WriteLine("  " + l);
                Console.WriteLine($"event-sim lint {args[3]}: G1 {p.Count} transition(s) the group-condition gate never steps; G2 {r.Count} registering state(s) re-entered within one run");
                return 0;
            }
            case "lint-files":
            {
                var files = args.Skip(2).SelectMany(a => a.Contains('*') ? Directory.GetFiles(Path.GetDirectoryName(a)!, Path.GetFileName(a)) : [a]).OrderBy(f => f).ToList();
                int totReg = 0, totConds = 0, totG2 = 0, totStates = 0;
                foreach (var f in files)
                {
                    var esd = ESD.Read(f);
                    var regStates = esd.StateGroups.Values.SelectMany(g => g.Values).Where(s => s.EntryCommands.Any(c => c.CommandBank == 1 && c.CommandID is >= 140000 and < 150000)).ToList();
                    int conds = regStates.Sum(s => s.EntryCommands.Count(c => c.CommandBank == 1 && c.CommandID is >= 140000 and < 150000));
                    var r = EventSim.Revisits(esd.StateGroups);
                    foreach (var l in r) Console.WriteLine($"  {Path.GetFileName(f)} {l}");
                    totReg += regStates.Count; totConds += conds; totG2 += r.Count; totStates += esd.StateGroups.Sum(g => g.Value.Count);
                    Console.WriteLine($"{Path.GetFileName(f)}: {esd.StateGroups.Count} groups, {regStates.Count} registering states ({conds} conditions), G2 {r.Count}");
                }
                Console.WriteLine($"event-sim lint-files: {files.Count} file(s), {totStates} states, {totReg} registering states ({totConds} conditions), G2 {totG2} re-entered within one run");
                return 0;
            }
            case "run":
            {
                var o = new EventSim.Options();
                var groups = new List<long>();
                int i = 4;
                for (; i < args.Length && args[i] != "--"; i++)
                    switch (args[i])
                    {
                        case "--groups": groups.AddRange(args[++i].Split(',').Select(long.Parse)); break;
                        case "--spot": { var kv = args[++i].Split('='); o.Spots[kv[0]] = V(kv[1]); break; }
                        case "--flag": { var kv = args[++i].Split('='); o.Flags[int.Parse(kv[0])] = int.Parse(kv[1]); break; }
                        case "--reverse": o.Reverse = true; break;
                        case "--trace": o.Trace = true; break;
                        case "--no-records": o.Records = false; break;
                        case "--fps": o.Fps = double.Parse(args[++i], CultureInfo.InvariantCulture); break;
                        default: throw new ArgumentException(args[i]);
                    }
                var sim = new EventSim(args[2], args[3], groups, o);
                Console.Write(sim.Describe());
                sim.Run(args.Skip(i + 1));
                Print(sim);
                return 0;
            }
            case "nests": return Nests(args[2], args.Contains("--trace"), args.Contains("--reverse"), !args.Contains("--no-records"));
            case "lint-translate": // event-sim lint-translate MAP [--all-chr]: rules G1 + G2 over the translator's output (no pack)
            {
                string map = args[2];
                var msb1 = MSB1.Read(Path.Combine(Program.DefaultDsrRoot, "map", "MapStudio", map + ".msb"));
                _ = Build.Maps.AsylumScript.Regions(msb1).ToList();
                var ds1 = new Build.Ds1Source(Program.DefaultDsrRoot);
                var emevd = EMEVD.Read(Path.Combine(Program.DefaultDsrRoot, "event", map + ".emevd.dcx"));
                Dictionary<int, int>? gens = args.Contains("--all-chr")
                    ? msb1.Parts.Enemies.Where(e => e.EntityID > 0).Select(e => e.EntityID).Concat([6023, 6024, 6450]).Distinct().ToDictionary(e => e, EntityRules.Generator)
                    : null;
                EmevdTranslator.IContext ctx = map == FirelinkContext.Map ? new FirelinkContext(null, ds1, gens?.Values) : new AsylumContext(null, ds1, gens);
                var t = new EmevdTranslator(emevd, ctx, EmevdDump.Defs());
                int gid = 38000;
                t.TranslateMap((id, slot) => gid++);
                var all = new Dictionary<long, Dictionary<long, ESD.State>>();
                foreach (var r in t.Results.Where(r => r.States != null)) all[r.EventId * 100 + r.Slot] = r.States!;
                var p = EventSim.Lint(all);
                var rv = EventSim.Revisits(all);
                foreach (var l in p.Concat(rv)) Console.WriteLine("  " + l);
                int reruns = all.Values.Count(g => g.Values.Any(s => s.EntryCommands.Any(c => c.CommandID == 130002)));
                Console.WriteLine($"event-sim lint-translate {map}{(gens != null ? " --all-chr" : "")}: {all.Count} translated event instances (group = event·100 + slot), G1 {p.Count} transition(s) the group-condition gate never steps, G2 {rv.Count} registering state(s) re-entered within one run; {reruns} event(s) re-execute (130002)");
                return 0;
            }
            default: Console.Error.WriteLine($"unknown event-sim mode {args[1]}"); return 1;
        }
    }

    static Vector3 V(string s) { var p = s.Split(',').Select(x => float.Parse(x, CultureInfo.InvariantCulture)).ToArray(); return new(p[0], p[1], p[2]); }

    static void Print(EventSim sim)
    {
        foreach (var l in sim.Log) Console.WriteLine("    " + l);
        Console.WriteLine("  timeline:");
        foreach (var l in sim.Timeline) Console.WriteLine("    " + l);
        var g2 = sim.G2Total;
        Console.WriteLine($"  G2: replayed slot reads {g2.Replays}, gate bypasses {g2.Bypasses}, registering states re-entered in a run {g2.Revisits}, re-executes {g2.Restarts}");
        if (sim.Unmodelled.Count > 0) Console.WriteLine("  unmodelled: " + string.Join(", ", sim.Unmodelled.OrderBy(x => x)));
    }

    /// <summary>Pass/fail checks of one scenario (printed as CHECK lines; the summary counts them).</summary>
    sealed class Checks
    {
        public int Pass, Fail;
        public readonly List<string> Failed = [];
        string scenario = "";
        EventSim? sim;
        public void Begin(string name, EventSim s) { scenario = name; sim = s; }
        public void Expect(string what, bool ok)
        {
            if (ok) Pass++; else { Fail++; Failed.Add($"{scenario}: {what}"); }
            Console.WriteLine($"  CHECK {(ok ? "pass" : "FAIL")}: {what}");
        }
        public EventSim.ShotInfo Shot(string name) => sim!.Shots.Last(s => s.Name == name);
        public void Prompt(string shot, string prompt) { var s = Shot(shot); Expect($"{shot} prompt {prompt} (got {s.Prompt}{(s.Warped ? ", warped" : "")})", s.Prompt == prompt && !s.Warped); }
        public void Warped(string shot, bool warped) { var s = Shot(shot); Expect($"{shot} {(warped ? "warped" : "not warped")} (got {(s.Warped ? "warped" : "here")})", s.Warped == warped); }
        /// <summary>The loading screen came d s (± 1) after the last press on the helper (the curl).</summary>
        public void LoadingAfter(int helper, double d)
        {
            var press = sim!.Presses.Where(p => p.Helper == helper && (sim.LoadingFrame < 0 || p.Frame <= sim.LoadingFrame)).Select(p => p.Frame).DefaultIfEmpty(-1).Max();
            double t = sim.LoadingFrame < 0 || press < 0 ? double.NaN : (sim.LoadingFrame - press) / sim.Fps;
            Expect($"loading {d:0.#} s (±1) after the last press on {helper} (got {(double.IsNaN(t) ? "no loading" : $"{t:0.00} s")})", Math.Abs(t - d) <= 1);
        }
        public void NoReplay()
        {
            var g = sim!.G2Total;
            Expect($"rule G2: no replayed slot read, gate bypass or re-entered registering state (got {g.Replays}/{g.Bypasses}/{g.Revisits}; re-executes {g.Restarts})", g.Replays == 0 && g.Bypasses == 0 && g.Revisits == 0);
        }
    }

    const string CurlUp = "\"Curl up like a ball\"", StandUp = "\"Stand up\"";

    /// <summary>
    /// The nest runs (the s9-3 in-game protocol, test A of the firelink track): Firelink 38000 (event 0: rule T1's reset),
    /// 38004 (11020020), 38005 (11020021) on a fresh save (142000000 off); the Asylum's 38003 (11810150) after the cliff
    /// flag 101000000; the courtyard fog (11810090). Spots: Firelink nest = warp 3701121 (-43.56, -30.85, 100.85); the
    /// walkway (-39.0, -30.85, 103.25, firelink NOTES test E); "edge" 1.77 m north of the nest box's centre (outside the
    /// 2 m box, inside the 2.41 m prompt sphere; sim only); the Asylum cliff landing 3701110 and the nest (2.67, 212.6,
    /// -96.18); the fog's boxes 3704400 (east) / 3704401 (west).
    /// </summary>
    static int Nests(string pack, bool trace, bool reverse, bool records)
    {
        var ck = new Checks();
        const int CurlHelper = 19027120; // "Curl up like a ball" (Stand up = 19028120)
        EventSim Fl()
        {
            var o = new EventSim.Options { Trace = trace, Reverse = reverse, Records = records };
            o.Spots["nest"] = new(-43.56f, -30.85f, 100.85f);
            o.Spots["walkway"] = new(-39.0f, -30.85f, 103.25f);
            o.Spots["edge"] = new(-43.36f, -30.85f, 102.9f);
            o.Spots["shrine"] = new(-47.41f, -59.82f, 53.30f);
            o.Flags[142000000] = 0;
            return new EventSim(pack, "m19_02_00_00", [38000, 38004, 38005], o);
        }
        string[] Burst(string prefix)
        {
            var l = new List<string>();
            for (int k = 1; k <= 6; k++) { if (k > 1) l.Add("sleep 0.15"); l.Add($"shot {prefix}{k}"); }
            return [.. l];
        }
        var runs = new (string Name, string[] Steps, Action Check)[]
        {
            ("A  s9-3 protocol + burst: curl → stand up → (burst, 3 s, 25 s) → curl → 20 s → warp",
                ["spot nest", "sleep 3", "shot fl-nest-1", "press", "sleep 3", "shot fl-nest-2", "press", "sleep 1", .. Burst("fl-burst-"), "sleep 3",
                 "shot fl-nest-3", "sleep 25", "shot fl-nest-4", "press", "sleep 12", "shot fl-nest-5", "sleep 12", "shot fl-nest-6", "sleep 10", "shot fl-nest-7"],
                () =>
                {
                    ck.Prompt("fl-nest-1", CurlUp); ck.Prompt("fl-nest-2", StandUp);
                    for (int k = 1; k <= 6; k++) ck.Prompt($"fl-burst-{k}", CurlUp);
                    ck.Prompt("fl-nest-3", CurlUp); ck.Prompt("fl-nest-4", CurlUp); ck.Prompt("fl-nest-5", StandUp);
                    ck.LoadingAfter(CurlHelper, 20.5); ck.Warped("fl-nest-7", true); ck.NoReplay();
                }),
            ("A2 the in-game s9-3 sequence: curl, stand up, then a third RETURN (curl) → warp",
                ["spot nest", "sleep 3", "press", "sleep 3", "press", "sleep 3", "shot after-stand-3s", "sleep 25", "shot after-stand-28s", "press", "sleep 3", "shot after-3rd-return", "sleep 22", "shot +25s"],
                () => { ck.Prompt("after-stand-3s", CurlUp); ck.Prompt("after-stand-28s", CurlUp); ck.Prompt("after-3rd-return", StandUp); ck.LoadingAfter(CurlHelper, 20.5); ck.Warped("+25s", true); ck.NoReplay(); }),
            ("E  leave while curled (DS1: stand up, no warp), re-enter, curl again → warp",
                ["spot nest", "sleep 3", "press", "sleep 3", "shot curled", "spot walkway", "sleep 1", "shot walked-out", "sleep 25", "shot walkway+26s",
                 "spot nest", "sleep 2", "shot back-in", "press", "sleep 21", "shot +21s"],
                () => { ck.Prompt("curled", StandUp); ck.Prompt("walked-out", "none"); ck.Prompt("walkway+26s", "none"); ck.Prompt("back-in", CurlUp); ck.LoadingAfter(CurlHelper, 20.5); ck.Warped("+21s", true); ck.NoReplay(); }),
            ("E2 walk to the walkway with the prompt up (not curled), come back, curl → warp",
                ["spot nest", "sleep 2", "shot prompt", "spot walkway", "sleep 2", "shot away", "spot nest", "sleep 2", "shot back", "press", "sleep 1", "shot curled", "sleep 21", "shot +22s"],
                () => { ck.Prompt("prompt", CurlUp); ck.Prompt("away", "none"); ck.Prompt("back", CurlUp); ck.Prompt("curled", StandUp); ck.LoadingAfter(CurlHelper, 20.5); ck.Warped("+22s", true); ck.NoReplay(); }),
            ("E3 step out of the nest box but stay in the prompt sphere (sim only): DS1 shows no prompt there; back in, curl",
                ["spot nest", "sleep 2", "shot prompt", "spot edge", "sleep 1", "shot edge", "press", "sleep 1", "shot edge-press", "spot nest", "sleep 1", "shot back", "press", "sleep 1", "shot curled"],
                () => { ck.Prompt("prompt", CurlUp); ck.Prompt("edge", "none"); ck.Prompt("edge-press", "none"); ck.Prompt("back", CurlUp); ck.Prompt("curled", StandUp); ck.NoReplay(); }),
            ("F  curl, reload the map (rule T1), 25 s: no warp; curl again → warp",
                ["spot nest", "sleep 3", "press", "sleep 3", "shot fl-tmp-1", "reload", "sleep 3", "shot fl-tmp-2", "sleep 25", "shot fl-tmp-3", "press", "sleep 21", "shot +21s"],
                () => { ck.Prompt("fl-tmp-1", StandUp); ck.Prompt("fl-tmp-2", CurlUp); ck.Prompt("fl-tmp-3", CurlUp); ck.LoadingAfter(CurlHelper, 20.5); ck.Warped("+21s", true); ck.NoReplay(); }),
            ("G  spam: curl, stand up, curl, stand up 0.5 s apart, then curl and wait",
                ["spot nest", "sleep 2", "press", "sleep 0.5", "press", "sleep 0.5", "press", "sleep 0.5", "press", "sleep 0.5", "shot after-4", "press", "sleep 21", "shot +21s"],
                () => { ck.Prompt("after-4", CurlUp); ck.LoadingAfter(CurlHelper, 20.5); ck.Warped("+21s", true); ck.NoReplay(); }),
        };
        foreach (var (name, steps, check) in runs)
        {
            var sim = Fl();
            Console.WriteLine($"=== Firelink {name}");
            if (name.StartsWith("A ")) Console.Write(sim.Describe());
            sim.Run(steps);
            Print(sim);
            ck.Begin(name[..2].Trim(), sim);
            check();
        }
        // W (informational, rule G2's open point): one curl/stand-up, then 140 walk-away cycles (each re-executes the event,
        // the run number +1), then curl: past 128 runs the curl run's records count as "newer" again (byte window)
        {
            var sim = Fl();
            var steps = new List<string> { "spot nest", "sleep 2", "press", "sleep 2", "press", "sleep 1" };
            for (int k = 0; k < 140; k++) steps.AddRange(["spot walkway", "sleep 0.5", "spot nest", "sleep 0.7"]);
            steps.AddRange(["shot w-back", "press", "sleep 2", "shot w-curled", "sleep 20", "shot w-+22s"]);
            Console.WriteLine("=== Firelink W  (informational) curl + stand up, 140 walk-away cycles, curl → warp?");
            sim.Run(steps);
            foreach (var l in sim.Timeline) Console.WriteLine("    " + l);
            var g2 = sim.G2Total;
            Console.WriteLine($"  G2: replayed slot reads {g2.Replays}, gate bypasses {g2.Bypasses}, registering states re-entered in a run {g2.Revisits}, re-executes {g2.Restarts}; loading {(sim.LoadingFrame >= 0 ? $"at {sim.LoadingFrame / sim.Fps:0.00} s" : "none")}");
        }

        // the Asylum's nest (11810150): curl → warp at once (single player: DS1's [7] SKIP IF multiplayer, no stand-up)
        EventSim As(bool cliffFlag)
        {
            var o = new EventSim.Options { Trace = trace, Reverse = reverse, Records = records };
            o.Spots["cliff"] = new(3.27f, 209.84f, -83.48f);
            o.Spots["nest"] = new(2.67f, 212.6f, -96.18f);
            o.Flags[101000000] = cliffFlag ? 1 : 0;
            var esd = ESD.Read(Path.Combine(pack, "gamedata", "ezstate", "event_m18_01_00_00.esd"));
            // the nest group: the one that arms the "Curl up" helper 18017001
            long g = esd.StateGroups.First(kv => kv.Value.Values.Any(s => s.EntryCommands.Any(c => c.CommandID == 140205
                && EventSim.Evaluate(c.Arguments[1], (_, _) => 0) == 18017001))).Key;
            return new EventSim(pack, "m18_01_00_00", [g], o);
        }
        var asRuns = new (string Name, bool Flag, string[] Steps, Action Check)[]
        {
            ("H  after the cliff flag: walk into the nest, curl → warp to Firelink",
                true, ["spot cliff", "sleep 2", "shot cliff", "spot nest", "sleep 2", "shot in-nest", "press", "sleep 2", "shot +2s"],
                () => { ck.Prompt("cliff", "none"); ck.Prompt("in-nest", CurlUp); ck.Warped("+2s", true); ck.NoReplay(); }),
            ("H2 leave the nest with the prompt up, come back, curl → warp",
                true, ["spot nest", "sleep 2", "shot in-nest", "spot cliff", "sleep 2", "shot away", "spot nest", "sleep 2", "shot back", "press", "sleep 2", "shot +2s"],
                () => { ck.Prompt("in-nest", CurlUp); ck.Prompt("away", "none"); ck.Prompt("back", CurlUp); ck.Warped("+2s", true); ck.NoReplay(); }),
            ("H3 before the cliff flag: no prompt in the nest",
                false, ["spot nest", "sleep 3", "shot nest-before", "press", "sleep 2", "shot +2s"],
                () => { ck.Prompt("nest-before", "none"); ck.Prompt("+2s", "none"); ck.NoReplay(); }),
        };
        foreach (var (name, flag, steps, check) in asRuns)
        {
            var sim = As(flag);
            Console.WriteLine($"=== Asylum {name}");
            if (name.StartsWith("H ")) Console.Write(sim.Describe());
            sim.Run(steps);
            Print(sim);
            ck.Begin(name[..2].Trim(), sim);
            check();
        }

        // the courtyard fog (11810090): the crossing detector between EventLocation 3704400 (east) and 3704401 (west)
        EventSim Fog(out int fogFlag)
        {
            var o = new EventSim.Options { Trace = trace, Reverse = reverse, Records = records };
            o.Spots["farE"] = new(10.5f, 200.9f, 19.6f);
            o.Spots["east"] = new(7.2f, 200.9f, 19.6f);
            o.Spots["west"] = new(4.4f, 200.9f, 19.6f);
            o.Spots["farW"] = new(1.5f, 200.9f, 19.6f);
            var esd = ESD.Read(Path.Combine(pack, "gamedata", "ezstate", "event_m18_01_00_00.esd"));
            var (g, states) = esd.StateGroups.First(kv => kv.Value.Values.Any(s => s.EntryCommands.Any(c => c.CommandID == 140132
                && EventSim.Evaluate(c.Arguments[1], (_, _) => 0) == 3704400)));
            fogFlag = states.TryGetValue(9000, out var end) && end.EntryCommands.FirstOrDefault(c => c.CommandID == 130101) is { } f
                ? (int)EventSim.Evaluate(f.Arguments[0], (_, _) => 0) : 0;
            return new EventSim(pack, "m18_01_00_00", [g], o);
        }
        var fogRuns = new (string Name, string[] Steps, Action<EventSim, int> Check)[]
        {
            ("FE cross east → west (s8-5's direction)", ["spot farE", "sleep 1", "spot east", "sleep 1", "spot west", "sleep 2", "shot crossed"],
                (s, f) => { Hidden(s, f, "crossed", true); }),
            ("FW cross west → east", ["spot farW", "sleep 1", "spot west", "sleep 1", "spot east", "sleep 2", "shot crossed"],
                (s, f) => { Hidden(s, f, "crossed", true); }),
            ("FA approach east, walk away, come back, cross west", ["spot farE", "sleep 1", "spot east", "sleep 1", "spot farE", "sleep 2", "shot away", "spot east", "sleep 1", "spot west", "sleep 2", "shot crossed"],
                (s, f) => { Hidden(s, f, "away", false); Hidden(s, f, "crossed", true); }),
            ("FS approach east, walk away, come round to the west box (no crossing), then cross east",
                ["spot farE", "sleep 1", "spot east", "sleep 1", "spot farE", "sleep 2", "spot farW", "sleep 2", "spot west", "sleep 2", "shot west-side", "spot east", "sleep 2", "shot crossed"],
                (s, f) => { Hidden(s, f, "west-side", false); Hidden(s, f, "crossed", true); }),
        };
        void Hidden(EventSim s, int flag, string shot, bool hidden)
        {
            int at = s.Shots.Last(x => x.Name == shot).Frame;
            bool hid = s.Objects.Values.Any(v => v.On == 0 && v.Frame <= at);
            bool set = s.Flag(flag) != 0; // (the flag as of the end of the run: set only by the traversal)
            ck.Expect($"{shot}: fog {(hidden ? $"hidden, flag {flag} set" : "still up")} (got {(hid ? "hidden" : "up")}{(hidden ? $", flag {(set ? 1 : 0)}" : "")})", hid == hidden && (!hidden || set));
        }
        foreach (var (name, steps, check) in fogRuns)
        {
            var sim = Fog(out int flag);
            Console.WriteLine($"=== Courtyard fog {name}");
            if (name.StartsWith("FE")) Console.Write(sim.Describe());
            sim.Run(steps);
            Print(sim);
            ck.Begin(name[..2], sim);
            check(sim, flag);
            ck.NoReplay();
        }

        Console.WriteLine($"event-sim nests{(records ? "" : " --no-records")}: {ck.Pass + ck.Fail} checks, {ck.Fail} failed");
        foreach (var f in ck.Failed) Console.WriteLine("  failed: " + f);
        return ck.Fail == 0 ? 0 : 1;
    }
}
