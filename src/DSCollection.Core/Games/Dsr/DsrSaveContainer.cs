using System.Buffers.Binary;
using DSCollection.Core.Common;
using System.Text;
using SoulsFormats;

namespace DSCollection.Core.Games.Dsr;

/// <summary>
/// The raw BND4 container of a DSR save, for the writer: where each encrypted entry sits in the file, and re-encryption of
/// an entry with its ORIGINAL IV so that its size, offset and every other byte of the file stay the same.
///
/// Entry headers (0x20 bytes each from file offset 0x40): +0x08 i64 entry size, +0x10 i32 data offset, +0x14 i32 name
/// offset (UTF-16). Observed on Michael's DRAKS0005.sl2 (11 entries at 0x2C0 + i*0x60030) and checked here against
/// SoulsFormats' own BND4 reader: <see cref="Parse"/> refuses the file unless every slice it finds is byte-identical to the
/// bytes SoulsFormats returns for that entry.
/// Entry encoding (save-dsr.md, 3 sources + every MD5 on the real save): MD5(IV + ciphertext) + IV + AES-128-CBC(plaintext),
/// no padding mode (the plaintext already carries the game's own padding bytes).
/// </summary>
internal sealed class DsrSaveContainer
{
    public sealed record RawEntry(string Name, int Offset, int Size);

    public byte[] Raw { get; }
    public IReadOnlyList<RawEntry> Entries { get; }

    DsrSaveContainer(byte[] raw, List<RawEntry> entries) { Raw = raw; Entries = entries; }

    public RawEntry? Find(string name) => Entries.FirstOrDefault(e => string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Parses the entry table and proves it against SoulsFormats. Throws InvalidDataException when they disagree.</summary>
    public static DsrSaveContainer Parse(byte[] raw)
    {
        if (raw.Length < 0x40 || raw[0] != 'B' || raw[1] != 'N' || raw[2] != 'D' || raw[3] != '4')
            throw new InvalidDataException("not a BND4 container");
        int count = BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(0x0C));
        long headerSize = BinaryPrimitives.ReadInt64LittleEndian(raw.AsSpan(0x20));
        if (count != DsrSaveLayout.EntryCount) throw new InvalidDataException($"{count} entries, a DSR save has {DsrSaveLayout.EntryCount}");
        if (headerSize != 0x20) throw new InvalidDataException($"entry header size 0x{headerSize:X}, expected 0x20");
        var list = new List<RawEntry>();
        for (int i = 0; i < count; i++)
        {
            int h = 0x40 + i * 0x20;
            long size = BinaryPrimitives.ReadInt64LittleEndian(raw.AsSpan(h + 0x08));
            int off = BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(h + 0x10));
            int nameOff = BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(h + 0x14));
            if (size <= 0 || off <= 0 || off + size > raw.Length || nameOff <= 0 || nameOff >= raw.Length)
                throw new InvalidDataException($"entry {i}: offset 0x{off:X} size 0x{size:X} does not fit the file");
            var sb = new StringBuilder();
            for (int p = nameOff; p + 1 < raw.Length; p += 2)
            {
                char c = (char)BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(p));
                if (c == 0) break;
                sb.Append(c);
            }
            list.Add(new RawEntry(sb.ToString(), off, (int)size));
        }
        // Prove the table: SoulsFormats must return exactly these bytes for each entry, in this order (its BND4 header
        // reading; the entry bytes are what BND4.Read would copy out, see Bnd4Entries).
        var files = Bnd4Entries.Read(raw);
        if (files.Count != list.Count) throw new InvalidDataException("SoulsFormats sees a different number of entries");
        for (int i = 0; i < list.Count; i++)
        {
            if (!string.Equals(Path.GetFileName(files[i].Name), list[i].Name, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"entry {i}: name {list[i].Name} vs SoulsFormats {files[i].Name}");
            if (!raw.AsSpan(list[i].Offset, list[i].Size).SequenceEqual(files[i].Bytes.Span))
                throw new InvalidDataException($"entry {list[i].Name}: the bytes at 0x{list[i].Offset:X} are not the bytes SoulsFormats reads");
        }
        return new DsrSaveContainer(raw, list);
    }

    /// <summary>The stored IV of an entry (bytes 16-31).</summary>
    public byte[] Iv(RawEntry e) => Raw.AsSpan(e.Offset + 16, 16).ToArray();

    /// <summary>Encrypts a full plaintext (length prefix + data + the game's padding, as decrypted) with the given IV:
    /// MD5(IV + ciphertext) + IV + ciphertext. Same size as the original entry when the plaintext is.</summary>
    public static byte[] Encrypt(byte[] plain, byte[] iv)
    {
        if (plain.Length % 16 != 0) throw new InvalidDataException($"plaintext of {plain.Length} bytes is not whole AES blocks");
        return Sl2Crypto.Encrypt(plain, iv, DsrSaveCrypto.KeySpan);
    }
}

/// <summary>
/// Byte-level write log over one decrypted entry: every write is recorded with a label, so that after building the new
/// plaintext the writer can prove that every changed byte lies inside a recorded write (and nothing else moved).
/// The DSR writer never inserts or removes bytes: every field it edits has a fixed size.
/// </summary>
internal sealed class DsrByteEditor
{
    readonly byte[] _orig;
    public byte[] Data { get; }
    readonly List<(int At, int Len, string What)> _writes = [];
    public IReadOnlyList<(int At, int Len, string What)> Writes => _writes;

    public DsrByteEditor(byte[] original) { _orig = original; Data = (byte[])original.Clone(); }

    public void Bytes(int at, ReadOnlySpan<byte> value, string what)
    {
        if (at < 4 || at + value.Length > _orig.Length) throw new InvalidOperationException($"write {what} at 0x{at:X} is outside the entry data");
        value.CopyTo(Data.AsSpan(at));
        _writes.Add((at, value.Length, what));
    }

    public void U32(int at, uint v, string what) { Span<byte> b = stackalloc byte[4]; BinaryPrimitives.WriteUInt32LittleEndian(b, v); Bytes(at, b, what); }
    public void I32(int at, int v, string what) => U32(at, unchecked((uint)v), what);
    public void U64(int at, ulong v, string what) { Span<byte> b = stackalloc byte[8]; BinaryPrimitives.WriteUInt64LittleEndian(b, v); Bytes(at, b, what); }
    public void U8(int at, byte v, string what) => Bytes(at, [v], what);

    public uint ReadU32(int at) => BinaryPrimitives.ReadUInt32LittleEndian(Data.AsSpan(at));
    public int ReadI32(int at) => BinaryPrimitives.ReadInt32LittleEndian(Data.AsSpan(at));

    public bool Changed => !Data.AsSpan().SequenceEqual(_orig);

    /// <summary>Number of bytes that differ from the original, and those outside every recorded write (must be 0).</summary>
    public (int Changed, int Unexplained, int FirstUnexplained) Diff()
    {
        var covered = new bool[_orig.Length];
        foreach (var (at, len, _) in _writes) for (int i = at; i < at + len; i++) covered[i] = true;
        int changed = 0, unexplained = 0, first = -1;
        for (int i = 0; i < _orig.Length; i++)
        {
            if (_orig[i] == Data[i]) continue;
            changed++;
            if (!covered[i]) { unexplained++; if (first < 0) first = i; }
        }
        return (changed, unexplained, first);
    }

    /// <summary>Labels of the writes that changed at least one byte, in order, without repeats.</summary>
    public IReadOnlyList<string> EffectiveFields()
    {
        var list = new List<string>();
        foreach (var (at, len, what) in _writes)
            if (!_orig.AsSpan(at, len).SequenceEqual(Data.AsSpan(at, len)) && !list.Contains(what)) list.Add(what);
        return list;
    }
}
