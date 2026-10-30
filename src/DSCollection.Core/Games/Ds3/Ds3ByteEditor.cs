using System.Buffers.Binary;

namespace DSCollection.Core.Games.Ds3;

/// <summary>
/// Edits a copy of one decrypted DS3 entry and records exactly which bytes changed, so the writer can prove afterwards
/// that every byte it did not mean to write is identical to the input.
///
/// Two kinds of edit:
///  - in-place writes (<see cref="WriteU32"/>, <see cref="WriteBytes"/>): only bytes whose value really changes are
///    recorded in <see cref="Touched"/> (final coordinates), so writing a value the entry already holds changes nothing;
///  - insertions (<see cref="Insert"/>): <c>count</c> zero bytes at an offset, shifting everything after it up to
///    <see cref="EditEnd"/> and dropping the last <c>count</c> bytes before <see cref="EditEnd"/>. In a character slot,
///    EditEnd is the end of the size field's range (0xC0004) and the dropped bytes are stale buffer content after the
///    last directory section (er-save-manager slot.py: "Everything after the last section is stale buffer content that
///    the game ignores, which is what absorbs growth"). Bytes after EditEnd (the AES padding) never move.
/// All insertions must be made before any in-place write, in descending offset order, so that every recorded
/// insertion offset is also an offset in the original entry (<see cref="Insertions"/> are in original coordinates).
/// </summary>
public sealed class Ds3ByteEditor
{
    readonly List<(int Offset, int Length)> _touched = [];
    readonly List<(int OldOffset, int Count)> _insertions = [];

    public byte[] Data { get; }
    public int EditEnd { get; }
    public IReadOnlyList<(int Offset, int Length)> Touched => _touched;
    public IReadOnlyList<(int OldOffset, int Count)> Insertions => _insertions;
    public bool Changed => _touched.Count > 0 || _insertions.Count > 0;

    public Ds3ByteEditor(byte[] original, int editEnd)
    {
        if (editEnd > original.Length || editEnd < 0) throw new ArgumentOutOfRangeException(nameof(editEnd));
        Data = (byte[])original.Clone();
        EditEnd = editEnd;
    }

    public uint U32(int off) => BinaryPrimitives.ReadUInt32LittleEndian(Data.AsSpan(off, 4));

    public void WriteU32(int off, uint value)
    {
        Span<byte> b = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(b, value);
        WriteBytes(off, b);
    }

    public void WriteI32(int off, int value) => WriteU32(off, unchecked((uint)value));

    public void WriteBytes(int off, ReadOnlySpan<byte> bytes)
    {
        if (off < 0 || off + bytes.Length > Data.Length) throw new ArgumentOutOfRangeException(nameof(off));
        int i = 0;
        while (i < bytes.Length)
        {
            if (Data[off + i] == bytes[i]) { i++; continue; }
            int start = i;
            while (i < bytes.Length && Data[off + i] != bytes[i]) { Data[off + i] = bytes[i]; i++; }
            _touched.Add((off + start, i - start));
        }
    }

    /// <summary>Inserts <paramref name="count"/> zero bytes at <paramref name="at"/> (see the class remarks).</summary>
    public void Insert(int at, int count)
    {
        if (_touched.Count > 0) throw new InvalidOperationException("insertions must come before in-place writes");
        if (_insertions.Count > 0 && at >= _insertions[^1].OldOffset)
            throw new InvalidOperationException("insertions must be made in descending offset order");
        if (count <= 0 || at < 0 || at + count > EditEnd) throw new ArgumentOutOfRangeException(nameof(at));
        Buffer.BlockCopy(Data, at, Data, at + count, EditEnd - at - count);
        Array.Clear(Data, at, count);
        _insertions.Add((at, count));
    }

    /// <summary>
    /// Records, as in-place writes, the bytes in [0, <paramref name="length"/>) that differ from <paramref name="original"/>.
    /// Used for the slot header's section directory, which <see cref="Insert"/> callers update directly; only valid when
    /// every insertion lies at or after <paramref name="length"/>, so those bytes never moved.
    /// </summary>
    public void RecordDirectChanges(byte[] original, int length)
    {
        if (_insertions.Any(i => i.OldOffset < length)) throw new InvalidOperationException("an insertion moved these bytes");
        int i = 0;
        while (i < length)
        {
            if (Data[i] == original[i]) { i++; continue; }
            int start = i;
            while (i < length && Data[i] != original[i]) i++;
            _touched.Add((start, i - start));
        }
    }

    /// <summary>Where a byte of the original entry sits now, or -1 when an insertion pushed it past <see cref="EditEnd"/>.</summary>
    public int MapOriginal(int oldOffset)
    {
        if (oldOffset >= EditEnd) return oldOffset;
        int q = oldOffset;
        foreach (var (at, n) in _insertions) if (at <= oldOffset) q += n;
        return q < EditEnd ? q : -1;
    }

    /// <summary>Ranges (final coordinates) holding inserted bytes.</summary>
    public IEnumerable<(int Offset, int Length)> InsertedRanges()
    {
        var asc = _insertions.OrderBy(x => x.OldOffset).ToList();
        int shift = 0;
        foreach (var (at, n) in asc) { yield return (at + shift, n); shift += n; }
    }

    /// <summary>
    /// Compares the edited entry with the original: every original byte must be at its mapped place with the same value,
    /// unless that place is a recorded in-place write. Returns null when that holds, else a description of the first
    /// byte that differs. Also counts what changed.
    /// </summary>
    public string? VerifyOnlyRecordedChanges(byte[] original, byte[] edited, out int bytesWritten, out int bytesInserted, out int bytesDropped)
    {
        bytesWritten = _touched.Sum(t => t.Length);
        bytesInserted = _insertions.Sum(i => i.Count);
        bytesDropped = 0;
        if (original.Length != edited.Length) return $"length {edited.Length} != original {original.Length}";
        var touched = new bool[edited.Length];
        foreach (var (o, l) in _touched) for (int i = o; i < o + l; i++) touched[i] = true;
        // ok[q]: q holds an original byte (mapped there) or an inserted one. Filled per range instead of per byte.
        var ok = new bool[edited.Length];
        foreach (var (o, l) in InsertedRanges()) for (int i = o; i < o + l; i++) ok[i] = true;

        // The original bytes map onto the edited entry in runs of constant shift: [0, EditEnd) is cut at every insertion
        // offset (ascending), the shift growing by each insertion's count; a byte whose new place reaches EditEnd is dropped;
        // bytes from EditEnd on never move. Within a run, equal stretches are skipped with a vectorised compare and only the
        // differing bytes are looked at, in ascending original offset, so the first byte reported is the one the former
        // byte-by-byte walk (MapOriginal per byte) reported, and the dropped count is the same.
        var asc = _insertions.OrderBy(x => x.OldOffset).ToList();
        int shift = 0, start = 0;
        for (int k = 0; k <= asc.Count; k++)
        {
            int end = k < asc.Count ? Math.Min(asc[k].OldOffset, EditEnd) : EditEnd;
            if (end > start)
            {
                string? why = CompareRun(original, edited, touched, ok, start, end, shift, ref bytesDropped);
                if (why != null) return why;
            }
            if (k < asc.Count) { start = Math.Max(start, end); shift += asc[k].Count; }
        }
        if (original.Length > EditEnd)
        {
            string? why = CompareRun(original, edited, touched, ok, EditEnd, original.Length, 0, ref bytesDropped);
            if (why != null) return why;
        }
        int gap = ok.AsSpan().IndexOf(false);
        if (gap >= 0) return $"byte at 0x{gap:X} is neither an original byte nor an inserted one";
        return null;
    }

    /// <summary>Original bytes [from, to) sit at +<paramref name="shift"/> (dropped where that reaches <see cref="EditEnd"/>,
    /// for bytes before EditEnd). Marks their places in <paramref name="ok"/>; returns the first untouched byte that differs.</summary>
    string? CompareRun(byte[] original, byte[] edited, bool[] touched, bool[] ok, int from, int to, int shift, ref int dropped)
    {
        int keep = from < EditEnd ? Math.Clamp(EditEnd - shift, from, to) : to;
        if (keep > from)
        {
            var a = original.AsSpan(from, keep - from);
            var b = edited.AsSpan(from + shift, keep - from);
            for (int i = Common.ByteDiff.NextDifference(a, b, 0); i >= 0; i = Common.ByteDiff.NextDifference(a, b, i + 1))
            {
                int p = from + i, q = p + shift;
                if (!touched[q]) return $"byte at 0x{q:X} (original 0x{p:X}) changed although nothing was written there";
            }
            ok.AsSpan(from + shift, keep - from).Fill(true);
        }
        dropped += to - keep;
        return null;
    }
}
