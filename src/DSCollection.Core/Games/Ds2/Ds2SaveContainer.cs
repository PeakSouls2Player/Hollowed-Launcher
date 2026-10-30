using DSCollection.Core.Common;
using SoulsFormats;
using SoulsFormats.Cryptography;

namespace DSCollection.Core.Games.Ds2;

/// <summary>
/// The raw bytes of a DS2 SotFS .sl2 with the place of every entry's encrypted blob (MD5(IV + ciphertext) + IV + AES-128-CBC).
/// Used by <see cref="Ds2SaveWriter"/> to replace edited entries in place: same length, the entry's original IV, a new MD5.
/// Every other byte of the file stays as it was. Michael's SaveDev.cs patches the same way; keeping the IV follows alfizari's
/// editor (<c>src/pc.py</c> <c>encrypt_sl2_data</c> reuses <c>self._iv</c>).
/// </summary>
internal sealed class Ds2SaveContainer
{
    public required byte[] Raw { get; init; }
    /// <summary>Entry name -> (offset of the encrypted blob in <see cref="Raw"/>, its length).</summary>
    public required IReadOnlyDictionary<string, (int Offset, int Length)> Blobs { get; init; }
    public required IReadOnlyList<string> Problems { get; init; }

    static readonly byte[] Key = SL2Decryptor.GetScholarSaveKey();

    public static Ds2SaveContainer Locate(byte[] raw)
    {
        var files = Bnd4Entries.Read(raw);
        var blobs = new Dictionary<string, (int, int)>(StringComparer.OrdinalIgnoreCase);
        var problems = new List<string>();
        // The first occurrence must be the only one, so the patch place is unambiguous. Each entry needs a scan of the whole
        // file (first occurrence, then any second one); the scans are independent, so they run in parallel and are reported
        // below in entry order exactly as a sequential loop would.
        var found = new (int First, bool Again)[files.Count];
        Parallel.For(0, files.Count, i =>
        {
            var enc = files[i].Bytes.Span;
            if (enc.Length < 48 || (enc.Length - 32) % 16 != 0) return;
            int pos = IndexOf(raw, enc, 0);
            found[i] = (pos, pos >= 0 && IndexOf(raw, enc, pos + 1) >= 0);
        });
        for (int i = 0; i < files.Count; i++)
        {
            var f = files[i];
            var enc = f.Bytes.Span;
            if (enc.Length < 48 || (enc.Length - 32) % 16 != 0) { problems.Add($"{f.Name}: {enc.Length} bytes is not hash + IV + AES blocks"); continue; }
            int pos = found[i].First;
            if (pos < 0) { problems.Add($"{f.Name}: encrypted bytes not found in the file"); continue; }
            if (found[i].Again) { problems.Add($"{f.Name}: encrypted bytes occur more than once in the file"); continue; }
            if (blobs.ContainsKey(f.Name)) { problems.Add($"{f.Name}: two entries with this name"); continue; }
            blobs[f.Name] = (pos, enc.Length);
        }
        var spans = blobs.Values.OrderBy(b => b.Item1).ToList();
        for (int i = 1; i < spans.Count; i++)
            if (spans[i].Item1 < spans[i - 1].Item1 + spans[i - 1].Item2) problems.Add("two entries overlap in the file");
        return new Ds2SaveContainer { Raw = raw, Blobs = blobs, Problems = problems };
    }

    /// <summary>Re-encrypts <paramref name="plain"/> with the IV already stored in the blob at <paramref name="offset"/>.</summary>
    public static byte[] Encrypt(byte[] raw, int offset, int length, byte[] plain)
    {
        if (plain.Length != length - 32) throw new InvalidOperationException($"plaintext is {plain.Length} bytes, the entry holds {length - 32}");
        return Sl2Crypto.Encrypt(plain, raw.AsSpan(offset + 16, 16), Key);
    }

    static int IndexOf(byte[] hay, ReadOnlySpan<byte> needle, int start)
    {
        if (start >= hay.Length) return -1;
        int i = hay.AsSpan(start).IndexOf(needle);
        return i < 0 ? -1 : start + i;
    }
}
