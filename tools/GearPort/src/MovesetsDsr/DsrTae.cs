using System.Buffers.Binary;
using System.Text;

namespace GearPort.MovesetsDsr;

/// <summary>
/// DSR (DS1 Remastered) player TAE, version 0x1000B, as the game ships it in c0000.anibnd (taeNew\x64\aNN.tae). Own
/// reader/writer because SoulsFormats' DS1 TAE writer produces files it cannot read back (research dsr-movesets.md E5).
/// Layout (OBSERVED on all 105 vanilla files; the writer reproduces every one byte for byte, <see cref="SelfTest"/>):
/// all offsets and "varints" are 32-bit little-endian.
/// <code>
/// 0x00 "TAE " 00 00 00 00 | 0B 00 01 00 | fileSize | 0x40 1 0x50 0x70 | i16 2, i16 1 | 0 | 24 x 00
/// 0x40 flags[8] | u8 1, u8 0, 6 x 00 | 0x50 ID (2000 + category) | animCount | animHeadersOffset | animGroupsOffset
/// 0x60 0x90 | animCount | firstBodyOffset | 0 | 1 | 0x80 | i64 0 | ID | ID | 0x50 | i64 0 | 0x98
/// 0x98 skeletonNameOffset | sibNameOffset | 0 | 0 | names (UTF-16, NUL)
/// anim headers: (id, bodyOffset) each; anim groups: count, offset, then (firstId, lastId, headerOffset) per run of
/// consecutive ids; anim bodies (28 bytes each): eventCount, eventHeadersOffset, groupCount (0), groupsOffset (0),
/// timesCount, timesOffset, animFileOffset; then per animation: anim file block, name, times (sorted unique floats),
/// event headers (startTimePtr, endTimePtr, bodyPtr), event bodies (type, paramsOffset or 0, params).
/// anim file block: type (0 Standard / 1 ImportOtherAnim), nameOffsetOffset (= block + 8), nameOffset, then
/// Standard: u8 loop, u8 importsHkx, u8 delayLoad, u8 0, i32 importSourceAnimId, i32 0;
/// Import: i32 importFromAnimId (category·10⁴ + local), i32 unknown, i32 0, i32 0.
/// </code>
/// </summary>
public sealed class DsrTae
{
    public byte[] Flags = new byte[8];
    public int Id;
    public string SkeletonName = "skeleton.HKXwin", SibName = "c9990.SIB";
    public List<Anim> Anims = [];

    public sealed class Anim
    {
        public long Id;
        /// <summary>0 = Standard, 1 = ImportOtherAnim.</summary>
        public int FileType;
        public string? Name;                 // UTF-16 file name ("a25_3000.HKXwin"); null = none
        public bool Loop, ImportsHkx, DelayLoad;
        public int ImportHkxSourceId = -1;   // Standard: hkx of another animation (category·10⁴ + local), -1 none
        public int ImportFromId, ImportUnknown;  // ImportOtherAnim
        public List<Event> Events = [];
        public override string ToString() => $"{Id} {(FileType == 1 ? $"import {ImportFromId}" : Name)} ({Events.Count} events)";
    }

    public sealed class Event
    {
        public int Type;
        public float Start, End;
        public byte[]? Params;   // null = no params (params offset 0)
        public Event Clone() => new() { Type = Type, Start = Start, End = End, Params = Params?.ToArray() };
        public int I32(int at) => BinaryPrimitives.ReadInt32LittleEndian(Params.AsSpan(at));
        public override string ToString() => $"[{Type} {Start:0.###}-{End:0.###} {(Params == null ? "-" : Convert.ToHexString(Params))}]";
    }

    public Anim? Find(long id) => Anims.FirstOrDefault(a => a.Id == id);

    static int R(byte[] b, int o) => BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(o));
    static float Rf(byte[] b, int o) => BinaryPrimitives.ReadSingleLittleEndian(b.AsSpan(o));
    static string Utf16(byte[] b, int o)
    {
        int e = o;
        while (e + 1 < b.Length && (b[e] != 0 || b[e + 1] != 0)) e += 2;
        return Encoding.Unicode.GetString(b, o, e - o);
    }

    public static DsrTae Read(byte[] b)
    {
        if (Encoding.ASCII.GetString(b, 0, 4) != "TAE " || R(b, 8) != 0x1000B || b[7] != 0)
            throw new InvalidDataException("not a DSR (0x1000B, 32-bit offsets) TAE");
        var t = new DsrTae { Flags = b[0x40..0x48], Id = R(b, 0x50) };
        int count = R(b, 0x54), headers = R(b, 0x58);
        t.SkeletonName = Utf16(b, R(b, 0x98));
        t.SibName = Utf16(b, R(b, 0x9C));
        // every offset that starts a block (for the last event's params length)
        var starts = new SortedSet<int> { b.Length };   // a name is present when its offset is not the start of the next block
        var bodies = new List<(long Id, int Body)>();
        for (int i = 0; i < count; i++) bodies.Add((R(b, headers + 8 * i), R(b, headers + 8 * i + 4)));
        foreach (var (_, body) in bodies)
        {
            int ev = R(b, body), eh = R(b, body + 4), tc = R(b, body + 16), to = R(b, body + 20), af = R(b, body + 24);
            if (R(b, body + 8) != 0 || R(b, body + 12) != 0) throw new InvalidDataException($"TAE {t.Id}: event groups are not supported");
            starts.Add(af); if (tc > 0) starts.Add(to); if (ev > 0) starts.Add(eh);
            for (int e = 0; e < ev; e++) { int eb = R(b, eh + 12 * e + 8); starts.Add(eb); }
        }
        foreach (var (id, body) in bodies)
        {
            var a = new Anim { Id = id };
            int ev = R(b, body), eh = R(b, body + 4), af = R(b, body + 24);
            a.FileType = R(b, af);
            int nameOff = R(b, R(b, af + 4));
            if (a.FileType == 0)
            {
                a.Loop = b[af + 12] != 0; a.ImportsHkx = b[af + 13] != 0; a.DelayLoad = b[af + 14] != 0;
                a.ImportHkxSourceId = R(b, af + 16);
                if (nameOff != af + 24) throw new InvalidDataException($"TAE {t.Id} anim {id}: name not right after the file block");
                if (!starts.Contains(nameOff)) a.Name = Utf16(b, nameOff);
            }
            else if (a.FileType == 1)
            {
                a.ImportFromId = R(b, af + 12); a.ImportUnknown = R(b, af + 16);
                if (nameOff != af + 28) throw new InvalidDataException($"TAE {t.Id} anim {id}: import block name offset {nameOff:X}");
                if (!starts.Contains(nameOff)) a.Name = Utf16(b, nameOff);
            }
            else throw new InvalidDataException($"TAE {t.Id} anim {id}: file type {a.FileType}");
            for (int e = 0; e < ev; e++)
            {
                int h = eh + 12 * e, eb = R(b, h + 8), po = R(b, eb + 4);
                var x = new Event { Start = Rf(b, R(b, h)), End = Rf(b, R(b, h + 4)), Type = R(b, eb) };
                if (po != 0)
                {
                    if (po != eb + 8) throw new InvalidDataException($"TAE {t.Id} anim {id} event {e}: params not right after the body");
                    int end = starts.First(s => s > eb);
                    x.Params = b[po..end];
                }
                a.Events.Add(x);
            }
            t.Anims.Add(a);
        }
        return t;
    }

    sealed class W
    {
        public List<byte> B = [];
        public int Pos => B.Count;
        public void I(int v) { Span<byte> s = stackalloc byte[4]; BinaryPrimitives.WriteInt32LittleEndian(s, v); B.AddRange(s.ToArray()); }
        public void F(float v) { Span<byte> s = stackalloc byte[4]; BinaryPrimitives.WriteSingleLittleEndian(s, v); B.AddRange(s.ToArray()); }
        public void Set(int at, int v) { var s = new byte[4]; BinaryPrimitives.WriteInt32LittleEndian(s, v); for (int i = 0; i < 4; i++) B[at + i] = s[i]; }
        public void Str(string s) { B.AddRange(Encoding.Unicode.GetBytes(s)); B.Add(0); B.Add(0); }
        public void Pad4() { while (B.Count % 4 != 0) B.Add(0); }
    }

    public byte[] Write()
    {
        var w = new W();
        w.B.AddRange("TAE "u8.ToArray()); w.I(0); w.I(0x1000B); w.I(0); w.I(0x40); w.I(1); w.I(0x50); w.I(0x70);
        w.B.AddRange(new byte[] { 2, 0, 1, 0 }); w.I(0); w.B.AddRange(new byte[24]);
        w.B.AddRange(Flags); w.B.AddRange(new byte[] { 1, 0, 0, 0, 0, 0, 0, 0 });
        w.I(Id); w.I(Anims.Count); int pHeaders = w.Pos; w.I(0); int pGroups = w.Pos; w.I(0);
        w.I(0x90); w.I(Anims.Count); int pFirst = w.Pos; w.I(0); w.I(0); w.I(1); w.I(0x80); w.I(0); w.I(0);
        w.I(Id); w.I(Id); w.I(0x50); w.I(0); w.I(0); w.I(0x98);
        int pSkel = w.Pos; w.I(0); int pSib = w.Pos; w.I(0); w.I(0); w.I(0);
        w.Set(pSkel, w.Pos); w.Str(SkeletonName);
        w.Set(pSib, w.Pos); w.Str(SibName); w.Pad4();
        w.Set(pHeaders, w.Pos);
        var hdr = new int[Anims.Count];
        for (int i = 0; i < Anims.Count; i++) { hdr[i] = w.Pos; w.I((int)Anims[i].Id); w.I(0); }
        // groups: runs of consecutive ids
        var runs = new List<(int First, int Last, int Header)>();
        for (int i = 0; i < Anims.Count; i++)
            if (runs.Count > 0 && Anims[i].Id == runs[^1].Last + 1) runs[^1] = (runs[^1].First, (int)Anims[i].Id, runs[^1].Header);
            else runs.Add(((int)Anims[i].Id, (int)Anims[i].Id, hdr[i]));
        w.Set(pGroups, w.Pos); w.I(runs.Count); w.I(w.Pos + 4);
        foreach (var r in runs) { w.I(r.First); w.I(r.Last); w.I(r.Header); }
        var body = new int[Anims.Count];
        w.Set(pFirst, w.Pos);
        for (int i = 0; i < Anims.Count; i++) { body[i] = w.Pos; w.Set(hdr[i] + 4, w.Pos); for (int k = 0; k < 7; k++) w.I(0); }
        for (int i = 0; i < Anims.Count; i++)
        {
            var a = Anims[i];
            int bo = body[i];
            w.Set(bo + 24, w.Pos);
            int af = w.Pos;
            w.I(a.FileType); w.I(af + 8); int pName = w.Pos; w.I(0);
            if (a.FileType == 0)
            {
                w.B.Add((byte)(a.Loop ? 1 : 0)); w.B.Add((byte)(a.ImportsHkx ? 1 : 0)); w.B.Add((byte)(a.DelayLoad ? 1 : 0)); w.B.Add(0);
                w.I(a.ImportHkxSourceId); w.I(0);
                w.Set(pName, w.Pos);
                if (a.Name != null) { w.Str(a.Name); w.Pad4(); }
            }
            else
            {
                w.I(a.ImportFromId); w.I(a.ImportUnknown); w.I(0); w.I(0);
                w.Set(pName, w.Pos);
                if (a.Name != null) { w.Str(a.Name); w.Pad4(); }
            }
            if (a.Events.Count == 0) continue;
            var times = a.Events.SelectMany(e => new[] { e.Start, e.End }).Distinct().Order().ToList();
            var tPos = new Dictionary<float, int>();
            w.Set(bo + 16, times.Count); w.Set(bo + 20, w.Pos);
            foreach (float t in times) { tPos[t] = w.Pos; w.F(t); }
            w.Set(bo, a.Events.Count); w.Set(bo + 4, w.Pos);
            int eh = w.Pos;
            foreach (var e in a.Events) { w.I(tPos[e.Start]); w.I(tPos[e.End]); w.I(0); }
            for (int k = 0; k < a.Events.Count; k++)
            {
                var e = a.Events[k];
                w.Set(eh + 12 * k + 8, w.Pos);
                w.I(e.Type);
                if (e.Params == null) w.I(0);
                else { w.I(w.Pos + 4); w.B.AddRange(e.Params); }
            }
        }
        w.Set(0x0C, w.Pos);
        return w.B.ToArray();
    }

    /// <summary>Read + write every vanilla TAE: the writer must reproduce each file byte for byte.</summary>
    public static List<string> SelfTest(IEnumerable<(string Name, byte[] Bytes)> files)
    {
        var bad = new List<string>();
        foreach (var (name, bytes) in files)
        {
            try
            {
                var re = Read(bytes).Write();
                if (!re.AsSpan().SequenceEqual(bytes))
                {
                    int i = 0; while (i < Math.Min(re.Length, bytes.Length) && re[i] == bytes[i]) i++;
                    bad.Add($"{name}: differs at 0x{i:X} (sizes {bytes.Length} / {re.Length})");
                }
            }
            catch (Exception e) { bad.Add($"{name}: {e.Message}"); }
        }
        return bad;
    }
}
