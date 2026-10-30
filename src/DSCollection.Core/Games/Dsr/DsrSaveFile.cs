using System.Buffers.Binary;
using DSCollection.Core.Common;
using SoulsFormats;

namespace DSCollection.Core.Games.Dsr;

/// <summary>
/// A Dark Souls Remastered save (DRAKS0005.sl2) opened read-only and decrypted in memory. The file is opened with
/// FileAccess.Read and never written. Entries keep their 4-byte length prefix (see <see cref="DsrSaveLayout"/>).
/// The container is read with SoulsFormats' BND4 reader; if that fails on a file of exactly the published DSR size,
/// the fixed geometry from pawREP's unpacker / DSRSave (entry i at 0x2C0 + i * 0x60030) is used instead.
/// </summary>
public sealed class DsrSaveFile
{
    readonly Dictionary<string, byte[]> _entries;

    public string Path { get; }
    /// <summary>Container-level problems (bad MD5, impossible length prefix, fallback geometry used).</summary>
    public IReadOnlyList<string> Problems { get; }
    public IReadOnlyCollection<string> EntryNames => _entries.Keys;

    DsrSaveFile(string path, Dictionary<string, byte[]> entries, List<string> problems)
    {
        Path = path;
        _entries = entries;
        Problems = problems;
    }

    /// <summary>The decrypted entry (length prefix included), or null.</summary>
    public byte[]? Entry(string name) => _entries.GetValueOrDefault(name);

    /// <summary>Decrypted character entry of load-menu slot 1..10 (USER_DATA000..009). Pass it to <see cref="DsrEventFlags.IsFlagSet"/>.</summary>
    public byte[]? Character(int slot) => Entry(DsrSaveLayout.CharacterEntry(slot));

    /// <summary>Decrypted load-menu entry (USER_DATA010).</summary>
    public byte[]? Menu => Entry(DsrSaveLayout.MenuEntry);

    /// <summary>Opens and decrypts a DSR save. Read-only.</summary>
    public static DsrSaveFile Open(string path)
    {
        return Parse(Sl2Io.ReadAllShared(path), path);
    }

    /// <summary>Decrypts an in-memory copy of a DSR save.</summary>
    public static DsrSaveFile Parse(byte[] raw, string path = "")
    {
        Sl2Io.RequireBnd4(raw, path);
        var problems = new List<string>();
        List<(string Name, ReadOnlyMemory<byte> Bytes)> files;
        try
        {
            files = [.. Bnd4Entries.Read(raw).Select(f => (f.Name, f.Bytes))];
        }
        catch (Exception ex) when (raw.Length == DsrSaveLayout.FileSize)
        {
            problems.Add($"SoulsFormats could not read the BND4 header ({ex.Message}); used the fixed DSR geometry 0x2C0 + i*0x60030 instead");
            files = [];
            for (int i = 0; i < DsrSaveLayout.EntryCount; i++)
                files.Add((DsrSaveLayout.EntryName(i), raw.AsMemory(DsrSaveLayout.FirstEntryDataOffset + i * DsrSaveLayout.EntryStride, DsrSaveLayout.EntryStride)));
        }

        if (files.Count != DsrSaveLayout.EntryCount)
            problems.Add($"{files.Count} entries; a DSR save has {DsrSaveLayout.EntryCount} (is this really DRAKS0005.sl2?)");
        if (raw.Length >= 32 && raw.AsSpan(24, 8).IndexOfAnyExcept((byte)0) >= 0)
            problems.Add("BND4 version field is not all zero (sl2-analyzer tells DSR from PtDE by an all-zero version)");

        var entries = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        // MD5 and AES of every entry at once (in parallel); the loop below reports in file order, as before.
        var decrypted = Sl2Crypto.HashAndDecryptAll(files.Select(f => f.Bytes).ToList(), DsrSaveCrypto.KeySpan);
        for (int i = 0; i < files.Count; i++)
        {
            var (name, encMem) = files[i];
            var enc = encMem.Span;
            string n = System.IO.Path.GetFileName(name);
            if (enc.Length < 48 || (enc.Length - 32) % 16 != 0) { problems.Add($"{n}: {enc.Length} bytes is not MD5 + IV + AES blocks"); continue; }
            if (enc.Length != DsrSaveLayout.EntryStride) problems.Add($"{n}: entry is {enc.Length:X} bytes, expected 0x{DsrSaveLayout.EntryStride:X}");
            if (!decrypted[i].HashOk) problems.Add($"{n}: stored MD5 does not match MD5(IV + ciphertext)");
            byte[] plain = decrypted[i].Plain!;
            int len = DsrSaveCrypto.DataLength(plain);
            if (len <= 0 || len > plain.Length - 4)
                problems.Add($"{n}: length prefix {len} does not fit {plain.Length} bytes (wrong key, or not a DSR save?)");
            else if (len != DsrSaveLayout.ExpectedDataLength)
                problems.Add($"{n}: length prefix 0x{len:X}, expected 0x{DsrSaveLayout.ExpectedDataLength:X}");
            entries[n] = plain;
        }
        if (!entries.ContainsKey(DsrSaveLayout.CharacterEntry(1)))
            throw new InvalidDataException($"{path}: no {DsrSaveLayout.CharacterEntry(1)}; not a DSR save");
        return new DsrSaveFile(path, entries, problems);
    }

    internal static uint U32(byte[] b, int at) => at >= 0 && at + 4 <= b.Length ? BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(at)) : 0u;
}
