using HKX2;
using SoulsFormats;

namespace BonfireHavok;

/// <summary>
/// Dark Souls III: Bonfire Collection, Havok side. Built on Smithbox's HKX2 (typed Havok 2014 classes for DS3, with a
/// packfile reader and writer) and Andre.SoulsFormats, kept in its own project so its SoulsFormats build doesn't clash
/// with SoulsFormatsNEXT in the main tools.
///   roundtrip [--data DIR] [--limit N]   Phase 0.2: read + write every DS3 Havok file kind and grade each file:
///       bytes  = written file identical to the original
///       stable = not identical, but re-reading our output and writing again gives the same bytes (lossless model)
///       FAIL   = exception or unstable output
/// </summary>
public static class Program
{
    const string DefaultData = @"C:\Modding\BonfireCollection\data\ds3";

    sealed class Tally { public int Files, Bytes, Stable, Fail; public List<string> Failures = new(); }

    public static int Main(string[] args)
    {
        if (args.Length > 1 && args[0] == "probe-sections") { ProbeSections.Run(args[1]); return 0; }
        if (args.Length > 4 && args[0] == "ds2-chr-havok") return Ds2ChrHavok.Run(args);
        if (args.Length > 1 && args[0] == "probe-census") { ProbeCensus.Run(args[1], args.Length > 2 ? int.Parse(args[2]) : 2); return 0; }
        if (args.Length > 1 && args[0] == "probe-graph") { ProbeGraph.Run(args[1]); return 0; }
        if (args.Length > 3 && args[0] == "collision-check") return CollisionCheck.Run(args);
        if (args.Length > 2 && args[0] == "ds3-objphysics") return Ds3ObjPhysics.Run(args);
        if (args.Length > 0 && args[0] == "obj-box") { ObjBox.Run(args.Length > 1 ? int.Parse(args[1]) : 0); return 0; }
        if (args.Length > 0 && args[0] == "obj-shapes") { ObjShapes.Run(); return 0; }
        if (args.Length > 3 && args[0] == "ds3-navmesh") return Ds3Navmesh.Run(args);
        if (args.Length > 2 && args[0] == "nav-dump") return NavDump.Run(args[1], args[2]);
        if (args.Length > 3 && args[0] == "ds3-collision") return Ds3Collision.Run(args);
        if (args.Length > 1 && args[0] == "chr-behbnd") return ChrBehbnd.Run(args);
        if (args.Length > 1 && args[0] == "chr-ragdoll") return ChrRagdoll.Run(args);
        if (args.Length > 1 && args[0] == "probe-props") { ProbeProps.Run(args[1]); return 0; }
        if (args.Length > 1 && args[0] == "skeleton") { foreach (var p in args[1..]) Skeletons.Print(p); return 0; }
        if (args.Length > 2 && args[0] == "probe-dump") { ProbeDump.Run(args[1], int.Parse(args[2]), args.Length > 3 ? int.Parse(args[3]) : 6); return 0; }
        if (args.Length > 1 && args[0] == "probe-common") { ProbeCommon.Run(args[1]); return 0; }
        if (args.Length > 2 && args[0] == "probe-beh") { ProbeBeh.Run(args[1], args[2]); return 0; }
        if (args.Length > 1 && args[0] == "hkx-validate") return Validate.Run(args[1]);
        if (args.Length > 1 && args[0] == "probe-bnd") { foreach (var p in args[1..]) ProbeBnd.Run(p); return 0; }
        if (args.Length > 0 && args[0] == "probe-links") { ProbeLinks.Run(@"C:\Modding\BonfireCollection\data\ds3"); return 0; }
        if (args.Length > 0 && args[0] == "navmesh-prove") return NavProof.Run(args);
        if (args.Length > 0 && args[0] == "navmesh-check") return NavSurvey.Run(args);
        if (args.Length > 1 && args[0] == "probe-nav") { ProbeNav.Run(args[1], args.Length > 2 ? int.Parse(args[2]) : 2); return 0; }
        if (args.Length > 1 && args[0] == "probe-layers") { ProbeLayers.Run(args[1]); return 0; }
        if (args.Length > 1 && args[0] == "probe-tree") { ProbeTree.Run(args[1], args.Length > 2 ? int.Parse(args[2]) : 3); return 0; }
        if (args.Length > 0 && args[0] == "collision-prove") return CollisionProof.Run(args);
        if (args.Length > 0 && args[0] == "collision-decode") return CollisionSurvey.Run(args);
        if (args.Length > 1 && args[0] == "probe-types") { ProbeTypes.Dump(args[1..]); return 0; }
        if (args.Length > 1 && args[0] == "probe-mirror") { Probe.Mirror(args[1]); return 0; }
        if (args.Length == 0 || args[0] != "roundtrip")
        {
            Console.WriteLine("usage: BonfireHavok roundtrip [--data DIR] [--limit N]");
            return 1;
        }
        string data = DefaultData;
        int limit = int.MaxValue;
        for (int i = 1; i < args.Length; i++)
        {
            if (args[i] == "--data") data = args[++i];
            else if (args[i] == "--limit") limit = int.Parse(args[++i]);
        }

        var tallies = new SortedDictionary<string, Tally>();
        void Check(string kind, string name, Memory<byte> raw)
        {
            if (!tallies.TryGetValue(kind, out var t)) tallies[kind] = t = new Tally();
            if (t.Files >= limit) return;
            t.Files++;
            try
            {
                byte[] bytes = (DCX.Is(raw) ? DCX.Decompress(raw) : raw).ToArray();
                byte[] once = Write(Read(bytes));
                if (once.AsSpan().SequenceEqual(bytes)) { t.Bytes++; return; }
                byte[] twice = Write(Read(once));
                if (twice.AsSpan().SequenceEqual(once)) t.Stable++;
                else Fail(t, $"{name}: unstable ({once.Length} vs {twice.Length} bytes)");
            }
            catch (Exception e) { Fail(t, $"{name}: {e.GetType().Name}: {e.Message}"); if (Environment.GetEnvironmentVariable("HK_TRACE") == "1") Console.WriteLine(e); }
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
                foreach (var f in BND4.Read(nvm).Files) Check("navmesh", Path.GetFileName(f.Name), f.Bytes);
        }

        Console.WriteLine("characters ...");
        foreach (string path in Directory.GetFiles(Path.Combine(data, "chr")).Order())
        {
            string file = Path.GetFileName(path).ToLowerInvariant();
            string? kind = file.Contains(".anibnd") ? "anibnd" : file.Contains(".behbnd") ? "behbnd" : file.Contains(".chrbnd") ? "chrbnd" : null;
            if (kind == null) continue;
            foreach (var f in BND4.Read(path).Files.Where(f => f.Name.EndsWith(".hkx", StringComparison.OrdinalIgnoreCase)))
            {
                string sub = kind == "anibnd" ? (Path.GetFileName(f.Name).StartsWith('a') ? "anibnd anim" : "anibnd skeleton") : kind;
                Check(sub, $"{file}/{Path.GetFileName(f.Name)}", f.Bytes);
            }
        }

        Console.WriteLine("\nkind               files   bytes  stable    FAIL");
        foreach (var (kind, t) in tallies)
        {
            Console.WriteLine($"{kind,-18} {t.Files,6} {t.Bytes,7} {t.Stable,7} {t.Fail,7}");
            foreach (string f in t.Failures.Take(3)) Console.WriteLine($"    {f}");
        }
        return tallies.Values.Any(t => t.Fail > 0) ? 2 : 0;
    }

    static void Fail(Tally t, string why) { t.Fail++; if (t.Failures.Count < 5) t.Failures.Add(why); }

    public static IHavokObject Read(byte[] bytes) =>
        new PackFileDeserializer().Deserialize(new BinaryReaderEx(false, bytes));

    public static byte[] Write(IHavokObject root)
    {
        var w = new BinaryWriterEx(false);
        new PackFileSerializer().Serialize(root, w);
        return w.FinishBytes();
    }
}
