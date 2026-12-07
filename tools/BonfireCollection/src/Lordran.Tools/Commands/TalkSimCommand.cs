using System.Globalization;
using Lordran.Tools.Build.Talk;

namespace Lordran.Tools.Commands;

/// <summary>
/// talk-sim PACKDIR MAP [GROUP...] [--scenario rest,far,talk,talk-no,hit,hit2,death|all] [--script "STEPS"] [--near M]
/// [--line-frames N] [--answer-frames N] [--start-count N] [--stuck-count] [--legacy-ops] [--bearing DEG] [--facing DEG]
/// [--log] [--trace]
/// — session 9 (track npctalk): runs a built pack's talk groups frame by frame with DS2's ESD semantics (Build/Talk/TalkSim:
/// up to 100 transitions per frame, stopping at the first iteration without one; first true condition, exit → pass →
/// entry, then while commands; DS2's comparison opcodes) in a scripted world and prints per scenario: within-frame cycles,
/// the prompt's lifetime, the lines in order, dialogs and answers, items, flags.
/// Steps (';'-separated): dist D [over N] | hold N | press | hit | kill | hp V | flag F V | answer yes,no,… |
/// menu talk,leave,… | until-idle [N]. --legacy-ops evaluates 0x91-0x94 with the table our tools used before session 9,
/// --start-count / --stuck-count are what-ifs for the hit counter (start value; 130351 without effect), --bearing /
/// --facing place the player for the key guide's angle tests (angle from the guide's +Z; facing off the guide).
/// </summary>
public static class TalkSimCommand
{
    const string Usage = "usage: talk-sim PACKDIR MAP [GROUP...] [--scenario NAME,...|all] [--script \"STEPS\"] [--near M] [--line-frames N] [--answer-frames N] [--start-count N] [--stuck-count] [--legacy-ops] [--bearing DEG] [--facing DEG] [--log] [--trace]";

    public static int Run(string[] args)
    {
        if (args.Length < 3) return CliArgs.Fail("talk-sim", Usage, "missing PACKDIR or MAP");
        string pack = args[1], map = args[2];
        var groups = new List<long>();
        var scenarios = new List<string> { "rest", "talk", "hit", "death" };
        string? script = null, nearArg = null;
        bool log = false, trace = false;
        var (esd, template) = TalkSim.LoadPack(pack, map);
        for (int i = 3; i < args.Length; i++)
        {
            string a = args[i];
            string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"{a} needs a value");
            switch (a)
            {
                case "--scenario": { string v = Next(); scenarios = v == "all" ? [.. TalkSim.Scripts.Keys] : [.. v.Split(',')]; break; }
                case "--script": script = Next(); break;
                case "--near": nearArg = Next(); break;
                case "--line-frames": template.LineFrames = int.Parse(Next(), CultureInfo.InvariantCulture); break;
                case "--answer-frames": template.AnswerFrames = int.Parse(Next(), CultureInfo.InvariantCulture); break;
                case "--start-count": template.StartCount = int.Parse(Next(), CultureInfo.InvariantCulture); break;
                case "--stuck-count": template.ResetWorks = false; break;
                case "--legacy-ops": template.LegacyOps = true; break;
                case "--no-flag-store": template.FlagMap = null; break; // session 9 (npcflags): every flag id stores (old model)
                case "--bearing": template.Bearing = double.Parse(Next(), CultureInfo.InvariantCulture); break;
                case "--facing": template.Facing = double.Parse(Next(), CultureInfo.InvariantCulture); break;
                case "--log": log = true; break;
                case "--trace": trace = true; log = true; break;
                default:
                    if (long.TryParse(a, out long gid)) groups.Add(gid);
                    else return CliArgs.Fail("talk-sim", Usage, $"unknown option {a}");
                    break;
            }
        }
        if (groups.Count == 0) groups = esd.StateGroups.Keys.Where(k => k < 2_000_000_000).OrderBy(k => k).ToList();
        Console.WriteLine($"talk-sim {map}: {esd.StateGroups.Count} groups, {template.TalkRows.Count} NpcTalkParam rows, {template.Lines.Count} talk lines; "
            + $"{template.Iterations} iterations/frame at {template.Fps} fps, line {template.LineFrames} frames, answers after {template.AnswerFrames} frames"
            + $"{(template.LegacyOps ? ", LEGACY comparison opcodes" : "")}{(template.StartCount > 0 ? $", hit count starts at {template.StartCount}" : "")}{(template.ResetWorks ? "" : ", 130351 without effect")}"
            + $"{(template.Bearing != 0 || template.Facing != 0 ? $", player at {template.Bearing}° from the key guide's +Z, facing {template.Facing}° off it" : "")}"
            + (template.FlagMap != null ? $", DS2 flag storage of {template.FlagMap} (unbacked writes dropped)" : ", every flag id stores (--no-flag-store)"));
        int cycles = 0;
        foreach (long gid in groups)
        {
            if (!esd.StateGroups.TryGetValue(gid, out var group)) { Console.WriteLine($"# group {gid}: not in talk_{map}.esd"); continue; }
            string near = nearArg ?? TalkSim.NearFor(group, template).ToString("0.##", CultureInfo.InvariantCulture);
            Console.WriteLine($"# talk group {gid}: {group.Count} states, player stands at {near} m");
            List<(string Name, string Steps)> runs = script != null ? [("script", script)] : [.. scenarios.Select(s => (s, TalkSim.Scripts[s]))];
            foreach (var (name, steps) in runs)
            {
                var r = TalkSim.Run(group, template, name, steps.Replace("{near}", near), trace);
                cycles += r.CycleFrames;
                Console.WriteLine("  " + TalkSim.Summary(r));
                foreach (var l in r.Lines) Console.WriteLine($"    line {l}");
                foreach (var d in r.Dialogs) Console.WriteLine($"    dialog {d}");
                foreach (var it in r.Items) Console.WriteLine($"    item {it}");
                foreach (var f in r.FlagChanges) Console.WriteLine($"    flag {f}");
                foreach (var u in r.Unmodelled) Console.WriteLine($"    not modelled: {u}");
                if (log) foreach (var e in r.Log) Console.WriteLine($"    @{e.Frame} {e.Kind}: {e.Text}");
            }
        }
        return cycles == 0 ? 0 : 1;
    }
}
