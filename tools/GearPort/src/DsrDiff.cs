using SoulsFormats;

namespace GearPort;

/// <summary>dsr-diff A B (2026-12-03, install-prep15): what differs between two DSR files of the same kind, for staging
/// diffs. A binder (anibnd / msgbnd / any BND3, DCX or not): files only in one and files whose bytes differ (id, name, sizes;
/// TAEs: entry ids added / removed / changed). A GameParam.parambnd.dcx: per param, rows added / removed and every changed cell
/// (param, row, field, a -> b). A loose .fmg or a BND4 msgbnd (DS3): FMG entries whose text differs. The counts are on the last\n/// line. Read-only.</summary>
public static class DsrDiff
{
    public static int Run(string[] args)
    {
        args = Program.WithoutOptions(args);
        string a = args[1], b = args[2];
        if (Path.GetFileName(a).StartsWith("GameParam", StringComparison.OrdinalIgnoreCase)) return Params(a, b);
        if (a.EndsWith(".fmg", StringComparison.OrdinalIgnoreCase)) return Fmg("", File.ReadAllBytes(a), File.ReadAllBytes(b));
        if (BND4.IsRead(a, out BND4 x4) && BND4.IsRead(b, out BND4 y4))
        {   // a DS3 msgbnd: per FMG, entries whose text differs
            int n = 0;
            foreach (var f in x4.Files)
            {
                var g = y4.Files.FirstOrDefault(h => h.ID == f.ID);
                if (g == null) { Console.WriteLine($"removed\t{f.ID}\t{f.Name}"); n++; continue; }
                if (!f.Bytes.AsSpan().SequenceEqual(g.Bytes)) n += Fmg($"{f.ID} {Path.GetFileName(f.Name)}", f.Bytes, g.Bytes);
            }
            foreach (var g in y4.Files.Where(h => x4.Files.All(f => f.ID != h.ID))) { Console.WriteLine($"added\t{g.ID}\t{g.Name}"); n++; }
            Console.WriteLine($"{x4.Files.Count} files; {n} differences");
            return 0;
        }
        var ba = BND3.Read(a); var bb = BND3.Read(b);
        var fa = ba.Files.ToDictionary(f => f.ID); var fb = bb.Files.ToDictionary(f => f.ID);
        int same = 0, changed = 0;
        foreach (var id in fa.Keys.Except(fb.Keys).OrderBy(x => x)) Console.WriteLine($"removed\t{id}\t{fa[id].Name}\t{fa[id].Bytes.Length}");
        foreach (var id in fb.Keys.Except(fa.Keys).OrderBy(x => x)) Console.WriteLine($"added\t{id}\t{fb[id].Name}\t{fb[id].Bytes.Length}");
        foreach (var id in fa.Keys.Intersect(fb.Keys).OrderBy(x => x))
        {
            var x = fa[id]; var y = fb[id];
            if (x.Name == y.Name && x.Bytes.AsSpan().SequenceEqual(y.Bytes)) { same++; continue; }
            changed++;
            string detail = "";
            if (id >= 5000000 && id < 6000000)
                try
                {
                    var ta = MovesetsDsr.DsrTae.Read(x.Bytes); var tb = MovesetsDsr.DsrTae.Read(y.Bytes);
                    var ea = ta.Anims.ToDictionary(n => n.Id); var eb = tb.Anims.ToDictionary(n => n.Id);
                    var ch = ea.Keys.Intersect(eb.Keys).Where(k => !Same(ea[k], eb[k])).OrderBy(k => k).ToList();
                    detail = $"\tentries -[{string.Join(",", ea.Keys.Except(eb.Keys).OrderBy(k => k))}] +[{string.Join(",", eb.Keys.Except(ea.Keys).OrderBy(k => k))}] changed [{string.Join(",", ch)}]";
                }
                catch (Exception e) { detail = "\t(TAE unreadable: " + e.Message + ")"; }
            Console.WriteLine($"changed\t{id}\t{y.Name}\t{x.Bytes.Length} -> {y.Bytes.Length}{detail}");
        }
        Console.WriteLine($"{fb.Count - fa.Keys.Intersect(fb.Keys).Count()} added, {fa.Count - fa.Keys.Intersect(fb.Keys).Count()} removed, {changed} changed, {same} byte-identical");
        return 0;
    }

    /// <summary>FMG entries whose text differs (both texts printed, newlines as \n); the count.</summary>
    static int Fmg(string label, byte[] a, byte[] b)
    {
        var ea = FMG.Read(a).Entries.GroupBy(e => e.ID).ToDictionary(g => g.Key, g => g.First().Text ?? "");
        var eb = FMG.Read(b).Entries.GroupBy(e => e.ID).ToDictionary(g => g.Key, g => g.First().Text ?? "");
        int n = 0;
        foreach (var id in ea.Keys.Union(eb.Keys).OrderBy(i => i))
        {
            string u = ea.GetValueOrDefault(id, "<none>"), v = eb.GetValueOrDefault(id, "<none>");
            if (u == v) continue;
            n++;
            Console.WriteLine($"{label}\t{id}\t{u.Replace("\r", "").Replace("\n", "\\n")}\n{label}\t{id}\t=> {v.Replace("\r", "").Replace("\n", "\\n")}");
        }
        if (label == "") Console.WriteLine($"{ea.Count} entries; {n} differ");
        return n;
    }

    static bool Same(MovesetsDsr.DsrTae.Anim x, MovesetsDsr.DsrTae.Anim y)
    {
        var t = new MovesetsDsr.DsrTae(); t.Anims.Add(x); var u = new MovesetsDsr.DsrTae(); u.Anims.Add(y);
        return t.Write().AsSpan().SequenceEqual(u.Write());
    }

    static int Params(string a, string b)
    {
        var pa = GameParams.LoadDsr(a, Program.Paths["smithbox"]); var pb = GameParams.LoadDsr(b, Program.Paths["smithbox"]);
        int cells = 0, rows = 0;
        foreach (var name in pa.Params.Keys.Union(pb.Params.Keys).OrderBy(n => n))
        {
            var x = pa.Params.ContainsKey(name) ? pa[name] : null; var y = pb.Params.ContainsKey(name) ? pb[name] : null;
            if (x == null || y == null) { Console.WriteLine($"{name}\tonly in {(x == null ? "B" : "A")}"); continue; }
            var rx = x.Rows.GroupBy(r => r.ID).ToDictionary(g => g.Key, g => g.First()); var ry = y.Rows.GroupBy(r => r.ID).ToDictionary(g => g.Key, g => g.First());
            foreach (var id in rx.Keys.Except(ry.Keys).OrderBy(i => i)) { Console.WriteLine($"{name}\t{id}\trow removed"); rows++; }
            foreach (var id in ry.Keys.Except(rx.Keys).OrderBy(i => i)) { Console.WriteLine($"{name}\t{id}\trow added"); rows++; }
            foreach (var id in rx.Keys.Intersect(ry.Keys).OrderBy(i => i))
                for (int i = 0; i < rx[id].Cells.Count; i++)
                {
                    string u = Convert.ToString(rx[id].Cells[i].Value, System.Globalization.CultureInfo.InvariantCulture) ?? "";
                    string v = Convert.ToString(ry[id].Cells[i].Value, System.Globalization.CultureInfo.InvariantCulture) ?? "";
                    if (rx[id].Cells[i].Value is byte[] bx && ry[id].Cells[i].Value is byte[] by) { u = Convert.ToHexString(bx); v = Convert.ToHexString(by); }
                    if (u != v) { Console.WriteLine($"{name}\t{id}\t{rx[id].Cells[i].Def.InternalName}\t{u} -> {v}"); cells++; }
                }
        }
        Console.WriteLine($"{rows} rows added/removed, {cells} cells changed");
        return 0;
    }
}
