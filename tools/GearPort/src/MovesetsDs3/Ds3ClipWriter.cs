using System.Buffers.Binary;
using System.Numerics;
using Lordran.Tools.Formats.Havok;

namespace GearPort.MovesetsDs3;

/// <summary>
/// Writes a DS3 player clip (aCCC_LLLLLL.hkx: hk_2014.1.0-r1 x64 packfile, hkRootLevelContainer → hkaAnimationContainer →
/// hkaSplineCompressedAnimation + hkaDefaultAnimatedReferenceFrame + hkaAnimationBinding, no reflection) by re-laying out
/// a vanilla DS3 clip of the same skeleton (<see cref="TemplateName"/>: 110 transform tracks bound 1:1 to the 110 bones,
/// no float tracks) with <see cref="HkPackEdit"/>: the spline data, block offsets, float block offsets and reference-frame
/// samples are replaced and the scalar fields patched. Field offsets are the ones <see cref="Movesets.Ds3AnimSource.ReadClip"/>
/// reads (research ds3-movesets / moveset-pipeline E1, E22) plus hkaSplineCompressedAnimation's block fields
/// (+0x44 mask/quantisation size, +0x48 block duration, +0x4C its inverse). The encoder is Echoes'
/// <see cref="HkSplineEncoder"/> (blocks of 256 frames, the layout DS3's own clips use: blockDuration 255 frames).
/// </summary>
public static class Ds3ClipWriter
{
    /// <summary>The vanilla clip used as layout template (c0000_a2x.anibnd.dcx).</summary>
    public const string TemplateName = "a025_030000.hkx";

    public sealed record Frames(List<(Vector3 T, Quaternion R, Vector3 S)[]> Tracks, List<float[]> RootMotion, float FrameDuration);

    public static byte[] Write(byte[] template, Frames f)
    {
        var e = new HkPackEdit(template);
        var pf = e.Packfile;
        int Obj(string cls) => pf.Objects.First(o => o.Class == cls).Offset;
        int sp = Obj("hkaSplineCompressedAnimation"), rf = Obj("hkaDefaultAnimatedReferenceFrame"), bi = Obj("hkaAnimationBinding");
        int tracks = e.ReadI32(sp + 0x18);
        if (tracks != f.Tracks.Count) throw new ArgumentException($"template has {tracks} tracks, clip {f.Tracks.Count}");
        if (e.ReadI32(sp + 0x1C) != 0) throw new InvalidDataException("template clip has float tracks");
        var enc = HkSplineEncoder.Encode(f.Tracks, [], f.FrameDuration);

        void Arr(int field, byte[] payload, int count)
        {
            int? dst = e.LocalDst(field) ?? throw new InvalidDataException($"template array at 0x{field:X} is empty");
            e.ReplaceBlock(dst.Value, payload);
            e.PatchI32(field + 8, count);
            e.PatchI32(field + 12, count | unchecked((int)0x80000000));
        }
        static byte[] Ints(int[] v) { var b = new byte[v.Length * 4]; for (int i = 0; i < v.Length; i++) BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(i * 4), v[i]); return b; }
        Arr(sp + 0x58, Ints(enc.BlockOffsets), enc.BlockOffsets.Length);
        Arr(sp + 0x68, Ints(enc.FloatBlockOffsets), enc.FloatBlockOffsets.Length);
        Arr(sp + 0x98, enc.Data, enc.Data.Length);
        float dur = enc.Duration;
        e.PatchF32(sp + 0x14, dur);
        e.PatchI32(sp + 0x38, enc.NumFrames);
        e.PatchI32(sp + 0x3C, enc.NumBlocks);
        e.PatchI32(sp + 0x40, enc.MaxFramesPerBlock);
        e.PatchI32(sp + 0x44, enc.MaskAndQuantizationSize);
        e.PatchF32(sp + 0x48, enc.BlockDuration);
        e.PatchF32(sp + 0x4C, 1f / enc.BlockDuration);
        e.PatchF32(sp + 0x50, enc.FrameDuration);
        // reference frame: (x, y, z, yaw) per frame
        var rs = new byte[f.RootMotion.Count * 16];
        for (int i = 0; i < f.RootMotion.Count; i++) for (int k = 0; k < 4; k++) BinaryPrimitives.WriteSingleLittleEndian(rs.AsSpan(i * 16 + k * 4), f.RootMotion[i][k]);
        Arr(rf + 0x48, rs, f.RootMotion.Count);
        e.PatchF32(rf + 0x40, dur);
        _ = bi;
        return e.Write();
    }
}
