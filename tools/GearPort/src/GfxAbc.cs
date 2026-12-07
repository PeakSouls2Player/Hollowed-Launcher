using System.Text;
using System.Text.RegularExpressions;

namespace GearPort;

/// <summary>gfx-abc FILE.gfx [REGEX] (2026-11-16, spell-look, DS3 icon RE): the tags of an uncompressed Scaleform GFX (SWF
/// layout, "GFX" signature) and the string constants of its DoABC (82) / DoABC1 (72) blocks; with REGEX only the matching
/// strings. Read-only.</summary>
public static class GfxAbc
{
    sealed record Tag(int Code, int Start, int Len);

    static List<Tag> Tags(byte[] b, int p, int end)
    {
        var o = new List<Tag>();
        while (p + 2 <= end)
        {
            int tc = BitConverter.ToUInt16(b, p); p += 2;
            int code = tc >> 6, len = tc & 0x3F;
            if (len == 0x3F) { len = BitConverter.ToInt32(b, p); p += 4; }
            o.Add(new(code, p, len));
            if (code == 0) break;
            p += len;
        }
        return o;
    }

    static string CStr(byte[] b, ref int p) { int e = p; while (b[e] != 0) e++; var s = Encoding.UTF8.GetString(b, p, e - p); p = e + 1; return s; }

    /// <summary>gfx-sprites FILE REGEX: sprites whose class / export name matches (SymbolClass 76, ExportAssets 56), their
    /// frames (labels, placed character ids and depth), and the bitmap fills of the shapes they place (bitmap id → the
    /// DefineExternalImage2 name, fill matrix scale / translate in twips).</summary>
    public static int Sprites(string[] args)
    {
        var pos = Program.WithoutOptions(args);
        var b = File.ReadAllBytes(pos[1]);
        var re = new Regex(pos[2], RegexOptions.IgnoreCase);
        int p = 8; int nbits = b[p] >> 3; p += (5 + 4 * nbits + 7) / 8; p += 4;
        var tags = Tags(b, p, b.Length);
        var names = new Dictionary<int, string>();
        var images = new Dictionary<int, string>();
        var sprites = new Dictionary<int, Tag>();
        var shapes = new Dictionary<int, Tag>();
        foreach (var t in tags)
        {
            int q = t.Start;
            if (t.Code is 76 or 56)
            {
                int n = BitConverter.ToUInt16(b, q); q += 2;
                for (int i = 0; i < n; i++) { int id = BitConverter.ToUInt16(b, q); q += 2; names[id] = CStr(b, ref q); }
            }
            else if (t.Code == 39) sprites[BitConverter.ToUInt16(b, q)] = t;
            else if (t.Code is 2 or 22 or 32 or 83) shapes[BitConverter.ToUInt16(b, q)] = t;
            else if (t.Code == 1009)
            {
                // DefineExternalImage2: u32 characterId? (GFx: u16 id, u16 format, u16 w, u16 h, u8 len + exportName, u8 len + fileName)
                int id = BitConverter.ToUInt16(b, q);
                images[id] = Encoding.ASCII.GetString(b, t.Start, Math.Min(t.Len, 80)).Replace("\0", ".");
                int e = t.Start + t.Len;
                var m = Regex.Match(Encoding.Latin1.GetString(b, t.Start, t.Len), @"MENU_[A-Za-z0-9_]+\.tga");
                images[id] = m.Success ? m.Value : $"tag1009[{Convert.ToHexString(b, t.Start, Math.Min(12, t.Len))}]";
            }
        }
        Console.WriteLine($"{tags.Count} tags; {sprites.Count} sprites, {shapes.Count} shapes, {images.Count} external images; ids of images: {string.Join(" ", images.Take(6).Select(kv => $"{kv.Key}={kv.Value}"))} ...");
        foreach (var (id, t) in sprites.OrderBy(kv => kv.Key))
        {
            string nm = names.GetValueOrDefault(id, "");
            if (!re.IsMatch(nm) && !re.IsMatch(id.ToString())) continue;
            int frames = BitConverter.ToUInt16(b, t.Start + 2);
            Console.WriteLine($"sprite {id} '{nm}': {frames} frames");
            int f = 0; var line = new List<string>();
            foreach (var st in Tags(b, t.Start + 4, t.Start + t.Len))
            {
                int q = st.Start;
                if (st.Code == 43) line.Add($"label '{CStr(b, ref q)}'");
                else if (st.Code is 26 or 70)
                {
                    int flags = b[q]; q += st.Code == 70 ? 2 : 1;
                    int depth = BitConverter.ToUInt16(b, q); q += 2;
                    if (st.Code == 70 && (b[st.Start + 1] & 0x08) != 0) { CStr(b, ref q); }   // class name
                    int cid = (flags & 0x02) != 0 ? BitConverter.ToUInt16(b, q) : -1;
                    string mtx = "";
                    if ((flags & 0x04) != 0)
                    {
                        int bp = (q + ((flags & 0x02) != 0 ? 2 : 0)) * 8;
                        int Bits(int n) { int v = 0; for (int i = 0; i < n; i++, bp++) v = (v << 1) | ((b[bp >> 3] >> (7 - (bp & 7))) & 1); return v; }
                        int SBits(int n) { int v = Bits(n); return n > 0 && (v & (1 << (n - 1))) != 0 ? v - (1 << n) : v; }
                        double sx = 1, sy = 1, r0 = 0, r1 = 0;
                        if (Bits(1) == 1) { int nb = Bits(5); sx = SBits(nb) / 65536.0; sy = SBits(nb) / 65536.0; }
                        if (Bits(1) == 1) { int nb = Bits(5); r0 = SBits(nb) / 65536.0; r1 = SBits(nb) / 65536.0; }
                        int nt = Bits(5); double tx = SBits(nt) / 20.0, ty = SBits(nt) / 20.0;
                        mtx = $" [scale {sx:0.###},{sy:0.###}{(r0 != 0 || r1 != 0 ? $" rot {r0:0.###},{r1:0.###}" : "")} at {tx:0.#},{ty:0.#}]";
                    }
                    string what = cid < 0 ? "" : images.TryGetValue(cid, out var imn) ? $"={imn}" : shapes.ContainsKey(cid) ? "=shape" : sprites.ContainsKey(cid) ? "=sprite" : "";
                    string ch = (cid >= 0 ? $"char {cid}{what}" : "move") + mtx;
                    line.Add($"d{depth}:{ch}");
                }
                else if (st.Code == 1) { Console.WriteLine($"  f{f++}: {string.Join(", ", line)}"); line.Clear(); if (f > 400) { Console.WriteLine("  ..."); break; } }
            }
            // shapes placed by the sprite: their bitmap fills
            foreach (var st in Tags(b, t.Start + 4, t.Start + t.Len).Where(x => x.Code is 26 or 70))
            {
                int q = st.Start; int flags = b[q]; q += st.Code == 70 ? 2 : 1; q += 2;
                if (st.Code == 70 && (b[st.Start + 1] & 0x08) != 0) CStr(b, ref q);
                if ((flags & 0x02) == 0) continue;
                int ch = BitConverter.ToUInt16(b, q);
                if (shapes.TryGetValue(ch, out var sh))
                {
                    // look for bitmap fill style ids (0x40-0x43 + u16 bitmap id) referring to known images
                    var refs = new List<string>();
                    for (int k = sh.Start + 2; k + 3 < sh.Start + sh.Len; k++)
                        if (b[k] is 0x40 or 0x41 or 0x42 or 0x43 && images.TryGetValue(BitConverter.ToUInt16(b, k + 1), out var im)) { refs.Add($"{im} (fill 0x{b[k]:X2} @+{k - sh.Start})"); }
                    if (refs.Count > 0) Console.WriteLine($"  shape {ch}: {string.Join("; ", refs.Distinct().Take(4))}");
                }
                else if (sprites.ContainsKey(ch)) Console.WriteLine($"  child sprite {ch} '{names.GetValueOrDefault(ch, "")}'");
            }
        }
        return 0;
    }

    public static int Run(string[] args)
    {
        var pos = Program.WithoutOptions(args);
        var b = File.ReadAllBytes(pos[1]);
        var re = pos.Length > 2 ? new Regex(pos[2], RegexOptions.IgnoreCase) : null;
        if (b[0] != (byte)'G' || b[1] != (byte)'F' || b[2] != (byte)'X') { Console.WriteLine("not an uncompressed GFX"); return 1; }
        int p = 8;
        int nbits = b[p] >> 3; p += (5 + 4 * nbits + 7) / 8;   // RECT
        p += 4;                                                  // frame rate, frame count
        var counts = new Dictionary<int, int>();
        while (p + 2 <= b.Length)
        {
            int tc = BitConverter.ToUInt16(b, p); p += 2;
            int code = tc >> 6, len = tc & 0x3F;
            if (len == 0x3F) { len = BitConverter.ToInt32(b, p); p += 4; }
            counts[code] = counts.GetValueOrDefault(code) + 1;
            if (code is 82 or 72)
            {
                int q = p;
                string name = "";
                if (code == 82) { q += 4; int e = q; while (b[e] != 0) e++; name = Encoding.ASCII.GetString(b, q, e - q); q = e + 1; }
                var strs = AbcStrings(b, q);
                var shown = re == null ? strs : strs.Where(s => re.IsMatch(s)).ToList();
                Console.WriteLine($"DoABC '{name}' @{p:X} {len} bytes: {strs.Count} strings{(re != null ? $", {shown.Count} match" : "")}");
                foreach (var s in shown) Console.WriteLine($"  {s}");
            }
            if (code == 0) break;
            p += len;
        }
        Console.WriteLine("tags: " + string.Join(" ", counts.OrderBy(kv => kv.Key).Select(kv => $"{kv.Key}x{kv.Value}")));
        return 0;
    }

    static uint U30(byte[] b, ref int p)
    {
        uint v = 0; int s = 0;
        for (int i = 0; i < 5; i++) { byte x = b[p++]; v |= (uint)(x & 0x7F) << s; if ((x & 0x80) == 0) break; s += 7; }
        return v;
    }

    /// <summary>The string pool of an ABC block (after the int / uint / double pools).</summary>
    public static List<string> AbcStrings(byte[] b, int p)
    {
        int minor = BitConverter.ToUInt16(b, p), major = BitConverter.ToUInt16(b, p + 2);
        p += 4;   // minor, major
        uint ni = U30(b, ref p); for (uint i = 1; i < ni; i++) U30(b, ref p);
        uint nu = U30(b, ref p); for (uint i = 1; i < nu; i++) U30(b, ref p);
        uint nd = U30(b, ref p); p += (int)Math.Max(0, (int)nd - 1) * 8;
        uint n = U30(b, ref p);
        if (Environment.GetEnvironmentVariable("GFXABC_DEBUG") == "1") Console.WriteLine($"  [abc {major}.{minor}: ints {ni}, uints {nu}, doubles {nd}, strings {n}]");
        var o = new List<string>();
        for (uint i = 1; i < n; i++) { int len = (int)U30(b, ref p); o.Add(Encoding.UTF8.GetString(b, p, len)); p += len; }
        return o;
    }
}
