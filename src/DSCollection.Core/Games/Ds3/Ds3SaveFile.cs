using DSCollection.Core.Common;
using SoulsFormats;
using SoulsFormats.Cryptography;

namespace DSCollection.Core.Games.Ds3;

/// <summary>
/// A Dark Souls III .sl2 (DS30000.sl2, or a mod's renamed copy such as BonfireCollection.sl2) opened read-only.
/// The file is a BND4 of 12 entries, USER_DATA000..USER_DATA011. Each entry is
/// MD5(IV + ciphertext) + IV + AES-128-CBC ciphertext under <see cref="SL2Decryptor.GetDS3SaveKey"/>.
/// Plaintexts are kept with their 4-byte length prefix (u32 0xC0000 for a slot), so every offset in
/// <see cref="Ds3SlotLayout"/> and <see cref="Ds3Summary"/> is relative to the first byte of the plaintext.
/// USER_DATA000-009 are the ten character slots, USER_DATA010 is the load-screen directory (slot in-use flags
/// and per-slot summaries), USER_DATA011 is not used by this reader. The file on disk is never written.
/// </summary>
public sealed class Ds3SaveFile
{
    public const int SlotCount = 10;
    public const string SummaryEntry = "USER_DATA010";

    readonly Dictionary<string, byte[]> _entries;
    readonly Dictionary<string, (long Offset, int Size)> _locations;
    readonly byte[] _raw;

    public string Path { get; }

    /// <summary>Entries whose stored MD5 did not match, or whose length prefix is impossible (wrong key, damaged file).</summary>
    public IReadOnlyList<string> Problems { get; }

    Ds3SaveFile(string path, byte[] raw, Dictionary<string, byte[]> entries, Dictionary<string, (long Offset, int Size)> locations, List<string> problems)
    {
        Path = path;
        _raw = raw;
        _entries = entries;
        _locations = locations;
        Problems = problems;
    }

    /// <summary>A copy of the whole file as read (encrypted container bytes).</summary>
    public byte[] RawCopy() => (byte[])_raw.Clone();

    /// <summary>The whole file as read, without a copy (read-only view for the writer's checks).</summary>
    internal ReadOnlySpan<byte> RawSpan => _raw;

    static readonly byte[] Key = SL2Decryptor.GetDS3SaveKey();

    /// <summary>Where an entry's stored bytes (MD5 + IV + ciphertext) sit in the file, or null when the entry is absent.</summary>
    public (long Offset, int Size)? EntryLocation(string name) => _locations.TryGetValue(name, out var l) ? l : null;

    /// <summary>
    /// Encrypts a plaintext (length prefix and padding included, a whole number of AES blocks) the way the game stores an
    /// entry: MD5(IV + ciphertext) + IV + AES-128-CBC(plaintext) under the DS3 key, with the IV given (the writer reuses
    /// the entry's original IV, as er-save-manager's parser.py does, so the stored size never changes).
    /// </summary>
    public static byte[] EncryptEntry(byte[] plaintext, ReadOnlySpan<byte> iv)
    {
        if (plaintext.Length % 16 != 0) throw new ArgumentException("plaintext is not a whole number of AES blocks", nameof(plaintext));
        if (iv.Length != 16) throw new ArgumentException("IV must be 16 bytes", nameof(iv));
        return Sl2Crypto.Encrypt(plaintext, iv, Key);
    }

    public static string SlotEntry(int slot) => $"USER_DATA{slot:D3}";

    public IReadOnlyCollection<string> EntryNames => _entries.Keys;

    /// <summary>Decrypted entry (length prefix included), or null when the save has no entry of that name.</summary>
    public byte[]? Entry(string name) => _entries.GetValueOrDefault(name);

    /// <summary>Decrypted character slot 0-9 (USER_DATA000-009).</summary>
    public byte[]? Slot(int slot) => slot is >= 0 and < SlotCount ? Entry(SlotEntry(slot)) : null;

    /// <summary>Decrypted USER_DATA010 (load-screen directory).</summary>
    public byte[]? SummaryData => Entry(SummaryEntry);

    /// <summary>Opens and decrypts a DS3 save. The file is opened with FileAccess.Read and never written.</summary>
    public static Ds3SaveFile Open(string path)
    {
        return Parse(Sl2Io.ReadAllShared(path), path);
    }

    /// <summary>Decrypts an in-memory copy of a DS3 save.</summary>
    public static Ds3SaveFile Parse(byte[] raw, string path = "")
    {
        Sl2Io.RequireBnd4(raw, path);
        var files = Bnd4Entries.Read(raw);
        var entries = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        var locations = new Dictionary<string, (long, int)>(StringComparer.OrdinalIgnoreCase);
        var problems = new List<string>();
        using (var headers = new BND4Reader(raw))
        {
            foreach (var h in headers.Files)
            {
                string n = System.IO.Path.GetFileName(h.Name);
                if (h.DataOffset >= 0 && h.DataOffset + h.CompressedSize <= raw.Length)
                    locations[n] = (h.DataOffset, (int)h.CompressedSize);
            }
        }
        // MD5 and AES of every entry at once (in parallel); the loop below reports in file order, as before.
        var decrypted = Sl2Crypto.HashAndDecryptAll(files.Select(f => f.Bytes).ToList(), Key);
        for (int i = 0; i < files.Count; i++)
        {
            var f = files[i];
            var enc = f.Bytes.Span;
            if (enc.Length < 48 || (enc.Length - 32) % 16 != 0)
            {
                problems.Add($"{f.Name}: {enc.Length} bytes is not hash + IV + whole AES blocks");
                continue;
            }
            if (!decrypted[i].HashOk)
                problems.Add($"{f.Name}: stored MD5 does not match MD5(IV + ciphertext)");
            byte[] plain = decrypted[i].Plain!;
            uint len = BitConverter.ToUInt32(plain, 0);
            if (len == 0 || len > plain.Length - 4)
                problems.Add($"{f.Name}: length prefix {len} does not fit {plain.Length} bytes (wrong key, or not a DS3 save?)");
            entries[System.IO.Path.GetFileName(f.Name)] = plain;
        }
        if (!entries.ContainsKey(SlotEntry(0)))
            throw new InvalidDataException($"{path}: no {SlotEntry(0)} entry; not a DS3 save");
        foreach (var f in files)
        {
            string n = System.IO.Path.GetFileName(f.Name);
            if (!locations.TryGetValue(n, out var loc) || loc.Item2 != f.Bytes.Length ||
                !raw.AsSpan((int)loc.Item1, loc.Item2).SequenceEqual(f.Bytes.Span))
            {
                locations.Remove(n);
                problems.Add($"{n}: BND4 header offset does not point at the entry's bytes");
            }
        }
        return new Ds3SaveFile(path, raw, entries, locations, problems);
    }
}
