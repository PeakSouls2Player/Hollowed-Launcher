using System.Globalization;
using System.Text;
using DSCollection.Core.Model;
using SoulsFormats;

namespace DSCollection.Launcher.Model.MenuStyle;

/// <summary>
/// Each game's own menu font and button icons for what dscboot draws over the games' menus (the inventory search, the
/// Codex prompt), taken from the player's install at run time into the menu style cache folder of the game
/// (<see cref="MenuStyleCache"/>): font.tsv and the font-N.dds pages it names. Nothing of the games is kept in the
/// repository: only where each piece sits in the game's own files.
///
/// DSR and DS2 keep bitmap fonts (a CCM glyph table and DDS pages, with the pad buttons and DSR's key caps as glyphs):
/// the pages needed are copied as they are. DS3 keeps its menu font as outlines in a Scaleform file (font.gfx, a SWF
/// DefineFont3): the Latin glyphs are rasterised into one page with mips. DS3's pad icons are sprites of the menu style
/// (kg_l3, kg_r3, kg_ok, kg_cancel).
///
/// font.tsv, tab separated:
///   dscollection-menu-font  1  &lt;stamp&gt;
///   font   &lt;line height in page pixels&gt;  &lt;page file&gt;,&lt;page file&gt;...
///   g      &lt;code&gt; &lt;page&gt; &lt;x&gt; &lt;y&gt; &lt;w&gt; &lt;h&gt; &lt;pre&gt; &lt;advance&gt;      (pixels of the page; pre: space before the glyph's cell)
///   icon   &lt;name&gt; &lt;code&gt;                                     (l3, r3, ok, cancel, x, y, key_slash, key_f4, ...)
/// </summary>
public static class MenuFontCache
{
    public const string FileName = "font.tsv";
    public const string FormatName = "dscollection-menu-font";
    public const int FormatVersion = 1;

    /// <summary>Builds all three games' fonts into the menu style cache; what could not be taken goes into notes.</summary>
    public static void BuildAll(LauncherSettings settings, string root, List<string>? notes = null)
    {
        void Run(Game game, Func<string, List<string>, bool> build)
        {
            var gameNotes = new List<string>();
            try { build(MenuStyleCache.DirectoryFor(root, game), gameNotes); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or EndOfStreamException
                                           or NotSupportedException or IndexOutOfRangeException or ArgumentException)
            { gameNotes.Add("font: " + ex.Message); }
            notes?.AddRange(gameNotes.Select(n => $"{GameInfo.Of(game).Short}: {n}"));
        }
        Run(Game.Dsr, (dir, n) => BuildDsr(Path.Combine(settings.InstallDirOf(Game.Dsr), "font", "english"), dir, n));
        Run(Game.Ds2, (dir, n) => BuildDs2(Path.Combine(settings.ExeDirOf(Game.Ds2), "font", "English", "FeFont_Big.fontbnd.dcx"), dir, n));
        Run(Game.Ds3, (dir, n) => BuildDs3(settings.ResolveDs3DataDirs().Select(d => Path.Combine(d, "font", "tsukuminpro", "font.gfx"))
            .FirstOrDefault(File.Exists), dir, n));
    }

    /// <summary>The icons of DSR's font: the Xbox pad set and the key caps (font\english\DSFont24, 2026-11-15).</summary>
    public static readonly IReadOnlyDictionary<string, int> DsrIcons = new Dictionary<string, int>
    {
        ["y"] = 9347, ["x"] = 9348, ["cancel"] = 9349, ["ok"] = 9350, ["rb"] = 9353, ["lb"] = 9355, ["r3"] = 9357, ["l3"] = 9358,
        ["key_enter"] = 14117, ["key_esc"] = 14118, ["key_slash"] = 14132, ["key_f4"] = 14137,
        ["key_down"] = 14157, ["key_up"] = 14158,
    };

    /// <summary>The icons of DS2's font (font\English\FeFont_Small): the pad buttons as the key guide uses them.</summary>
    public static readonly IReadOnlyDictionary<string, int> Ds2Icons = new Dictionary<string, int>
    {
        ["y"] = 9312, ["x"] = 9313, ["rb"] = 9318, ["lb"] = 9320, ["r3"] = 9322, ["l3"] = 9323, ["ok"] = 9330, ["cancel"] = 9331,
    };

    /// <summary>DSR: font\english\DSFont24.ccm.dcx and .tpf.dcx, loose in the install.</summary>
    public static bool BuildDsr(string fontDir, string outDir, List<string>? notes = null)
    {
        string ccm = Path.Combine(fontDir, "DSFont24.ccm.dcx"), tpf = Path.Combine(fontDir, "DSFont24.tpf.dcx");
        if (!File.Exists(ccm) || !File.Exists(tpf)) { notes?.Add("font: DSFont24 not found in " + fontDir); return false; }
        string stamp = Stamp(ccm, tpf);
        if (UpToDate(outDir, stamp)) return true;
        var table = CCM.Read(Unpack(File.ReadAllBytes(ccm)));
        var pages = TPF.Read(Unpack(File.ReadAllBytes(tpf))).Textures.Select(t => t.Bytes.ToArray()).ToList();
        return WriteBitmapFont(table, pages, DsrIcons, outDir, stamp, notes);
    }

    /// <summary>DS2: font\English\FeFont_Small.fontbnd.dcx (its CCM and one TPF per page), loose in the install.</summary>
    public static bool BuildDs2(string fontBnd, string outDir, List<string>? notes = null)
    {
        if (!File.Exists(fontBnd)) { notes?.Add("font: " + fontBnd + " not found"); return false; }
        string stamp = Stamp(fontBnd);
        if (UpToDate(outDir, stamp)) return true;
        byte[] bytes = Unpack(File.ReadAllBytes(fontBnd));
        var files = (BND4.Is(bytes) ? BND4.Read(bytes).Files : BND3.Read(bytes).Files).OrderBy(f => f.ID).ToList();
        var ccmFile = files.FirstOrDefault(f => f.Name.EndsWith(".ccm", StringComparison.OrdinalIgnoreCase));
        if (ccmFile == null) { notes?.Add("font: no CCM in " + Path.GetFileName(fontBnd)); return false; }
        var pages = files.Where(f => f.Name.EndsWith(".tpf", StringComparison.OrdinalIgnoreCase))
            .Select(f => TPF.Read(Unpack(f.Bytes.ToArray())).Textures[0].Bytes.ToArray()).ToList();
        return WriteBitmapFont(CCM.Read(ccmFile.Bytes.ToArray()), pages, Ds2Icons, outDir, stamp, notes);
    }

    static bool WriteBitmapFont(CCM table, List<byte[]> pages, IReadOnlyDictionary<string, int> icons, string outDir, string stamp,
        List<string>? notes)
    {
        var wanted = Enumerable.Range(32, 95).Concat(icons.Values).Distinct().Where(table.Glyphs.ContainsKey).ToList();
        if (!wanted.Contains('A')) { notes?.Add("font: no Latin glyphs in the table"); return false; }
        var used = wanted.Select(c => (int)table.Glyphs[c].TexIndex).Distinct().OrderBy(i => i).ToList();
        if (used.Any(i => i < 0 || i >= pages.Count)) { notes?.Add("font: a glyph names a page that is not there"); return false; }
        Directory.CreateDirectory(outDir);
        var sb = new StringBuilder();
        var rows = new StringBuilder();
        int line = 0;
        foreach (int code in wanted)
        {
            var g = table.Glyphs[code];
            // The table's coordinates are fractions of its nominal page size (DS2's first page is twice that size).
            int x = R(g.UV1.X * table.TexWidth), y = R(g.UV1.Y * table.TexHeight), x1 = R(g.UV2.X * table.TexWidth), y1 = R(g.UV2.Y * table.TexHeight);
            if (code < 127) line = Math.Max(line, y1 - y);
            rows.Append(Inv($"g\t{code}\t{used.IndexOf(g.TexIndex)}\t{x}\t{y}\t{x1 - x}\t{y1 - y}\t{g.PreSpace}\t{g.Advance}\n"));
        }
        sb.Append(Inv($"{FormatName}\t{FormatVersion}\t{stamp}\n"));
        sb.Append(Inv($"font\t{line}\t{string.Join(",", used.Select((_, i) => $"font-{i}.dds"))}\n"));
        sb.Append(rows);
        foreach (var (name, code) in icons)
            if (table.Glyphs.ContainsKey(code)) sb.Append(Inv($"icon\t{name}\t{code}\n"));
        for (int i = 0; i < used.Count; i++) File.WriteAllBytes(Path.Combine(outDir, $"font-{i}.dds"), pages[used[i]]);
        Finish(outDir, sb.ToString(), used.Count);
        return true;
    }

    /// <summary>
    /// DS3: font\tsukuminpro\font.gfx of an unpacked data folder (the menus' Latin text is this font's). The glyphs
    /// 32..126 are rasterised at <see cref="Ds3Em"/> pixels per em into one BGRA page with mips.
    /// </summary>
    public static bool BuildDs3(string? gfx, string outDir, List<string>? notes = null)
    {
        if (gfx == null || !File.Exists(gfx)) { notes?.Add("font: font\\tsukuminpro\\font.gfx not found in the DS3 data folders"); return false; }
        string stamp = Stamp(gfx);
        if (UpToDate(outDir, stamp)) return true;
        var font = SwfFont.Read(File.ReadAllBytes(gfx)).FirstOrDefault(f => f.Index('A') >= 0);
        if (font == null) { notes?.Add("font: no Latin font in " + gfx); return false; }

        const int pad = 3, pageW = 1024;
        double s = Ds3Em / 1024.0;
        int ascent = (int)Math.Ceiling(font.Ascent / 20.0 * s), line = ascent + (int)Math.Ceiling(font.Descent / 20.0 * s) + pad * 2;
        var cells = new List<(int Code, int Glyph, int W, int Adv)>();
        foreach (int code in Enumerable.Range(32, 95))
        {
            int g = font.Index((ushort)code);
            if (g < 0) continue;
            double adv = font.Advance[g] / 20.0 * s;
            cells.Add((code, g, (int)Math.Ceiling(adv) + pad * 2, (int)Math.Round(adv)));
        }
        int pageH = 0, cx = 0, cy = 0;
        var place = new List<(int X, int Y)>();
        foreach (var c in cells)
        {
            if (cx + c.W > pageW) { cx = 0; cy += line; }
            place.Add((cx, cy));
            cx += c.W;
        }
        pageH = cy + line;
        pageH = (pageH + 3) / 4 * 4;
        var alpha = new byte[pageW * pageH];
        var sb = new StringBuilder();
        sb.Append(Inv($"{FormatName}\t{FormatVersion}\t{stamp}\n"));
        sb.Append(Inv($"font\t{line}\tfont-0.dds\n"));
        for (int i = 0; i < cells.Count; i++)
        {
            var c = cells[i];
            var cov = SwfFont.Raster(font.Outline(c.Glyph), s, pad, pad + ascent, c.W, line);
            for (int y = 0; y < line; y++) Buffer.BlockCopy(cov, y * c.W, alpha, (place[i].Y + y) * pageW + place[i].X, c.W);
            sb.Append(Inv($"g\t{c.Code}\t0\t{place[i].X}\t{place[i].Y}\t{c.W}\t{line}\t{-pad}\t{c.Adv}\n"));
        }
        Directory.CreateDirectory(outDir);
        File.WriteAllBytes(Path.Combine(outDir, "font-0.dds"), AlphaDds(alpha, pageW, pageH));
        Finish(outDir, sb.ToString(), 1);
        return true;
    }

    /// <summary>DS3's font is rasterised at this many pixels per em (its menus draw it at about 27 on a 1080-line screen).</summary>
    public const int Ds3Em = 64;

    static int R(float v) => (int)Math.Round(v);
    static string Inv(FormattableString s) => s.ToString(CultureInfo.InvariantCulture);
    static byte[] Unpack(byte[] b) => DCX.Is(b) ? DCX.Decompress(b).ToArray() : b;

    static string Stamp(params string[] paths) =>
        string.Join("|", paths.Select(p => $"{Path.GetFileName(p)}:{new FileInfo(p).Length}:{File.GetLastWriteTimeUtc(p).Ticks}"))
            .Replace('\t', ' ') + "|v" + FormatVersion + "|icons2";  // icons2: LB and RB joined the icon set (2026-11-16), so older caches rebuild

    static bool UpToDate(string outDir, string stamp)
    {
        try
        {
            string path = Path.Combine(outDir, FileName);
            if (!File.Exists(path)) return false;
            using var r = new StreamReader(path);
            if (r.ReadLine() != Inv($"{FormatName}\t{FormatVersion}\t{stamp}")) return false;
            // Every page it names must still be there.
            string[] font = (r.ReadLine() ?? "").Split('\t');
            return font.Length >= 3 && font[0] == "font" && font[2].Split(',').All(p => File.Exists(Path.Combine(outDir, p)));
        }
        catch (IOException) { return false; }
    }

    // The pages are in place before font.tsv names them; pages of an earlier, larger set go.
    static void Finish(string outDir, string tsv, int pages)
    {
        string path = Path.Combine(outDir, FileName);
        File.WriteAllText(path + ".tmp", tsv, new UTF8Encoding(false));
        File.Move(path + ".tmp", path, overwrite: true);
        foreach (var old in Directory.GetFiles(outDir, "font-*.dds"))
            if (int.TryParse(Path.GetFileNameWithoutExtension(old)[5..], out int n) && n >= pages) File.Delete(old);
    }

    /// <summary>White with the coverage as alpha, BGRA8 with a full mip chain (DX10 header, DXGI_FORMAT_B8G8R8A8_UNORM).</summary>
    public static byte[] AlphaDds(byte[] alpha, int w, int h)
    {
        var levels = new List<(byte[] A, int W, int H)> { (alpha, w, h) };
        while (levels[^1].W > 1 || levels[^1].H > 1)
        {
            var (a, lw, lh) = levels[^1];
            int nw = Math.Max(1, lw / 2), nh = Math.Max(1, lh / 2);
            var n = new byte[nw * nh];
            for (int y = 0; y < nh; y++)
                for (int x = 0; x < nw; x++)
                {
                    int x1 = Math.Min(lw - 1, x * 2 + 1), y1 = Math.Min(lh - 1, y * 2 + 1);
                    n[y * nw + x] = (byte)((a[y * 2 * lw + x * 2] + a[y * 2 * lw + x1] + a[y1 * lw + x * 2] + a[y1 * lw + x1] + 2) / 4);
                }
            levels.Add((n, nw, nh));
        }
        var dds = new byte[148 + levels.Sum(l => l.W * l.H * 4)];
        void U32(int at, uint v) => BitConverter.TryWriteBytes(dds.AsSpan(at), v);
        U32(0, 0x20534444); U32(4, 124);
        U32(8, 0x1 | 0x2 | 0x4 | 0x8 | 0x1000 | 0x20000);  // caps, height, width, pitch, pixelformat, mipmapcount
        U32(12, (uint)h); U32(16, (uint)w); U32(20, (uint)w * 4); U32(28, (uint)levels.Count);
        U32(76, 32); U32(80, 0x4); "DX10"u8.CopyTo(dds.AsSpan(84));
        U32(108, 0x1000 | 0x8 | 0x400000);  // texture, complex, mipmap
        U32(128, 87); U32(132, 3); U32(136, 0); U32(140, 1); U32(144, 0);
        int at = 148;
        foreach (var (a, lw, lh) in levels)
            for (int i = 0; i < lw * lh; i++, at += 4) { dds[at] = dds[at + 1] = dds[at + 2] = 255; dds[at + 3] = a[i]; }
        return dds;
    }
}

/// <summary>A font of a SWF / Scaleform GFx file (DefineFont2 / DefineFont3): codes, advances and glyph outlines.</summary>
public sealed class SwfFont
{
    public string Name = "";
    public int Ascent, Descent;       // in twentieths of a unit of the 1024 em
    public ushort[] Codes = [];
    public short[] Advance = [];
    int[] _shapeAt = [];
    byte[] _data = [];
    double _div = 20;

    public int Index(ushort code) => Array.IndexOf(Codes, code);

    sealed class Bits(byte[] d, int pos)
    {
        public int Pos = pos;
        int _bit;
        public uint U(int n)
        {
            uint v = 0;
            for (int i = 0; i < n; i++)
            {
                v = (v << 1) | (uint)((d[Pos] >> (7 - _bit)) & 1);
                if (++_bit == 8) { _bit = 0; Pos++; }
            }
            return v;
        }
        public int S(int n)
        {
            if (n == 0) return 0;
            uint v = U(n);
            return (v & (1u << (n - 1))) != 0 ? (int)(v | (0xFFFFFFFF << n)) : (int)v;
        }
        public void Align() { if (_bit != 0) { _bit = 0; Pos++; } }
    }

    /// <summary>Every font with a layout in an uncompressed SWF ("FWS" or Scaleform's "GFX").</summary>
    public static List<SwfFont> Read(byte[] d)
    {
        var list = new List<SwfFont>();
        bool gfx = d.Length > 21 && d[0] == (byte)'G' && d[1] == (byte)'F' && d[2] == (byte)'X', fws = d.Length > 21 && d[0] == (byte)'F' && d[1] == (byte)'W' && d[2] == (byte)'S';
        if (!gfx && !fws) return list;
        var head = new Bits(d, 8);
        int nb = (int)head.U(5);
        head.U(nb * 4);
        head.Align();
        int p = head.Pos + 4;
        while (p + 2 <= d.Length)
        {
            int ch = d[p] | (d[p + 1] << 8);
            p += 2;
            int code = ch >> 6, len = ch & 0x3F;
            if (len == 0x3F) { len = BitConverter.ToInt32(d, p); p += 4; }
            if (code == 0 || len < 0 || p + len > d.Length) break;
            if (code == 75 || code == 48) { if (ReadFont(d, p, code == 75) is { } f) list.Add(f); }
            p += len;
        }
        return list;
    }

    static SwfFont? ReadFont(byte[] d, int p, bool font3)
    {
        var f = new SwfFont { _data = d, _div = font3 ? 20 : 1 };
        p += 2;
        int flags = d[p++];
        p++;
        int nameLen = d[p++];
        f.Name = Encoding.UTF8.GetString(d, p, nameLen).TrimEnd('\0');
        p += nameLen;
        int n = d[p] | (d[p + 1] << 8);
        p += 2;
        bool wideOffsets = (flags & 0x08) != 0, wideCodes = (flags & 0x04) != 0, layout = (flags & 0x80) != 0;
        if (n == 0 || !layout) return null;
        int tableBase = p;
        f._shapeAt = new int[n];
        for (int i = 0; i < n; i++)
        {
            f._shapeAt[i] = tableBase + (wideOffsets ? BitConverter.ToInt32(d, p) : BitConverter.ToUInt16(d, p));
            p += wideOffsets ? 4 : 2;
        }
        p = tableBase + (wideOffsets ? BitConverter.ToInt32(d, p) : BitConverter.ToUInt16(d, p));
        f.Codes = new ushort[n];
        for (int i = 0; i < n; i++) { f.Codes[i] = wideCodes ? BitConverter.ToUInt16(d, p) : d[p]; p += wideCodes ? 2 : 1; }
        f.Ascent = BitConverter.ToInt16(d, p);
        f.Descent = BitConverter.ToInt16(d, p + 2);
        p += 6;
        f.Advance = new short[n];
        for (int i = 0; i < n; i++) { f.Advance[i] = BitConverter.ToInt16(d, p); p += 2; }
        return f;
    }

    /// <summary>A glyph's outline as closed polylines in units of the 1024 em (y down, 0 the baseline), curves flattened.</summary>
    public List<List<(double X, double Y)>> Outline(int glyph)
    {
        var bits = new Bits(_data, _shapeAt[glyph]);
        int fillBits = (int)bits.U(4), lineBits = (int)bits.U(4);
        var paths = new List<List<(double, double)>>();
        List<(double, double)>? cur = null;
        double x = 0, y = 0;
        while (true)
        {
            if (bits.U(1) == 0)
            {
                uint fl = bits.U(5);
                if (fl == 0) break;
                if ((fl & 1) != 0)
                {
                    int nb = (int)bits.U(5);
                    x = bits.S(nb);
                    y = bits.S(nb);
                    cur = [(x / _div, y / _div)];
                    paths.Add(cur);
                }
                if ((fl & 2) != 0) bits.U(fillBits);
                if ((fl & 4) != 0) bits.U(fillBits);
                if ((fl & 8) != 0) bits.U(lineBits);
                if ((fl & 16) != 0) throw new InvalidDataException("a glyph with its own styles");
                continue;
            }
            if (cur == null) { cur = [(x / _div, y / _div)]; paths.Add(cur); }
            if (bits.U(1) == 1)
            {
                int nb = (int)bits.U(4) + 2;
                if (bits.U(1) == 1) { x += bits.S(nb); y += bits.S(nb); }
                else if (bits.U(1) == 1) y += bits.S(nb);
                else x += bits.S(nb);
                cur.Add((x / _div, y / _div));
            }
            else
            {
                int nb = (int)bits.U(4) + 2;
                double cx = x + bits.S(nb), cy = y + bits.S(nb);
                double ax = cx + bits.S(nb), ay = cy + bits.S(nb);
                for (int i = 1; i <= 8; i++)
                {
                    double t = i / 8.0, u = 1 - t;
                    cur.Add(((u * u * x + 2 * u * t * cx + t * t * ax) / _div, (u * u * y + 2 * u * t * cy + t * t * ay) / _div));
                }
                x = ax;
                y = ay;
            }
        }
        return paths;
    }

    /// <summary>
    /// Coverage (0..255) of an outline scaled by s, its origin at (ox, oy) of a w x h box: non-zero winding, five
    /// sub-lines per pixel row with exact spans along each.
    /// </summary>
    public static byte[] Raster(List<List<(double X, double Y)>> paths, double s, double ox, double oy, int w, int h)
    {
        const int sub = 5;
        var acc = new float[w * h];
        var xs = new List<(double X, int Dir)>();
        for (int sy = 0; sy < h * sub; sy++)
        {
            double yy = (sy + 0.5) / sub;
            xs.Clear();
            foreach (var path in paths)
                for (int i = 0, n = path.Count; i < n; i++)
                {
                    var a = path[i];
                    var b = path[(i + 1) % n];
                    double ay = a.Y * s + oy, by = b.Y * s + oy;
                    if (ay == by) continue;
                    if ((yy >= ay && yy < by) || (yy >= by && yy < ay))
                        xs.Add(((a.X + (b.X - a.X) * (yy - ay) / (by - ay)) * s + ox, by > ay ? 1 : -1));
                }
            xs.Sort((p, q) => p.X.CompareTo(q.X));
            int wind = 0, row = sy / sub;
            for (int i = 0; i + 1 < xs.Count; i++)
            {
                wind += xs[i].Dir;
                if (wind == 0) continue;
                double x0 = Math.Max(0, xs[i].X), x1 = Math.Min(w, xs[i + 1].X);
                for (int px = (int)x0; px < w && px < x1; px++)
                {
                    double c = Math.Min(x1, px + 1) - Math.Max(x0, px);
                    if (c > 0) acc[row * w + px] += (float)(c / sub);
                }
            }
        }
        var o = new byte[w * h];
        for (int i = 0; i < o.Length; i++) o[i] = (byte)Math.Clamp((int)(acc[i] * 255 + 0.5f), 0, 255);
        return o;
    }
}
