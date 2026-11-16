using Org.BouncyCastle.Crypto.Engines;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.OpenSsl;
using SoulsFormats;

namespace BonfireCollection;

/// <summary>
/// Read-only access to DS3's archives (Data1-5, DLC1-2). The .bhd headers are RSA-encrypted; the public keys are the
/// ones UXM ships (copied once into data\ds3\keys). Each archive is matched to its key by trial: the right key turns
/// the header into a "BHD5" signature. Nothing here writes to the game folder.
/// </summary>
public sealed class Ds3Archive
{
    public static readonly string[] All = { "Data1", "Data2", "Data3", "Data4", "Data5", "DLC1", "DLC2" };

    public string Name { get; }
    public string BdtPath { get; }
    public BHD5 Header { get; }

    Ds3Archive(string name, string bdtPath, BHD5 header)
    {
        Name = name;
        BdtPath = bdtPath;
        Header = header;
    }

    public IEnumerable<BHD5.FileHeader> Files => Header.Buckets.SelectMany(b => b);

    public static Ds3Archive Open(string gameDir, string archive, string keyDir)
    {
        byte[] raw = File.ReadAllBytes(Path.Combine(gameDir, archive + ".bhd"));
        foreach (string pem in Directory.GetFiles(keyDir, "*.pem").Order())
        {
            byte[]? bhd = TryDecrypt(raw, pem);
            if (bhd != null && bhd.Length > 4 && bhd[0] == 'B' && bhd[1] == 'H' && bhd[2] == 'D' && bhd[3] == '5')
                return new Ds3Archive(archive, Path.Combine(gameDir, archive + ".bdt"), BHD5.Read(bhd, BHD5.Game.DarkSouls3));
        }
        throw new InvalidDataException($"{archive}.bhd: no key in {keyDir} decrypts it");
    }

    static byte[]? TryDecrypt(byte[] input, string pemPath)
    {
        try
        {
            RsaKeyParameters key;
            using (var reader = File.OpenText(pemPath))
                key = (RsaKeyParameters)new PemReader(reader).ReadObject();
            var engine = new RsaEngine();
            engine.Init(false, key);
            int inSize = engine.GetInputBlockSize(), outSize = engine.GetOutputBlockSize();
            if (input.Length % inSize != 0)
                return null;
            using var output = new MemoryStream(input.Length);
            for (int offset = 0; offset + inSize <= input.Length; offset += inSize)
            {
                byte[] block = engine.ProcessBlock(input, offset, inSize);
                if (block.Length < outSize)
                    output.Write(new byte[outSize - block.Length]);
                output.Write(block);
                if (offset == 0 && !(output.Length > 4 && output.GetBuffer()[0] == 'B' && output.GetBuffer()[1] == 'H'))
                    return null; // wrong key: bail after the first block
            }
            return output.ToArray();
        }
        catch
        {
            return null;
        }
    }
}
