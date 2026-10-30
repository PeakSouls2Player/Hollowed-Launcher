namespace DSCollection.Core.Common;

/// <summary>File helpers shared by the three games' save readers and writers.</summary>
internal static class Sl2Io
{
    /// <summary>Reads a whole save read-only, allowing the game (or another tool) to keep it open for writing or deleting.
    /// The file is never written through this handle.</summary>
    public static byte[] ReadAllShared(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var raw = new byte[fs.Length];
        fs.ReadExactly(raw);
        return raw;
    }

    /// <summary>True when the buffer starts with the BND4 magic.</summary>
    public static bool IsBnd4(ReadOnlySpan<byte> raw) => raw.Length >= 4 && raw[0] == 'B' && raw[1] == 'N' && raw[2] == 'D' && raw[3] == '4';

    /// <summary>Throws the readers' common InvalidDataException when <paramref name="raw"/> is not a BND4 container.</summary>
    public static void RequireBnd4(ReadOnlySpan<byte> raw, string path)
    {
        if (!IsBnd4(raw)) throw new InvalidDataException($"{path}: not a BND4 .sl2 container");
    }
}
