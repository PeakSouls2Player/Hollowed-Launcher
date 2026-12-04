using SoulsFormats;

namespace GearPort;

/// <summary>
/// dsr-param-graft A B OUT PARAM:FROM[-TO] [...] (2026-12-03, queue dsr-preacher): DSR GameParam A with the rows FROM..TO of
/// PARAM taken from GameParam B (cells copied when A has the row, the row added when only B has it, removed when only A has
/// it), written to OUT. Params not named are written back untouched (their file bytes kept). For staging one item's rows on
/// top of whichever live GameParam is current. A and B are only read.
/// </summary>
public static class ParamGraft
{
    public static int Run(string[] args)
    {
        var pos = Program.WithoutOptions(args);
        if (pos.Length < 5) { Console.Error.WriteLine("dsr-param-graft A B OUT PARAM:FROM[-TO] ..."); return 1; }
        string a = pos[1], b = pos[2], outPath = pos[3];
        if (Path.GetFullPath(outPath).Equals(Path.GetFullPath(a), StringComparison.OrdinalIgnoreCase)) { Console.Error.WriteLine("OUT must not be A"); return 1; }
        var A = GameParams.LoadDsr(a, Program.Paths["smithbox"]);
        var B = GameParams.LoadDsr(b, Program.Paths["smithbox"]);
        var changed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var spec in pos[4..])
        {
            var (name, range) = (spec.Split(':')[0], spec.Split(':')[1]);
            int from = int.Parse(range.Split('-')[0]), to = range.Contains('-') ? int.Parse(range.Split('-')[1]) : from;
            PARAM pa = A[name], pb = B[name];
            int copied = 0, added = 0, removed = 0;
            foreach (var rb in pb.Rows.Where(r => r.ID >= from && r.ID <= to).ToList())
            {
                var ra = pa[rb.ID];
                if (ra == null) { pa.Rows.Add(Cells.Clone(pa, rb, rb.ID, rb.Name ?? "")); added++; continue; }
                foreach (var c in ra.Cells) c.Value = rb[c.Def.InternalName]!.Value;
                ra.Name = rb.Name; copied++;
            }
            foreach (var ra in pa.Rows.Where(r => r.ID >= from && r.ID <= to && pb[r.ID] == null).ToList()) { pa.Rows.Remove(ra); removed++; }
            pa.Rows.Sort((x, y) => x.ID.CompareTo(y.ID));
            changed.Add(name);
            Console.WriteLine($"{name} {from}-{to}: {copied} rows copied, {added} added, {removed} removed");
        }
        var bnd = BND3.Read(a);
        foreach (var f in bnd.Files)
        {
            string n = Path.GetFileNameWithoutExtension(f.Name.Replace('\\', '/'));
            if (changed.Contains(n)) f.Bytes = A[n].Write();
        }
        bnd.Write(outPath);
        return 0;
    }
}
