namespace BonfireHavok;

/// <summary>hkx-validate DIR: every *.hkx in DIR must read with HKX2 (DS3's typed classes) and write back stable.</summary>
public static class Validate
{
    public static int Run(string dir)
    {
        int ok = 0, bad = 0;
        var classes = new SortedDictionary<string, int>();
        foreach (string path in Directory.GetFiles(dir, "*.hkx", SearchOption.AllDirectories).Order())
        {
            try
            {
                var bytes = File.ReadAllBytes(path);
                var root = Program.Read(bytes);
                var once = Program.Write(root);
                var twice = Program.Write(Program.Read(once));
                if (!once.AsSpan().SequenceEqual(twice)) throw new InvalidDataException("unstable");
                if (root is HKX2.hkRootLevelContainer rlc)
                    foreach (var v in rlc.m_namedVariants) classes[v.m_className] = classes.GetValueOrDefault(v.m_className) + 1;
                ok++;
            }
            catch (Exception e) { bad++; if (bad <= 5) Console.WriteLine($"  {Path.GetFileName(path)}: {e.GetType().Name}: {e.Message}"); }
        }
        Console.WriteLine($"{dir}: {ok} read by HKX2 and stable, {bad} failed; root objects: " + string.Join(", ", classes.Select(c => $"{c.Key} x{c.Value}")));
        return bad > 0 ? 2 : 0;
    }
}
