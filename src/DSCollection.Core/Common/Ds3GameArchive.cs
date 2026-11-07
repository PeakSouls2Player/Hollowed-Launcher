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
