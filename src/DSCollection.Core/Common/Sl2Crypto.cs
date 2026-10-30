using System.Runtime.ExceptionServices;
using System.Security.Cryptography;

namespace DSCollection.Core.Common;

/// <summary>
/// The per-entry encryption shared by the DSR, DS2 SotFS and DS3 .sl2 files (only the key differs): each BND4 entry is
/// <c>MD5(IV + ciphertext)</c> (16 bytes) + <c>IV</c> (16 bytes) + AES-128-CBC ciphertext with no padding mode (the
/// plaintext already carries the game's own length prefix and padding). Sources per game: docs/research/save-dsr.md,
/// save-ds2.md, save-ds3.md; SoulsFormats' <c>SL2Decryptor</c> does the same with a CryptoStream.
///
/// This class uses the one-shot <see cref="SymmetricAlgorithm.DecryptCbc(ReadOnlySpan{byte}, ReadOnlySpan{byte}, PaddingMode)"/>
/// instead of SoulsFormats' CryptoStream + MemoryStream: the same AES-CBC, so the same bytes (checked on every entry of
/// Michael's four saves, docs/performance.md), with one allocation per entry instead of a growing stream.
/// </summary>
internal static class Sl2Crypto
{
    public const int HashSize = 16, IvSize = 16, HeaderSize = HashSize + IvSize;

    /// <summary>True when <paramref name="length"/> can be MD5 + IV + at least one whole AES block.</summary>
    public static bool HasEntryShape(int length) => length >= HeaderSize + 16 && (length - HeaderSize) % 16 == 0;

    /// <summary>True if the entry's first 16 bytes equal MD5 of the rest (IV + ciphertext).</summary>
    public static bool HashMatches(ReadOnlySpan<byte> entry)
    {
        if (entry.Length < HeaderSize) return false;
        Span<byte> md5 = stackalloc byte[HashSize];
        MD5.HashData(entry[HashSize..], md5);
        return md5.SequenceEqual(entry[..HashSize]);
    }

    /// <summary>Decrypts one stored entry (hash and IV included in <paramref name="entry"/>); the result keeps the length prefix.</summary>
    public static byte[] Decrypt(ReadOnlySpan<byte> entry, ReadOnlySpan<byte> key)
    {
        using var aes = CreateAes(key);
        return Decrypt(aes, entry);
    }

    static byte[] Decrypt(Aes aes, ReadOnlySpan<byte> entry) =>
        aes.DecryptCbc(entry[HeaderSize..], entry.Slice(HashSize, IvSize), PaddingMode.None);

    /// <summary>MD5(IV + ciphertext) + IV + AES-128-CBC(<paramref name="plain"/>): the stored form of an entry. The caller
    /// passes the entry's original IV so that the stored size and every other byte of the file stay the same.</summary>
    public static byte[] Encrypt(ReadOnlySpan<byte> plain, ReadOnlySpan<byte> iv, ReadOnlySpan<byte> key)
    {
        if (iv.Length != IvSize) throw new ArgumentException("IV must be 16 bytes", nameof(iv));
        var blob = new byte[HeaderSize + plain.Length];
        iv.CopyTo(blob.AsSpan(HashSize));
        using (var aes = CreateAes(key))
            aes.EncryptCbc(plain, iv, blob.AsSpan(HeaderSize), PaddingMode.None);
        MD5.HashData(blob.AsSpan(HashSize), blob.AsSpan(0, HashSize));
        return blob;
    }

    /// <summary>Result of <see cref="HashAndDecryptAll"/> for one entry.</summary>
    public readonly record struct EntryResult(bool HashOk, byte[]? Plain);

    /// <summary>
    /// MD5 check and decryption of every entry that has the entry shape (<see cref="HasEntryShape"/>), spread over the CPU
    /// cores. Entries without the shape get (false, null) and are left to the caller's own message. Results come back in
    /// input order, so a caller that walks them in order reports exactly what a sequential loop would. If a decryption
    /// throws, the exception of the lowest-numbered entry is rethrown unchanged (not wrapped), as a sequential loop would.
    /// </summary>
    public static EntryResult[] HashAndDecryptAll(IReadOnlyList<ReadOnlyMemory<byte>> entries, ReadOnlySpan<byte> key)
    {
        int n = entries.Count;
        var results = new EntryResult[n];
        var errors = new Exception?[n];
        byte[] k = key.ToArray();
        long total = 0;
        foreach (var e in entries) total += e.Length;
        void One(Aes aes, int i)
        {
            var enc = entries[i].Span;
            if (!HasEntryShape(enc.Length)) return;
            try { results[i] = new EntryResult(HashMatches(enc), Decrypt(aes, enc)); }
            catch (Exception ex) { errors[i] = ex; }
        }
        if (n < 2 || total < ParallelThreshold || Environment.ProcessorCount < 2)
        {
            using var aes = CreateAes(k);
            for (int i = 0; i < n; i++) One(aes, i);
        }
        else
        {
            Parallel.For(0, n, () => CreateAes(k), (i, _, aes) => { One(aes, i); return aes; }, aes => aes.Dispose());
        }
        foreach (var ex in errors) if (ex != null) ExceptionDispatchInfo.Capture(ex).Throw();
        return results;
    }

    /// <summary>Below this many stored bytes the entries are hashed and decrypted on the calling thread.</summary>
    const long ParallelThreshold = 1 << 20;

    static Aes CreateAes(ReadOnlySpan<byte> key)
    {
        var aes = Aes.Create();
        aes.Key = key.ToArray();
        return aes;
    }
}
