using DSCollection.Launcher.Model.MenuStyle;

namespace DSCollection.Launcher.Model.Tests;

/// <summary>
/// The games' menu fonts for dscboot (MenuFontCache): the SWF font reader and rasteriser behind DS3's page, and the page
/// file. Synthetic data only: nothing of the games.
/// </summary>
public class MenuFontCacheTests
{
    // An uncompressed SWF with one DefineFont3: glyph 'A' is a square of 512 x 512 units (x 20) standing on the baseline.
    static byte[] Swf()
    {
        var shape = new BitWriter();
        shape.U(4, 1); shape.U(4, 0);                       // one fill bit, no line bits
        shape.U(1, 0); shape.U(5, 0b00101);                 // style change: fill 1, move to
        shape.U(5, 15); shape.S(15, 0); shape.S(15, 0);     // move to 0, 0
        shape.U(1, 1);                                      // fill style 1
        void Line(int dx, int dy)
        {
            shape.U(1, 1); shape.U(1, 1); shape.U(4, 13);   // edge, straight, 15 bits
            shape.U(1, 1); shape.S(15, dx); shape.S(15, dy);
        }
        Line(10240, 0); Line(0, -10240); Line(-10240, 0); Line(0, 10240);
        shape.U(1, 0); shape.U(5, 0);                       // end
        byte[] glyph = shape.Bytes();

        var font = new List<byte>();
        void U16(int v) { font.Add((byte)v); font.Add((byte)(v >> 8)); }
        U16(1);                 // font id
        font.Add(0x80 | 0x04);  // has layout, wide codes
        font.Add(1);            // language
        font.Add(4); font.AddRange("Test"u8.ToArray());
        U16(1);                 // one glyph
        U16(4);                 // offset of glyph 0 from the table's start (2 + 2)
        U16(4 + glyph.Length);  // code table offset
        font.AddRange(glyph);
        U16('A');
        U16(16000); U16(4000); U16(0);  // ascent, descent, leading
        U16(12000);                     // advance
        var swf = new List<byte>();
        swf.AddRange("FWS"u8.ToArray());
        swf.Add(11);
        swf.AddRange(new byte[4]);
        swf.Add(0);                          // RECT with 0 bits
        swf.AddRange(new byte[4]);           // frame rate, frame count
        swf.Add(0xFF); swf.Add((75 << 6 | 0x3F) >> 8);
        swf.AddRange(BitConverter.GetBytes(font.Count));
        swf.AddRange(font);
        swf.AddRange(new byte[2]);           // end tag
        swf.AddRange(new byte[16]);
        return swf.ToArray();
    }

    sealed class BitWriter
    {
        readonly List<bool> _bits = [];
        public void U(int n, uint v) { for (int i = n - 1; i >= 0; i--) _bits.Add(((v >> i) & 1) != 0); }
        public void S(int n, int v) => U(n, (uint)v & ((1u << n) - 1));
        public byte[] Bytes()
        {
            var b = new byte[(_bits.Count + 7) / 8];
            for (int i = 0; i < _bits.Count; i++) if (_bits[i]) b[i / 8] |= (byte)(0x80 >> (i % 8));
            return b;
        }
    }

    [Fact]
    public void A_swf_font_gives_its_codes_advances_and_outline()
    {
        var fonts = SwfFont.Read(Swf());
        var font = Assert.Single(fonts);
        Assert.Equal("Test", font.Name);
        Assert.Equal(0, font.Index('A'));
        Assert.Equal(-1, font.Index('B'));
        Assert.Equal(12000, font.Advance[0]);
        Assert.Equal(16000, font.Ascent);
        var path = Assert.Single(font.Outline(0));
        Assert.Equal((0d, 0d), path[0]);
        Assert.Contains((512d, -512d), path);
    }

    [Fact]
    public void The_rasteriser_fills_the_outline_and_nothing_else()
    {
        var font = SwfFont.Read(Swf())[0];
        // 512 units at 1/64 = 8 pixels; the baseline at row 10, the glyph's left at column 2.
        var cov = SwfFont.Raster(font.Outline(0), 1 / 64.0, 2, 10, 16, 12);
        Assert.Equal(255, cov[5 * 16 + 5]);   // inside
        Assert.Equal(0, cov[5 * 16 + 12]);    // right of it
        Assert.Equal(0, cov[0 * 16 + 5]);     // above it
        Assert.Equal(0, cov[11 * 16 + 5]);    // under the baseline
        Assert.Equal(64 * 255, cov.Sum(c => (int)c));
    }

    [Fact]
    public void The_page_is_a_bgra_dds_with_every_mip()
    {
        var alpha = new byte[8 * 4];
        alpha[0] = 200;
        var dds = MenuFontCache.AlphaDds(alpha, 8, 4);
        Assert.Equal(0x20534444u, BitConverter.ToUInt32(dds, 0));
        Assert.Equal(4, BitConverter.ToInt32(dds, 12));
        Assert.Equal(8, BitConverter.ToInt32(dds, 16));
        Assert.Equal(4, BitConverter.ToInt32(dds, 28));           // 8x4, 4x2, 2x1, 1x1
        Assert.Equal(87, BitConverter.ToInt32(dds, 128));         // DXGI_FORMAT_B8G8R8A8_UNORM
        Assert.Equal(148 + (32 + 8 + 2 + 1) * 4, dds.Length);
        Assert.Equal(new byte[] { 255, 255, 255, 200 }, dds[148..152]);
        Assert.Equal(50, dds[148 + 32 * 4 + 3]);                  // the first mip's first pixel: 200 / 4
    }

    [Fact]
    public void A_missing_source_is_a_note_not_an_exception()
    {
        var notes = new List<string>();
        string dir = Path.Combine(Path.GetTempPath(), "dsc-menufont-" + Guid.NewGuid().ToString("N"));
        Assert.False(MenuFontCache.BuildDsr(Path.Combine(dir, "none"), dir, notes));
        Assert.False(MenuFontCache.BuildDs2(Path.Combine(dir, "none.fontbnd.dcx"), dir, notes));
        Assert.False(MenuFontCache.BuildDs3(null, dir, notes));
        Assert.Equal(3, notes.Count);
        Assert.False(Directory.Exists(dir));
    }
}
