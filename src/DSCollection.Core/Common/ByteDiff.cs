namespace DSCollection.Core.Common;

/// <summary>
/// Byte comparisons for the writers' "nothing else changed" proofs. They give exactly the answers of the per-byte loops
/// they replace (same counts, same first offset), but compare equal runs with vectorised span operations, so a 9 MB file
/// costs a memcmp instead of nine million bounds-checked steps plus a LINQ scan per changed byte.
/// </summary>
internal static class ByteDiff
{
    /// <summary>
    /// Number of offsets i in [0, b.Length) where a[i] != b[i] and i lies in none of the half-open <paramref name="excluded"/>
    /// ranges [Start, End). Requires a.Length == b.Length.
    /// </summary>
    public static int CountOutside(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b, IEnumerable<(long Start, long End)> excluded)
    {
        if (a.Length != b.Length) throw new ArgumentException("buffers differ in length");
        int n = b.Length;
        var ranges = excluded.Select(r => (Start: (int)Math.Clamp(r.Start, 0, n), End: (int)Math.Clamp(r.End, 0, n)))
            .Where(r => r.End > r.Start).OrderBy(r => r.Start).ToList();
        int count = 0, pos = 0;
        foreach (var (s, e) in ranges)
        {
            if (s > pos) count += CountDifferences(a[pos..s], b[pos..s]);
            pos = Math.Max(pos, e);
        }
        if (pos < n) count += CountDifferences(a[pos..], b[pos..]);
        return count;
    }

    /// <summary>Number of positions where two equal-length spans differ.</summary>
    public static int CountDifferences(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b)
    {
        int count = 0, i = 0;
        while (i < a.Length)
        {
            i += a[i..].CommonPrefixLength(b[i..]);
            if (i >= a.Length) break;
            count++;
            i++;
        }
        return count;
    }

    /// <summary>First offset at or after <paramref name="from"/> where two equal-length spans differ, or -1.</summary>
    public static int NextDifference(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b, int from)
    {
        if (from >= a.Length) return -1;
        int i = from + a[from..].CommonPrefixLength(b[from..]);
        return i < a.Length ? i : -1;
    }
}
