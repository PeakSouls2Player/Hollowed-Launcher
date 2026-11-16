using SoulsFormats;

namespace GearPort;

/// <summary>
/// dsr-esd [TEXT]: where DSR's talk scripts (script\talk\*.talkesdbnd.dcx, EzState ESD) offer a menu entry, and what gates it
/// (2026-11-05: a save-written character's bonfire menu has no "Attune Magic"). Finds TEXT ("Attune Magic" by default) in the
/// game's English menu / event FMGs, then prints every state whose commands or conditions carry one of those text ids, with
/// its commands and conditions as decoded EzState expressions: int constants, f(args) calls (the function id is the value
/// pushed before the arguments), operators. A flag check, an inventory or attunement check shows as a call next to the entry.
/// </summary>
public static class DsrEsd
{
    public static int Run(string[] args)
    {
        string text = args.Skip(1).FirstOrDefault(a => !a.StartsWith("--")) ?? "Attune Magic";
        string game = Program.Paths["dsr"];
        var ids = new SortedSet<int>();
        // int:N (2026-11-13): states whose commands / conditions carry the int constant N (e.g. int:10000, the first
        // ShopLineupParam [Attunement] row an OpenMagicEquip-style command passes), no FMG lookup
        if (text.StartsWith("int:")) ids.Add(int.Parse(text[4..]));
        else
        foreach (var bnd in Directory.GetFiles(Path.Combine(game, "msg", "ENGLISH"), "*.msgbnd.dcx"))
            foreach (var f in BND3.Read(bnd).Files.Where(f => f.Name.EndsWith(".fmg")))
                foreach (var e in FMG.Read(f.Bytes).Entries.Where(e => e.Text?.Trim() == text))
                {
                    ids.Add(e.ID);
                    Console.WriteLine($"text {e.ID}: '{e.Text}' in {Path.GetFileName(bnd)} / {Path.GetFileName(f.Name)}");
                }
        if (ids.Count == 0) { Console.WriteLine($"no '{text}' in the English FMGs"); return 1; }
        var talkDir = Path.Combine(game, "script", "talk");
        int hits = 0;
        foreach (var bnd in Directory.GetFiles(talkDir, "*.talkesdbnd.dcx"))
            foreach (var f in BND3.Read(bnd).Files.Where(f => f.Name.EndsWith(".esd")))
            {
                ESD esd;
                try { esd = ESD.Read(f.Bytes); } catch { continue; }
                foreach (var (gid, group) in esd.StateGroups)
                    foreach (var (sid, st) in group)
                    {
                        var all = st.EntryCommands.Concat(st.WhileCommands).Concat(st.ExitCommands).ToList();
                        bool has = all.Any(c => c.Arguments.Any(a => Ints(a).Any(ids.Contains)))
                                   || Conds(st.Conditions).Any(c => Ints(c.Evaluator).Any(ids.Contains) || c.PassCommands.Any(p => p.Arguments.Any(a => Ints(a).Any(ids.Contains))));
                        if (!has) continue;
                        hits++;
                        Console.WriteLine($"\n== {Path.GetFileName(bnd)} / {Path.GetFileName(f.Name)} group {gid} state {sid}");
                        foreach (var c in all) Console.WriteLine($"  cmd {c.CommandBank}:{c.CommandID}({string.Join(", ", c.Arguments.Select(Expr))})");
                        foreach (var c in Conds(st.Conditions))
                            Console.WriteLine($"  cond -> {c.TargetState?.ToString() ?? "-"}: {Expr(c.Evaluator)}" +
                                (c.PassCommands.Count > 0 ? "  pass " + string.Join("; ", c.PassCommands.Select(p => $"{p.CommandBank}:{p.CommandID}({string.Join(", ", p.Arguments.Select(Expr))})")) : ""));
                    }
            }
        Console.WriteLine($"\n{hits} state(s) mention text id(s) {string.Join(", ", ids)}");
        return 0;
    }

    static IEnumerable<ESD.Condition> Conds(List<ESD.Condition> cs) => cs.SelectMany(c => new[] { c }.Concat(Conds(c.Subconditions)));

    /// <summary>The int constants in an EzState expression.</summary>
    static IEnumerable<int> Ints(byte[] b)
    {
        for (int i = 0; i < b.Length; i++)
        {
            byte x = b[i];
            if (x < 0x80) yield return x - 64;
            else if (x == 0x82 && i + 4 < b.Length) { yield return BitConverter.ToInt32(b, i + 1); i += 4; }
            else if (x == 0x80) i += 4;
            else if (x == 0x81) i += 8;
            else if (x == 0xA5) { while (i + 2 < b.Length && !(b[i + 1] == 0 && b[i + 2] == 0)) i += 2; i += 2; }
        }
    }

    /// <summary>An EzState expression in postfix, decoded to infix where it is a call or a binary operator.</summary>
    static string Expr(byte[] b)
    {
        var st = new Stack<string>();
        string[] ops = ["+", "-", "*", "/", "<=", ">=", "<", ">", "==", "!="];
        for (int i = 0; i < b.Length; i++)
        {
            byte x = b[i];
            if (x < 0x80) st.Push((x - 64).ToString());
            else if (x == 0x80) { st.Push(BitConverter.ToSingle(b, i + 1).ToString("G4")); i += 4; }
            else if (x == 0x81) { st.Push(BitConverter.ToDouble(b, i + 1).ToString("G4")); i += 8; }
            else if (x == 0x82) { st.Push(BitConverter.ToInt32(b, i + 1).ToString()); i += 4; }
            else if (x >= 0x84 && x <= 0x8A)
            {
                int n = x - 0x84;
                var a = new string[n];
                for (int k = n - 1; k >= 0; k--) a[k] = st.Count > 0 ? st.Pop() : "?";
                string fn = st.Count > 0 ? st.Pop() : "?";
                st.Push($"f{fn}({string.Join(", ", a)})");
            }
            else if (x >= 0x8C && x <= 0x95) { string r = st.Count > 0 ? st.Pop() : "?", l = st.Count > 0 ? st.Pop() : "?"; st.Push($"({l} {ops[x - 0x8C]} {r})"); }
            else if (x == 0x98) { string r = st.Count > 0 ? st.Pop() : "?", l = st.Count > 0 ? st.Pop() : "?"; st.Push($"({l} && {r})"); }
            else if (x == 0x99) { string r = st.Count > 0 ? st.Pop() : "?", l = st.Count > 0 ? st.Pop() : "?"; st.Push($"({l} || {r})"); }
            else if (x == 0xA1) break;
            else st.Push($"<{x:X2}>");
        }
        return string.Join(" ", st.Reverse());
    }
}
