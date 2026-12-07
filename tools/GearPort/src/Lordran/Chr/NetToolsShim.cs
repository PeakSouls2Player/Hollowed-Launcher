// GearPort shim for the one Echoes of Lordran helper the vendored NmbRuntimeCheck.Run calls (Commands/NetTools.cs NmbOf,
// which there goes through MorphemeTools.LoadFiles): the NMB of a .nmb file or of an anibnd (.dcx or plain BND4).
using SoulsFormats;

namespace Lordran.Tools.Commands;

public static class NetTools
{
    /// <summary>The .nmb bytes of <paramref name="path"/>: the file itself, or the first .nmb of an anibnd.</summary>
    public static byte[] NmbOf(string path)
    {
        byte[] raw = File.ReadAllBytes(path);
        if (path.EndsWith(".nmb", StringComparison.OrdinalIgnoreCase)) return raw;
        if (DCX.Is(raw)) raw = DCX.Decompress(raw);
        return BND4.Read(raw).Files.First(f => f.Name.EndsWith(".nmb", StringComparison.OrdinalIgnoreCase)).Bytes;
    }
}
