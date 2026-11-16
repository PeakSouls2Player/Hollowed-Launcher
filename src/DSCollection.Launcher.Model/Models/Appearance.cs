using System.Runtime.CompilerServices;
using DSCollection.Core.Games.Ds3;
using DSCollection.Core.Model;
using Ds3LookPart = DSCollection.Core.Games.Looks.Ds3Look.Part;

namespace DSCollection.Launcher.Model.Models;

/// <summary>An sRGB colour from a save's face data (0-255 per channel).</summary>
public readonly record struct Rgb(byte R, byte G, byte B);

/// <summary>
/// How a DS3 character looks: the face, hair, eye, eyebrow and beard parts and their colours, as character creation
/// set them. Part ids follow FaceParam (FACE_PARAM_ST): face n is FG_A_01nn, hair n is HR_A_00nn, eyes are FG_A_15nn
/// (left) and FG_A_16nn (right), eyebrows FG_A_20nn, beards FG_A_30nn; id 0 of brows and beards is "none".
/// </summary>
public sealed record Appearance(int Face, int Hair, int EyeL, int EyeR, int Brow, int Beard,
    Rgb Skin, Rgb HairColor, Rgb EyeLColor, Rgb EyeRColor, Rgb BrowColor, Rgb BeardColor)
{
    /// <summary>The look the launcher shows when a save's face data can't be read: FaceParam row 1000's.</summary>
    public static Appearance Default { get; } = new(0, 1, 0, 0, 1, 0,
        new Rgb(0x91, 0x82, 0x78), new Rgb(0x32, 0x32, 0x32), new Rgb(0x46, 0x46, 0x46), new Rgb(0x46, 0x46, 0x46),
        new Rgb(0x32, 0x32, 0x32), new Rgb(0x32, 0x32, 0x32));

    /// <summary>
    /// DS2's own skin on DS3's skin scale: the colour a DS2 face's FaceGen skin coefficients turn (<see cref="FaceGenSkin.Skin"/>).
    /// DS2's bare-body albedo (bd_1001_m_1_d, as Bonfire's DS2 ports carry it) averages (0.427, 0.203, 0.121) in linear
    /// light, a warm tan, but far more saturated than DS2 shows its characters.
    /// With DS3's default (<see cref="Default"/>'s 145, 130, 120) as the neutral, DS2 characters came out a pale grey (MIKE
    /// and ACHILLES: 143, 135, 131); at that texture's own colour (187, 134, 105) a flat salmon (r/g 1.88 in linear light).
    /// This neutral draws DS2's characters at r/g 1.48, b/g 0.71 on the Appearance page, as DS1's in-game skin measures
    /// (1.49, 0.71: the wiki's Hollow Soldier set screenshot), a little warmer than DSR's saved tones.
    /// </summary>
    public static Rgb Ds2Skin { get; } = new(164, 128, 104);

    /// <summary>A woman: the female bare body (FC_F_0000) and her armor's _F_ parts, and no beard.</summary>
    public bool Female { get; init; }

    /// <summary>
    /// The whole list of body and head parts to draw instead of DS3's facegen split, for a game whose heads are made
    /// another way (DSR's NPCs: FC_F_9000 and their own HR_F_0006). Null: the bare body plus <see cref="HeadParts"/>.
    /// </summary>
    public IReadOnlyList<string>? Parts { get; init; }

    /// <summary>
    /// The creator's face sliders as the save keeps them (FACE +0x72, FaceParam bytes 47..173: age, gender, caricature, 61
    /// shape, 36 texture and 26 asymmetry sliders); the face parts are reshaped with them (<see cref="FaceGenControls"/>).
    /// Null: the parts' own mean face.
    /// </summary>
    public byte[]? Sliders { get; init; }

    /// <summary>
    /// The face as FaceGen coefficients (50 symmetric geometry modes), for games that keep those instead of DS3's sliders
    /// (DSR, DS2: <see cref="FaceGenCoefficients"/>). Used before <see cref="Sliders"/>.
    /// </summary>
    public float[]? Coefficients { get; init; }

    /// <summary>The 30 asymmetric geometry coefficients that go with <see cref="Coefficients"/> (DS2 keeps them), or null.</summary>
    public float[]? AsymCoefficients { get; init; }

    /// <summary>
    /// The face's 50 FaceGen texture coefficients, for games that keep them (DSR, DS2); null for DS3, whose texture
    /// sliders are in <see cref="Sliders"/>.
    /// </summary>
    public float[]? TextureCoefficients { get; init; }

    /// <summary>
    /// Set by the assembler: the face's own colour per texel over its skin (<see cref="FaceGenSkin.Map"/>, RGB8, square,
    /// on the FaceGen face part's first UV set), or null to draw the face in the plain skin colour.
    /// </summary>
    public byte[]? FaceMap { get; init; }

    /// <summary>The bare body under the armor: FC_F_0000 for a woman, FC_M_0000 for a man.</summary>
    public string Body => Female ? "FC_F_0000" : "FC_M_0000";

    /// <summary>
    /// A DS3 NPC's look: their FaceParam row (CharaInitParam.npcPlayerFaceGenId) with its part ids and colours, and
    /// their sex (CharaInitParam.NpcPlayerSex, 0 for a woman). FaceParam's Gender is a face slider, not the sex.
    /// </summary>
    public static Appearance FromFaceParam(SoulsFormats.PARAM.Row row, bool female)
    {
        int Id(string field) => row[field] is { } c ? Convert.ToInt32(c.Value) : 0;
        Rgb Colour(string prefix) => new((byte)Id(prefix + "_R"), (byte)Id(prefix + "_G"), (byte)Id(prefix + "_B"));
        // A beard or brow colour of 0, 0, 0 is unset: it follows the hair (Cornyx's pale hair, 195 165 145, and beard 0).
        var hair = Colour("hairColor");
        Rgb OrHair(Rgb c) => c is { R: 0, G: 0, B: 0 } ? hair : c;
        return new Appearance(Id("facePartsId"), Id("hairPartsId"), Id("eyeLPartsId"), Id("eyeRPartsId"), Id("eyeBrowPartsId"), Id("beardPartsId"),
            Colour("skinColor"), hair, Colour("eyeLColor"), Colour("eyeRColor"), OrHair(Colour("eyeBrowColor")), OrHair(Colour("beardColor"))) { Female = female };
    }

    /// <summary>The head parts to draw over the bare body (<see cref="Body"/>), in this look.</summary>
    public IReadOnlyList<string> HeadParts()
    {
        var parts = new List<string> { $"FG_A_{100 + Face:D4}", $"FG_A_{1500 + EyeL:D4}", $"FG_A_{1600 + EyeR:D4}" };
        if (Brow > 0) parts.Add($"FG_A_{2000 + Brow:D4}");
        // Women's FaceParam rows carry a beard id too (Irina's is 2); the game draws none on them.
        if (Beard > 0 && !Female) parts.Add($"FG_A_{3000 + Beard:D4}");
        if (Hair > 0) parts.Add($"HR_A_{Hair:D4}");
        return parts;
    }

    /// <summary>
    /// The colour a part's hair or eye material is tinted with (null when the part has no colour of its own, so it
    /// takes the skin colour if it is skin).
    /// </summary>
    public Rgb? ColorOf(string partName)
    {
        string n = partName.ToUpperInvariant();
        if (n.StartsWith("HR_")) return HairColor;
        if (n.StartsWith("FG_A_15")) return EyeLColor;
        if (n.StartsWith("FG_A_16")) return EyeRColor;
        if (n.StartsWith("FG_A_20")) return BrowColor;
        if (n.StartsWith("FG_A_30")) return BeardColor;
        // DS2's own face parts (Ds2FaceGen): fg_3001 the eyes, fg_4xxx the brows, fg_5xxx a beard, fg_70NN the hair.
        if (n.StartsWith("FG_3")) return EyeLColor;
        if (n.StartsWith("FG_4")) return BrowColor;
        if (n.StartsWith("FG_5")) return BeardColor;
        if (n.StartsWith("FG_7")) return HairColor;
        return null;
    }

    static readonly ConditionalWeakTable<GameCharacter, Appearance> Known = new();

    /// <summary>The look read with <paramref name="character"/>, or null when none was read (DS2, DSR, or unreadable).</summary>
    public static Appearance? Of(GameCharacter character) => Known.TryGetValue(character, out var a) ? a : null;

    internal static void Remember(GameCharacter character, Appearance? look)
    {
        if (look != null) Known.AddOrUpdate(character, look);
    }

    /// <summary>
    /// Shows <paramref name="character"/> with <paramref name="look"/> from now on (the Appearance page's live preview and
    /// the look it saved). Null puts back <paramref name="saved"/>, the look read with the save.
    /// </summary>
    public static void Preview(GameCharacter character, Appearance? look, Appearance? saved = null)
    {
        if ((look ?? saved) is { } a) Known.AddOrUpdate(character, a);
        else Known.Remove(character);
    }

    static readonly ConditionalWeakTable<GameCharacter, DSCollection.Core.Games.Looks.DsrLook> KnownDsr = new();

    /// <summary>The DSR look (sex, hairstyle, colours, FaceGen face and skin) read with <paramref name="character"/>, or null.</summary>
    public static DSCollection.Core.Games.Looks.DsrLook? DsrLookOf(GameCharacter character) =>
        PreviewedDsr.TryGetValue(character, out var p) ? p : KnownDsr.TryGetValue(character, out var l) ? l : null;

    static readonly ConditionalWeakTable<GameCharacter, DSCollection.Core.Games.Looks.DsrLook> PreviewedDsr = new();

    static readonly ConditionalWeakTable<GameCharacter, DSCollection.Core.Games.Looks.Ds2Look> KnownDs2 = new(), PreviewedDs2 = new();

    /// <summary>The DS2 look read with <paramref name="character"/> (or the one being edited on the Appearance page), or null.</summary>
    public static DSCollection.Core.Games.Looks.Ds2Look? Ds2LookOf(GameCharacter character) =>
        PreviewedDs2.TryGetValue(character, out var p) ? p : KnownDs2.TryGetValue(character, out var l) ? l : null;

    internal static void RememberDs2(GameCharacter character, DSCollection.Core.Games.Looks.Ds2Look? look)
    {
        if (look != null) KnownDs2.AddOrUpdate(character, look);
    }

    /// <summary>Shows an edited DS2 look on a DS2 character drawn on DS2's own body; null goes back to the saved one.</summary>
    public static void PreviewDs2(GameCharacter character, DSCollection.Core.Games.Looks.Ds2Look? edited)
    {
        if (edited != null) PreviewedDs2.AddOrUpdate(character, edited);
        else PreviewedDs2.Remove(character);
    }

    /// <summary>A DS2 look as the parts Ds2FaceGen builds the head from.</summary>
    public static Ds2Head HeadOf(DSCollection.Core.Games.Looks.Ds2Look l) => new(!l.IsMale,
        FaceGenCoefficients.FromDs2(l.Data.AsSpan(DSCollection.Core.Games.Looks.Ds2Look.FaceGeometry, 50)),
        FaceGenCoefficients.FromDs2(l.Data.AsSpan(DSCollection.Core.Games.Looks.Ds2Look.FaceTexture, 50)),
        l.Hair, l.Brow, l.Beard);

    /// <summary>
    /// Shows an edited DSR look on a DSR character drawn on DSR's own body (the Appearance page): its sex, hairstyle row
    /// and FaceGen face then come from <paramref name="edited"/>; null goes back to the look read with the save.
    /// </summary>
    public static void PreviewDsr(GameCharacter character, DSCollection.Core.Games.Looks.DsrLook? edited)
    {
        if (edited != null) PreviewedDsr.AddOrUpdate(character, edited);
        else PreviewedDsr.Remove(character);
    }

    internal static void RememberDsr(GameCharacter character, DSCollection.Core.Games.Looks.DsrLook? look)
    {
        if (look != null) KnownDsr.AddOrUpdate(character, look);
    }

    /// <summary>A DS3 hair for the n-th style of another game's list (0 = shaved): DS3's base styles in order.</summary>
    public static int Ds3HairFor(int n, bool shavedFirst) => shavedFirst && n == 0 ? 0 : Looks.LookCatalog.Ds3Hair[2 + (shavedFirst ? n - 1 : n) % 11];

    /// <summary>
    /// DSR's look in DS3's parts: sex, hairstyle by its place in the list, hair and eye colours, no beard; the face's own
    /// FaceGen shape and skin (DSR keeps FaceGen coefficients, which DS3's face parts take as they are). The skin colour
    /// comes from <paramref name="faceSkin"/> (FaceGen's texture model) when it is at hand.
    /// </summary>
    public static Appearance FromDsr(DSCollection.Core.Games.Looks.DsrLook l, FaceGenSkin? faceSkin)
    {
        var hair = new Rgb(l.HairTint.R, l.HairTint.G, l.HairTint.B);
        var eye = new Rgb(l.EyeTint.R, l.EyeTint.G, l.EyeTint.B);
        int i = Math.Max(0, DSCollection.Core.Games.Looks.DsrLook.HairIndex(l.Sex, l.Hair));
        var tex = FaceGenCoefficients.FromDsr(l.Skin);
        var look = Default with
        {
            Female = !l.IsMale, Hair = Ds3HairFor(i, shavedFirst: true), Beard = 0,
            HairColor = hair, BrowColor = hair, BeardColor = hair, EyeLColor = eye, EyeRColor = eye,
            Coefficients = FaceGenCoefficients.FromDsr(l.Face), TextureCoefficients = tex,
        };
        return faceSkin is { } fs ? look with { Skin = fs.Skin(tex, Default.Skin) } : look;
    }

    /// <summary>
    /// The look of a DS3 save's FACE block and body type (<see cref="Ds3Look"/>): part ids, colours, and Type B drawn as the
    /// female body. Null when a part id is outside the creator's range.
    /// </summary>
    public static Appearance? FromDs3Look(DSCollection.Core.Games.Looks.Ds3Look l)
    {
        int[] ids = [l[Ds3LookPart.Face], l[Ds3LookPart.Hair], l[Ds3LookPart.EyeL], l[Ds3LookPart.EyeR], l[Ds3LookPart.Brow], l[Ds3LookPart.Beard]];
        if (ids.Any(v => v is < 0 or > 199)) return null;
        Rgb C(Ds3LookPart p) { var c = l.ColorOf(p); return new Rgb(c.R, c.G, c.B); }
        return new Appearance(ids[0], ids[1], ids[2], ids[3], ids[4], ids[5],
            C(Ds3LookPart.Face), C(Ds3LookPart.Hair), C(Ds3LookPart.EyeL), C(Ds3LookPart.EyeR), C(Ds3LookPart.Brow), C(Ds3LookPart.Beard))
        {
            Female = l.BodyType == DSCollection.Core.Games.Looks.Ds3Look.TypeB,
            Sliders = l.Face.AsSpan(DSCollection.Core.Games.Looks.Ds3Look.Sliders, DSCollection.Core.Games.Looks.Ds3Look.SliderEnd - DSCollection.Core.Games.Looks.Ds3Look.Sliders).ToArray(),
        };
    }

    /// <summary>
    /// Reads the FACE block of a DS3 slot. Layout (after "FACE", version, size, padding): nine u32 part ids (face,
    /// hair, left eye, right eye, eyebrows, beard, accessory, decal, eyelashes), then nine RGBA colours in the same
    /// order except the first is skin; then FaceParam's shape bytes. Checked against FaceParam rows and two saves.
    /// </summary>
    public static Appearance? ReadDs3(byte[] slotData)
    {
        // The FACE block and the body type together (a Type B character is drawn on the female body).
        try { return FromDs3Look(DSCollection.Core.Games.Looks.Ds3Look.Read(slotData)); }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or IndexOutOfRangeException) { }

        Ds3SlotLayout layout;
        try { layout = Ds3SlotLayout.Parse(slotData); }
        catch (InvalidDataException) { return null; }
        int f = layout.Face;
        if (f < 0 || f + 0x30 + 9 * 4 > slotData.Length || !slotData.AsSpan(f, 4).SequenceEqual("FACE"u8)) return null;
        int Id(int i) => BitConverter.ToInt32(slotData, f + 0x0C + i * 4);
        Rgb Color(int i) => new(slotData[f + 0x30 + i * 4], slotData[f + 0x31 + i * 4], slotData[f + 0x32 + i * 4]);
        int[] ids = [Id(0), Id(1), Id(2), Id(3), Id(4), Id(5)];
        if (ids.Any(v => v is < 0 or > 99)) return null;
        return new Appearance(ids[0], ids[1], ids[2], ids[3], ids[4], ids[5],
            Color(0), Color(1), Color(2), Color(3), Color(4), Color(5));
    }
}
