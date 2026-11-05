using DSCollection.Core.Launch;
using DSCollection.Core.Overlay;
using Xunit;

namespace DSCollection.Core.Tests.Overlay;

public class MinimapSettingsTests
{
    // native/AutoBoot/test/minimap_data_test.cpp parses this same text with the DLL's ParseStyle.
    const string Custom =
        "[minimap]\r\nenabled = 1\r\nshape = circle\r\nsize = large\r\nopacity = 70\r\nframe_color = 8fb8d8\r\n" +
        "arrow_color = e8be6e\r\nbackground_color = 0c0a08\r\ncorner = bottom_left\r\nmargin_px = 24\r\nzoom = 1.5\r\n" +
        "rotate = player\r\nshow_label = 0\r\nshow_frame = 1\r\nshow_compass_n = 1\r\nclear_game_hud = 0\r\n";

    static readonly MinimapSettings CustomSettings = new()
    {
        Shape = MinimapShape.Circle,
        Size = MinimapSize.Large,
        Opacity = 70,
        FrameColor = "#8FB8D8",
        Corner = MinimapCorner.BottomLeft,
        Zoom = 1.5,
        RotateWithPlayer = true,
        ShowLabel = false,
        ShowCompass = true,
        ClearGameHud = false,
    };

    [Fact]
    public void Writes_the_keys_the_dll_reads() => Assert.Equal(Custom, CustomSettings.ToIniSection());

    [Fact]
    public void Defaults_keep_the_old_look()
    {
        string ini = new MinimapSettings().ToIniSection();
        Assert.Contains("shape = square\r\nsize = medium\r\nopacity = 100\r\nframe_color = c9a55c\r\n", ini);
        Assert.Contains("corner = top_right\r\nmargin_px = 24\r\nzoom = 1\r\nrotate = north_up\r\n", ini);
        Assert.Contains("show_label = 1\r\nshow_frame = 1\r\nshow_compass_n = 0\r\nclear_game_hud = 1\r\n", ini);
    }

    [Fact]
    public void Round_trips_through_the_boot_ini()
    {
        var all = new AutoBootSettings { Minimap = CustomSettings }.ToIni();
        Assert.Contains(Custom, all);
        Assert.Equal(CustomSettings.Normalized(), MinimapSettings.FromIni(all));
        Assert.Equal(new MinimapSettings(), MinimapSettings.FromIni(new MinimapSettings().ToIniSection()));
        var off = new MinimapSettings { Enabled = false, Size = MinimapSize.XLarge, Corner = MinimapCorner.TopLeft, ShowFrame = false };
        Assert.Equal(off, MinimapSettings.FromIni(new AutoBootSettings { Minimap = off }.ToIni()));
    }

    [Fact]
    public void No_minimap_section_unless_set() => Assert.DoesNotContain("[minimap]", new AutoBootSettings().ToIni());

    [Fact]
    public void Bad_values_are_clamped_or_fall_back()
    {
        var s = new MinimapSettings { Opacity = 3, Zoom = 12, Margin = -5, FrameColor = "gold", ArrowColor = "#12345", Shape = (MinimapShape)9 }.Normalized();
        Assert.Equal(20, s.Opacity);
        Assert.Equal(3.0, s.Zoom);
        Assert.Equal(0, s.Margin);
        Assert.Equal(MinimapSettings.Gold, s.FrameColor);
        Assert.Equal(MinimapSettings.ArrowGold, s.ArrowColor);
        Assert.Equal(MinimapShape.Square, s.Shape);
        Assert.Equal(1.0, new MinimapSettings { Zoom = double.NaN }.Normalized().Zoom);

        var read = MinimapSettings.FromIni("[minimap]\r\nopacity = 400\r\nzoom = 0.1\r\nsize = huge\r\ncorner = middle\r\nframe_color = nope\r\nshow_frame = maybe\r\n[other]\r\nopacity = 50\r\n");
        Assert.Equal(100, read.Opacity);
        Assert.Equal(0.5, read.Zoom);
        Assert.Equal(MinimapSize.Medium, read.Size);
        Assert.Equal(MinimapCorner.TopRight, read.Corner);
        Assert.Equal(MinimapSettings.Gold, read.FrameColor);
        Assert.True(read.ShowFrame);
    }

    [Theory]
    [InlineData(MinimapSize.Small, 180)]
    [InlineData(MinimapSize.Medium, 240)]
    [InlineData(MinimapSize.Large, 320)]
    [InlineData(MinimapSize.XLarge, 420)]
    public void Sizes_match_the_dll(MinimapSize size, int pixels) => Assert.Equal(pixels, MinimapSettings.Pixels(size));
}
