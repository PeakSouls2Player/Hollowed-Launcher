using Lordran.Tools.Formats.Havok;
using SoulsFormats;

namespace BonfireCollection.Commands;

/// <summary>
/// hkx-roundtrip [--data DIR] [--limit N] [--out FILE]
/// Phase 0.2: every DS3 Havok file kind is read into an object graph and written back with the DS2-proven 2014
/// packfile writer (template = the file itself). Each file is graded: "bytes" (identical), "graph" (output re-reads
/// to the same object graph) or FAIL. Prints a per-kind summary and the first failures only.
/// </summary>
public static class HkxRoundTrip
{
    sealed class Tally { public int Files, Bytes, Graph, Fail; public List<string> Failures = new(); }

    public static int Run(string[] args)
    {
        string data = Program.DataDir, outFile = Path.Combine(Program.DataDir, "survey", "hkx-roundtrip.tsv");
        int limit = int.MaxValue;
        for (int i = 1; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--data": data = args[++i]; break;
                case "--limit": limit = int.Parse(args[++i]); break;
                case "--out": outFile = args[++i]; break;
                case "--rebuild-classdb": break;
                default: Console.Error.WriteLine($"unknown option {args[i]}"); return 1;
            }
        }

        var db = HkClassDb.Load(args.Contains("--rebuild-classdb"));
        Console.WriteLine($"class index: {db.Count} classes");
        var missingAll = new SortedDictionary<string, int>();
        var tallies = new SortedDictionary<string, Tally>();
        void Check(string kind, string name, byte[] bytes)
        {
            if (!tallies.TryGetValue(kind, out var t)) tallies[kind] = t = new Tally();
            if (t.Files >= limit) return;
            t.Files++;
            try
            {
                if (DCX.Is(bytes)) bytes = DCX.Decompress(bytes);
                var pf = new HkPackfile(bytes);
                var missing = db.Complete(pf);
                foreach (string m in missing) missingAll[m] = missingAll.GetValueOrDefault(m) + 1;
                var root = pf.ReadRoot();
                byte[] written = new HkPackWriter(pf).Write(root);
                if (written.AsSpan().SequenceEqual(bytes)) { t.Bytes++; return; }
                string? diff = Diff(root, new HkPackfile(written).ReadRoot(), "root");
                if (diff == null) t.Graph++;
                else { t.Fail++; if (t.Failures.Count < 5) t.Failures.Add($"{name}: {diff}"); }
            }
            catch (Exception e)
            {
                t.Fail++;
                if (t.Failures.Count < 5) t.Failures.Add($"{name}: {e.GetType().Name}: {e.Message}");
            }
        }

        Console.WriteLine("maps ...");
        foreach (string mapDir in Directory.GetDirectories(Path.Combine(data, "map"), "m??_??_??_??"))
        {
            string map = Path.GetFileName(mapDir);
            foreach (var (prefix, kind) in new[] { ("h", "collision hi"), ("l", "collision lo") })
            {
                string bhd = Path.Combine(mapDir, $"{prefix}{map[1..]}.hkxbhd");
                if (File.Exists(bhd))
                    foreach (var f in BXF4.Read(bhd, Path.ChangeExtension(bhd, ".hkxbdt")).Files) Check(kind, f.Name, f.Bytes);
            }
            string nvm = Path.Combine(mapDir, $"{map}.nvmhktbnd.dcx");
            if (File.Exists(nvm))
                foreach (var f in BND4.Read(nvm).Files) Check("navmesh", f.Name, f.Bytes);
        }

        Console.WriteLine("characters ...");
        foreach (string path in Directory.GetFiles(Path.Combine(data, "chr")).Order())
        {
            string name = Path.GetFileName(path).ToLowerInvariant();
            string? kind = name.Contains(".anibnd") ? "anibnd" : name.Contains(".behbnd") ? "behbnd" : name.Contains(".chrbnd") ? "chrbnd" : null;
            if (kind == null) continue;
            foreach (var f in BND4.Read(path).Files.Where(f => f.Name.Contains(".hkx", StringComparison.OrdinalIgnoreCase)))
            {
                string sub = kind == "anibnd" ? (Path.GetFileName(f.Name).StartsWith('a') ? "anibnd anim" : "anibnd skeleton") : kind;
                Check(sub, $"{name}/{Path.GetFileName(f.Name)}", f.Bytes);
            }
        }

        using var w = new StreamWriter(outFile);
        w.WriteLine("kind\tfiles\tbytes\tgraph\tfail\tfirstFailures");
        Console.WriteLine("\nkind               files   bytes   graph    FAIL");
        foreach (var (kind, t) in tallies)
        {
            Console.WriteLine($"{kind,-18} {t.Files,6} {t.Bytes,7} {t.Graph,7} {t.Fail,7}");
            foreach (string f in t.Failures.Take(2)) Console.WriteLine($"    {f}");
            w.WriteLine($"{kind}\t{t.Files}\t{t.Bytes}\t{t.Graph}\t{t.Fail}\t{string.Join(" | ", t.Failures)}");
        }
        if (missingAll.Count > 0)
            Console.WriteLine($"\nclasses with no reflection anywhere ({missingAll.Count}): " + string.Join(", ", missingAll.Take(25).Select(m => $"{m.Key} x{m.Value}")));
        return tallies.Values.Any(t => t.Fail > 0) ? 2 : 0;
    }

    /// <summary>First difference between two object graphs, or null. Shared objects are visited once.</summary>
    static string? Diff(object? a, object? b, string path, HashSet<object>? seen = null)
    {
        seen ??= new HashSet<object>(ReferenceEqualityComparer.Instance);
        switch (a)
        {
            case null: return b == null ? null : $"{path}: null vs {b}";
            case HkPObj oa:
                if (b is not HkPObj ob) return $"{path}: object vs {b?.GetType().Name}";
                if (!seen.Add(oa)) return null;
                if (oa.Class != ob.Class) return $"{path}: class {oa.Class} vs {ob.Class}";
                foreach (var (k, v) in oa.Fields)
                    if (Diff(v, ob[k], $"{path}.{k}", seen) is string d) return d;
                return oa.Fields.Count == ob.Fields.Count ? null : $"{path}: field count";
            case List<object?> la:
                if (b is not List<object?> lb || la.Count != lb.Count) return $"{path}: list length";
                for (int i = 0; i < la.Count; i++)
                    if (Diff(la[i], lb[i], $"{path}[{i}]", seen) is string d) return d;
                return null;
            case float[] fa:
                return b is float[] fb && fa.AsSpan().SequenceEqual(fb) ? null : $"{path}: vector";
            case byte[] ba:
                return b is byte[] bb && ba.AsSpan().SequenceEqual(bb) ? null : $"{path}: bytes";
            case HkPRaw:
                return b is HkPRaw ? null : $"{path}: raw pointer";
            default:
                return Equals(a, b) ? null : $"{path}: {a} vs {b}";
        }
    }
}
