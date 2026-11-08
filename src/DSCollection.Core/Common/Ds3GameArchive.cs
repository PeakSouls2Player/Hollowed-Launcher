using Org.BouncyCastle.Crypto.Engines;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.OpenSsl;
using SoulsFormats;
using SoulsFormats.Cryptography;

namespace DSCollection.Core.Common;

/// <summary>
/// Read-only access to DS3's Data1 archive (Data1.bhd/.bdt in the Game folder: sound banks, menus, params). Unlike DS2,
/// DS3 does not ship the RSA public key that opens the .bhd header, so Data1's is kept here (the same public key every
/// unpacker uses); file data is AES-encrypted per file, which SoulsFormats undoes. Nothing here writes.
/// </summary>
public sealed class Ds3GameArchive
{
    /// <summary>The public key of Data1.bhd (DS3 1.15).</summary>
    const string Data1Key =
        "-----BEGIN RSA PUBLIC KEY-----\n" +
        "MIIBCwKCAQEA05hqyboW/qZaJ3GBIABFVt1X1aa0/sKINklvpkTRC+5Ytbxvp18L\n" +
        "M1gN6gjTgSJiPUgdlaMbptVa66MzvilEk60aHyVVEhtFWy+HzUZ3xRQm6r/2qsK3\n" +
        "8wXndgEU5JIT2jrBXZcZfYDCkUkjsGVkYqjBNKfp+c5jlnNwbieUihWTSEO+DA8n\n" +
        "aaCCzZD3e7rKhDQyLCkpdsGmuqBvl02Ou7QeehbPPno78mOYs2XkP6NGqbFFGQwa\n" +
        "swyyyXlQ23N15ZaFGRRR0xYjrX4LSe6OJ8Mx/Zkec0o7L28CgwCTmcD2wO8TEATE\n" +
        "AUbbV+1Su9uq2+wQxgnsAp+xzhn9og9hmwIEC35bSQ==\n" +
        "-----END RSA PUBLIC KEY-----\n";

    readonly string _bdt;
    readonly Dictionary<ulong, BHD5.FileHeader> _files;

    Ds3GameArchive(string bdt, BHD5 header)
    {
        _bdt = bdt;
        _files = new Dictionary<ulong, BHD5.FileHeader>();
        foreach (var f in header.Buckets.SelectMany(b => b)) _files.TryAdd(f.FileNameHash, f);
    }

    /// <summary>
    /// Data1 of the Game folder; null when it does not hold Data1.bhd/.bdt. A header the key does not open (another
    /// game version, a damaged file) is an <see cref="InvalidDataException"/>.
    /// </summary>
    public static Ds3GameArchive? OpenData1(string gameDir)
    {
        string bhd = Path.Combine(gameDir, "Data1.bhd"), bdt = Path.Combine(gameDir, "Data1.bdt");
        if (!File.Exists(bhd) || !File.Exists(bdt)) return null;
        byte[] header = DecryptRsa(File.ReadAllBytes(bhd), Data1Key);
        if (header.Length < 4 || header[0] != 'B' || header[1] != 'H' || header[2] != 'D' || header[3] != '5')
            throw new InvalidDataException("Data1.bhd: the header does not open with DS3's key");
        return new Ds3GameArchive(bdt, BHD5.Read(header, BHD5.Game.DarkSouls3));
    }

    /// <summary>The public keys of the archives that hold the maps (UXM's published keys): Data5 the base game's map\mapstudio,
    /// DLC1 Ashes of Ariandel (m45), DLC2 The Ringed City (m50, m51). Checked 2026-11-07: each opens its .bhd and holds those MSBs.</summary>
    static readonly (string Archive, string Pem)[] MapArchiveKeys =
    [
        ("Data5",
            "-----BEGIN RSA PUBLIC KEY-----\n" +
            "MIIBCwKCAQEAvKTlU3nka4nQesRnYg1NWovCCTLhEBAnjmXwI69lFYfc4lvZsTrQ\n" +
            "E0Y25PtoP0ZddA3nzflJNz1rBwAkqfBRGTeeTCAyoNp/iel3EAkid/pKOt3JEkHx\n" +
            "rojRuWYSQ0EQawcBbzCfdLEjizmREepRKHIUSDWgu0HTmwSFHHeCFbpBA1h99L2X\n" +
            "izH5XFTOu0UIcUmBLsK6DYsIj5QGrWaxwwXcTJN/X+/syJ/TbQK9W/TCGaGiirGM\n" +
            "1u2wvZXSZ7uVM3CHwgNhAMiqLvqORygcDeNqxgq+dXDTxka43j7iPJWdHs8b25fy\n" +
            "aH3kbUxKlDGaEENNNyZQcQrgz8Q76jIE0QIEFUsz9w==\n" +
            "-----END RSA PUBLIC KEY-----\n"),
        ("DLC1",
            "-----BEGIN RSA PUBLIC KEY-----\n" +
            "MIIBCwKCAQEAsCGM9dFwzaIOUIin3DXy7xrmI2otKGLZJQyKi5X3znKhSTywpcFc\n" +
            "KoW6hgjeh4fJW24jhzwBosG6eAzDINm+K02pHCG8qZ/D/hIbu+ui0ENDKqrVyFhn\n" +
            "QtX5/QJkVQtj8M4a0FIfdtE3wkxaKtP6IXWIy4DesSdGWONVWLfi2eq62A5ts5MF\n" +
            "qMoSV3XjTYuCgXqZQ6eOE+NIBQRqpZxLNFSzbJwWXpAg2kBMkpy5+ywOByjmWzUw\n" +
            "jnIFl1T17R8DpTU/93ojx+/q1p+b1o5is5KcoP7QwjOqzjHJH8bTytzRbgmRcDMW\n" +
            "3ahxgI070d45TMXK2YwRzI6/JbM1P29anQIEFezyYw==\n" +
            "-----END RSA PUBLIC KEY-----\n"),
        ("DLC2",
            "-----BEGIN RSA PUBLIC KEY-----\n" +
            "MIIBCwKCAQEAtCXU9a/GBMVoqtpQox9p0/5sWPaIvDp8avLFnIBhN7vkgTwulZHi\n" +
            "u64vZAiUAdVeFX4F+Qtk+5ivK488Mu2CzAMJcz5RvyMQJtOQXuDDqzIv21Tr5zuu\n" +
            "sswoErHxxP8TZNxkHm7Ram7Oqtn7LQnMTYxsBgZZ34yJkRtAmZnGoCu5YaUR5euk\n" +
            "8lF75idi97ssczUNV212tLzIMa1YOV7sxOb7+gc0VTIqs3pa+OXLPI/bMfwUc/KN\n" +
            "jur5aLDDntQHGx5zuNtc78gMGwlmPqDhgTusKPO4VyKvoL0kITYvukoXJATaa1HI\n" +
            "WVUjhLm+/uj8r8PNgolerDeS+8FM5Bpe9QIEHwCZLw==\n" +
            "-----END RSA PUBLIC KEY-----\n"),
    ];

    /// <summary>The Game folder's map archives (Data5, DLC1, DLC2) that are present and open with their key.</summary>
    public static IReadOnlyList<Ds3GameArchive> OpenMapArchives(string gameDir) =>
        [.. MapArchiveKeys.Select(k => Open(gameDir, k.Archive, k.Pem)).OfType<Ds3GameArchive>()];

    /// <summary>Any of the Game folder's archives (Data2, DLC1 ...) with its public key (PEM); null when the files or the key do
    /// not open it.</summary>
    public static Ds3GameArchive? Open(string gameDir, string archive, string pem)
    {
        string bhd = Path.Combine(gameDir, archive + ".bhd"), bdt = Path.Combine(gameDir, archive + ".bdt");
        if (!File.Exists(bhd) || !File.Exists(bdt)) return null;
        byte[] header;
        try { header = DecryptRsa(File.ReadAllBytes(bhd), pem); }
        catch (Exception ex) when (ex is InvalidDataException or InvalidCastException or ArgumentException or IOException or Org.BouncyCastle.Crypto.CryptoException) { return null; }
        if (header.Length < 4 || header[0] != 'B' || header[1] != 'H' || header[2] != 'D' || header[3] != '5') return null;
        return new Ds3GameArchive(bdt, BHD5.Read(header, BHD5.Game.DarkSouls3));
    }

    public bool Contains(string path) => _files.ContainsKey(HashHelper.FromPathHash(path));

    /// <summary>A file by its archive path ("/sound/fdp_main.fsb"), decrypted; null when absent.</summary>
    public byte[]? Read(string path)
    {
        if (!_files.TryGetValue(HashHelper.FromPathHash(path), out var f)) return null;
        using var fs = File.OpenRead(_bdt);
        return f.ReadFile(fs);
    }

    /// <summary>Raw RSA with the public exponent, block by block, each output block left-padded to the engine's size.</summary>
    static byte[] DecryptRsa(byte[] input, string pem)
    {
        RsaKeyParameters key;
        using (var reader = new StringReader(pem))
            key = (RsaKeyParameters)new PemReader(reader).ReadObject();
        var engine = new RsaEngine();
        engine.Init(false, key);
        int inSize = engine.GetInputBlockSize(), outSize = engine.GetOutputBlockSize();
        if (input.Length % inSize != 0) throw new InvalidDataException("Data1.bhd: not a whole number of RSA blocks");
        using var output = new MemoryStream(input.Length);
        for (int offset = 0; offset + inSize <= input.Length; offset += inSize)
        {
            byte[] block = engine.ProcessBlock(input, offset, inSize);
            if (block.Length < outSize) output.Write(new byte[outSize - block.Length]);
            output.Write(block);
        }
        return output.ToArray();
    }
}
