using DSCollection.Core.Common;
using SoulsFormats;
using SoulsFormats.Cryptography;

namespace DSCollection.Core.Games.Ds2;

/// <summary>
/// A DS2 SotFS .sl2 opened read-only: the BND4's entries decrypted with the Scholar key
/// (entry = MD5(IV + ciphertext) + IV + AES-128-CBC ciphertext). Plaintexts keep their 4-byte length prefix, so
/// every offset in <see cref="Ds2SaveLayout"/> applies directly. The file on disk is never written.
/// </summary>
public sealed class Ds2SaveFile
{
    static readonly byte[] Key = SL2Decryptor.GetScholarSaveKey();
    readonly Dictionary<string, byte[]> _entries;

    /// <summary>Entries whose stored MD5 did not match MD5(IV + ciphertext), or whose length prefix is impossible.</summary>
    public IReadOnlyList<string> Problems { get; }

    public string Path { get; }

    Ds2SaveFile(string path, Dictionary<string, byte[]> entries, List<string> problems)
    {
        Path = path;
        _entries = entries;
        Problems = problems;
    }

    public IReadOnlyCollection<string> EntryNames => _entries.Keys;

    /// <summary>The decrypted entry (length prefix included), or null if the save has no such entry.</summary>
    public byte[]? Entry(string name) => _entries.GetValueOrDefault(name);

    /// <summary>Character entry of Data List slot 1-10.</summary>
    public byte[]? Character(int slot) => Entry(Ds2SaveLayout.CharacterEntry(slot));

    /// <summary>World (map/event-flag/bonfire) entry of Data List slot 1-10; pass it to <see cref="Ds2EventFlags.IsFlagSet"/>.</summary>
    public byte[]? World(int slot) => Entry(Ds2SaveLayout.WorldEntry(slot));

    public byte[]? Header => Entry(Ds2SaveLayout.HeaderEntry);

    /// <summary>Opens and decrypts a DS2 SotFS save. Read-only (the file is opened with FileAccess.Read).</summary>
    public static Ds2SaveFile Open(string path)
    {
        return Parse(Sl2Io.ReadAllShared(path), path);
    }

    /// <summary>Decrypts an in-memory copy of a DS2 SotFS save.</summary>
    public static Ds2SaveFile Parse(byte[] raw, string path = "")
    {
        Sl2Io.RequireBnd4(raw, path);
        var files = Bnd4Entries.Read(raw);
        var entries = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        var problems = new List<string>();
        // MD5 and AES of every entry at once (in parallel); the loop below reports in file order, as before.
        var decrypted = Sl2Crypto.HashAndDecryptAll(files.Select(f => f.Bytes).ToList(), Key);
        for (int i = 0; i < files.Count; i++)
        {
            var f = files[i];
            var enc = f.Bytes.Span;
            if (enc.Length < 48 || (enc.Length - 32) % 16 != 0) { problems.Add($"{f.Name}: {enc.Length} bytes is not hash+IV+AES blocks"); continue; }
            if (!decrypted[i].HashOk)
                problems.Add($"{f.Name}: stored MD5 does not match MD5(IV + ciphertext)");
            byte[] plain = decrypted[i].Plain!;
            uint len = BitConverter.ToUInt32(plain, 0);
            if (len == 0 || len > plain.Length - 4)
                problems.Add($"{f.Name}: length prefix {len} does not fit {plain.Length} bytes (wrong key or not a SotFS save?)");
            entries[f.Name] = plain;
        }
        if (!entries.TryGetValue(Ds2SaveLayout.HeaderEntry, out var header))
            throw new InvalidDataException($"{path}: no {Ds2SaveLayout.HeaderEntry}; not a DS2 SotFS save");
        // The MD5 does not depend on the key, so a DS3 / DSR / vanilla-DS2 save passes it and "decrypts" to noise.
        // The length prefix is the key check: refuse instead of returning ten garbage characters (seen with DS30000.sl2,
        // BonfireCollection.sl2 and DRAKS0005.sl2 before this check existed).
        uint headerLen = BitConverter.ToUInt32(header, 0);
        if (headerLen == 0 || headerLen > header.Length - 4)
            throw new InvalidDataException($"{path}: {Ds2SaveLayout.HeaderEntry} does not decrypt with the DS2 SotFS key (length prefix {headerLen} in {header.Length} bytes); not a DS2 SotFS save");
        return new Ds2SaveFile(path, entries, problems);
    }
}
