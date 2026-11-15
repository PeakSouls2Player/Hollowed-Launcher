using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SoulsFormats;

namespace DSCollection.Core.Difficulty;

/// <summary>
/// DSR's area-entry popup is a picture, not text: menu\menu.drb's F23_MapName dialog shows one sprite per area name
/// (mapname_AA_BB_N), cut from Menu20, Menu21 and Menu30 in menu\ENGLISH\menu_local.tpf (observed 2026-11-04). The tier
/// line therefore goes into the pictures, in place: each named cell is redrawn at its stock size with the name scaled
/// to <see cref="NameScale"/> at the top and "DIFFICULTY LEVEL N ZONE" in the tier's colour along the bottom, and the
/// dialog's white rule moves up to sit under the smaller name. No texture changes size and no sprite rectangle moves:
/// a first build that grew the sheets (Menu20 to 2048x8192, the TPF from 26 to 53 MB) made DSR exit at start-up
/// (observed 2026-11-04), so the texture bytes are patched into the stock TPF where they were, and the TPF is not
/// rewritten. See docs/research/difficulty-tiers.md.
/// </summary>
public static class DsrMapNameBanner
{
    /// <summary>The tier line's rows at the bottom of each cell (texels; the sprite is drawn at half size, so 19 px at 720p).</summary>
    public const int StripHeight = 38;

    /// <summary>The name's size in its redrawn cell. The stock baseline sits at texel row 120 of 160.</summary>
    public const double NameScale = 0.75;

    /// <summary>How far line_white moves up (screen units, 1280x720): the baseline moves from 120 to 90 texels at half size.</summary>
    public const int LineShift = 15;

    /// <summary>The sprite names and the area (area-tiers.tsv spelling) whose tier each shows, from data/difficulty/dsr-mapname-sprites.tsv.</summary>
    public static IReadOnlyDictionary<string, string> LoadSprites(string? path = null)
    {
        path ??= Common.RepoPaths.FindUp("data/difficulty/dsr-mapname-sprites.tsv", Common.RepoPaths.Kind.File);
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        if (path == null || !File.Exists(path)) return map;
        foreach (var line in File.ReadLines(path))
        {
            if (line.Length == 0 || line[0] == '#') continue;
            var f = line.Split('\t');
            if (f.Length >= 2 && f[0].StartsWith("mapname_", StringComparison.Ordinal) && f[1].Length > 0) map[f[0]] = f[1];
        }
        return map;
    }

    /// <summary>One rendered tier line: text coverage and shadow coverage per texel.</summary>
    public sealed record Strip(int Tier, int Width, int Height, byte[] Text, byte[] Shadow);

    /// <summary>data/difficulty/dsr-banner-strips.bin (tools/difficulty/make-dsr-banner-strips.py).</summary>
    public static IReadOnlyDictionary<int, Strip> LoadStrips(string? path = null)
    {
        path ??= Common.RepoPaths.FindUp("data/difficulty/dsr-banner-strips.bin", Common.RepoPaths.Kind.File);
        var strips = new Dictionary<int, Strip>();
        if (path == null || !File.Exists(path)) return strips;
        using var fs = File.OpenRead(path);
        var magic = new byte[8];
        fs.ReadExactly(magic);
        if (Encoding.ASCII.GetString(magic) != "DSCSTRP1") throw new InvalidDataException($"{path} is not a strip file");
        using var z = new ZLibStream(fs, CompressionMode.Decompress);
        using var br = new BinaryReader(z);
        int count = br.ReadInt32();
        for (int i = 0; i < count; i++)
        {
            int tier = br.ReadInt32(), w = br.ReadInt32(), h = br.ReadInt32();
            var both = br.ReadBytes(w * h * 2);
            var text = new byte[w * h];
            var shadow = new byte[w * h];
            for (int p = 0; p < w * h; p++) { text[p] = both[p * 2]; shadow[p] = both[p * 2 + 1]; }
            strips[tier] = new Strip(tier, w, h, text, shadow);
        }
        return strips;
    }

    /// <summary>
    /// Redraws the popup sprites of <paramref name="tiers"/> (sprite name to tier). <paramref name="drbDcx"/> and
    /// <paramref name="tpfDcx"/> are the stock files' bytes, as stored (DCX). Sprites not named keep their stock picture,
    /// but the rule moves for all of them, so the writer names every sprite.
    /// </summary>
    public static (byte[] Drb, byte[] Tpf, int Sprites) Build(byte[] drbDcx, byte[] tpfDcx, IReadOnlyDictionary<string, int> tiers,
        IReadOnlyDictionary<int, Strip> strips)
    {
        var drbRaw = DCX.Decompress(drbDcx, out var drbCompression);
        var drb = DRB.Read(drbRaw, DRB.DRBVersion.DarkSoulsRemastered);
        var tpfRaw = DCX.Decompress(tpfDcx, out var tpfCompression);
        var tpf = TPF.Read(tpfRaw);
        var dialog = drb.Dlgs.FirstOrDefault(d => d.Name == "F23_MapName") ?? throw new InvalidDataException("menu.drb has no F23_MapName");

        var bySheet = new Dictionary<string, List<(DRB.Shape.SpriteBase S, int Tier)>>(StringComparer.Ordinal);
        foreach (var o in dialog.Dlgos)
        {
            if (o.Shape is not DRB.Shape.SpriteBase s || !tiers.TryGetValue(o.Name, out int t) || !strips.ContainsKey(t)) continue;
            if (s.TextureIndex < 0 || s.TextureIndex >= drb.Textures.Count) continue;
            string sheet = drb.Textures[s.TextureIndex].Name;
            (bySheet.TryGetValue(sheet, out var l) ? l : bySheet[sheet] = []).Add((s, t));
        }

        int drawn = 0;
        foreach (var (sheet, sprites) in bySheet)
        {
            var tex = tpf.Textures.FirstOrDefault(x => x.Name == sheet) ?? throw new InvalidDataException($"menu_local.tpf has no {sheet}");
            var dds = Redraw(tex.Name, tex.Bytes, sprites, strips);
            PatchTexture(tpfRaw, sheet, dds);
            drawn += sprites.Count;
        }
        if (drawn > 0 && dialog.Dlgos.FirstOrDefault(o => o.Name == "line_white")?.Shape is { } line)
        {
            line.TopEdge -= LineShift;
            line.BottomEdge -= LineShift;
        }
        return (drb.Write(drbCompression), DCX.Compress(tpfRaw, tpfCompression), drawn);
    }

    /// <summary>
    /// Copies <paramref name="dds"/> over the named texture's bytes in an uncompressed PC TPF, which must hold the same
    /// number of bytes there (header: "TPF\0", data size, count, platform, flag, encoding; 20-byte entries of data
    /// offset, size, format, type, mips, flags, name offset, unknown).
    /// </summary>
    public static void PatchTexture(byte[] tpf, string name, byte[] dds)
    {
        if (tpf.Length < 16 || Encoding.ASCII.GetString(tpf, 0, 4) != "TPF\0" || tpf[12] != 0)
            throw new InvalidDataException("not a PC TPF");
        int count = BitConverter.ToInt32(tpf, 8);
        bool utf16 = tpf[14] == 1;
        for (int i = 0; i < count; i++)
        {
            int e = 16 + i * 20;
            int offset = BitConverter.ToInt32(tpf, e), size = BitConverter.ToInt32(tpf, e + 4), nameAt = BitConverter.ToInt32(tpf, e + 12);
            string n;
            if (utf16) { int end = nameAt; while (tpf[end] != 0 || tpf[end + 1] != 0) end += 2; n = Encoding.Unicode.GetString(tpf, nameAt, end - nameAt); }
            else { int end = Array.IndexOf(tpf, (byte)0, nameAt); n = Encoding.ASCII.GetString(tpf, nameAt, end - nameAt); }
            if (n != name) continue;
            if (size != dds.Length) throw new InvalidDataException($"{name}: {dds.Length} bytes do not fit its {size}");
            dds.CopyTo(tpf, offset);
            return;
        }
        throw new InvalidDataException($"the TPF has no {name}");
    }

    /// <summary>The texture with the named cells redrawn, the same size as <paramref name="dds"/>. Blocks that no cell touches keep their stock bytes, at every mip level.</summary>
    static byte[] Redraw(string name, byte[] dds, List<(DRB.Shape.SpriteBase S, int Tier)> sprites, IReadOnlyDictionary<int, Strip> strips)
    {
        if (dds.Length < 128 || Encoding.ASCII.GetString(dds, 0, 4) != "DDS " || Encoding.ASCII.GetString(dds, 84, 4) != "DXT5")
            throw new InvalidDataException($"{name} is not a DXT5 DDS");
        int h = BitConverter.ToInt32(dds, 12), w = BitConverter.ToInt32(dds, 16), mips = Math.Max(1, BitConverter.ToInt32(dds, 28));
        var img = Bc3.Decode(dds.AsSpan(128, Bc3.Size(w, h)), w, h);
        var dirty = new List<(int L, int T, int R, int B)>();

        foreach (var (s, tier) in sprites)
        {
            int l = s.TexLeftEdge, t = s.TexTopEdge, cw = s.TexRightEdge - l, ch = s.TexBottomEdge - t;
            var cell = new byte[cw * ch * 4];
            for (int r = 0; r < ch; r++) Array.Copy(img, ((t + r) * w + l) * 4, cell, r * cw * 4, cw * 4);
            int nw = (int)Math.Round(cw * NameScale), nh = (int)Math.Round(ch * NameScale);
            var small = Shrink(cell, cw, ch, nw, nh);
            var redrawn = new byte[cw * ch * 4];
            int ox = (cw - nw) / 2;
            for (int r = 0; r < nh; r++) Array.Copy(small, r * nw * 4, redrawn, (r * cw + ox) * 4, nw * 4);

            var strip = strips[tier];
            DrawStrip(redrawn, cw, ch, (cw - strip.Width) / 2, ch - strip.Height, strip, tier);
            for (int r = 0; r < ch; r++) Array.Copy(redrawn, r * cw * 4, img, ((t + r) * w + l) * 4, cw * 4);
            dirty.Add((l, t, l + cw, t + ch));
        }

        // Re-encode only the blocks a cell touches, at each mip level, from a box-filtered chain of the redrawn sheet.
        var output = (byte[])dds.Clone();
        int offset = 128, lw = w, lh = h, scale = 1;
        byte[] level = img;
        for (int m = 0; m < mips; m++)
        {
            int bw = Math.Max(1, (lw + 3) / 4), bh = Math.Max(1, (lh + 3) / 4);
            var blocks = new HashSet<(int X, int Y)>();
            foreach (var (l, t, r, b) in dirty)
                for (int by = t / scale / 4; by <= Math.Min(bh - 1, (b - 1) / scale / 4); by++)
                for (int bx = l / scale / 4; bx <= Math.Min(bw - 1, (r - 1) / scale / 4); bx++)
                    blocks.Add((bx, by));
            Span<byte> px = stackalloc byte[64];
            foreach (var (bx, by) in blocks)
            {
                var one = new byte[16 * 4];
                for (int i = 0; i < 16; i++)
                {
                    int x = Math.Min(bx * 4 + (i & 3), lw - 1), y = Math.Min(by * 4 + (i >> 2), lh - 1);
                    Array.Copy(level, (y * lw + x) * 4, one, i * 4, 4);
                }
                Bc3.Encode(one, 4, 4).CopyTo(output, offset + (by * bw + bx) * 16);
            }
            offset += Bc3.Size(lw, lh);
            if (m + 1 < mips) { (level, lw, lh) = Bc3.Half(level, lw, lh); scale *= 2; }
        }
        return output;
    }

    /// <summary>The tier line over a cell (straight-alpha RGBA, <paramref name="cw"/> by <paramref name="ch"/>) at
    /// (<paramref name="sx"/>, <paramref name="sy"/>): the text in the tier's colour over its black shadow over whatever of
    /// the cell is there (descenders).</summary>
    internal static void DrawStrip(byte[] redrawn, int cw, int ch, int sx, int sy, Strip strip, int tier)
    {
        var colour = Hex(TierStyle.Colour(tier));
        for (int r = 0; r < strip.Height; r++)
        for (int c = 0; c < strip.Width; c++)
        {
            int tx = sx + c, ty = sy + r;
            if (tx < 0 || tx >= cw || ty < 0 || ty >= ch) continue;
            int i = r * strip.Width + c, o = (ty * cw + tx) * 4;
            float ta = strip.Text[i] / 255f, sa = strip.Shadow[i] / 255f * 0.75f;
            float ua = redrawn[o + 3] / 255f;
            float a1 = sa + ua * (1 - sa);
            float r1 = a1 > 0 ? redrawn[o] * ua * (1 - sa) / a1 : 0, g1 = a1 > 0 ? redrawn[o + 1] * ua * (1 - sa) / a1 : 0, b1 = a1 > 0 ? redrawn[o + 2] * ua * (1 - sa) / a1 : 0;
            float a = ta + a1 * (1 - ta);
            if (a <= 0) continue;
            redrawn[o] = (byte)Math.Round((colour.R * ta + r1 * a1 * (1 - ta)) / a);
            redrawn[o + 1] = (byte)Math.Round((colour.G * ta + g1 * a1 * (1 - ta)) / a);
            redrawn[o + 2] = (byte)Math.Round((colour.B * ta + b1 * a1 * (1 - ta)) / a);
            redrawn[o + 3] = (byte)Math.Round(a * 255);
        }
    }

    /// <summary>A strip scaled to <paramref name="height"/> pixels (area resample of both channels).</summary>
    internal static Strip ScaleStrip(Strip s, int height)
    {
        if (height == s.Height) return s;
        int w = Math.Max(1, (int)Math.Round(s.Width * (double)height / s.Height));
        var rgba = new byte[s.Width * s.Height * 4];
        for (int i = 0; i < s.Width * s.Height; i++) { rgba[i * 4] = s.Text[i]; rgba[i * 4 + 1] = s.Shadow[i]; rgba[i * 4 + 3] = 255; }
        var small = Shrink(rgba, s.Width, s.Height, w, height);
        byte[] t = new byte[w * height], sh = new byte[w * height];
        for (int i = 0; i < w * height; i++) { t[i] = small[i * 4]; sh[i] = small[i * 4 + 1]; }
        return new Strip(s.Tier, w, height, t, sh);
    }

    /// <summary>Area-weighted downscale with premultiplied alpha.</summary>
    internal static byte[] Shrink(byte[] src, int sw, int sh, int dw, int dh)
    {
        var dst = new byte[dw * dh * 4];
        double fx = (double)sw / dw, fy = (double)sh / dh;
        for (int y = 0; y < dh; y++)
        {
            double y0 = y * fy, y1 = y0 + fy;
            for (int x = 0; x < dw; x++)
            {
                double x0 = x * fx, x1 = x0 + fx, r = 0, g = 0, b = 0, a = 0, area = 0;
                for (int sy = (int)y0; sy < Math.Min(sh, (int)Math.Ceiling(y1)); sy++)
                {
                    double wy = Math.Min(y1, sy + 1) - Math.Max(y0, sy);
                    for (int sx = (int)x0; sx < Math.Min(sw, (int)Math.Ceiling(x1)); sx++)
                    {
                        double wgt = wy * (Math.Min(x1, sx + 1) - Math.Max(x0, sx));
                        int o = (sy * sw + sx) * 4;
                        double al = src[o + 3] * wgt;
                        r += src[o] * al; g += src[o + 1] * al; b += src[o + 2] * al; a += al; area += wgt;
                    }
                }
                int d = (y * dw + x) * 4;
                if (a > 0) { dst[d] = (byte)Math.Round(r / a); dst[d + 1] = (byte)Math.Round(g / a); dst[d + 2] = (byte)Math.Round(b / a); }
                dst[d + 3] = (byte)Math.Round(a / area);
            }
        }
        return dst;
    }

    static (int R, int G, int B) Hex(string c) =>
        (Convert.ToInt32(c.Substring(1, 2), 16), Convert.ToInt32(c.Substring(3, 2), 16), Convert.ToInt32(c.Substring(5, 2), 16));
}

/// <summary>
/// Puts the redrawn popup into GearPort's DSR out folder (menu\menu.drb.dcx and menu\ENGLISH\menu_local.tpf.dcx), which
/// the session mount links into the install, and takes it out again for Off. The stock files come from the install,
/// checked against their known SHA-256 and kept in the ledger folder, so a later read never picks up the mounted copy.
/// A file in the out folder that is not what this wrote is never touched.
/// </summary>
public sealed class DsrBannerWriter(string ledgerDir, TierTable tiers, IReadOnlyDictionary<string, string> sprites, IReadOnlyDictionary<int, DsrMapNameBanner.Strip> strips)
{
    public const string DrbRelative = @"menu\menu.drb.dcx";
    public const string TpfRelative = @"menu\ENGLISH\menu_local.tpf.dcx";
    /// <summary>run 22 (2026-11-15): GearPort's port-dsr-icons adds the ports' icon sprites to menu.drb and leaves its
    /// result here as well as in menu\: the popup is drawn on top of this DRB instead of the stock one, and Off puts it back
    /// (instead of taking menu.drb out, which would drop the icons).</summary>
    public const string BaseDrbRelative = @"menu-base\menu.drb.dcx";

    /// <summary>DSR 1.03.1 (Steam) stock files.</summary>
    public static readonly IReadOnlyDictionary<string, string> StockSha = new Dictionary<string, string>
    {
        [DrbRelative] = "b7c52d98de6fc85d95cde97c3611c43fca91e2992ac5e589a99a91c03310cb96",
        [TpfRelative] = "b8124ed29906d9dd9605072077d4a0730c2ca1782bbb119ef221831db5603e99",
    };

    sealed record State(string Key, Dictionary<string, string> Written);

    string StatePath => Path.Combine(ledgerDir, "dsr-banner.json");
    string StockDir => Path.Combine(ledgerDir, "dsr-banner-stock");

    static string Native(string rel) => rel.Replace('\\', Path.DirectorySeparatorChar);
    static string Sha(byte[] b) => Convert.ToHexStringLower(SHA256.HashData(b));
    static string Sha(string path) { using var f = File.OpenRead(path); return Convert.ToHexStringLower(SHA256.HashData(f)); }

    /// <summary>The tier each popup sprite shows for <paramref name="request"/>, by sprite name.</summary>
    public IReadOnlyDictionary<string, int> Tiers(DifficultyRequest request)
    {
        var map = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (sprite, place) in sprites)
            if (DifficultyWriter.AreaTier(tiers, Model.Game.Dsr, place) is int t)
                map[sprite] = Math.Clamp(request.Effective(t), TierStyle.Min, TierStyle.Max);
        return map;
    }

    /// <summary>One line for the launch log.</summary>
    public string Apply(string? install, string outDir, DifficultyRequest request)
    {
        State? state = File.Exists(StatePath) ? JsonSerializer.Deserialize<State>(File.ReadAllText(StatePath)) : null;
        if (request.IsVanilla) return Remove(outDir, state);
        byte[]? baseDrb = File.Exists(Path.Combine(outDir, Native(BaseDrbRelative))) ? File.ReadAllBytes(Path.Combine(outDir, Native(BaseDrbRelative))) : null;
        if (sprites.Count == 0 || strips.Count == 0) return "area popups as shipped (banner data missing)";

        var t = Tiers(request);
        string key = string.Join(",", t.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"{p.Key}={p.Value}")) + ";v3" + (baseDrb != null ? ";base=" + Sha(baseDrb) : "");
        string drbOut = Path.Combine(outDir, Native(DrbRelative)), tpfOut = Path.Combine(outDir, Native(TpfRelative));
        if (state is { } s0 && s0.Key == key && Ours(drbOut, s0) == true && Ours(tpfOut, s0) == true)
            return $"area popups: {t.Count} with a tier line (already in place)";
        foreach (var p in new[] { drbOut, tpfOut })
            if (Ours(p, state) == false && !(p == drbOut && baseDrb != null && Sha(p) == Sha(baseDrb)))
                return $"area popups as shipped: {Path.GetFileName(p)} in the mod folder is not the launcher's";

        var drb = baseDrb ?? Stock(install, DrbRelative);
        var tpf = Stock(install, TpfRelative);
        if (drb == null || tpf == null) return "area popups as shipped: the stock menu files were not found (not English, or not DSR 1.03.1)";
        var (newDrb, newTpf, n) = DsrMapNameBanner.Build(drb, tpf, t, strips);

        var written = new Dictionary<string, string> { [DrbRelative] = Sha(newDrb), [TpfRelative] = Sha(newTpf) };
        Directory.CreateDirectory(ledgerDir);
        // The state goes first: a crash between the two writes still leaves files this recognises as its own.
        var merged = new Dictionary<string, string>(written);
        if (state != null) foreach (var (k, v) in state.Written) merged.TryAdd(k + "#prev", v);
        File.WriteAllText(StatePath, JsonSerializer.Serialize(new State(key, merged)));
        Write(drbOut, newDrb);
        Write(tpfOut, newTpf);
        File.WriteAllText(StatePath, JsonSerializer.Serialize(new State(key, written)));
        return $"area popups: {n} with a tier line";
    }

    string Remove(string outDir, State? state)
    {
        if (state == null) return "area popups as shipped";
        int removed = 0;
        foreach (var rel in new[] { DrbRelative, TpfRelative })
        {
            string p = Path.Combine(outDir, Native(rel));
            if (Ours(p, state) != true) continue;
            string basePath = Path.Combine(outDir, Native(BaseDrbRelative));
            if (rel == DrbRelative && File.Exists(basePath)) Write(p, File.ReadAllBytes(basePath));   // GearPort's icons stay
            else File.Delete(p);
            removed++;
        }
        File.Delete(StatePath);
        return removed == 0 ? "area popups as shipped" : $"area popups as shipped ({removed} files taken out of the mod folder)";
    }

    /// <summary>null: no file; true: a file this wrote; false: someone else's.</summary>
    static bool? Ours(string path, State? state)
    {
        if (!File.Exists(path)) return null;
        string sha = Sha(path);
        return state != null && state.Written.ContainsValue(sha);
    }

    /// <summary>The stock file: the install's when it is stock (and kept), otherwise the kept copy.</summary>
    byte[]? Stock(string? install, string rel)
    {
        string kept = Path.Combine(StockDir, Native(rel));
        if (install != null && Path.Combine(install, Native(rel)) is var live && File.Exists(live))
        {
            var b = File.ReadAllBytes(live);
            if (Sha(b) == StockSha[rel])
            {
                if (!File.Exists(kept)) { Directory.CreateDirectory(Path.GetDirectoryName(kept)!); File.WriteAllBytes(kept, b); }
                return b;
            }
        }
        if (File.Exists(kept) && File.ReadAllBytes(kept) is var k && Sha(k) == StockSha[rel]) return k;
        return null;
    }

    static void Write(string path, byte[] bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string tmp = path + ".tmp";
        File.WriteAllBytes(tmp, bytes);
        File.Move(tmp, path, overwrite: true);
    }
}
