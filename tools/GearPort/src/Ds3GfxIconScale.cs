using System.Text;
using System.Text.RegularExpressions;

namespace GearPort;

/// <summary>
/// ds3-gfx-icon-scale --menu IN --out-stage DIR [--scale 5] [--sheets 08000,09000] (2026-11-16, spell-look DS3 icon fix):
/// DS3 cuts item icons on sheets 08000 / 09000 as 32 px cells (OBSERVED, diagnostic boot 6: id 8074 drew block (10, 1) of a
/// 64-column 32 px grid at native 32 px in the slot corner), where the other sheets give 160 px cells. This writes copies of
/// the menu gfx with, inside every item-icon clip (a sprite whose class name contains "IconImage_Item"), the child sprite
/// that shows MENU_DummyIcon_08000 / 09000 placed at SCALE (5 = 160 px). The status clips (IconImage_Status) and every other
/// sprite stay as they are, so the status icons on the same strips keep drawing as before. Only the one PlaceObject record
/// of each such child sprite changes (its matrix), plus the sprite's and the file's lengths. IN is only read.
/// </summary>
public static class Ds3GfxIconScale
{
    sealed record Tag(int Code, int HeaderStart, int Start, int Len);

    static List<Tag> Tags(byte[] b, int p, int end)
    {
        var o = new List<Tag>();
        while (p + 2 <= end)
        {
            int h = p;
            int tc = BitConverter.ToUInt16(b, p); p += 2;
            int code = tc >> 6, len = tc & 0x3F;
            if (len == 0x3F) { len = BitConverter.ToInt32(b, p); p += 4; }
            o.Add(new(code, h, p, len));
            if (code == 0) break;
            p += len;
        }
        return o;
    }

    static byte[] Header(int code, int len) => len < 0x3F && code != 39
        ? BitConverter.GetBytes((ushort)((code << 6) | len))
        : [.. BitConverter.GetBytes((ushort)((code << 6) | 0x3F)), .. BitConverter.GetBytes(len)];

    static string CStr(byte[] b, ref int p) { int e = p; while (b[e] != 0) e++; var s = Encoding.UTF8.GetString(b, p, e - p); p = e + 1; return s; }

    /// <summary>A MATRIX with scale (sx, sy), no rotate, translate (0, 0).</summary>
    static byte[] Matrix(double scale)
    {
        int v = (int)Math.Round(scale * 65536);
        int nb = 2; while ((1 << (nb - 1)) <= v) nb++;
        var bits = new List<int> { 1 };
        void Put(int val, int n) { for (int i = n - 1; i >= 0; i--) bits.Add((val >> i) & 1); }
        Put(nb, 5); Put(v, nb); Put(v, nb);
        bits.Add(0);          // no rotate
        Put(0, 5);            // translate bits 0
        var o = new byte[(bits.Count + 7) / 8];
        for (int i = 0; i < bits.Count; i++) if (bits[i] == 1) o[i >> 3] |= (byte)(0x80 >> (i & 7));
        return o;
    }

    /// <summary>Length in bytes of the MATRIX record at <paramref name="p"/>.</summary>
    static int MatrixLen(byte[] b, int p)
    {
        int bp = p * 8;
        int Bits(int n) { int v = 0; for (int i = 0; i < n; i++, bp++) v = (v << 1) | ((b[bp >> 3] >> (7 - (bp & 7))) & 1); return v; }
        if (Bits(1) == 1) { int n = Bits(5); bp += 2 * n; }
        if (Bits(1) == 1) { int n = Bits(5); bp += 2 * n; }
        int nt = Bits(5); bp += 2 * nt;
        return (bp + 7) / 8 - p;
    }

    public static int Run()
    {
        string inDir = Program.Paths.GetValueOrDefault("menu") ?? Path.Combine(Program.Paths["data"], "ds3", "menu");
        string outDir = Program.Paths.GetValueOrDefault("out-stage") ?? "";
        double scale = double.Parse(Program.Paths.GetValueOrDefault("scale") ?? "5", System.Globalization.CultureInfo.InvariantCulture);
        var sheets = (Program.Paths.GetValueOrDefault("sheets") ?? "08000,09000").Split(',');
        if (outDir.Length == 0) { Console.Error.WriteLine("ds3-gfx-icon-scale needs --out-stage DIR"); return 1; }
        Directory.CreateDirectory(Path.Combine(outDir, "menu"));
        var log = new List<string> { "file\tclip\tsheet sprite\timage\tbefore\tafter" };
        int files = 0, patched = 0;
        foreach (var path in Directory.GetFiles(inDir, "*.gfx").OrderBy(p => p))
        {
            var b = File.ReadAllBytes(path);
            if (b[0] != (byte)'G' || b[1] != (byte)'F' || b[2] != (byte)'X') continue;
            int p0 = 8; int nbits = b[p0] >> 3; p0 += (5 + 4 * nbits + 7) / 8; p0 += 4;
            var tags = Tags(b, p0, b.Length);
            var names = new Dictionary<int, string>(); var images = new Dictionary<int, string>(); var sprites = new Dictionary<int, Tag>();
            foreach (var t in tags)
            {
                int q = t.Start;
                if (t.Code is 76 or 56) { int n = BitConverter.ToUInt16(b, q); q += 2; for (int i = 0; i < n; i++) { int id = BitConverter.ToUInt16(b, q); q += 2; names[id] = CStr(b, ref q); } }
                else if (t.Code == 39) sprites[BitConverter.ToUInt16(b, q)] = t;
                else if (t.Code == 1009)
                {
                    var m = Regex.Match(Encoding.Latin1.GetString(b, t.Start, t.Len), @"MENU_DummyIcon_(\d{5})\.tga");
                    if (m.Success) images[BitConverter.ToUInt16(b, t.Start)] = m.Groups[1].Value;
                }
            }
            // (sprite tag, inner PlaceObject tag, image) to patch: children of IconImage_Item clips that place a target sheet image
            var targets = new List<(Tag Sprite, Tag Place, string Sheet, string Clip)>();
            foreach (var (clipId, clipTag) in sprites.Where(kv => names.GetValueOrDefault(kv.Key, "").Contains("IconImage_Item")))
                foreach (var st in Tags(b, clipTag.Start + 4, clipTag.Start + clipTag.Len).Where(x => x.Code is 26 or 70))
                {
                    int q = st.Start; int flags = b[q]; q += st.Code == 70 ? 2 : 1; q += 2;
                    if (st.Code == 70 && (b[st.Start + 1] & 0x08) != 0) CStr(b, ref q);
                    if ((flags & 0x02) == 0) continue;
                    int child = BitConverter.ToUInt16(b, q);
                    if (!sprites.TryGetValue(child, out var ct)) continue;
                    foreach (var pt in Tags(b, ct.Start + 4, ct.Start + ct.Len).Where(x => x.Code is 26 or 70))
                    {
                        int r = pt.Start; int f2 = b[r]; r += (pt.Code == 70 ? 2 : 1) + 2;
                        if (pt.Code == 70 && (b[pt.Start + 1] & 0x08) != 0) CStr(b, ref r);
                        if ((f2 & 0x02) == 0 || (f2 & 0x04) == 0) continue;
                        if (images.TryGetValue(BitConverter.ToUInt16(b, r), out var sh) && sheets.Contains(sh) && !targets.Any(x => x.Sprite == ct))
                            targets.Add((ct, pt, sh, names.GetValueOrDefault(clipId, clipId.ToString())));
                    }
                }
            if (Environment.GetEnvironmentVariable("GFXSCALE_DEBUG") == "1" && path.EndsWith("03_020_spell.gfx"))
                Console.WriteLine($"debug {Path.GetFileName(path)}: {tags.Count} tags, {names.Count} names, {images.Count} sheet images ({string.Join(",", images.Select(kv => $"{kv.Key}={kv.Value}"))}), {sprites.Count} sprites, item clips {string.Join(",", sprites.Keys.Where(k => names.GetValueOrDefault(k, "").Contains("IconImage_Item")))}");
            if (targets.Count == 0) continue;
            // rebuild: walk the top-level tags, re-emit the target sprites with the new matrix
            var outB = new List<byte>(b[..p0]);
            foreach (var t in tags)
            {
                var tg = targets.FirstOrDefault(x => x.Sprite == t);
                if (tg.Sprite == null) { outB.AddRange(b[t.HeaderStart..(t.Start + t.Len)]); continue; }
                var body = new List<byte>(b[t.Start..(t.Start + 4)]);   // sprite id, frame count
                foreach (var it in Tags(b, t.Start + 4, t.Start + t.Len))
                {
                    if (it != tg.Place) { body.AddRange(b[it.HeaderStart..(it.Start + it.Len)]); continue; }
                    int r = it.Start + (it.Code == 70 ? 2 : 1) + 2;          // flags (1 or 2 bytes), depth
                    if (it.Code == 70 && (b[it.Start + 1] & 0x08) != 0) CStr(b, ref r);
                    r += 2;                                                    // character id
                    var head = b[it.Start..r];
                    int mLen = MatrixLen(b, r);
                    var rest = b[(r + mLen)..(it.Start + it.Len)];
                    var mtx = Matrix(scale);
                    var inner = head.Concat(mtx).Concat(rest).ToArray();
                    body.AddRange(Header(it.Code, inner.Length)); body.AddRange(inner);
                    log.Add($"{Path.GetFileName(path)}\t{tg.Clip}\t{BitConverter.ToUInt16(b, t.Start)}\t{tg.Sheet}\tmatrix {mLen} bytes\tscale {scale} ({mtx.Length} bytes)");
                    patched++;
                }
                outB.AddRange(Header(39, body.Count)); outB.AddRange(body);
            }
            var arr = outB.ToArray();
            BitConverter.GetBytes(arr.Length).CopyTo(arr, 4);
            File.WriteAllBytes(Path.Combine(outDir, "menu", Path.GetFileName(path)), arr);
            files++;
        }
        File.WriteAllLines(Path.Combine(outDir, "ds3-gfx-icon-scale.tsv"), log);
        Console.WriteLine($"ds3-gfx-icon-scale: {patched} sheet sprites in {files} gfx placed at scale {scale} -> {Path.Combine(outDir, "menu")}");
        return 0;
    }
}
