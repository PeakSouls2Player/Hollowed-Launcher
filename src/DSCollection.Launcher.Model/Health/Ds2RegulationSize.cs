using System.Security.Cryptography;

namespace DSCollection.Launcher.Model.Health;

/// <summary>
/// The decompressed size of DS2 SotFS's enc_regulation.bnd.dcx, read from the DCX header without decrypting the rest.
/// DS2 loads the regulation into a fixed 10 MiB "Regulation" heap: 0x9FFFE0 bytes free (the 2026-10-30 crash dump). A bigger
/// one crashes the game on load. The Echoes loader v2.12 (regheap.c) grows that heap before WinMain to the pack's loader.ini
/// [loader] regulation_heap_mb MiB (2026-11-02), see <see cref="LimitFor"/>.
/// The file is 16 bytes of IV, a 16-byte tag, then AES-128 in counter mode (CWC; counter block 0x80, IV[0..11], 32-bit
/// big-endian counter from 1) over a DCX. The DCX header's DCS block holds the size: big-endian at 0x1C.
/// Key and layout: GearPort src/Formats/Ds2RegulationCipher.cs.
/// </summary>
public static class Ds2RegulationSize
{
    /// <summary>Vanilla DS2 (10 MiB Regulation heap).</summary>
    public const long Limit = 0x9FFFE0;

    /// <summary>The limit for an Echoes pack: its loader.ini regulation_heap_mb (11..32 MiB, Echoes loader v2.12+) minus the
    /// heap's 0x20-byte header, else <see cref="Limit"/>.</summary>
    public static long LimitFor(string pack)
    {
        string ini = Path.Combine(pack, "loader.ini");
        if (!File.Exists(ini)) return Limit;
        int mb = 0;
        try
        {
            foreach (string raw in File.ReadLines(ini))
            {
                string line = raw.Trim();
                int eq = line.IndexOf('=');
                if (line.StartsWith(';') || eq < 0 || !line[..eq].Trim().Equals("regulation_heap_mb", StringComparison.OrdinalIgnoreCase)) continue;
                if (int.TryParse(line[(eq + 1)..].Trim(), out int v)) mb = v;
            }
        }
        catch (IOException) { return Limit; }
        catch (UnauthorizedAccessException) { return Limit; }
        return mb <= 10 ? Limit : ((long)Math.Min(mb, 32) << 20) - 0x20;
    }

    static readonly byte[] Key = Convert.FromHexString("40178130DF0A94543309E171ECBF254C");
    const int HeaderSize = 32;

    /// <summary>The decompressed size. Throws <see cref="InvalidDataException"/> when the file does not decrypt to a DCX.</summary>
    public static long Read(string path)
    {
        var head = new byte[HeaderSize + 48];
        using (var f = File.OpenRead(path))
            f.ReadExactly(head);
        return FromHeader(head);
    }

    public static long FromHeader(ReadOnlySpan<byte> head)
    {
        if (head.Length < HeaderSize + 48) throw new InvalidDataException("the regulation file is cut short");
        var plain = Decrypt(head[..16], head.Slice(HeaderSize, 48));
        if (plain[0] != 'D' || plain[1] != 'C' || plain[2] != 'X' || plain[0x18] != 'D' || plain[0x19] != 'C' || plain[0x1A] != 'S')
            throw new InvalidDataException("the regulation does not decrypt to a DCX (wrong key or not a DS2 SotFS regulation)");
        return (long)(uint)(plain[0x1C] << 24 | plain[0x1D] << 16 | plain[0x1E] << 8 | plain[0x1F]);
    }

    /// <summary>Encrypts (the same as decrypts) <paramref name="data"/> as the start of a regulation with this IV. For tests.</summary>
    public static byte[] Crypt(ReadOnlySpan<byte> iv, ReadOnlySpan<byte> data) => Decrypt(iv, data);

    static byte[] Decrypt(ReadOnlySpan<byte> iv, ReadOnlySpan<byte> data)
    {
        var counter = new byte[16];
        counter[0] = 0x80;
        iv[..11].CopyTo(counter.AsSpan(1));
        counter[15] = 1;
        using var aes = Aes.Create();
        aes.Key = Key;
        var result = new byte[data.Length];
        var keystream = new byte[16];
        for (int offset = 0; offset < data.Length; offset += 16)
        {
            aes.EncryptEcb(counter, keystream, PaddingMode.None);
            int n = Math.Min(16, data.Length - offset);
            for (int i = 0; i < n; i++) result[offset + i] = (byte)(data[offset + i] ^ keystream[i]);
            for (int i = 15; i >= 12 && ++counter[i] == 0; i--) { }
        }
        return result;
    }
}
