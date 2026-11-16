using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using DSCollection.Core.Model;
using SoulsFormats;

namespace DSCollection.Launcher.Model.MenuStyle;

/// <summary>
/// Each game's own menu look for the in-game DS1 / DS2 / DS3 travel pages (docs/research/cross-travel-tabs.md), taken
/// from the player's install at run time into %LocalAppData%\DSCollection\cache\menu-style\&lt;game&gt;\ for dscboot to
/// draw with. Nothing of the games is ever kept in the repository: only where each piece sits in the game's own textures.
///
/// Each sprite is cut from a menu texture as DDS without decoding it: block-compressed textures (BC1/BC3/BC7) are cut
/// on whole 4x4 blocks, and style.json gives the sprite's exact place inside its cut (uv) next to the 9-slice margins,
/// colours and metrics. dscboot hands the DDS straight to D3D11, which samples these formats natively. A sprite whose
/// texture is missing or not the expected size is left out; dscboot then draws that piece in its plain fallback.
/// </summary>
public static class MenuStyleCache
{
    public const string FormatName = "dscollection-menu-style";
    public const int FormatVersion = 1;

    /// <summary>%LocalAppData%\DSCollection\cache\menu-style: one folder per game (dsr, ds2, ds3).</summary>
    public static string DefaultRoot => Core.Common.AppDataPaths.Combine("cache", "menu-style");

    /// <summary>
    /// Where a game's menu files are: DSR the install's menu\ (loose), DS2 the unpacked menu\ folders, DS3 the menu\ of
    /// its unpacked data folders. DS2's and DS3's installs keep them packed.
    /// </summary>
    public static IReadOnlyList<string> MenuDirs(LauncherSettings settings, Game game) => game switch
    {
        Game.Dsr => [Path.Combine(settings.InstallDirOf(Game.Dsr), "menu")],
        Game.Ds2 => settings.ResolveDs2MenuDirs(),
        _ => settings.ResolveDs3DataDirs().Select(d => Path.Combine(d, "menu")).ToList(),
    };

    /// <summary>Builds all three games' caches; what could not be taken goes into <paramref name="notes"/>.</summary>
    public static void BuildAll(LauncherSettings settings, string root, List<string>? notes = null)
    {
        foreach (var game in new[] { Game.Dsr, Game.Ds2, Game.Ds3 })
        {
            var gameNotes = new List<string>();
            try { Build(GameStyle.For(game), MenuDirs(settings, game), DirectoryFor(root, game), gameNotes); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { gameNotes.Add(ex.Message); }
            notes?.AddRange(gameNotes.Select(n => $"{GameInfo.Of(game).Short}: {n}"));
        }
    }

    /// <summary>The cache folder of one game (the launcher writes it, dscboot reads it).</summary>
    public static string DirectoryFor(string cacheRoot, Game game) =>
        Path.Combine(cacheRoot, GameInfo.Of(game).Short.ToLowerInvariant());

    /// <summary>
    /// Builds a game's cache from its menu folders (DSR: the install's menu\, DS2: the unpacked menu\, DS3: the
    /// unpacked menu\). Returns the style written, or the one already there when the sources have not changed.
    /// </summary>
    public static MenuStyleFile Build(GameStyle style, IReadOnlyList<string> menuDirs, string outDir, List<string>? notes = null)
    {
        var sources = style.Sprites.Select(s => s.File).Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(f => (File: f, Path: menuDirs.Select(d => Path.Combine(d, f)).FirstOrDefault(System.IO.File.Exists)))
            .ToList();
        string stamp = Stamp(style, sources.Select(s => s.Path));
        string jsonPath = Path.Combine(outDir, "style.json");
        // Reused only when complete: dscboot reads style.ini, so a cache from before it had one is built again.
        if (Load(outDir) is { } existing && existing.Stamp == stamp && System.IO.File.Exists(Path.Combine(outDir, "style.ini"))) return existing;

        Directory.CreateDirectory(outDir);
        var sprites = new Dictionary<string, MenuSprite>();
        var textures = new Dictionary<string, TPF?>(StringComparer.OrdinalIgnoreCase);
        foreach (var spec in style.Sprites)
        {
            string? path = sources.First(s => s.File.Equals(spec.File, StringComparison.OrdinalIgnoreCase)).Path;
            if (path == null) { notes?.Add($"{spec.Name}: {spec.File} not found"); continue; }
            string key = path + "#" + spec.Entry;
            if (!textures.TryGetValue(key, out var tpf)) textures[key] = tpf = ReadTpf(path, spec.Entry, notes);
            var dds = tpf?.Textures.FirstOrDefault(t => t.Name.Equals(spec.Texture, StringComparison.OrdinalIgnoreCase))?.Bytes;
            if (dds == null) { notes?.Add($"{spec.Name}: texture {spec.Texture} not in {spec.File}"); continue; }
            var cut = DdsCut.Cut(dds, spec.Width, spec.Height, spec.X0, spec.Y0, spec.X1, spec.Y1);
            if (cut == null) { notes?.Add($"{spec.Name}: {spec.Texture} is not the {spec.Width}x{spec.Height} block-compressed texture expected"); continue; }
            string file = spec.Name + ".dds";
            System.IO.File.WriteAllBytes(Path.Combine(outDir, file), cut.Bytes);
            sprites[spec.Name] = new MenuSprite
            {
                File = file,
                Width = spec.X1 - spec.X0,
                Height = spec.Y1 - spec.Y0,
                Uv = [cut.U0, cut.V0, cut.U1, cut.V1],
                Slice = spec.Slice,
                MirrorX = spec.MirrorX,
            };
        }
        var result = new MenuStyleFile
        {
            Game = GameInfo.Of(style.Game).Short.ToLowerInvariant(),
            Stamp = stamp,
            Sprites = sprites,
            Colors = style.Colors,
            Metrics = style.Metrics,
        };
        // Old sprites of an earlier version go, so dscboot never mixes two.
        // (The font's pages, font-N.dds, are MenuFontCache's and stay.)
        foreach (var old in Directory.GetFiles(outDir, "*.dds"))
            if (!Path.GetFileName(old).StartsWith("font-", StringComparison.OrdinalIgnoreCase) && !sprites.Values.Any(s => s.File.Equals(Path.GetFileName(old), StringComparison.OrdinalIgnoreCase))) System.IO.File.Delete(old);
        // style.ini first: style.json is the "done" mark Load and the next Build look for.
        string ini = Path.Combine(outDir, "style.ini");
        System.IO.File.WriteAllText(ini + ".tmp", ToIni(result));
        System.IO.File.Move(ini + ".tmp", ini, overwrite: true);
        string tmp = jsonPath + ".tmp";
        System.IO.File.WriteAllText(tmp, JsonSerializer.Serialize(result, Json));
        System.IO.File.Move(tmp, jsonPath, overwrite: true);
        return result;
    }

    /// <summary>
    /// The same style for dscboot, which reads ini files (GetPrivateProfileString) and has no JSON reader:
    /// [style] sprites = panel,select; [sprite.&lt;name&gt;] file, width, height, uv, slice, mirror_x; [colors]; [metrics].
    /// </summary>
    public static string ToIni(MenuStyleFile style)
    {
        static string F(float v) => v.ToString("0.######", CultureInfo.InvariantCulture);
        var sb = new System.Text.StringBuilder();
        sb.Append("[style]\r\n").Append($"game = {style.Game}\r\nstamp = {style.Stamp}\r\nsprites = {string.Join(",", style.Sprites.Keys)}\r\n");
        foreach (var (name, s) in style.Sprites)
        {
            sb.Append($"\r\n[sprite.{name}]\r\nfile = {s.File}\r\nwidth = {s.Width}\r\nheight = {s.Height}\r\n");
            sb.Append($"uv = {string.Join(",", s.Uv.Select(F))}\r\n");
            if (s.Slice is { } m) sb.Append($"slice = {string.Join(",", m)}\r\n");
            sb.Append($"mirror_x = {(s.MirrorX ? 1 : 0)}\r\n");
        }
        if (style.Colors is { } c)
            sb.Append($"\r\n[colors]\r\ntext = {c.Text}\r\ntext_dim = {c.TextDim}\r\naccent = {c.Accent}\r\nheader = {c.Header}\r\nbackdrop = {c.Backdrop}\r\n");
        if (style.Metrics is { } mt)
            sb.Append($"\r\n[metrics]\r\nfont_px = {mt.FontPx}\r\nheader_font_px = {mt.HeaderFontPx}\r\nrow_px = {mt.RowPx}\r\n" +
                      $"area_row_px = {mt.AreaRowPx}\r\npanel_width_px = {mt.PanelWidthPx}\r\npadding_px = {mt.PaddingPx}\r\n");
        return sb.ToString();
    }

    /// <summary>The style.json of a cache folder, or null when there is none or it is not this format.</summary>
    public static MenuStyleFile? Load(string dir)
    {
        try
        {
            var path = Path.Combine(dir, "style.json");
            if (!System.IO.File.Exists(path)) return null;
            var f = JsonSerializer.Deserialize<MenuStyleFile>(System.IO.File.ReadAllText(path), Json);
            return f is { Format: FormatName, FormatVersion: FormatVersion } ? f : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }

    static TPF? ReadTpf(string path, string? entry, List<string>? notes)
    {
        try
        {
            byte[] bytes = System.IO.File.ReadAllBytes(path);
            if (DCX.Is(bytes)) bytes = DCX.Decompress(bytes).ToArray();
            if (entry != null)
            {
                IEnumerable<BinderFile> files = BND4.Is(bytes) ? BND4.Read(bytes).Files : BND3.Is(bytes) ? BND3.Read(bytes).Files : [];
                var file = files.FirstOrDefault(f => Path.GetFileName(f.Name).Equals(entry, StringComparison.OrdinalIgnoreCase));
                if (file == null) { notes?.Add($"{entry} not in {Path.GetFileName(path)}"); return null; }
                bytes = file.Bytes.ToArray();
            }
            return TPF.Is(bytes) ? TPF.Read(bytes) : null;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or EndOfStreamException or UnauthorizedAccessException or NotSupportedException)
        {
            notes?.Add($"{Path.GetFileName(path)}: {ex.Message}");
            return null;
        }
    }

    // What the cache was built from: the spec and each source's size and time, so a game update rebuilds it.
    static string Stamp(GameStyle style, IEnumerable<string?> paths)
    {
        var parts = new List<string> { FormatVersion.ToString(CultureInfo.InvariantCulture), JsonSerializer.Serialize(style.Sprites, Json) };
        foreach (var p in paths)
            parts.Add(p == null ? "-" : $"{Path.GetFileName(p)}:{new FileInfo(p).Length}:{System.IO.File.GetLastWriteTimeUtc(p).Ticks}");
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(string.Join("|", parts))))[..16];
    }

    internal static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };
}

/// <summary>
/// One piece of a game's menu: where it sits in which texture (pixels, from the game's own files on Michael's install,
/// 2026-11-04), and its 9-slice margins (left, top, right, bottom, in its own pixels) when it stretches.
/// MirrorX: the texture holds only the left part of a symmetric frame; the right part is the left one mirrored.
/// </summary>
public sealed record SpriteSpec(string Name, string File, string? Entry, string Texture, int Width, int Height,
    int X0, int Y0, int X1, int Y1, int[]? Slice = null, bool MirrorX = false);

/// <summary>Colours as "#rrggbb" or "#rrggbbaa"; picked off the same textures and the games' menus.</summary>
public sealed record MenuColors(string Text, string TextDim, string Accent, string Header, string Backdrop);

/// <summary>Sizes in pixels on a 1080-line screen (dscboot scales them).</summary>
public sealed record MenuMetrics(int FontPx, int HeaderFontPx, int RowPx, int AreaRowPx, int PanelWidthPx, int PaddingPx);

public sealed record GameStyle(Game Game, IReadOnlyList<SpriteSpec> Sprites, MenuColors Colors, MenuMetrics Metrics)
{
    /// <summary>
    /// The pieces of each game's own travel menu look. A "panel" is the list's frame, "header" the title strip,
    /// "select" the selected row, the rest trims.
    /// </summary>
    public static GameStyle For(Game game) => game switch
    {
        // menu\menu_0.tpf.dcx (Menu01, DXT5 2048x1024): the menus' black leather panel and its bronze rails.
        Game.Dsr => new(game,
        [
            new("panel", "menu_0.tpf.dcx", null, "Menu01", 2048, 1024, 561, 3, 1559, 783, Slice: [24, 24, 24, 24]),
            new("rail", "menu_0.tpf.dcx", null, "Menu01", 2048, 1024, 361, 75, 447, 810, Slice: [0, 120, 0, 120]),
            new("bar", "menu_0.tpf.dcx", null, "Menu01", 2048, 1024, 361, 818, 1199, 856, Slice: [40, 0, 40, 0]),
        ],
            new MenuColors("#d9cca8", "#8f8570", "#a8844f", "#e6dcc0", "#000000c0"),
            new MenuMetrics(28, 34, 44, 38, 760, 28)),
        // menu\03.febnd.dcx, BonFire_01.tpf (DXT5 1024x1024): the bonfire menu's own framed panel (only its left part is in
        // the texture), its glowing selection bar and the bronze trim.
        Game.Ds2 => new(game,
        [
            new("panel", "03.febnd.dcx", "BonFire_01.tpf", "BonFire_01", 1024, 1024, 12, 3, 1024, 550, Slice: [48, 72, 0, 40], MirrorX: true),
            new("select", "03.febnd.dcx", "BonFire_01.tpf", "BonFire_01", 1024, 1024, 198, 935, 714, 1018, Slice: [24, 20, 24, 20]),
            new("trim", "03.febnd.dcx", "BonFire_01.tpf", "BonFire_01", 1024, 1024, 19, 751, 109, 772),
        ],
            new MenuColors("#e8e6df", "#9a978c", "#f08a2a", "#9cc3d8", "#000000b0"),
            new MenuMetrics(26, 30, 42, 36, 760, 32)),
        // menu\01_common.tpf.dcx (BC7): the sort list's framed panel, the title strip and the ember line under a selection.
        _ => new(Game.Ds3,
        [
            new("panel", "01_common.tpf.dcx", null, "MENU_SortList_Base", 496, 368, 0, 0, 496, 368, Slice: [40, 70, 40, 70]),
            new("header", "01_common.tpf.dcx", null, "MENU_L_Title", 848, 96, 4, 4, 680, 80, Slice: [16, 0, 120, 0]),
            new("select", "01_common.tpf.dcx", null, "MENU_Top", 1024, 1024, 14, 593, 781, 602, Slice: [60, 0, 60, 0]),
            // The key guide's pad icons (32x32 each): the stick clicks, OK (A) and Cancel (B).
            new("kg_l3", "01_common.tpf.dcx", null, "KG_L3", 32, 32, 0, 0, 32, 32),
            new("kg_r3", "01_common.tpf.dcx", null, "KG_R3", 32, 32, 0, 0, 32, 32),
            new("kg_ok", "01_common.tpf.dcx", null, "KG_OK", 32, 32, 0, 0, 32, 32),
            new("kg_cancel", "01_common.tpf.dcx", null, "KG_Cancel", 32, 32, 0, 0, 32, 32),
            // X and Y are the face buttons' left and top ones; R2 the right trigger.
            new("kg_x", "01_common.tpf.dcx", null, "KG_R_L", 32, 32, 0, 0, 32, 32),
            new("kg_y", "01_common.tpf.dcx", null, "KG_R_U", 32, 32, 0, 0, 32, 32),
            new("kg_r2", "01_common.tpf.dcx", null, "KG_R2", 32, 32, 0, 0, 32, 32),
            new("kg_lb", "01_common.tpf.dcx", null, "KG_L1", 32, 32, 0, 0, 32, 32),
            new("kg_rb", "01_common.tpf.dcx", null, "KG_R1", 32, 32, 0, 0, 32, 32),
        ],
            new MenuColors("#dcd2bc", "#8c8576", "#e8762a", "#e9e1cf", "#000000b8"),
            new MenuMetrics(26, 32, 42, 36, 720, 30)),
    };
}

/// <summary>style.json.</summary>
public sealed record MenuStyleFile
{
    public string Format { get; init; } = MenuStyleCache.FormatName;
    public int FormatVersion { get; init; } = MenuStyleCache.FormatVersion;
    public string Game { get; init; } = "";
    public string Stamp { get; init; } = "";
    public Dictionary<string, MenuSprite> Sprites { get; init; } = new();
    public MenuColors? Colors { get; init; }
    public MenuMetrics? Metrics { get; init; }
}

/// <summary>A sprite in the cache: its DDS, its size in pixels and its place inside the DDS (u0, v0, u1, v1).</summary>
public sealed record MenuSprite
{
    public string File { get; init; } = "";
    public int Width { get; init; }
    public int Height { get; init; }
    public float[] Uv { get; init; } = [];
    public int[]? Slice { get; init; }
    public bool MirrorX { get; init; }
}

/// <summary>Cuts a rectangle out of a block-compressed DDS (top mip) on whole 4x4 blocks, without decoding it.</summary>
public static class DdsCut
{
    public sealed record Result(byte[] Bytes, int Width, int Height, float U0, float V0, float U1, float V1);

    const uint Magic = 0x20534444; // "DDS "

    /// <summary>Null when the DDS is not a block-compressed texture of the expected size or the rectangle is outside it.</summary>
    public static Result? Cut(byte[] dds, int expectWidth, int expectHeight, int x0, int y0, int x1, int y1)
    {
        if (dds.Length < 128 || BitConverter.ToUInt32(dds, 0) != Magic) return null;
        int height = BitConverter.ToInt32(dds, 12), width = BitConverter.ToInt32(dds, 16);
        if (width != expectWidth || height != expectHeight) return null;
        if (x0 < 0 || y0 < 0 || x1 > width || y1 > height || x1 <= x0 || y1 <= y0) return null;
        string fourCc = System.Text.Encoding.ASCII.GetString(dds, 84, 4);
        bool dx10 = fourCc == "DX10";
        int header = dx10 ? 148 : 128;
        if (dds.Length < header) return null;
        int blockBytes = dx10 ? BlockBytes(BitConverter.ToInt32(dds, 128)) : fourCc switch
        {
            "DXT1" => 8,
            "DXT3" or "DXT5" or "ATI2" or "BC5U" => 16,
            _ => 0,
        };
        if (blockBytes == 0) return null;

        int bw = (width + 3) / 4;
        int bx0 = x0 / 4, by0 = y0 / 4, bx1 = (x1 + 3) / 4, by1 = (y1 + 3) / 4;
        int cutW = (bx1 - bx0) * 4, cutH = (by1 - by0) * 4;
        if (dds.Length < header + (long)bw * ((height + 3) / 4) * blockBytes) return null;
        var data = new byte[(bx1 - bx0) * (by1 - by0) * blockBytes];
        int rowBytes = (bx1 - bx0) * blockBytes;
        for (int by = by0; by < by1; by++)
            Buffer.BlockCopy(dds, header + (by * bw + bx0) * blockBytes, data, (by - by0) * rowBytes, rowBytes);

        var bytes = new byte[header + data.Length];
        Buffer.BlockCopy(dds, 0, bytes, 0, header);
        BitConverter.TryWriteBytes(bytes.AsSpan(8), 0x1 | 0x2 | 0x4 | 0x1000 | 0x80000); // caps, height, width, pixelformat, linear size
        BitConverter.TryWriteBytes(bytes.AsSpan(12), cutH);
        BitConverter.TryWriteBytes(bytes.AsSpan(16), cutW);
        BitConverter.TryWriteBytes(bytes.AsSpan(20), data.Length);
        BitConverter.TryWriteBytes(bytes.AsSpan(28), 1);               // one mip
        BitConverter.TryWriteBytes(bytes.AsSpan(108), 0x1000);         // DDSCAPS_TEXTURE
        Buffer.BlockCopy(data, 0, bytes, header, data.Length);
        float px0 = bx0 * 4, py0 = by0 * 4;
        return new Result(bytes, cutW, cutH, (x0 - px0) / cutW, (y0 - py0) / cutH, (x1 - px0) / cutW, (y1 - py0) / cutH);
    }

    static int BlockBytes(int dxgi) => dxgi switch
    {
        70 or 71 or 72 => 8,                     // BC1
        73 or 74 or 75 or 76 or 77 or 78 => 16,  // BC2, BC3
        79 or 80 or 81 => 8,                     // BC4
        82 or 83 or 84 => 16,                    // BC5
        94 or 95 or 96 or 97 or 98 or 99 => 16,  // BC6H, BC7
        _ => 0,
    };
}
