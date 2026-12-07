using Lordran.Tools.Build.Events;
using SoulsFormats;

namespace BonfireCollection.Commands;

/// <summary>esd-dump TALKESDBND tNNNNNN: one talk script's state machines as text: per state its entry/exit/while
/// commands (bank:id(args)) and conditions (function calls with constant args -> target state), to learn DS3 talk
/// command and function IDs from vanilla scripts (no decompiler needed for what we build).</summary>
public static class EsdDump
{
    public static int Run(string[] args)
    {
        var f = BND4.Read(args[1]).Files.First(x => Path.GetFileNameWithoutExtension(x.Name).Equals(args[2], StringComparison.OrdinalIgnoreCase));
        var esd = ESD.Read(f.Bytes);
        static string Expr(byte[] b) => Show(EsdCalls.Parse(b));
        static string Show(EsdCalls.Node? n) => n switch
        {
            EsdCalls.Const c => c.V.ToString(),
            EsdCalls.Param p => $"p{p.I}",
            EsdCalls.Call c => $"f{c.Fn}({string.Join(",", c.Args.Select(Show))})",
            EsdCalls.Other o => o.Kids.Length == 0 ? "?" : $"({string.Join(" op ", o.Kids.Select(Show))})",
            _ => "",
        };
        static string Cmd(ESD.CommandCall c) => $"{c.CommandBank}:{c.CommandID}({string.Join(",", c.Arguments.Select(Expr))})";
        void Cond(ESD.Condition c, string indent)
        {
            Console.WriteLine($"{indent}if {Expr(c.Evaluator)} -> {(c.TargetState?.ToString() ?? "sub")}{(c.PassCommands.Count > 0 ? " do " + string.Join("; ", c.PassCommands.Select(Cmd)) : "")}");
            foreach (var s in c.Subconditions) Cond(s, indent + "  ");
        }
        foreach (var (gid, states) in esd.StateGroups.OrderBy(g => g.Key))
        {
            Console.WriteLine($"group {gid} ({states.Count} states)");
            foreach (var (sid, s) in states.OrderBy(x => x.Key))
            {
                Console.WriteLine($"  state {sid}: entry {string.Join("; ", s.EntryCommands.Select(Cmd))} | while {string.Join("; ", s.WhileCommands.Select(Cmd))} | exit {string.Join("; ", s.ExitCommands.Select(Cmd))}");
                foreach (var c in s.Conditions) Cond(c, "    ");
            }
        }
        return 0;
    }
}
