using System.Xml;

namespace BonfireCollection;

/// <summary>
/// TAE event layouts from Smithbox's templates (Assets\TAE\TAE.Template.{game}.xml: &lt;event id name&gt; holding typed
/// parameters s8/u8/s16/u16/s32/u32/s64/f32/b, packed in order, little-endian). Read and write parameters by name.
/// </summary>
public sealed class TaeSchema
{
    public const string TemplateDir = @"C:\Modding\BonfireCollection\tools\smithbox\Assets\TAE";

    public sealed record Param(string Type, string Name, int Offset, int Size);
    public sealed record EventType(int Id, string Name, List<Param> Params)
    {
        public int Size => Params.Count == 0 ? 0 : Params[^1].Offset + Params[^1].Size;
        public Param? this[string name] => Params.FirstOrDefault(p => p.Name == name);
    }

    public readonly Dictionary<int, EventType> Events = new();
    public readonly string Game;

    public TaeSchema(string game)
    {
        Game = game;
        var xml = new XmlDocument();
        xml.Load(Path.Combine(TemplateDir, $"TAE.Template.{game}.xml"));
        foreach (XmlElement e in xml.DocumentElement!.SelectNodes("event")!)
        {
            int offset = 0;
            var ps = new List<Param>();
            foreach (XmlNode n in e.ChildNodes)
            {
                if (n is not XmlElement p) continue;
                int size = p.LocalName switch { "s8" or "u8" or "b" => 1, "s16" or "u16" => 2, "s32" or "u32" or "f32" => 4, "s64" => 8, _ => throw new InvalidDataException($"param type {p.LocalName}") };
                ps.Add(new Param(p.LocalName, p.GetAttribute("name"), offset, size));
                offset += size;
            }
            Events[int.Parse(e.GetAttribute("id"))] = new EventType(int.Parse(e.GetAttribute("id")), e.GetAttribute("name"), ps);
        }
    }

    /// <summary>A parameter past the end of the stored bytes reads as 0 (some events store fewer bytes than the
    /// template lists).</summary>
    public static double Get(byte[] b, Param p) => p.Offset + p.Size > b.Length ? 0 : p.Type switch
    {
        "s8" => (sbyte)b[p.Offset], "u8" or "b" => b[p.Offset],
        "s16" => BitConverter.ToInt16(b, p.Offset), "u16" => BitConverter.ToUInt16(b, p.Offset),
        "s32" => BitConverter.ToInt32(b, p.Offset), "u32" => BitConverter.ToUInt32(b, p.Offset),
        "s64" => BitConverter.ToInt64(b, p.Offset), "f32" => BitConverter.ToSingle(b, p.Offset),
        _ => 0,
    };

    public static void Set(byte[] b, Param p, double v)
    {
        switch (p.Type)
        {
            case "s8": b[p.Offset] = (byte)(sbyte)v; break;
            case "u8": case "b": b[p.Offset] = (byte)v; break;
            case "s16": BitConverter.TryWriteBytes(b.AsSpan(p.Offset), (short)v); break;
            case "u16": BitConverter.TryWriteBytes(b.AsSpan(p.Offset), (ushort)v); break;
            case "s32": BitConverter.TryWriteBytes(b.AsSpan(p.Offset), (int)v); break;
            case "u32": BitConverter.TryWriteBytes(b.AsSpan(p.Offset), (uint)v); break;
            case "s64": BitConverter.TryWriteBytes(b.AsSpan(p.Offset), (long)v); break;
            case "f32": BitConverter.TryWriteBytes(b.AsSpan(p.Offset), (float)v); break;
        }
    }
}
