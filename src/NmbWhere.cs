using System.Buffers.Binary;
using Lordran.Tools.Formats.Morpheme;
using SoulsFormats;

namespace GearPort;

/// <summary>nmb-where ANIBND|NMB SUBSTR (2026-11-16, spell-look): for every clip leaf whose clip file name contains SUBSTR, the
/// chain of ancestor nodes and, at each state machine on the way, the conditions of the transitions entering the state on the
/// path (condition type, control parameter, raw range). Read-only.</summary>
public static class NmbWhere
{
    static ushort U16(byte[] b, int o) => BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(o));

    public static int Run(string[] args)
    {
        var pos = Program.WithoutOptions(args);
        var bytes = File.ReadAllBytes(pos[1]);
        if (DCX.Is(bytes)) bytes = DCX.Decompress(bytes).ToArray();
        if (BND4.Is(bytes)) bytes = BND4.Read(bytes).Files.First(f => f.Name.EndsWith(".nmb", StringComparison.OrdinalIgnoreCase)).Bytes;
        var ed = new NmbNetClone(bytes);
        var net = ed.View(); var x = ed.X;
        var names = NmbNetEdit.NodeNames(x);
        var files = NmbFileNamesFull.Read(ed.Nmb.Bundles[ed.Nmb.IndexOf(13)].Data).Files;
        string Nm(int n) => names.TryGetValue(n, out var s) ? s : "";
        string Cps(int i)
        {
            int o = net.GetNode(i).Offset; int ncp = x[o + 0x0E];
            long pCP = (long)BinaryPrimitives.ReadUInt64LittleEndian(x.AsSpan(o + 0x28));
            if (pCP == 0 || ncp == 0) return "";
            var l = new List<string>();
            for (int k = 0; k < ncp; k++) { int v = U16(x, o + (int)pCP + 4 * k); if (v != 0xFFFF) l.Add($"{v}:{Nm(v).Replace("ControlParameters|", "")}"); }
            return l.Count > 0 ? $" CPin({string.Join(",", l)})" : "";
        }
        if (pos[2].StartsWith("sm:"))
        {
            int smn = int.Parse(pos[2][3..]);
            int A = net.GetNode(smn).Attribs.First(a => a.Type == 38).Offset;
            var sm = NmbNetEdit.ReadSmDef(x, A);
            long pC = (long)BinaryPrimitives.ReadUInt64LittleEndian(x.AsSpan(A + 0x30));
            string Conds(NmbNetEdit.SmState st) => string.Join(" & ", st.Entry.Select(k =>
            {
                int c = A + (int)(long)BinaryPrimitives.ReadUInt64LittleEndian(x.AsSpan(A + (int)pC + 8 * k));
                int t = U16(x, c);
                if (Environment.GetEnvironmentVariable("NMBWHERE_HEX") == "1") return $"c{t}:{Convert.ToHexString(x, c, NmbNetEdit.CondSize[t])}";
                return t switch
                {
                    627 => $"{Nm(U16(x, c + 0x48)).Replace("ControlParameters|", "")} [{BinaryPrimitives.ReadSingleLittleEndian(x.AsSpan(c + 0x4C))},{BinaryPrimitives.ReadSingleLittleEndian(x.AsSpan(c + 0x50))}]",
                    625 => $"{Nm(U16(x, c + 0x48)).Replace("ControlParameters|", "")} i[{BinaryPrimitives.ReadInt32LittleEndian(x.AsSpan(c + 0x4C))},{BinaryPrimitives.ReadInt32LittleEndian(x.AsSpan(c + 0x50))}]",
                    601 or 617 => $"ev{t} {BinaryPrimitives.ReadInt32LittleEndian(x.AsSpan(c + 0x48))}",
                    _ => $"c{t}",
                };
            }));
            Console.WriteLine($"SM {smn}: default state {sm.Default}, {sm.States.Count} states");
            for (int i = 0; i < sm.States.Count; i++)
            {
                var st = sm.States[i]; var sn = net.GetNode(st.Node);
                string kind = sn.Type is 400 or 402 ? $"TRANSITION(t{sn.Type}, attribs {string.Join("/", sn.Attribs.Select(a => $"{a.Type}:{a.Size}"))}, children {string.Join(",", sn.Children)}) {st.Src}->{st.Dst} when {Conds(st)} [entry conds {string.Join(",", st.Entry)}]" : $"state type {sn.Type} {Nm(st.Node)}{Cps(st.Node)}";
                Console.WriteLine($" [{i}] node {st.Node} {kind}");
            }
            Console.WriteLine($" global: {Conds(sm.Glob)} exits [{string.Join(",", sm.Glob.ExitTrans)}]");
            return 0;
        }
        int shown = 0, max = pos.Length > 3 ? int.Parse(pos[3]) : 6;
        foreach (var node in net.Nodes())
        {
            if (NmbNetwork.Find(node, 21) is not { } sa) continue;
            int ci = net.ClipIndex(sa);
            if (ci >= files.Count || !files[ci].Contains(pos[2], StringComparison.OrdinalIgnoreCase)) continue;
            if (shown++ >= max) { Console.WriteLine("..."); break; }
            Console.WriteLine($"leaf {node.Index} type {node.Type} clip {ci} {files[ci]}");
            int child = node.Index;
            for (int p = node.Parent; p != 0xFFFF && p >= 0; child = p, p = net.GetNode(p).Parent)
            {
                var pn = net.GetNode(p);
                Console.WriteLine($"  ^ {p} type {pn.Type} {Nm(p)}{Cps(p)} children [{string.Join(",", pn.Children.Select(c => c == 0xFFFF ? "-" : c.ToString()))}]");
                if (pn.Type != 10) continue;
                int A = pn.Attribs.First(a => a.Type == 38).Offset;
                var sm = NmbNetEdit.ReadSmDef(x, A);
                long pC = (long)BinaryPrimitives.ReadUInt64LittleEndian(x.AsSpan(A + 0x30));
                int si = sm.States.FindIndex(s => s.Node == child);
                if (si < 0) continue;
                foreach (var (st, ti) in sm.States.Select((s, i) => (s, i)).Where(t => t.s.Dst == si))
                {
                    var conds = new List<string>();
                    foreach (int k in st.Entry)
                    {
                        int c = A + (int)(long)BinaryPrimitives.ReadUInt64LittleEndian(x.AsSpan(A + (int)pC + 8 * k));
                        int t = U16(x, c);
                        string d = $"{t}";
                        if (t is 625 or 627 or 623 or 624 or 606 or 608 or 602 or 603)
                        {
                            string cp = Nm(U16(x, c + 0x48));
                            d += $" {cp.Replace("ControlParameters|", "")} " + (t == 627
                                ? $"[{BinaryPrimitives.ReadSingleLittleEndian(x.AsSpan(c + 0x4C))},{BinaryPrimitives.ReadSingleLittleEndian(x.AsSpan(c + 0x50))}]"
                                : $"[{BinaryPrimitives.ReadInt32LittleEndian(x.AsSpan(c + 0x4C))},{BinaryPrimitives.ReadInt32LittleEndian(x.AsSpan(c + 0x50))}]");
                        }
                        else if (t is 601 or 617) d += $" ev {BinaryPrimitives.ReadInt32LittleEndian(x.AsSpan(c + 0x48))}";
                        conds.Add(d);
                    }
                    Console.WriteLine($"      <- transition node {st.Node} from state {st.Src} (node {(st.Src < sm.States.Count ? sm.States[st.Src].Node : -1)} {Nm(st.Src < sm.States.Count ? sm.States[st.Src].Node : 0)}): {string.Join(" & ", conds)}");
                }
            }
        }
        return 0;
    }
}
