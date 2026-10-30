using System.Buffers.Binary;
using DSCollection.Core.Common;
using SoulsFormats.Cryptography;

namespace DSCollection.Core.Games.Dsr;

/// <summary>
/// Per-entry encryption of a DSR .sl2. Each BND4 entry is
/// <c>MD5(IV + ciphertext)</c> (16 bytes) + <c>IV</c> (16 bytes) + AES-128-CBC(<c>u32 length</c> + data + padding),
/// the same shape as DS2 SotFS / DS3, only the key differs (SoulsFormats does not ship it).
/// Key 0123456789ABCDEFFEDCBA9876543210: jtesta/souls_givifier, mi5hmash/SL2Bonfire, pawREP's DSR SL2 unpacker,
/// Piroshkiv/DSRSave and darthdemono/sl2-analyzer all carry the same 16 bytes.
/// Padding: <c>n = 16 - (length+4) % 16</c> bytes of value n, and none when already aligned (souls_givifier
/// custom_pkcs7_padding, SL2Bonfire CustomPkcs7Padding), so it cannot be stripped as standard PKCS#7.
/// </summary>
public static class DsrSaveCrypto
{
    static readonly byte[] Key =
        [0x01, 0x23, 0x45, 0x67, 0x89, 0xAB, 0xCD, 0xEF, 0xFE, 0xDC, 0xBA, 0x98, 0x76, 0x54, 0x32, 0x10];

    /// <summary>A copy of the DSR save key.</summary>
    public static byte[] GetKey() => (byte[])Key.Clone();

    /// <summary>True if the entry's first 16 bytes equal MD5 of the rest (IV + ciphertext).</summary>
    public static bool HashMatches(byte[] entry) => Sl2Crypto.HashMatches(entry);

    /// <summary>Decrypts one entry. The result keeps the 4-byte length prefix (offsets in <see cref="DsrSaveLayout"/> assume it).</summary>
    public static byte[] DecryptEntry(byte[] entry)
    {
        if (entry.Length < 48 || (entry.Length - 32) % 16 != 0)
            throw new InvalidDataException($"{entry.Length} bytes is not MD5 + IV + whole AES blocks");
        return Sl2Crypto.Decrypt(entry, Key);
    }

    /// <summary>The DSR key without a copy, for the shared <see cref="Sl2Crypto"/> helpers.</summary>
    internal static ReadOnlySpan<byte> KeySpan => Key;

    /// <summary>The length prefix of a decrypted entry.</summary>
    public static int DataLength(byte[] plain) => plain.Length >= 4 ? BinaryPrimitives.ReadInt32LittleEndian(plain) : -1;

    /// <summary>
    /// Builds an encrypted entry from raw data (no length prefix), with a random IV. For synthetic test saves only:
    /// DSCollection never writes to a real save through this class.
    /// </summary>
    public static byte[] EncryptEntry(ReadOnlySpan<byte> data)
    {
        int pad = 16 - (data.Length + 4) % 16;
        if (pad == 16) pad = 0;
        var plain = new byte[4 + data.Length + pad];
        BinaryPrimitives.WriteInt32LittleEndian(plain, data.Length);
        data.CopyTo(plain.AsSpan(4));
        plain.AsSpan(4 + data.Length).Fill((byte)pad);
        return SL2Decryptor.EncryptSL2File(plain, Key);
    }
}
