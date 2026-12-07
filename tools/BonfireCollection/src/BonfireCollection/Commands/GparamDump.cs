using SoulsFormats;

namespace BonfireCollection.Commands;

/// <summary>gparam-dump FILE [FILTER]: a GPARAM (DS3 .gparam.dcx, DS2 .fltparam) as group / param / value ids and
/// values, to map DS2 lighting fields onto DS3's. FILTER keeps groups or params whose name contains it.</summary>
public static class GparamDump
{
    public static int Run(string[] args)
    {
        byte[] raw = File.ReadAllBytes(args[1]);
        var g = GPARAM.Read(DCX.Is(raw) ? DCX.Decompress(raw).ToArray() : raw);
        string? filter = args.Length > 2 ? (args[2] == "*" ? "" : args[2]) : null;   // "*" = every param
        Console.WriteLine($"{Path.GetFileName(args[1])}: game {g.Game}, {g.Groups.Count} groups");
        foreach (var grp in g.Groups)
        {
            bool gm = filter == null || (grp.Name1 ?? "").Contains(filter, StringComparison.OrdinalIgnoreCase) || (grp.Name2 ?? "").Contains(filter, StringComparison.OrdinalIgnoreCase);
            if (filter == null) { Console.WriteLine($"group {grp.Name1} / {grp.Name2}: {grp.Params.Count} params"); continue; }
            foreach (var p in grp.Params)
            {
                if (!gm && !(p.Name1 ?? "").Contains(filter, StringComparison.OrdinalIgnoreCase) && !(p.Name2 ?? "").Contains(filter, StringComparison.OrdinalIgnoreCase)) continue;
                string vals = string.Join(" ", p.Values.Take(6).Select((v, i) => $"[{(p.ValueIDs.Count > i ? p.ValueIDs[i] : -1)}]{Fmt(v)}"));
                Console.WriteLine($"  {grp.Name1}.{p.Name1} ({p.Name2}) {p.Type}: {vals}{(p.Values.Count > 6 ? $" ... ({p.Values.Count})" : "")}");
            }
        }
        return 0;
    }

    static string Fmt(object v) => v switch
    {
        System.Numerics.Vector2 a => $"({a.X:0.###},{a.Y:0.###})",
        System.Numerics.Vector3 a => $"({a.X:0.###},{a.Y:0.###},{a.Z:0.###})",
        System.Numerics.Vector4 a => $"({a.X:0.###},{a.Y:0.###},{a.Z:0.###},{a.W:0.###})",
        System.Drawing.Color c => $"#{c.R:X2}{c.G:X2}{c.B:X2}{c.A:X2}",
        float f => f.ToString("0.###"),
        byte[] b when b.Length == 4 => $"rgba({b[2]},{b[1]},{b[0]},{b[3]})",   // DS2 Byte4 colours are BGRA
        _ => v?.ToString() ?? "null",
    };
}
