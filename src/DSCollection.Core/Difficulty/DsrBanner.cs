using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SoulsFormats;

namespace DSCollection.Core.Difficulty;

/// <summary>
/// DSR's area-entry popup is a picture, not text: menu\menu.drb's F23_MapName dialog shows one sprite per area name
/// (mapname_AA_BB_N), cut from Menu20, Menu21 and Menu30 in menu\ENGLISH\menu_local.tpf (observed 2026-11-04). The tier
/// line therefore goes into the pictures: each named sprite gets a new cell, its name as shipped with
/// "DIFFICULTY LEVEL N ZONE" in the tier's colour under it, packed below the sheet's own contents (the sheet grows to the
/// next power of two), and the sprite's texture rectangle and screen rectangle are pointed at it. Everything else in
/// both files is left as read. See docs/research/difficulty-tiers.md.
/// </summary>
public static class DsrMapNameBanner
{
    /// <summary>The cell under the name (texels; the sprite is drawn at half size, so 32 px at 720p).</summary>
    public const int StripHeight = 64;
    const int Gap = 4;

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
    /// <paramref name="tpfDcx"/> are the stock files' bytes, as stored (DCX). Sprites not named keep their stock picture.
    /// </summary>
    public static (byte[] Drb, byte[] Tpf, int Sprites) Build(byte[] drbDcx, byte[] tpfDcx, IReadOnlyDictionary<string, int> tiers,
        IReadOnlyDictionary<int, Strip> strips)
    {
        var drbRaw = DCX.Decompress(drbDcx, out var drbCompression);
        var drb = DRB.Read(drbRaw, DRB.DRBVersion.DarkSoulsRemastered);
        var tpf = TPF.Read(tpfDcx);
        var dialog = drb.Dlgs.FirstOrDefault(d => d.Name == "F23_MapName") ?? throw new InvalidDataException("menu.drb has no F23_MapName");

        var bySheet = new Dictionary<string, List<DRB.Shape.SpriteBase>>(StringComparer.Ordinal);
        var tierOf = new Dictionary<DRB.Shape.SpriteBase, int>();
        foreach (var o in dialog.Dlgos)
        {
            if (o.Shape is not DRB.Shape.SpriteBase s || !tiers.TryGetValue(o.Name, out int t) || !strips.ContainsKey(t)) continue;
            if (s.TextureIndex < 0 || s.TextureIndex >= drb.Textures.Count) continue;
            string sheet = drb.Textures[s.TextureIndex].Name;
            (bySheet.TryGetValue(sheet, out var l) ? l : bySheet[sheet] = []).Add(s);
            tierOf[s] = t;
        }

        int drawn = 0;
        foreach (var (sheet, sprites) in bySheet)
        {
            var tex = tpf.Textures.FirstOrDefault(x => x.Name == sheet) ?? throw new InvalidDataException($"menu_local.tpf has no {sheet}");
            drawn += Redraw(tex, sprites, tierOf, strips);
        }
        byte[] drbOut = drb.Write(drbCompression);
        return (drbOut, tpf.Write(), drawn);
    }

    static int Redraw(TPF.Texture tex, List<DRB.Shape.SpriteBase> sprites, Dictionary<DRB.Shape.SpriteBase, int> tierOf, IReadOnlyDictionary<int, Strip> strips)
    {
        var dds = tex.Bytes;
        if (dds.Length < 128 || Encoding.ASCII.GetString(dds, 0, 4) != "DDS " || Encoding.ASCII.GetString(dds, 84, 4) != "DXT5")
            throw new InvalidDataException($"{tex.Name} is not a DXT5 DDS");
        int h0 = BitConverter.ToInt32(dds, 12), w = BitConverter.ToInt32(dds, 16), mips0 = Math.Max(1, BitConverter.ToInt32(dds, 28));
        var full = Bc3.Decode(dds.AsSpan(128, Bc3.Size(w, h0)), w, h0);

        // Shelf packing below the sheet's own rows: cells keep their texel size, the strip adds StripHeight rows.
        var placed = new List<(DRB.Shape.SpriteBase S, int X, int Y, int W, int H)>();
        int x = 0, y = h0 + Gap, rowH = 0;
        foreach (var s in sprites.OrderByDescending(s => s.TexRightEdge - s.TexLeftEdge))
        {
            int cw = s.TexRightEdge - s.TexLeftEdge, ch = s.TexBottomEdge - s.TexTopEdge + StripHeight;
            if (x + cw > w) { x = 0; y += rowH + Gap; rowH = 0; }
            placed.Add((s, x, y, cw, ch));
            x = (x + cw + Gap + 3) / 4 * 4;
            rowH = Math.Max(rowH, ch);
        }
        int need = y + rowH + Gap, h = h0;
        while (h < need) h *= 2;

        var img = new byte[w * h * 4];
        full.CopyTo(img, 0);
        foreach (var (s, px, py, cw, ch) in placed)
        {
            int nameH = s.TexBottomEdge - s.TexTopEdge;
            for (int r = 0; r < nameH; r++)
                Array.Copy(full, ((s.TexTopEdge + r) * w + s.TexLeftEdge) * 4, img, ((py + r) * w + px) * 4, cw * 4);
            var strip = strips[tierOf[s]];
            var colour = Hex(TierStyle.Colour(tierOf[s]));
            int sx = px + (cw - strip.Width) / 2, sy = py + nameH;
            for (int r = 0; r < strip.Height; r++)
            for (int c = 0; c < strip.Width; c++)
            {
                int tx = sx + c;
                if (tx < px || tx >= px + cw) continue;
                int i = r * strip.Width + c, o = ((sy + r) * w + tx) * 4;
                float ta = strip.Text[i] / 255f, sa = strip.Shadow[i] / 255f * 0.75f;
                // Text over its shadow (black), straight alpha.
                float a = ta + sa * (1 - ta);
                if (a <= 0) continue;
                img[o] = (byte)Math.Round(colour.R * ta / a);
                img[o + 1] = (byte)Math.Round(colour.G * ta / a);
                img[o + 2] = (byte)Math.Round(colour.B * ta / a);
                img[o + 3] = (byte)Math.Round(a * 255);
            }
            s.TexLeftEdge = (short)px; s.TexTopEdge = (short)py;
            s.TexRightEdge = (short)(px + cw); s.TexBottomEdge = (short)(py + ch);
            // Same scale as the stock sprite (screen units per texel), taller by the strip.
            double scale = (double)(s.BottomEdge - s.TopEdge) / nameH;
            s.BottomEdge = (short)(s.TopEdge + (int)Math.Round(ch * scale));
        }

        // Mips: the stock sheet's own levels are kept for its rows; new rows are encoded from a box-filtered chain.
        int levels = 1;
        for (int m = Math.Max(w, h); m > 1; m /= 2) levels++;
        using var ms = new MemoryStream();
        var header = (byte[])dds[..128].Clone();
        BitConverter.GetBytes(h).CopyTo(header, 12);
        BitConverter.GetBytes(Bc3.Size(w, h)).CopyTo(header, 20);
        BitConverter.GetBytes(levels).CopyTo(header, 28);
        ms.Write(header);
        int stockOffset = 128, lw = w, lh = h, sh = h0, sw = w;
        byte[] level = img;
        for (int m = 0; m < levels; m++)
        {
            byte[] encoded;
            bool stockLevel = m < mips0 && sh % 4 == 0 && sw == lw && sh >= 4;
            if (stockLevel)
            {
                int stockSize = Bc3.Size(sw, sh);
                int rest = lh - sh;
                var below = Bc3.Encode(level.AsSpan(sh * lw * 4), lw, rest);
                encoded = [.. dds.AsSpan(stockOffset, stockSize), .. below];
            }
            else encoded = Bc3.Encode(level, lw, lh);
            ms.Write(encoded);
            if (m < mips0) stockOffset += Bc3.Size(sw, sh);
            if (m + 1 < levels) (level, lw, lh) = Bc3.Half(level, lw, lh);
            sw = Math.Max(1, sw / 2); sh = Math.Max(1, sh / 2);
        }
        tex.Bytes = ms.ToArray();
        if (tex.Mipmaps != 0) tex.Mipmaps = (byte)levels; // the stock header says 0 (the DDS carries the count)
        return placed.Count;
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
        if (sprites.Count == 0 || strips.Count == 0) return "area popups as shipped (banner data missing)";

        var t = Tiers(request);
        string key = string.Join(",", t.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"{p.Key}={p.Value}")) + ";v1";
        string drbOut = Path.Combine(outDir, Native(DrbRelative)), tpfOut = Path.Combine(outDir, Native(TpfRelative));
        if (state is { } s0 && s0.Key == key && Ours(drbOut, s0) == true && Ours(tpfOut, s0) == true)
            return $"area popups: {t.Count} with a tier line (already in place)";
        foreach (var p in new[] { drbOut, tpfOut })
            if (Ours(p, state) == false) return $"area popups as shipped: {Path.GetFileName(p)} in the mod folder is not the launcher's";

        var drb = Stock(install, DrbRelative);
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
            if (Ours(p, state) == true) { File.Delete(p); removed++; }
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
