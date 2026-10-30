using SoulsFormats;

namespace DSCollection.Core.Common;

/// <summary>
/// The entries of a BND4 .sl2 as SoulsFormats reads them, without copying them out of the file buffer.
///
/// <c>BND4.Read(raw)</c> parses the header (<c>BND4.ReadHeader</c>) and then copies each entry's bytes into a new array
/// (<c>BinderFileHeader.ReadFileData</c>: <c>GetBytes(DataOffset, CompressedSize)</c>, decompressed only when the entry is
/// flagged compressed). <see cref="BND4Reader"/> runs the same <c>ReadHeader</c> and stops there. So when every entry is
/// uncompressed and lies inside the buffer, the entry bytes are exactly <c>raw[DataOffset .. DataOffset + CompressedSize]</c>
/// and this class hands out those slices, saving one copy of the whole save per open (8-9 MB for DS2/DS3). Any other case
/// (a compressed or out-of-range entry) goes through <c>BND4.Read</c> itself, so its results and exceptions are unchanged.
/// </summary>
internal static class Bnd4Entries
{
    /// <param name="Name">The entry name as SoulsFormats returns it.</param>
    /// <param name="Bytes">The stored bytes (MD5 + IV + ciphertext for a save entry).</param>
    public readonly record struct Entry(string Name, ReadOnlyMemory<byte> Bytes);

    public static List<Entry> Read(byte[] raw)
    {
        List<BinderFileHeader> headers;
        using (var reader = new BND4Reader(raw))
            headers = reader.Files;
        var list = new List<Entry>(headers.Count);
        foreach (var h in headers)
        {
            if (Binder.IsCompressed(h.Flags) || h.DataOffset < 0 || h.CompressedSize < 0 || h.CompressedSize > int.MaxValue ||
                h.DataOffset + h.CompressedSize > raw.Length)
                return [.. BND4.Read(raw).Files.Select(f => new Entry(f.Name, f.Bytes))];
            list.Add(new Entry(h.Name, raw.AsMemory((int)h.DataOffset, (int)h.CompressedSize)));
        }
        return list;
    }
}
