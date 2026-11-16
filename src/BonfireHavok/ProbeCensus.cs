using HKX2;
using SoulsFormats;
namespace BonfireHavok;
/// <summary>probe-census HKXBHD [N]: object counts by type (and where each shape hangs) for the first N files of a
/// collision archive, to see what a written file carries besides our bodies.</summary>
public static class ProbeCensus
{
    public static void Run(string bhd, int n)
    {
        foreach (var f in BXF4.Read(bhd, Path.ChangeExtension(bhd, ".hkxbdt")).Files.Take(n))
        {
            var bytes = (DCX.Is(f.Bytes) ? DCX.Decompress(f.Bytes) : f.Bytes).ToArray();
            var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
            var counts = new SortedDictionary<string, int>();
            var shapes = new List<string>();
            void Walk(object o, string path)
            {
                if (o == null || !seen.Add(o)) return;
                string t = o.GetType().Name;
                counts[t] = counts.GetValueOrDefault(t) + 1;
                if (o is hknpShape) shapes.Add($"{path} {t}");
                if (o is hkcdSimdTree st) shapes.Add($"{path} simdTree nodes {st.m_nodes.Count}: " + string.Join(" | ", st.m_nodes.Select(nd =>
                    string.Join(";", nd.GetType().GetFields().Select(fi => fi.Name + "=" + (fi.GetValue(nd) is System.Collections.IEnumerable e && fi.GetValue(nd) is not string ? string.Join(",", e.Cast<object>()) : fi.GetValue(nd)))))));
                foreach (var fi in o.GetType().GetFields())
                {
                    var v = fi.GetValue(o);
                    if (v is IHavokObject) Walk(v, path + "." + fi.Name);
                    else if (v is System.Collections.IEnumerable e && v is not string) { int i = 0; foreach (var x in e) { if (x is IHavokObject) Walk(x, $"{path}.{fi.Name}[{i}]"); i++; } }
                }
            }
            Walk(Program.Read(bytes), "root");
            Console.WriteLine($"{f.Name}: {bytes.Length:N0} bytes; " + string.Join(", ", counts.Select(c => $"{c.Key} x{c.Value}")));
            foreach (var s in shapes.Take(8)) Console.WriteLine("  " + s);
        }
    }
}
