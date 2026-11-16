using System.Buffers.Binary;
using Lordran.Tools.Formats.Havok;

namespace GearPort.MovesetsDs3;

/// <summary>
/// Byte-level editor for hk_2014.1.0-r1 x64 packfiles WITHOUT reflection (DS3's clips and behaviour files ship with an
/// empty __types__ section, research ds3-target-movesets.md T4/T5). The __data__ section (always the last section in these
/// files) is cut into blocks at every object start and every local-fixup destination (array payloads, strings); a block
/// can be replaced by bytes of another length (later blocks move, every fixup is relocated), bytes can be patched in
/// place, new blocks appended after the data, and fixups added or re-pointed. Pointers in these files are only ever
/// expressed through fixups, so relocation is exact. With no replacement the original data section stays a byte-identical
/// prefix of the written one (the behaviour edits rely on that: vanilla objects keep their offsets).
/// </summary>
public sealed class HkPackEdit
{
    readonly byte[] file;
    readonly HkPackfile pf;
    readonly int di, dataStart;
    byte[] data;                                        // the original data section (patched in place)
    readonly List<(int Src, int Dst)> local = [];
    readonly List<(int Src, int Sec, int Dst)> global = [];
    readonly List<(int Src, int Sec, int Off)> virt = [];
    readonly SortedDictionary<int, byte[]> replaced = [];   // block start → new bytes
    readonly List<byte> appended = [];                  // after the (aligned) original data
    public HkPackfile Packfile => pf;
    public int DataSection => di;
    public int OriginalDataSize { get; }
    /// <summary>Offset (section-relative, in the written file) where the appended area starts.</summary>
    public int AppendBase { get; }

    public HkPackEdit(byte[] bytes)
    {
        file = bytes;
        pf = new HkPackfile(bytes);
        di = pf.Sections.FindIndex(s => s.Name == "__data__");
        if (di != pf.Sections.Count - 1) throw new NotSupportedException("packfile: __data__ is not the last section");
        var d = pf.Sections[di];
        dataStart = d.Start;
        OriginalDataSize = d.DataSize;
        data = bytes[d.Start..(d.Start + d.DataSize)];
        AppendBase = Align(OriginalDataSize, 16);
        // ordered fixup tables (the reader's dictionaries lose the order)
        for (int p = d.Start + d.LocalFixups; p + 8 <= d.Start + d.GlobalFixups; p += 8)
        { int s = I32(bytes, p); if (s != -1) local.Add((s, I32(bytes, p + 4))); }
        for (int p = d.Start + d.GlobalFixups; p + 12 <= d.Start + d.VirtualFixups; p += 12)
        { int s = I32(bytes, p); if (s != -1) global.Add((s, I32(bytes, p + 4), I32(bytes, p + 8))); }
        for (int p = d.Start + d.VirtualFixups; p + 12 <= d.Start + d.Exports; p += 12)
        { int s = I32(bytes, p); if (s != -1) virt.Add((s, I32(bytes, p + 4), I32(bytes, p + 8))); }
    }

    static int I32(byte[] b, int at) => BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(at));
    public static int Align(int v, int a) => (v + a - 1) / a * a;

    // ------------------------------------------------------------------ reading (original data)
    public int ReadI32(int off) => off >= AppendBase ? I32([.. appended], off - AppendBase) : I32(data, off);
    public byte[] Bytes(int off, int len) => data[off..(off + len)];
    public int? LocalDst(int src) { foreach (var (s, d) in local) if (s == src) return d; return null; }
    public string CString(int off) { int e = off; while (data[e] != 0) e++; return System.Text.Encoding.ASCII.GetString(data, off, e - off); }
    public IReadOnlyList<(int Src, int Dst)> Locals => local;
    public IReadOnlyList<(int Src, int Sec, int Dst)> Globals => global;
    public IReadOnlyList<(int Src, int Sec, int Off)> Virtuals => virt;

    // ------------------------------------------------------------------ editing
    public void Patch(int off, ReadOnlySpan<byte> bytes)
    {
        if (off >= AppendBase) { for (int i = 0; i < bytes.Length; i++) appended[off - AppendBase + i] = bytes[i]; return; }
        bytes.CopyTo(data.AsSpan(off));
    }
    public void PatchI32(int off, int v) { Span<byte> b = stackalloc byte[4]; BinaryPrimitives.WriteInt32LittleEndian(b, v); Patch(off, b); }
    public void PatchF32(int off, float v) { Span<byte> b = stackalloc byte[4]; BinaryPrimitives.WriteSingleLittleEndian(b, v); Patch(off, b); }

    /// <summary>Replaces the block that starts at <paramref name="blockStart"/> (an object or a local-fixup destination)
    /// with <paramref name="bytes"/> (padded to 16). Fixups whose source lies in the old block are dropped unless they are
    /// added again with <see cref="AddLocalInBlock"/>.</summary>
    public void ReplaceBlock(int blockStart, byte[] bytes)
    {
        if (!Boundaries().Contains(blockStart)) throw new ArgumentException($"no block starts at 0x{blockStart:X}");
        replaced[blockStart] = bytes;
    }

    /// <summary>Appends bytes after the data (aligned); returns their section-relative offset in the written file.</summary>
    public int Append(ReadOnlySpan<byte> bytes, int align = 16)
    {
        while ((AppendBase + appended.Count) % align != 0) appended.Add(0);
        int at = AppendBase + appended.Count;
        foreach (var b in bytes) appended.Add(b);
        return at;
    }
    public int AppendString(string s) { var b = System.Text.Encoding.ASCII.GetBytes(s + "\0"); return Append(b, 16); }

    public void AddLocal(int src, int dst) => local.Add((src, dst));
    public void AddGlobal(int src, int dst) => global.Add((src, di, dst));
    public void AddVirtual(int src, int nameSection, int nameOffset) => virt.Add((src, nameSection, nameOffset));
    public void RetargetLocal(int src, int dst)
    {
        int i = local.FindIndex(x => x.Src == src);
        if (i < 0) throw new InvalidOperationException($"no local fixup at 0x{src:X}");
        local[i] = (src, dst);
    }
    /// <summary>The (class-name section, offset) of an existing object's class, for new objects of the same class.</summary>
    public (int Sec, int Off) ClassNameOf(int objOffset) { var v = virt.First(x => x.Src == objOffset); return (v.Sec, v.Off); }

    SortedSet<int> Boundaries()
    {
        var s = new SortedSet<int> { 0, OriginalDataSize };
        foreach (var v in virt) if (v.Src < OriginalDataSize) s.Add(v.Src);
        foreach (var l in local) if (l.Dst < OriginalDataSize) s.Add(l.Dst);
        return s;
    }

    // ------------------------------------------------------------------ writing
    public byte[] Write()
    {
        // block relocation map (original offset → new offset); blocks keep their alignment because every growth is a
        // multiple of 16
        var bounds = Boundaries().ToList();
        var outData = new List<byte>(data.Length + appended.Count + 64);
        var starts = new List<(int Old, int New, int OldLen, bool Replaced)>();
        for (int i = 0; i + 1 < bounds.Count; i++)
        {
            int a = bounds[i], b = bounds[i + 1];
            int at = outData.Count;
            if (replaced.TryGetValue(a, out var nb))
            {
                outData.AddRange(nb);
                // keep the delta a multiple of 16 so later blocks keep their alignment
                int grow = nb.Length - (b - a);
                while (((outData.Count - at) - (b - a)) % 16 != 0) outData.Add(0);
                starts.Add((a, at, b - a, true));
            }
            else { outData.AddRange(new ArraySegment<byte>(data, a, b - a)); starts.Add((a, at, b - a, false)); }
        }
        int newDataEnd = outData.Count;
        int appendDelta = Align(newDataEnd, 16) - AppendBase;
        while (outData.Count < Align(newDataEnd, 16)) outData.Add(0);
        outData.AddRange(appended);
        while (outData.Count % 16 != 0) outData.Add(0);

        int Map(int off, bool isDst)
        {
            if (off >= AppendBase) return off + appendDelta;
            // binary search the block containing off
            int lo = 0, hi = starts.Count - 1;
            while (lo < hi) { int m = (lo + hi + 1) / 2; if (starts[m].Old <= off) lo = m; else hi = m - 1; }
            var s = starts[lo];
            if (s.Replaced && off != s.Old && !isDst) return -1;   // a fixup source inside a replaced block: dropped
            return s.New + (off - s.Old);
        }
        var lf = new List<(int, int)>(); var gf = new List<(int, int, int)>(); var vf = new List<(int, int, int)>();
        foreach (var (s, d) in local) { int ns = Map(s, false); if (ns < 0) continue; lf.Add((ns, Map(d, true))); }
        foreach (var (s, sec, d) in global) { int ns = Map(s, false); if (ns < 0) continue; gf.Add((ns, sec, sec == di ? Map(d, true) : d)); }
        foreach (var (s, sec, no) in virt) { int ns = Map(s, false); if (ns < 0) continue; vf.Add((ns, sec, no)); }
        foreach (var (s, d) in extraLocal) lf.Add((s, d));

        var d0 = pf.Sections[di];
        var o = new List<byte>(dataStart + outData.Count + 16 * (lf.Count + gf.Count + vf.Count) + 64);
        o.AddRange(new ArraySegment<byte>(file, 0, dataStart));
        o.AddRange(outData);
        int localOff = outData.Count;
        foreach (var (s, d) in lf) { Add32(o, s); Add32(o, d); }
        Pad(o, dataStart);
        int globalOff = o.Count - dataStart;
        foreach (var (s, sec, d) in gf) { Add32(o, s); Add32(o, sec); Add32(o, d); }
        Pad(o, dataStart);
        int virtOff = o.Count - dataStart;
        foreach (var (s, sec, off) in vf) { Add32(o, s); Add32(o, sec); Add32(o, off); }
        Pad(o, dataStart);
        int end = o.Count - dataStart;
        var res = o.ToArray();
        // section header of __data__ (FileVersion 11: 0x40-byte headers after the 0x40 header + predicates)
        int headerEnd = 0x40 + (pf.FileVersion >= 11 ? pf.Predicates.Length : 0);
        int h = headerEnd + di * (pf.FileVersion >= 11 ? 0x40 : 0x30);
        if (BinaryPrimitives.ReadInt32LittleEndian(res.AsSpan(h + 0x14)) != dataStart) throw new InvalidDataException("packfile: data section header not found");
        void W(int at, int v) => BinaryPrimitives.WriteInt32LittleEndian(res.AsSpan(h + at), v);
        W(0x18, localOff); W(0x1C, globalOff); W(0x20, virtOff); W(0x24, end); W(0x28, end); W(0x2C, end);
        return res;
    }

    readonly List<(int Src, int Dst)> extraLocal = [];
    /// <summary>A local fixup for a replaced block's own content, given in WRITTEN offsets (call after laying it out with
    /// <see cref="WrittenOffsetOf"/>).</summary>
    public void AddLocalInBlock(int writtenSrc, int writtenDst) => extraLocal.Add((writtenSrc, writtenDst));

    /// <summary>Where an original offset lands in the written file (blocks before it may have been replaced).</summary>
    public int WrittenOffsetOf(int off)
    {
        int delta = 0;
        var bounds = Boundaries().ToList();
        for (int i = 0; i + 1 < bounds.Count && bounds[i] < off; i++)
            if (replaced.TryGetValue(bounds[i], out var nb))
            {
                if (off < bounds[i + 1]) return bounds[i] + delta + (off - bounds[i]);
                int len = nb.Length; int old = bounds[i + 1] - bounds[i];
                while ((len - old) % 16 != 0) len++;
                delta += len - old;
            }
        return off + delta;
    }

    static void Add32(List<byte> o, int v) { o.Add((byte)v); o.Add((byte)(v >> 8)); o.Add((byte)(v >> 16)); o.Add((byte)(v >> 24)); }
    static void Pad(List<byte> o, int start) { while ((o.Count - start) % 16 != 0) o.Add(0xFF); }
}
