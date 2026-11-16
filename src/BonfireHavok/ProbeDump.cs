using System.Collections;
using HKX2;
namespace BonfireHavok;
/// <summary>probe-dump BND FILEID [depth]: generic field dump of one hkx in a binder.</summary>
public static class ProbeDump
{
    public static void Run(string bnd, int id, int maxDepth)
    {
        var f = SoulsFormats.BND4.Read(bnd).Files.First(x => x.ID == id);
        var root = Program.Read(f.Bytes.ToArray());
        var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
        void Dump(object? o, string indent, int depth)
        {
            if (o is null) { Console.WriteLine(indent + "null"); return; }
            if (o is IHavokObject)
            {
                if (!seen.Add(o)) { Console.WriteLine($"{indent}<{o.GetType().Name} (seen)>"); return; }
                Console.WriteLine($"{indent}{o.GetType().Name}");
                if (depth >= maxDepth) return;
                foreach (var fi in o.GetType().GetFields())
                {
                    var v = fi.GetValue(o);
                    if (v is IHavokObject || (v is IList l && l.Count > 0 && l[0] is IHavokObject)) { Console.WriteLine($"{indent}  .{fi.Name}:"); if (v is IList ll) { int i = 0; foreach (var x in ll) { if (i++ >= 6) { Console.WriteLine($"{indent}    ... {ll.Count} items"); break; } Dump(x, indent + "    ", depth + 1); } } else Dump(v, indent + "    ", depth + 1); }
                    else if (v is IList l2 && v is not string) Console.WriteLine($"{indent}  .{fi.Name} = [{l2.Count}] {string.Join(",", l2.Cast<object>().Take(12))}");
                    else Console.WriteLine($"{indent}  .{fi.Name} = {v}");
                }
            }
            else Console.WriteLine(indent + o);
        }
        Dump(root, "", 0);
    }
}
