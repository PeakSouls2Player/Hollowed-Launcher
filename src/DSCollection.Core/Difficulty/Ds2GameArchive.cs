using Org.BouncyCastle.Crypto.Engines;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.OpenSsl;
using SoulsFormats;
using SoulsFormats.Cryptography;

namespace DSCollection.Core.Difficulty;

/// <summary>
/// Read-only access to one of DS2 SotFS's archives (GameDataEbl.bhd/.bdt in the Game folder). The .bhd header is
/// RSA-encrypted with the public key DS2 ships beside it (GameDataKeyCode.pem); file data may be AES-encrypted per file,
/// which SoulsFormats undoes. Ported from Echoes of Lordran's Ds2Archive (code only). Nothing here writes.
/// </summary>
public sealed class Ds2GameArchive
{
    readonly string _bdt;
    readonly Dictionary<ulong, BHD5.FileHeader> _files;

    Ds2GameArchive(string bdt, BHD5 header)
    {
        _bdt = bdt;
        _files = new Dictionary<ulong, BHD5.FileHeader>();
        foreach (var f in header.Buckets.SelectMany(b => b)) _files.TryAdd(f.FileNameHash, f);
    }

    /// <summary>GameDataEbl, or null when the Game folder does not hold it.</summary>
    public static Ds2GameArchive? OpenGameData(string gameDir) => Open(gameDir, "GameDataEbl", "GameDataKeyCode");

    public static Ds2GameArchive? Open(string gameDir, string archive, string key)
    {
        string bhd = Path.Combine(gameDir, archive + ".bhd"), bdt = Path.Combine(gameDir, archive + ".bdt"), pem = Path.Combine(gameDir, key + ".pem");
        if (!File.Exists(bhd) || !File.Exists(bdt) || !File.Exists(pem)) return null;
        return new Ds2GameArchive(bdt, BHD5.Read(DecryptRsa(bhd, pem), BHD5.Game.DarkSouls2));
    }

    /// <summary>A file by its archive path ("/menu/tex/icon/mapname/english/map_name_100400.tpf"); null when absent.</summary>
    public byte[]? Read(string path)
    {
        if (!_files.TryGetValue(HashHelper.FromPathHash(path), out var f)) return null;
        using var fs = File.OpenRead(_bdt);
        return f.ReadFile(fs);
    }

    /// <summary>Raw RSA with the public exponent, block by block, each output block left-padded to the engine's size.</summary>
    static byte[] DecryptRsa(string path, string pemPath)
    {
        RsaKeyParameters key;
        using (var reader = File.OpenText(pemPath))
            key = (RsaKeyParameters)new PemReader(reader).ReadObject();
        var engine = new RsaEngine();
        engine.Init(false, key);
        int inSize = engine.GetInputBlockSize(), outSize = engine.GetOutputBlockSize();
        byte[] input = File.ReadAllBytes(path);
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
