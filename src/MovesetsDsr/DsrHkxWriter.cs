using System.Buffers.Binary;
using System.Text;
using Lordran.Tools.Formats.Havok;

namespace GearPort.MovesetsDsr;

/// <summary>
/// Writes DSR player animations: Havok 2015 binary tagfiles ("TAG0", SDK 20150100) with the object graph every vanilla
/// c0000 clip has (research dsr-movesets.md E8: 2143/2143 clips are hkRootLevelContainer → hkaAnimationContainer →
/// hkaSplineCompressedAnimation + hkaAnimationBinding (61 tracks, identity track → bone map) [+ hkaDefaultAnimatedReferenceFrame]).
/// A vanilla clip is the template: its SDKV and TYPE chunks are copied verbatim (so the game sees exactly the type
/// descriptions it ships); DATA is re-laid out item by item with the animation's arrays (data, blockOffsets,
/// floatBlockOffsets, referenceFrameSamples) and scalars replaced; ITEM gets the new offsets/counts and PTCH the moved
/// pointer locations (pointers in DATA hold item indices, so they need no change). Rebuilding the template with nothing
/// replaced gives the template's bytes back (<see cref="Identity"/>, checked in the verifier).
/// </summary>
public sealed class DsrHkxWriter
{
    sealed record Chunk(string Tag, int Flags, byte[] Body);
    readonly byte[] sdkv, type;
    readonly byte[] data;
    readonly List<(uint TypeFlags, int Offset, int Count)> items = [];
    readonly List<(int Type, List<int> Offsets)> patches = [];
    readonly int[] elemSize;
    readonly int animItem, refItem;
    readonly Dictionary<string, (int Offset, int Size)> animFields = [], refFields = [];
    public int TrackCount { get; }

    public DsrHkxWriter(byte[] template)
    {
        var tf = new HkTagfile(template);
        var top = Chunks(template, 0, template.Length);
        if (top.Count != 1 || top[0].Tag != "TAG0") throw new InvalidDataException("template is not a TAG0 tagfile");
        var kids = Chunks(top[0].Body, 0, top[0].Body.Length);
        sdkv = kids.First(c => c.Tag == "SDKV").Body;
        data = kids.First(c => c.Tag == "DATA").Body;
        type = kids.First(c => c.Tag == "TYPE").Body;
        var indx = Chunks(kids.First(c => c.Tag == "INDX").Body, 0, kids.First(c => c.Tag == "INDX").Body.Length);
        var item = indx.First(c => c.Tag == "ITEM").Body;
        for (int i = 0; i + 12 <= item.Length; i += 12)
            items.Add((BinaryPrimitives.ReadUInt32LittleEndian(item.AsSpan(i)), BinaryPrimitives.ReadInt32LittleEndian(item.AsSpan(i + 4)), BinaryPrimitives.ReadInt32LittleEndian(item.AsSpan(i + 8))));
        var ptch = indx.First(c => c.Tag == "PTCH").Body;
        for (int p = 0; p < ptch.Length;)
        {
            int ti = BinaryPrimitives.ReadInt32LittleEndian(ptch.AsSpan(p)), n = BinaryPrimitives.ReadInt32LittleEndian(ptch.AsSpan(p + 4));
            patches.Add((ti, Enumerable.Range(0, n).Select(k => BinaryPrimitives.ReadInt32LittleEndian(ptch.AsSpan(p + 8 + 4 * k))).ToList()));
            p += 8 + 4 * n;
        }
        if (items.Count != tf.Items.Count) throw new InvalidDataException("ITEM parse mismatch");
        elemSize = tf.Items.Select(it => it.Type == null ? 0 : HkTagfile.SizeOf(it.Type)).ToArray();
        animItem = tf.Items.FindIndex(it => it.Type?.Name == "hkaSplineCompressedAnimation" && (it.Flags & 0x10) != 0);
        refItem = tf.Items.FindIndex(it => it.Type?.Name == "hkaDefaultAnimatedReferenceFrame" && (it.Flags & 0x10) != 0);
        if (animItem < 0) throw new InvalidDataException("template has no hkaSplineCompressedAnimation");
        foreach (var f in tf.Items[animItem].Type!.AllFields()) animFields[f.Name] = (f.Offset, HkTagfile.SizeOf(f.Type));
        if (refItem >= 0) foreach (var f in tf.Items[refItem].Type!.AllFields()) refFields[f.Name] = (f.Offset, HkTagfile.SizeOf(f.Type));
        TrackCount = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(items[animItem].Offset + animFields["numberOfTransformTracks"].Offset));
    }

    static List<Chunk> Chunks(byte[] b, int pos, int end)
    {
        var l = new List<Chunk>();
        while (pos + 8 <= end)
        {
            uint head = BinaryPrimitives.ReadUInt32BigEndian(b.AsSpan(pos));
            int size = (int)(head & 0x3FFFFFFF);
            l.Add(new Chunk(Encoding.ASCII.GetString(b, pos + 4, 4), (int)(head >> 30), b[(pos + 8)..(pos + size)]));
            pos += size;
        }
        return l;
    }

    static byte[] ChunkBytes(string tag, int flags, byte[] body)
    {
        var o = new byte[8 + body.Length];
        BinaryPrimitives.WriteUInt32BigEndian(o, (uint)(flags << 30) | (uint)o.Length);
        Encoding.ASCII.GetBytes(tag).CopyTo(o, 4);
        body.CopyTo(o, 8);
        return o;
    }

    int ArrayItem(int objItem, Dictionary<string, (int Offset, int Size)> fields, string name) =>
        (int)BinaryPrimitives.ReadInt64LittleEndian(data.AsSpan(items[objItem].Offset + fields[name].Offset));

    /// <summary>The template rebuilt with nothing replaced (must equal the template's bytes).</summary>
    public byte[] Identity() => Build(new Dictionary<int, (byte[], int)>(), new Dictionary<(int, int), byte[]>());

    /// <summary>A new clip: <paramref name="enc"/> (61 transform tracks, bone order) and root motion samples (x, y, z, w per frame;
    /// null/empty = the template's reference frame zeroed).</summary>
    public byte[] Write(HkSplineEncoder.Result enc, IReadOnlyList<float[]> rootSamples)
    {
        var repl = new Dictionary<int, (byte[] Bytes, int Count)>();
        var scal = new Dictionary<(int Item, int At), byte[]>();
        void Arr(int obj, Dictionary<string, (int Offset, int Size)> f, string name, byte[] bytes, int count) => repl[ArrayItem(obj, f, name)] = (bytes, count);
        void I32(int obj, Dictionary<string, (int Offset, int Size)> f, string name, int v) { var b = new byte[4]; BinaryPrimitives.WriteInt32LittleEndian(b, v); scal[(obj, f[name].Offset)] = b; }
        void F32(int obj, Dictionary<string, (int Offset, int Size)> f, string name, float v) { var b = new byte[4]; BinaryPrimitives.WriteSingleLittleEndian(b, v); scal[(obj, f[name].Offset)] = b; }
        byte[] Ints(int[] a) { var b = new byte[4 * a.Length]; for (int i = 0; i < a.Length; i++) BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(4 * i), a[i]); return b; }

        Arr(animItem, animFields, "data", enc.Data, enc.Data.Length);
        Arr(animItem, animFields, "blockOffsets", Ints(enc.BlockOffsets), enc.BlockOffsets.Length);
        Arr(animItem, animFields, "floatBlockOffsets", Ints(enc.FloatBlockOffsets), enc.FloatBlockOffsets.Length);
        F32(animItem, animFields, "duration", enc.Duration);
        I32(animItem, animFields, "numFrames", enc.NumFrames);
        I32(animItem, animFields, "numBlocks", enc.NumBlocks);
        I32(animItem, animFields, "maxFramesPerBlock", enc.MaxFramesPerBlock);
        I32(animItem, animFields, "maskAndQuantizationSize", enc.MaskAndQuantizationSize);
        F32(animItem, animFields, "blockDuration", enc.BlockDuration);
        F32(animItem, animFields, "blockInverseDuration", 1f / enc.BlockDuration);
        F32(animItem, animFields, "frameDuration", enc.FrameDuration);
        if (refItem >= 0)
        {
            var s = rootSamples.Count > 0 ? rootSamples : Enumerable.Range(0, enc.NumFrames).Select(_ => new float[4]).ToList();
            var b = new byte[16 * s.Count];
            for (int i = 0; i < s.Count; i++) for (int k = 0; k < 4; k++) BinaryPrimitives.WriteSingleLittleEndian(b.AsSpan(16 * i + 4 * k), s[i][k]);
            Arr(refItem, refFields, "referenceFrameSamples", b, s.Count);
            F32(refItem, refFields, "duration", enc.Duration);
        }
        else if (rootSamples.Count > 0) throw new InvalidOperationException("template has no reference frame");
        return Build(repl, scal);
    }

    byte[] Build(Dictionary<int, (byte[] Bytes, int Count)> repl, Dictionary<(int Item, int At), byte[]> scal)
    {
        var nd = new List<byte>();
        var newOff = new int[items.Count];
        var newCount = new int[items.Count];
        // DATA order = the template's offset order (items are not stored in index order)
        foreach (int i in Enumerable.Range(1, items.Count - 1).OrderBy(i => items[i].Offset))
        {
            var (_, off, count) = items[i];
            byte[] bytes;
            if (repl.TryGetValue(i, out var r)) { bytes = r.Bytes; newCount[i] = r.Count; }
            else { bytes = data[off..(off + count * elemSize[i])]; newCount[i] = count; }
            foreach (var ((it, at), v) in scal.Where(kv => kv.Key.Item == i)) { bytes = bytes.ToArray(); v.CopyTo(bytes, at); }
            // keep at least the template's alignment of this item (largest power of two ≤ 16 dividing its offset)
            int align = off == 0 ? 16 : Math.Min(16, off & -off);
            while (nd.Count % align != 0) nd.Add(0);
            newOff[i] = nd.Count;
            nd.AddRange(bytes);
        }
        while (nd.Count < data.Length && nd.Count % 16 != 0) nd.Add(0);
        if (nd.Count % 16 != 0) while (nd.Count % 16 != 0) nd.Add(0);
        // template trailing bytes past the last item (identity): keep the template's DATA length when nothing moved
        if (repl.Count == 0 && scal.Count == 0 && nd.Count < data.Length) nd.AddRange(data[nd.Count..]);

        int Map(int old)
        {
            for (int i = 1; i < items.Count; i++)
            {
                var (_, off, count) = items[i];
                int len = Math.Max(1, count * elemSize[i]);
                if (old >= off && old < off + len)
                {
                    if (repl.ContainsKey(i)) throw new InvalidOperationException($"pointer inside replaced item {i}");
                    return newOff[i] + (old - off);
                }
            }
            throw new InvalidDataException($"pointer at 0x{old:X} is in no item");
        }
        var item = new byte[12 * items.Count];
        for (int i = 0; i < items.Count; i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(item.AsSpan(12 * i), items[i].TypeFlags);
            BinaryPrimitives.WriteInt32LittleEndian(item.AsSpan(12 * i + 4), i == 0 ? items[i].Offset : newOff[i]);
            BinaryPrimitives.WriteInt32LittleEndian(item.AsSpan(12 * i + 8), i == 0 ? items[i].Count : newCount[i]);
        }
        var ptch = new List<byte>();
        foreach (var (t, offs) in patches)
        {
            var b = new byte[8 + 4 * offs.Count];
            BinaryPrimitives.WriteInt32LittleEndian(b, t); BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(4), offs.Count);
            for (int k = 0; k < offs.Count; k++) BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(8 + 4 * k), Map(offs[k]));
            ptch.AddRange(b);
        }
        var indx = ChunkBytes("ITEM", 1, item).Concat(ChunkBytes("PTCH", 1, ptch.ToArray())).ToArray();
        var body = ChunkBytes("SDKV", 1, sdkv).Concat(ChunkBytes("DATA", 1, nd.ToArray())).Concat(ChunkBytes("TYPE", 0, type)).Concat(ChunkBytes("INDX", 0, indx)).ToArray();
        return ChunkBytes("TAG0", 0, body);
    }
}
