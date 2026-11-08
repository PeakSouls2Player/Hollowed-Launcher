using System.Buffers.Binary;
using DSCollection.Core.Games.Ds2;
using DSCollection.Core.Games.Ds3;
using DSCollection.Core.Games.Dsr;

namespace DSCollection.Core.Games.Looks;

/// <summary>An sRGB colour, 0-255 per channel.</summary>
public readonly record struct LookColor(byte R, byte G, byte B)
{
    public static LookColor FromFloats(float r, float g, float b) => new(ToByte(r), ToByte(g), ToByte(b));
    static byte ToByte(float v) => (byte)Math.Clamp((int)MathF.Round(v * 255f), 0, 255);
    public float Rf => R / 255f;
    public float Gf => G / 255f;
    public float Bf => B / 255f;
    public string Hex => $"#{R:X2}{G:X2}{B:X2}";
}

/// <summary>
/// How a DS3 character looks: the slot's 0xF4-byte FACE block and the body type. Layout (docs/research/appearance.md):
/// "FACE", u32 3, u32 0xF4; +0x0C nine u32 part ids (face, hair, left eye, right eye, brow, beard, accessory, decal,
/// eyelashes); +0x30 nine RGBA colours in the same order, the first being skin; +0x54 decal place, +0x58 body scales;
/// +0x72..+0xF0 FaceParam bytes 47..175 (age, aesthetic, the FaceGen shape, skin and asymmetry controls).
/// Body type is PlayerGameData +0x9A: 1 = Type A, 0 = Type B.
/// </summary>
public sealed class Ds3Look
{
    public const int FaceSize = Ds3SlotLayout.FaceBlockSize;
    public const int PartIds = 0x0C, Colors = 0x30, Sliders = 0x72, SliderEnd = 0xF1;
    /// <summary>FaceParam row byte that lands at <see cref="Sliders"/> (bytes 47..175 map to +0x72..+0xF0).</summary>
    public const int FaceParamSliderStart = 47;
    public const int TypeA = 1, TypeB = 0;

    public enum Part { Face = 0, Hair = 1, EyeL = 2, EyeR = 3, Brow = 4, Beard = 5, Accessory = 6, Decal = 7, Eyelashes = 8 }

    public byte BodyType { get; set; }
    public byte[] Face { get; }

    public Ds3Look(byte bodyType, byte[] face)
    {
        if (face.Length != FaceSize || !face.AsSpan(0, 4).SequenceEqual("FACE"u8) || BinaryPrimitives.ReadUInt32LittleEndian(face.AsSpan(8)) != FaceSize)
            throw new InvalidDataException("not a DS3 FACE block of 0xF4 bytes");
        BodyType = bodyType;
        Face = (byte[])face.Clone();
    }

    public Ds3Look Clone() => new(BodyType, Face);

    public int this[Part p]
    {
        get => BinaryPrimitives.ReadInt32LittleEndian(Face.AsSpan(PartIds + 4 * (int)p));
        set => BinaryPrimitives.WriteInt32LittleEndian(Face.AsSpan(PartIds + 4 * (int)p), value);
    }

    /// <summary>The colour of a part (Face = skin).</summary>
    public LookColor ColorOf(Part p) { int o = Colors + 4 * (int)p; return new(Face[o], Face[o + 1], Face[o + 2]); }
    public void SetColor(Part p, LookColor c) { int o = Colors + 4 * (int)p; Face[o] = c.R; Face[o + 1] = c.G; Face[o + 2] = c.B; }

    public bool TypeAOn => BodyType == TypeA;

    /// <summary>
    /// Picks a face template as the creator does: the FaceParam row's shape, skin and asymmetry controls and its skin colour.
    /// <paramref name="faceParamRow"/> is the row's 176 bytes in paramdef order (u8 fields, FACE_PARAM_ST).
    /// </summary>
    public void ApplyTemplate(ReadOnlySpan<byte> faceParamRow)
    {
        int n = SliderEnd - Sliders;
        if (faceParamRow.Length < FaceParamSliderStart + n) throw new ArgumentException("FaceParam row is too short");
        faceParamRow.Slice(FaceParamSliderStart, n).CopyTo(Face.AsSpan(Sliders));
        SetColor(Part.Face, new LookColor(faceParamRow[1], faceParamRow[2], faceParamRow[3]));
    }

    /// <summary>The template row whose shape controls equal this face's, or -1.</summary>
    public int MatchTemplate(IReadOnlyList<byte[]> rows)
    {
        int n = SliderEnd - Sliders;
        for (int i = 0; i < rows.Count; i++)
            if (rows[i].Length >= FaceParamSliderStart + n && rows[i].AsSpan(FaceParamSliderStart, n).SequenceEqual(Face.AsSpan(Sliders, n))) return i;
        return -1;
    }

    public bool SameAs(Ds3Look o) => BodyType == o.BodyType && Face.AsSpan().SequenceEqual(o.Face);

    /// <summary>Reads the look of DS3 slot <paramref name="slot"/> (0-9) from its decrypted slot data.</summary>
    public static Ds3Look Read(byte[] slotData)
    {
        var l = Ds3SlotLayout.Parse(slotData);
        return new Ds3Look(slotData[l.GaitemEnd + Ds3SlotLayout.RelBodyType], slotData.AsSpan(l.Face, FaceSize).ToArray());
    }
}

/// <summary>
/// How a DSR character looks. Offsets in the decrypted character entry (with its 4-byte length prefix), observed on all
/// of Michael's characters and matching DSRSave (Apache-2.0) 0x10 bytes earlier: gender +0x11A (1 = male), physique
/// +0x11F, hair part id +0x334 (male 1000 + 100i, female 3000 + 100i) with the creator's list index at +0x165, hair and
/// eye colours as RGBA float32 at +0xE404 and +0xE414, the FaceGen face (50 bytes) at +0xE424 and skin (50) at +0xE456.
/// The load-menu record keeps a copy: hair +0x60, eyes +0x70, face +0x80, skin +0xB2.
/// </summary>
public sealed class DsrLook
{
    public const int Gender = 0x11A, Physique = 0x11F, HairId = 0x334, HairMenuIndex = 0x165;
    public const int HairColor = 0xE404, EyeColor = 0xE414, FaceData = 0xE424, SkinData = 0xE456, BlockSize = 50;
    public const int RecHair = 0x60, RecEye = 0x70, RecFace = 0x80, RecSkin = 0xB2;
    public const int MaleHairBase = 1000, FemaleHairBase = 3000, HairStep = 100, HairCount = 10;
    public const int Male = 1, Female = 0;

    public byte Sex { get; set; }
    public byte Build { get; set; }
    public int Hair { get; set; }
    public LookColor HairTint { get; set; }
    public LookColor EyeTint { get; set; }
    public byte[] Face { get; }
    public byte[] Skin { get; }

    public DsrLook(byte sex, byte build, int hair, LookColor hairTint, LookColor eyeTint, byte[] face, byte[] skin)
    {
        if (face.Length != BlockSize || skin.Length != BlockSize) throw new ArgumentException("DSR face and skin blocks are 50 bytes");
        Sex = sex; Build = build; Hair = hair; HairTint = hairTint; EyeTint = eyeTint; Face = (byte[])face.Clone(); Skin = (byte[])skin.Clone();
    }

    public DsrLook Clone() => new(Sex, Build, Hair, HairTint, EyeTint, Face, Skin);
    public bool IsMale => Sex == Male;

    public static int HairFor(byte sex, int index) => (sex == Male ? MaleHairBase : FemaleHairBase) + index * HairStep;
    public static int HairIndex(byte sex, int hair)
    {
        int b = sex == Male ? MaleHairBase : FemaleHairBase;
        return (hair - b) % HairStep == 0 && (hair - b) / HairStep is >= 0 and < HairCount ? (hair - b) / HairStep : -1;
    }

    /// <summary>A face template: FaceGenParam row bytes 0..49 (face) and 50..99 (skin).</summary>
    public void ApplyTemplate(ReadOnlySpan<byte> faceGenRow)
    {
        faceGenRow[..BlockSize].CopyTo(Face);
        faceGenRow.Slice(BlockSize, BlockSize).CopyTo(Skin);
    }

    public int MatchTemplate(IReadOnlyList<byte[]> rows)
    {
        for (int i = 0; i < rows.Count; i++)
            if (rows[i].Length >= 2 * BlockSize && rows[i].AsSpan(0, BlockSize).SequenceEqual(Face) && rows[i].AsSpan(BlockSize, BlockSize).SequenceEqual(Skin)) return i;
        return -1;
    }

    /// <summary>Changing sex keeps the hairstyle's place in the list (the other sex has its own ten).</summary>
    public void SetSex(byte sex)
    {
        int i = HairIndex(Sex, Hair);
        Sex = sex;
        Hair = HairFor(sex, i < 0 ? 0 : i);
    }

    public bool SameAs(DsrLook o) => Sex == o.Sex && Build == o.Build && Hair == o.Hair && HairTint == o.HairTint && EyeTint == o.EyeTint
        && Face.AsSpan().SequenceEqual(o.Face) && Skin.AsSpan().SequenceEqual(o.Skin);

    static LookColor F4(ReadOnlySpan<byte> d, int o) => LookColor.FromFloats(
        BinaryPrimitives.ReadSingleLittleEndian(d[o..]), BinaryPrimitives.ReadSingleLittleEndian(d[(o + 4)..]), BinaryPrimitives.ReadSingleLittleEndian(d[(o + 8)..]));

    public static DsrLook Read(byte[] entry) => new(entry[Gender], entry[Physique], BinaryPrimitives.ReadInt32LittleEndian(entry.AsSpan(HairId)),
        F4(entry, HairColor), F4(entry, EyeColor), entry.AsSpan(FaceData, BlockSize).ToArray(), entry.AsSpan(SkinData, BlockSize).ToArray());

    /// <summary>Why the entry's look fields cannot be trusted as mapped, or null. The record must mirror the entry, colours must be
    /// opaque floats in 0..1, sex 0 or 1, and the hair id one of that sex's ten.</summary>
    public static string? Problem(byte[] entry, ReadOnlySpan<byte> record)
    {
        if (entry.Length < SkinData + BlockSize) return "character entry is too short";
        if (entry[Gender] > 1) return $"gender byte {entry[Gender]} is not 0 or 1";
        for (int c = 0; c < 2; c++)
        {
            int o = c == 0 ? HairColor : EyeColor;
            for (int k = 0; k < 4; k++)
            {
                float v = BinaryPrimitives.ReadSingleLittleEndian(entry.AsSpan(o + 4 * k));
                if (!(v >= 0f && v <= 1f) || (k == 3 && v != 1f)) return $"colour float at +0x{o + 4 * k:X} is {v} (not a 0..1 colour)";
            }
        }
        if (HairIndex(entry[Gender], BinaryPrimitives.ReadInt32LittleEndian(entry.AsSpan(HairId))) < 0) return "hair id is not one of the creator's for this gender";
        if (!record.Slice(RecHair, 16).SequenceEqual(entry.AsSpan(HairColor, 16)) || !record.Slice(RecEye, 16).SequenceEqual(entry.AsSpan(EyeColor, 16))
            || !record.Slice(RecFace, BlockSize).SequenceEqual(entry.AsSpan(FaceData, BlockSize)) || !record.Slice(RecSkin, BlockSize).SequenceEqual(entry.AsSpan(SkinData, BlockSize)))
            return "the load-menu record does not mirror the entry's colours and face (layout differs from the map)";
        return null;
    }

    internal void WriteTo(byte[] entry, Span<byte> record)
    {
        entry[Gender] = Sex; entry[Physique] = Build;
        BinaryPrimitives.WriteInt32LittleEndian(entry.AsSpan(HairId), Hair);
        if (HairIndex(Sex, Hair) is int i and >= 0) entry[HairMenuIndex] = (byte)i;
        void Color(int o, LookColor c) { BinaryPrimitives.WriteSingleLittleEndian(entry.AsSpan(o), c.Rf); BinaryPrimitives.WriteSingleLittleEndian(entry.AsSpan(o + 4), c.Gf); BinaryPrimitives.WriteSingleLittleEndian(entry.AsSpan(o + 8), c.Bf); BinaryPrimitives.WriteSingleLittleEndian(entry.AsSpan(o + 12), 1f); }
        // A colour the player did not change keeps its exact floats (a byte round trip would move it by up to 1/510).
        var before = Read(entry);
        if (before.HairTint != HairTint) Color(HairColor, HairTint);
        if (before.EyeTint != EyeTint) Color(EyeColor, EyeTint);
        Face.CopyTo(entry, FaceData); Skin.CopyTo(entry, SkinData);
        entry.AsSpan(HairColor, 16).CopyTo(record[RecHair..]); entry.AsSpan(EyeColor, 16).CopyTo(record[RecEye..]);
        Face.CopyTo(record[RecFace..]); Skin.CopyTo(record[RecSkin..]);
    }
}

/// <summary>
/// How a DS2 SotFS character looks: the 0xA4-byte appearance block at +0xEC of the character entry, copied at +0 of the
/// slot's Data List record in USER_DATA000 and USER_DATA022. Fields (er-save-manager's map, checked on Michael's saves):
/// eye RGB +0, hair RGB +3, brow RGB +6, beard RGB +9, tattoo RGBA +0xC, FaceGen coefficients +0x10..+0x91, gender +0x92
/// (0 male), hairstyle +0x94 (male 1-9, 11; female 20-28, 30), tattoo/physique +0x95, brow +0x96, beard +0x98 (255 none),
/// build +0x99 (male 0-7, female 20-27).
/// </summary>
public sealed class Ds2Look
{
    public const int Block = 0xEC, Size = 0xA4;
    public const int Eye = 0x00, HairRgb = 0x03, BrowRgb = 0x06, BeardRgb = 0x09, GenderAt = 0x92, HairAt = 0x94, TattooPhysique = 0x95, BrowAt = 0x96, BeardAt = 0x98, BuildAt = 0x99;
    public const byte NoBeard = 0xFF;
    /// <summary>The face's FaceGen coefficients, one signed byte each: 50 geometry, 30 asymmetry, 50 texture (skin).</summary>
    public const int FaceGeometry = 0x10, FaceAsymmetry = 0x42, FaceTexture = 0x60;
    public static readonly int[] MaleHair = [1, 2, 3, 4, 5, 6, 7, 8, 9, 11], FemaleHair = [20, 21, 22, 23, 24, 25, 26, 27, 28, 30];

    public byte[] Data { get; }
    public Ds2Look(byte[] block)
    {
        if (block.Length != Size) throw new ArgumentException("DS2 appearance block is 0xA4 bytes");
        Data = (byte[])block.Clone();
    }
    public Ds2Look Clone() => new(Data);

    public bool IsMale => Data[GenderAt] == 0;
    public int Hair { get => Data[HairAt]; set => Data[HairAt] = (byte)value; }
    public int Brow { get => Data[BrowAt]; set => Data[BrowAt] = (byte)value; }
    public int Beard { get => Data[BeardAt]; set => Data[BeardAt] = (byte)value; }
    public int Build { get => Data[BuildAt]; set => Data[BuildAt] = (byte)value; }
    LookColor Rgb(int o) => new(Data[o], Data[o + 1], Data[o + 2]);
    void Rgb(int o, LookColor c) { Data[o] = c.R; Data[o + 1] = c.G; Data[o + 2] = c.B; }
    public LookColor EyeTint { get => Rgb(Eye); set => Rgb(Eye, value); }
    public LookColor HairTint { get => Rgb(HairRgb); set => Rgb(HairRgb, value); }
    public LookColor BrowTint { get => Rgb(BrowRgb); set => Rgb(BrowRgb, value); }
    public LookColor BeardTint { get => Rgb(BeardRgb); set => Rgb(BeardRgb, value); }

    public static int[] HairsFor(bool male) => male ? MaleHair : FemaleHair;

    /// <summary>Changes gender, moving the hairstyle and build to the same place in the other gender's lists; a woman has no beard.</summary>
    public void SetMale(bool male)
    {
        if (male == IsMale) return;
        int hi = Array.IndexOf(HairsFor(IsMale), Hair);
        int build = Build % 20;
        Data[GenderAt] = male ? (byte)0 : (byte)1;
        Hair = HairsFor(male)[hi < 0 ? 0 : hi];
        Build = male ? build : 20 + build;
        if (!male) Beard = NoBeard;
    }

    public bool SameAs(Ds2Look o) => Data.AsSpan().SequenceEqual(o.Data);

    public static Ds2Look Read(byte[] characterEntry) => new(characterEntry.AsSpan(Block, Size).ToArray());

    public static string? Problem(byte[] characterEntry, ReadOnlySpan<byte> rec000, ReadOnlySpan<byte> rec022)
    {
        if (characterEntry.Length < Block + Size) return "character entry is too short";
        var b = characterEntry.AsSpan(Block, Size);
        if (b[GenderAt] > 1) return $"gender byte {b[GenderAt]} is not 0 or 1";
        if (Array.IndexOf(HairsFor(b[GenderAt] == 0), (int)b[HairAt]) < 0) return $"hairstyle {b[HairAt]} is not one of the creator's for this gender";
        if (!rec000[..Size].SequenceEqual(b) || !rec022[..Size].SequenceEqual(b)) return "the load-screen records do not mirror the appearance block (layout differs from the map)";
        return null;
    }
}
