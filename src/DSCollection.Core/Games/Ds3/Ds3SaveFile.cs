using System.Security.Cryptography;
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

    public string Path { get; }

    /// <summary>Entries whose stored MD5 did not match, or whose length prefix is impossible (wrong key, damaged file).</summary>
    public IReadOnlyList<string> Problems { get; }

    Ds3SaveFile(string path, Dictionary<string, byte[]> entries, List<string> problems)
    {
        Path = path;
        _entries = entries;
        Problems = problems;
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
        byte[] raw;
        using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            raw = new byte[fs.Length];
            fs.ReadExactly(raw);
        }
        return Parse(raw, path);
    }

    /// <summary>Decrypts an in-memory copy of a DS3 save.</summary>
    public static Ds3SaveFile Parse(byte[] raw, string path = "")
    {
        if (raw.Length < 4 || raw[0] != 'B' || raw[1] != 'N' || raw[2] != 'D' || raw[3] != '4')
            throw new InvalidDataException($"{path}: not a BND4 .sl2 container");
        var bnd = BND4.Read(raw);
        var key = SL2Decryptor.GetDS3SaveKey();
        var entries = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        var problems = new List<string>();
        foreach (var f in bnd.Files)
        {
            byte[] enc = f.Bytes;
            if (enc.Length < 48 || (enc.Length - 32) % 16 != 0)
            {
                problems.Add($"{f.Name}: {enc.Length} bytes is not hash + IV + whole AES blocks");
                continue;
            }
            if (!MD5.HashData(enc.AsSpan(16)).AsSpan().SequenceEqual(enc.AsSpan(0, 16)))
                problems.Add($"{f.Name}: stored MD5 does not match MD5(IV + ciphertext)");
            byte[] plain = SL2Decryptor.DecryptSL2File(enc, key);
            uint len = BitConverter.ToUInt32(plain, 0);
            if (len == 0 || len > plain.Length - 4)
                problems.Add($"{f.Name}: length prefix {len} does not fit {plain.Length} bytes (wrong key, or not a DS3 save?)");
            entries[System.IO.Path.GetFileName(f.Name)] = plain;
        }
        if (!entries.ContainsKey(SlotEntry(0)))
            throw new InvalidDataException($"{path}: no {SlotEntry(0)} entry; not a DS3 save");
        return new Ds3SaveFile(path, entries, problems);
    }
}
