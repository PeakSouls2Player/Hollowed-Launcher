using DSCollection.Core.Games.Looks;
using SoulsFormats;

namespace DSCollection.Launcher.Model.Looks;

/// <summary>One choice on the Appearance page: what the save stores and what the player reads.</summary>
public sealed record LookOption(int Value, string Label);

/// <summary>A named colour swatch.</summary>
public sealed record LookSwatch(string Name, LookColor Color);

/// <summary>
/// What each game's character creator offers, for the Appearance page: face templates (rows of the game's own params,
/// read from the install), part lists and colour swatches. The lists follow the games' own menus
/// (DS3 CharMakeMenuListItemParam, DSR's creator text, DS2's hair models); names are the games' menu names.
/// </summary>
public sealed class LookCatalog
{
    // ---- DS3 ----------------------------------------------------------------------------------------------------
    /// <summary>The ten origins of DS3's "Base Template" list, FaceParam rows 1000-1009 (Type A) and 2000-2009 (Type B).</summary>
    public static readonly string[] Ds3TemplateNames =
        ["Commoner", "Northern Warrior", "Astora Noble", "Dragon Academy Student", "Carim Novice", "Catarina Merrymaker",
         "Serpentine Traveler", "Great Swamp Outcast", "Londor Shadow of Death", "Irithyllian"];
    /// <summary>DS3 hairstyles in menu order (CharMakeMenuListItemParam table 7): HR_A_00nn and the DLC's 01nn.</summary>
    public static readonly int[] Ds3Hair = [0, 112, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 101, 102, 103, 104, 105, 106, 107, 108, 109, 110, 111];
    public static readonly int[] Ds3Brows = Enumerable.Range(0, 17).ToArray();
    public static readonly int[] Ds3Beards = Enumerable.Range(0, 12).ToArray();
    public static readonly int[] Ds3Eyes = Enumerable.Range(0, 9).ToArray();

    /// <summary>Template rows by body type: 176 FaceParam bytes each, index = template. Empty when DS3's regulation can't be read.</summary>
    public IReadOnlyList<byte[]> Ds3TypeA { get; init; } = [];
    public IReadOnlyList<byte[]> Ds3TypeB { get; init; } = [];
    public IReadOnlyList<byte[]> Ds3Templates(byte bodyType) => bodyType == Ds3Look.TypeA ? Ds3TypeA : Ds3TypeB;

    // ---- DSR ----------------------------------------------------------------------------------------------------
    public static readonly string[] DsrMaleFaces =
        ["Commoner", "Delta Farmer", "Astora Noble", "Dragon Scholar", "Thorolund Cleric", "Jubilant Catarina", "Dubious Carim", "Classic Zena", "Eerie Great Swamp", "Far East Traveler"];
    public static readonly string[] DsrFemaleFaces =
        ["Commoner", "Delta Farmer", "Astora Royalty", "Dragon Scholar", "Thorolund Cleric", "Jubilant Catarina", "Dubious Carim", "Classic Zena", "Eerie Great Swamp", "Far East Traveler"];
    public static readonly string[] DsrBuilds = ["Average", "Slim", "Very Slim", "Large", "Very Large", "Large Upper Body", "Large Lower Body", "Top-heavy", "Tiny Head"];
    public static readonly string[] DsrMaleHair =
        ["Shaved", "Rough Warrior", "Short Wave", "Pulled Back", "Bound Back", "Long and Natural", "Neat and Young", "Neat, Slightly Long", "Short Curls", "Old Nobility"];
    public static readonly string[] DsrFemaleHair =
        ["Shaved", "Clipped Short", "Wild Curls", "Straight Bangs", "Parted Bangs", "Bound with Bangs", "Bangs Pulled Back", "Bound Both Sides", "Loosely Bound", "Noble Braid"];

    /// <summary>FaceGenParam rows 1000-1009 (male) and 2000-2009 (female): face bytes 0-49, skin 50-99.</summary>
    public IReadOnlyList<byte[]> DsrMale { get; init; } = [];
    public IReadOnlyList<byte[]> DsrFemale { get; init; } = [];
    public IReadOnlyList<byte[]> DsrTemplates(bool male) => male ? DsrMale : DsrFemale;

    /// <summary>DSR's FaceGen texture model and mean face colours (null when DSR is not installed): skin tones for DSR's and DS2's faces.</summary>
    public Models.FaceGenSkin? DsrSkin { get; init; }

    // ---- DS2 ----------------------------------------------------------------------------------------------------
    public static readonly int[] Ds2Brows = Enumerable.Range(0, 8).ToArray();
    public static readonly int[] Ds2Beards = [Ds2Look.NoBeard, 0, 1, 2, 3, 4, 5, 6, 7, 8];

    // ---- colours ------------------------------------------------------------------------------------------------
    /// <summary>Hair swatches, natural first (DSR's creator names its ten; the rest widen the range).</summary>
    public static readonly LookSwatch[] Hair =
    [
        new("Black", new(28, 26, 24)), new("Dark Brown", new(60, 42, 30)), new("Light Brown", new(118, 86, 58)), new("Dark Red", new(98, 38, 26)),
        new("Auburn", new(140, 66, 36)), new("Copper", new(176, 92, 48)), new("Golden", new(196, 160, 92)), new("Ash Blond", new(176, 164, 136)),
        new("Gray", new(128, 126, 122)), new("Silver", new(196, 198, 202)), new("White", new(232, 230, 224)), new("Dark Blue", new(34, 44, 76)),
        new("Dark Purple", new(62, 38, 72)), new("Burning Red", new(186, 36, 22)),
    ];
    public static readonly LookSwatch[] Eyes =
    [
        new("Brown", new(92, 60, 36)), new("Hazel", new(120, 98, 54)), new("Amber", new(176, 120, 40)), new("Green", new(70, 110, 64)),
        new("Gray", new(120, 124, 128)), new("Blue", new(64, 104, 160)), new("Pale Blue", new(150, 180, 210)), new("Violet", new(110, 80, 150)),
        new("Red", new(170, 40, 30)), new("Black", new(30, 28, 28)),
    ];
    public static readonly LookSwatch[] Skin =
    [
        new("Porcelain", new(234, 214, 200)), new("Fair", new(214, 186, 166)), new("Rose", new(206, 168, 152)), new("Light", new(186, 156, 134)),
        new("Olive", new(160, 136, 104)), new("Tan", new(156, 122, 96)), new("Bronze", new(130, 96, 70)), new("Umber", new(100, 72, 52)),
        new("Deep", new(72, 52, 40)), new("Ashen", new(150, 150, 146)),
    ];

    public static LookCatalog Empty { get; } = new();

    /// <summary>
    /// Reads the templates from each install: DS3's regulation (Data0.bdt, with data/ref/paramdefs/DS3) and DSR's
    /// GameParam. Anything unreadable leaves that game's list empty (the page then offers no templates for it).
    /// </summary>
    public static LookCatalog Load(string? ds3Regulation, string? ds3Paramdefs, string? dsrGameParam)
    {
        IReadOnlyList<byte[]> a = [], b = [], m = [], f = [];
        try
        {
            if (ds3Regulation != null && ds3Paramdefs != null && File.Exists(ds3Regulation))
            {
                var reg = SoulsFormats.Cryptography.RegulationDecryptor.DecryptDS3Regulation(ds3Regulation);
                var file = reg.Files.FirstOrDefault(x => x.Name.Replace('\\', '/').EndsWith("/FaceParam.param", StringComparison.OrdinalIgnoreCase));
                if (file != null)
                {
                    var p = PARAM.Read(file.Bytes);
                    p.ApplyParamdef(PARAMDEF.XmlDeserialize(Path.Combine(ds3Paramdefs, "FaceParam.xml")));
                    byte[]? Row(int id) => p.Rows.FirstOrDefault(r => r.ID == id) is { } r
                        ? r.Cells.Where(c => !c.Def.InternalName.StartsWith("Padding", StringComparison.Ordinal)).Select(c => Convert.ToByte(c.Value)).ToArray() : null;
                    a = Enumerable.Range(1000, 10).Select(Row).OfType<byte[]>().ToList();
                    b = Enumerable.Range(2000, 10).Select(Row).OfType<byte[]>().ToList();
                }
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or EndOfStreamException or FormatException or OverflowException) { }
        try
        {
            if (dsrGameParam != null && File.Exists(dsrGameParam))
            {
                var file = BND3.Read(dsrGameParam).Files.FirstOrDefault(x => x.Name.EndsWith("FaceGenParam.param", StringComparison.OrdinalIgnoreCase));
                if (file != null)
                {
                    var rows = RawRows(file.Bytes.ToArray());
                    m = Enumerable.Range(1000, 10).Select(i => rows.GetValueOrDefault(i)).OfType<byte[]>().ToList();
                    f = Enumerable.Range(2000, 10).Select(i => rows.GetValueOrDefault(i)).OfType<byte[]>().ToList();
                }
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or EndOfStreamException) { }
        // DSR's FaceGen colours faces (and DS2's, the same texture model): <install>\facegen\FaceGen.fgbnd beside param\.
        Models.FaceGenSkin? skin = null;
        if (dsrGameParam != null && Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(dsrGameParam))) is { } root)
            skin = new[] { "FaceGen.fgbnd", "FaceGen.fgbnd.dcx" }.Select(n => Path.Combine(root, "facegen", n)).Where(File.Exists)
                .Select(Models.FaceGenSkin.ReadDsr).FirstOrDefault(x => x != null);
        return new LookCatalog { Ds3TypeA = a.Count == 10 ? a : [], Ds3TypeB = b.Count == 10 ? b : [], DsrMale = m.Count == 10 ? m : [], DsrFemale = f.Count == 10 ? f : [], DsrSkin = skin };
    }

    /// <summary>
    /// DSR's FaceGenParam rows as stored (128 bytes each): the old PARAM layout, u16 row count at +0x0A, then 12-byte row
    /// headers from +0x30 (id, data offset, name offset). Read raw so no paramdef is needed.
    /// </summary>
    internal static Dictionary<int, byte[]> RawRows(byte[] param)
    {
        var rows = new Dictionary<int, byte[]>();
        int count = BitConverter.ToUInt16(param, 0x0A);
        for (int i = 0; i < count; i++)
        {
            int h = 0x30 + i * 12;
            if (h + 12 > param.Length) break;
            int id = BitConverter.ToInt32(param, h), off = BitConverter.ToInt32(param, h + 4);
            if (off < 0 || off + 128 > param.Length) continue;
            rows[id] = param.AsSpan(off, 128).ToArray();
        }
        return rows;
    }
}
