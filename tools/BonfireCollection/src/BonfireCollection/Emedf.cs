using System.Text.Json;

namespace BonfireCollection;

/// <summary>
/// EMEVD instruction definitions (DarkScript3's emedf JSON, tools\emedf\{ds1,ds3}-common.emedf.json): every
/// instruction's bank ("main class" index), id, name and typed arguments. Types: 0 u8, 1 u16, 2 u32, 3 s8, 4 s16,
/// 5 s32, 6 f32, 8 string (DarkScript3's numbering).
/// </summary>
public sealed class Emedf
{
    public sealed record Arg(string Name, int Type, string? Enum);
    public sealed record Instr(int Bank, int Id, string Name, string Class, List<Arg> Args);

    public readonly Dictionary<(int Bank, int Id), Instr> ByKey = new();

    public Emedf(string game)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(@"C:\Modding\BonfireCollection\tools\emedf", $"{game}-common.emedf.json")),
            new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        foreach (var cls in doc.RootElement.GetProperty("main_classes").EnumerateArray())
        {
            int bank = cls.GetProperty("index").GetInt32();
            string cname = cls.GetProperty("name").GetString() ?? "";
            foreach (var ins in cls.GetProperty("instrs").EnumerateArray())
            {
                var args = ins.TryGetProperty("args", out var a) ? a.EnumerateArray().Select(x => new Arg(
                    x.GetProperty("name").GetString() ?? "", x.GetProperty("type").GetInt32(),
                    x.TryGetProperty("enum_name", out var e) ? e.GetString() : null)).ToList() : new();
                ByKey[(bank, ins.GetProperty("index").GetInt32())] = new Instr(bank, ins.GetProperty("index").GetInt32(), ins.GetProperty("name").GetString() ?? "", cname, args);
            }
        }
    }

    public static int Size(int type) => type switch { 0 or 3 => 1, 1 or 4 => 2, 2 or 5 or 6 => 4, _ => 4 };

    /// <summary>Argument byte offsets with natural alignment (each argument aligned to its own size).</summary>
    public static int[] Offsets(Instr i)
    {
        var o = new int[i.Args.Count]; int pos = 0;
        for (int k = 0; k < i.Args.Count; k++) { int s = Size(i.Args[k].Type); pos = (pos + s - 1) / s * s; o[k] = pos; pos += s; }
        return o;
    }
}
