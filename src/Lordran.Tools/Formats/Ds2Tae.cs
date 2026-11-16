using System.Buffers.Binary;

namespace Lordran.Tools.Formats;

/// <summary>
/// In-place editor for DS2 SOTFS TimeAct files (<c>timeact/chr/cNNNNNN_pl|sfx|snd.tae</c>), session 8 (track chr step 2).
/// SoulsFormats reads them but its writer gives another layout (tae-roundtrip: 0/696 vanilla files byte-identical), so the
/// 1:1 pipeline edits the vanilla bytes in place and never moves anything. Layout (64-bit, from SoulsFormats' reader and
/// checked against c103000_pl.tae): header u32 animation count at 0x54, u64 offset of the animation table at 0x58; table
/// entries {u64 animation id, u64 record offset}; record {u64 event headers, u64 event groups, u64 times, u64 anim file
/// struct, i32 event count, i32 group count, i32 time count, i32 0}; event header {u64 start-time ptr, u64 end-time ptr,
/// u64 event data ptr}; times = the record's own f32 table; anim file struct {u32 type (0 = standard), u32 0, u64 p (= +0x10
/// or 0), at p: u64 name ptr, u8 loop, u8 30, u8, u8, i32 length}. The i32 is the clip length in frames at 30 fps (150/150
/// c103000_pl animations equal round(NSA duration × 30) of the clip their TimeAct track names, session 8); the byte before
/// is 30 (the frame rate, read by SoulsFormats as a bool).
/// </summary>
public sealed class Ds2Tae
{
    public readonly byte[] Bytes;
    public readonly Dictionary<long, int> Records = [];   // animation id → record offset

    public Ds2Tae(byte[] bytes)
    {
        Bytes = (byte[])bytes.Clone();
        if (BinaryPrimitives.ReadUInt32LittleEndian(Bytes) != 0x20454154) throw new InvalidDataException("not a TAE");
        int n = BinaryPrimitives.ReadInt32LittleEndian(Bytes.AsSpan(0x54));
        int tab = (int)BinaryPrimitives.ReadInt64LittleEndian(Bytes.AsSpan(0x58));
        for (int i = 0; i < n; i++)
            Records[BinaryPrimitives.ReadInt64LittleEndian(Bytes.AsSpan(tab + 16 * i))] = (int)BinaryPrimitives.ReadInt64LittleEndian(Bytes.AsSpan(tab + 16 * i + 8));
    }

    long L(int o) => BinaryPrimitives.ReadInt64LittleEndian(Bytes.AsSpan(o));
    int I(int o) => BinaryPrimitives.ReadInt32LittleEndian(Bytes.AsSpan(o));

    public int EventCount(long anim) => Records.TryGetValue(anim, out int r) ? I(r + 32) : 0;

    /// <summary>The event types and times of an animation (for reports).</summary>
    public List<(int Type, float Start, float End)> Events(long anim)
    {
        var list = new List<(int, float, float)>();
        if (!Records.TryGetValue(anim, out int r)) return list;
        int pEv = (int)L(r), n = I(r + 32);
        for (int k = 0; k < n; k++)
        {
            int h = pEv + 24 * k;
            list.Add((I((int)L(h + 16)), BitConverter.ToSingle(Bytes, (int)L(h)), BitConverter.ToSingle(Bytes, (int)L(h + 8))));
        }
        return list;
    }

    /// <summary>Length field (frames at 30 fps) of the animation's standard header, or null if it has none.</summary>
    int? LengthOffset(long anim)
    {
        if (!Records.TryGetValue(anim, out int r)) return null;
        int pf = (int)L(r + 24);
        if (pf == 0 || I(pf) != 0) return null;           // not a standard header
        int p = (int)L(pf + 8);
        return p == 0 ? null : p + 12;
    }

    public int? Length(long anim) => LengthOffset(anim) is int o ? I(o) : null;

    public void SetLength(long anim, int frames30)
    {
        if (LengthOffset(anim) is int o) BinaryPrimitives.WriteInt32LittleEndian(Bytes.AsSpan(o), frames30);
    }

    /// <summary>Drop every event of the animation (counts and pointers zeroed like vanilla event-less animations; the old
    /// event bytes stay as unreferenced data).</summary>
    public void ClearEvents(long anim)
    {
        if (!Records.TryGetValue(anim, out int r)) return;
        for (int k = 0; k < 3; k++) BinaryPrimitives.WriteInt64LittleEndian(Bytes.AsSpan(r + 8 * k), 0);
        BinaryPrimitives.WriteInt32LittleEndian(Bytes.AsSpan(r + 32), 0);
        BinaryPrimitives.WriteInt32LittleEndian(Bytes.AsSpan(r + 36), 0);
        BinaryPrimitives.WriteInt32LittleEndian(Bytes.AsSpan(r + 40), 0);
    }

    readonly HashSet<int> scaledTimes = [];

    /// <summary>Multiply every time of the animation's own time table by <paramref name="ratio"/> (each table entry once,
    /// even if two animations shared one).</summary>
    public void ScaleTimes(long anim, double ratio)
    {
        if (!Records.TryGetValue(anim, out int r)) return;
        int pT = (int)L(r + 16), n = I(r + 40);
        for (int k = 0; k < n; k++)
        {
            int o = pT + 4 * k;
            if (!scaledTimes.Add(o)) continue;
            float t = BitConverter.ToSingle(Bytes, o);
            BinaryPrimitives.WriteSingleLittleEndian(Bytes.AsSpan(o), (float)(t * ratio));
        }
    }
}
