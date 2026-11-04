using DSCollection.Core.Model;
using DSCollection.Launcher.Model.MenuStyle;
using SoulsFormats;

namespace DSCollection.Launcher.Model.Tests;

/// <summary>
/// The per-game menu look cache for the in-game travel pages: sprites cut from a menu texture on whole blocks, without
/// decoding, with their exact place, and only from textures that are what the spec expects. Synthetic textures only.
/// </summary>
public class MenuStyleCacheTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "dsc-menustyle-" + Guid.NewGuid().ToString("N"));

    public MenuStyleCacheTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    // A DXT5 DDS of w x h whose every 16-byte block is filled with its block index.
    static byte[] Dxt5(int w, int h)
    {
        int bw = w / 4, bh = h / 4;
        var b = new byte[128 + bw * bh * 16];
        BitConverter.TryWriteBytes(b.AsSpan(0), 0x20534444);
        BitConverter.TryWriteBytes(b.AsSpan(4), 124);
        BitConverter.TryWriteBytes(b.AsSpan(12), h);
        BitConverter.TryWriteBytes(b.AsSpan(16), w);
        BitConverter.TryWriteBytes(b.AsSpan(76), 32);
        BitConverter.TryWriteBytes(b.AsSpan(80), 0x4);
        "DXT5"u8.CopyTo(b.AsSpan(84));
        for (int i = 0; i < bw * bh; i++) b.AsSpan(128 + i * 16, 16).Fill((byte)i);
        return b;
    }

    void WriteTpf(string file, string texture, byte[] dds)
    {
        var tpf = new TPF();
        tpf.Textures.Add(new TPF.Texture(texture, 5, 0, dds, TPF.TPFPlatform.PC));
        tpf.Write(Path.Combine(_dir, file));
    }

    static GameStyle Style(params SpriteSpec[] sprites) => GameStyle.For(Game.Dsr) with { Sprites = sprites };

    [Fact]
    public void A_sprite_is_cut_on_whole_blocks_with_its_exact_place()
    {
        // 16 x 8 = 4 x 2 blocks; the sprite 5..11 x 1..7 covers block columns 1-2 and rows 0-1.
        var cut = DdsCut.Cut(Dxt5(16, 8), 16, 8, 5, 1, 11, 7)!;
        Assert.Equal(8, cut.Width);
        Assert.Equal(8, cut.Height);
        Assert.Equal(8, BitConverter.ToInt32(cut.Bytes, 12));
        Assert.Equal(8, BitConverter.ToInt32(cut.Bytes, 16));
        Assert.Equal(1, BitConverter.ToInt32(cut.Bytes, 28));
        Assert.Equal(128 + 4 * 16, cut.Bytes.Length);
        // Blocks 1, 2 (row 0) then 5, 6 (row 1).
        Assert.Equal(new[] { 1, 2, 5, 6 }, Enumerable.Range(0, 4).Select(i => (int)cut.Bytes[128 + i * 16]));
        Assert.Equal(1 / 8f, cut.U0);
        Assert.Equal(1 / 8f, cut.V0);
        Assert.Equal(7 / 8f, cut.U1);
        Assert.Equal(7 / 8f, cut.V1);

        // Not the expected size, outside the texture, or not block-compressed: nothing.
        Assert.Null(DdsCut.Cut(Dxt5(16, 8), 32, 8, 0, 0, 4, 4));
        Assert.Null(DdsCut.Cut(Dxt5(16, 8), 16, 8, 0, 0, 20, 4));
        var plain = Dxt5(16, 8);
        "ABCD"u8.CopyTo(plain.AsSpan(84));
        Assert.Null(DdsCut.Cut(plain, 16, 8, 0, 0, 4, 4));
    }

    [Fact]
    public void The_cache_holds_the_found_sprites_and_leaves_out_the_rest()
    {
        WriteTpf("menu_0.tpf", "Menu01", Dxt5(16, 8));
        var style = Style(
            new SpriteSpec("panel", "menu_0.tpf", null, "Menu01", 16, 8, 4, 0, 12, 8, Slice: [2, 2, 2, 2]),
            new SpriteSpec("wrong_size", "menu_0.tpf", null, "Menu01", 2048, 1024, 0, 0, 4, 4),
            new SpriteSpec("no_texture", "menu_0.tpf", null, "Menu99", 16, 8, 0, 0, 4, 4),
            new SpriteSpec("no_file", "menu_9.tpf", null, "Menu01", 16, 8, 0, 0, 4, 4));
        var notes = new List<string>();
        string outDir = Path.Combine(_dir, "cache", "dsr");

        var built = MenuStyleCache.Build(style, [Path.Combine(_dir, "missing"), _dir], outDir, notes);

        Assert.Equal(new[] { "panel" }, built.Sprites.Keys);
        Assert.True(File.Exists(Path.Combine(outDir, "panel.dds")));
        Assert.Equal(new[] { 0f, 0f, 1f, 1f }, built.Sprites["panel"].Uv);
        Assert.Equal(3, notes.Count);
        var loaded = MenuStyleCache.Load(outDir)!;
        Assert.Equal("dsr", loaded.Game);
        Assert.Equal(new[] { 2, 2, 2, 2 }, loaded.Sprites["panel"].Slice);
        Assert.Equal(style.Colors, loaded.Colors);
        Assert.Contains("\"mirror_x\"", File.ReadAllText(Path.Combine(outDir, "style.json")));
        // dscboot's copy (it reads ini files).
        string ini = File.ReadAllText(Path.Combine(outDir, "style.ini"));
        Assert.Contains("[style]\r\ngame = dsr\r\n", ini);
        Assert.Contains("sprites = panel\r\n", ini);
        Assert.Contains("[sprite.panel]\r\nfile = panel.dds\r\nwidth = 8\r\nheight = 8\r\nuv = 0,0,1,1\r\nslice = 2,2,2,2\r\nmirror_x = 0\r\n", ini);
        Assert.Contains("[metrics]\r\nfont_px = ", ini);
    }

    [Fact]
    public void An_unchanged_install_reuses_the_cache_and_a_changed_one_rebuilds_it()
    {
        WriteTpf("menu_0.tpf", "Menu01", Dxt5(16, 8));
        var style = Style(new SpriteSpec("panel", "menu_0.tpf", null, "Menu01", 16, 8, 0, 0, 16, 8));
        string outDir = Path.Combine(_dir, "cache", "dsr");
        var first = MenuStyleCache.Build(style, [_dir], outDir);
        File.WriteAllText(Path.Combine(outDir, "stale.dds"), "x");

        Assert.Equal(first.Stamp, MenuStyleCache.Build(style, [_dir], outDir).Stamp);
        Assert.True(File.Exists(Path.Combine(outDir, "stale.dds")));  // reused as is

        // A cache without dscboot's style.ini (made before it existed) is built again, so every game gets one.
        File.Delete(Path.Combine(outDir, "style.ini"));
        MenuStyleCache.Build(style, [_dir], outDir);
        Assert.True(File.Exists(Path.Combine(outDir, "style.ini")));
        Assert.False(File.Exists(Path.Combine(outDir, "stale.dds")));

        // The game updated its menu texture (another size): rebuilt, the piece left out, old files gone.
        WriteTpf("menu_0.tpf", "Menu01", Dxt5(32, 8));
        File.SetLastWriteTimeUtc(Path.Combine(_dir, "menu_0.tpf"), DateTime.UtcNow.AddMinutes(1));
        var second = MenuStyleCache.Build(style, [_dir], outDir);
        Assert.NotEqual(first.Stamp, second.Stamp);
        Assert.Empty(second.Sprites);
        Assert.Empty(Directory.GetFiles(outDir, "*.dds"));
    }

    [Fact]
    public void Every_game_has_a_panel_and_specs_that_fit_their_textures()
    {
        foreach (var game in new[] { Game.Dsr, Game.Ds2, Game.Ds3 })
        {
            var style = GameStyle.For(game);
            Assert.Equal(game, style.Game);
            Assert.Contains(style.Sprites, s => s.Name == "panel");
            Assert.All(style.Sprites, s =>
            {
                Assert.InRange(s.X0, 0, s.X1 - 1);
                Assert.InRange(s.Y0, 0, s.Y1 - 1);
                Assert.True(s.X1 <= s.Width && s.Y1 <= s.Height, $"{game} {s.Name} outside its texture");
                if (s.Slice is { } m) Assert.True(m[0] + m[2] < s.X1 - s.X0 && m[1] + m[3] < s.Y1 - s.Y0, $"{game} {s.Name} slice too wide");
            });
        }
    }
}
