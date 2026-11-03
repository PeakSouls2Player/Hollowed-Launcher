using SoulsFormats;
using System.Numerics;
using System.Text.Json;

static class Probe
{
    public static Dictionary<string, string> Aliases(string file)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(file)) return d;
        foreach (var e in JsonDocument.Parse(File.ReadAllText(file)).RootElement.EnumerateArray())
            d.TryAdd(e.GetProperty("ID").GetString()!, e.GetProperty("Name").GetString()!);
        return d;
    }

    static string Near(IEnumerable<(string Model, Vector3 Pos, Vector3 Rot, Vector3 Scale)> objs, Vector3 at, Dictionary<string, string> names, Func<string, string?> file) =>
        string.Join(" | ", objs.Select(o => (o, d: Vector3.Distance(o.Pos, at))).Where(x => x.d < 2.5f).OrderBy(x => x.d).Take(5)
            .Select(x =>
            {
                string geo = "";
                if (Geo.BoundsOf(file(x.o.Model)) is var (min, max))
                {
                    var p = Geo.Local(at + new Vector3(0, 0.45f, 0), Geo.Placement(x.o.Pos, x.o.Rot, x.o.Scale));
                    var s = max - min;
                    geo = $" [{s.X:0.0}x{s.Y:0.0}x{s.Z:0.0} hip({p.X:0.00},{p.Y:0.00},{p.Z:0.00}) in({min.X:0.0}..{max.X:0.0},{min.Y:0.0}..{max.Y:0.0},{min.Z:0.0}..{max.Z:0.0})]";
                }
                return $"{x.o.Model}@{x.d:0.00}{(names.TryGetValue(x.o.Model, out var n) && n.Length > 0 ? " " + n : "")}{geo}";
            }));

    public static void Dsr(string dir, string aliases)
    {
        var names = Aliases(Path.Combine(aliases, "DS1R", "Assets.json"));
        foreach (var path in Directory.GetFiles(Path.Combine(dir, "map", "MapStudio"), "*.msb"))
        {
            MSB1 msb; try { msb = MSB1.Read(path); } catch (Exception ex) { Console.Error.WriteLine(path + ": " + ex.Message); continue; }
            var objs = msb.Parts.Objects.Select(o => (o.ModelName, o.Position, o.Rotation, o.Scale)).ToList();
            foreach (var e in msb.Parts.Enemies)
            {
                if (e.TalkID <= 0) continue;
                Console.WriteLine($"dsr\t{Path.GetFileNameWithoutExtension(path)}\t{e.Name}\t{e.ModelName}\ttalk {e.TalkID}\tinit {e.CharaInitID}\tanim {e.InitAnimID}\tent {e.EntityID}\t{Near(objs, e.Position, names, m => Path.Combine(dir, "obj", m + ".objbnd.dcx"))}");
            }
        }
    }

    public static void Ds3(string dir, string aliases)
    {
        var names = Aliases(Path.Combine(aliases, "DS3", "Assets.json"));
        foreach (var (k, v) in Aliases(Path.Combine(aliases, "DS3", "MapPieces.json"))) names.TryAdd(k, v);
        foreach (var path in Directory.GetFiles(Path.Combine(dir, "map", "mapstudio"), "*.msb.dcx"))
        {
            MSB3 msb; try { msb = MSB3.Read(path); } catch (Exception ex) { Console.Error.WriteLine(path + ": " + ex.Message); continue; }
            var objs = msb.Parts.Objects.Select(o => (o.ModelName, o.Position, o.Rotation, o.Scale)).ToList();
            foreach (var e in msb.Parts.Enemies)
            {
                if (e.TalkID <= 0) continue;
                Console.WriteLine($"ds3\t{Path.GetFileName(path)[..12]}\t{e.Name}\t{e.ModelName}\ttalk {e.TalkID}\tinit {e.CharaInitID}\tanim {e.BackupEventAnimID} {e.UnkT78}\tent {e.EntityID}\t{Near(objs, e.Position, names, m => Path.Combine(dir, "obj", m + ".objbnd.dcx"))}");
            }
        }
    }
}

static class EmevdProbe
{
    public static void Run(string file, int[] entities)
    {
        var e = EMEVD.Read(file);
        foreach (var ev in e.Events)
            foreach (var ins in ev.Instructions)
            {
                var a = ins.ArgData;
                var ints = Enumerable.Range(0, a.Length / 4).Select(i => BitConverter.ToInt32(a, i * 4)).ToArray();
                if (ints.Any(entities.Contains))
                    Console.WriteLine($"ev {ev.ID}\t{ins.Bank}[{ins.ID}]\t{string.Join(" ", ints)}");
            }
    }
}

static class EmevdDump
{
    public static void Run(string file, long[] events)
    {
        var e = EMEVD.Read(file);
        foreach (var ev in e.Events.Where(v => events.Contains(v.ID)))
        {
            Console.WriteLine($"== {ev.ID} params: {string.Join(" ", ev.Parameters.Select(p => $"[i{p.InstructionIndex} t{p.TargetStartByte} s{p.SourceStartByte} n{p.ByteCount}]"))}");
            for (int k = 0; k < ev.Instructions.Count; k++)
            {
                var ins = ev.Instructions[k];
                var a = ins.ArgData;
                Console.WriteLine($"  {k}\t{ins.Bank}[{ins.ID}]\t{string.Join(" ", Enumerable.Range(0, a.Length / 4).Select(i => BitConverter.ToInt32(a, i * 4)))}");
            }
        }
    }
}

static class BndList
{
    public static void Run(string file)
    {
        IBinder b = BND4.Is(file) ? BND4.Read(file) : BND3.Read(file);
        foreach (var f in b.Files.Take(40)) Console.WriteLine($"{f.ID}\t{f.Name}\t{f.Bytes.Length}");
        Console.WriteLine($"... {b.Files.Count} files");
    }
}
