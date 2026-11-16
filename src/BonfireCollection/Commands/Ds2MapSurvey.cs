using SoulsFormats;

namespace BonfireCollection.Commands;

/// <summary>ds2-map-survey mAA_BB_00_00 [--data DIR]: what a DS2 map's models are made of, to write the DS2 -> DS3 map
/// piece rules from: FLVER versions, MTDs with their texture parameter names (counts), vertex layouts, TPF formats.</summary>
public static class Ds2MapSurvey
{
    public static int Run(string[] args)
    {
        string map = args[1], data = Ds2Collision.DefaultData;
        for (int i = 2; i < args.Length; i++) if (args[i] == "--data") data = args[++i];
        string mapbhd = Path.Combine(data, "model", "map", $"m{map[1..]}.mapbhd");
        var mtds = new SortedDictionary<string, int>(); var layouts = new SortedDictionary<string, int>(); var versions = new SortedDictionary<string, int>();
        var names = new List<string>();
        foreach (var f in BXF4.Read(mapbhd, Path.ChangeExtension(mapbhd, ".mapbdt")).Files)
        {
            names.Add(Path.GetFileName(f.Name));
            if (!f.Name.Contains(".flv")) continue;
            var fl = FLVER2.Read(DCX.Is(f.Bytes) ? DCX.Decompress(f.Bytes) : f.Bytes);
            versions[$"{fl.Header.Version:X}"] = versions.GetValueOrDefault($"{fl.Header.Version:X}") + 1;
            foreach (var m in fl.Materials)
            {
                string k = Path.GetFileName(m.MTD) + " {" + string.Join(" ", m.Textures.Select(t => t.ParamName)) + "}";
                mtds[k] = mtds.GetValueOrDefault(k) + 1;
            }
            foreach (var bl in fl.BufferLayouts)
            {
                string k = string.Join(" ", bl.Select(x => $"{x.Semantic}{x.Index}:{x.Type}"));
                layouts[k] = layouts.GetValueOrDefault(k) + 1;
            }
        }
        Console.WriteLine($"files: {names.Count} ({string.Join(" ", names.Take(6))} ...); FLVER versions {string.Join(" ", versions.Select(v => $"{v.Key}x{v.Value}"))}");
        Console.WriteLine("materials (mtd {params} x count):"); foreach (var m in mtds.OrderByDescending(x => x.Value)) Console.WriteLine($"  {m.Value,5} {m.Key}");
        Console.WriteLine("layouts:"); foreach (var l in layouts.OrderByDescending(x => x.Value)) Console.WriteLine($"  {l.Value,5} {l.Key}");
        string tbhd = Path.Combine(data, "model", "map", $"t{map[1..]}.tpfbhd");
        var fmt = new SortedDictionary<int, int>(); int texCount = 0; var sample = new List<string>();
        foreach (var f in BXF4.Read(tbhd, Path.ChangeExtension(tbhd, ".tpfbdt")).Files)
            foreach (var t in TPF.Read(DCX.Is(f.Bytes) ? DCX.Decompress(f.Bytes) : f.Bytes).Textures) { fmt[t.Format] = fmt.GetValueOrDefault(t.Format) + 1; texCount++; if (sample.Count < 6) sample.Add($"{t.Name}:{t.Format}"); }
        Console.WriteLine($"textures {texCount}: formats {string.Join(" ", fmt.Select(x => $"{x.Key}x{x.Value}"))}; e.g. {string.Join(" ", sample)}");
        return 0;
    }
}
