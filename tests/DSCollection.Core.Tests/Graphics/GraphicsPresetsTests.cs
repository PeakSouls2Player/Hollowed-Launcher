using System.Text;
using DSCollection.Core.Graphics;
using DSCollection.Core.Model;
using Xunit;

namespace DSCollection.Core.Tests.Graphics;

public sealed class GraphicsPresetsTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "dsc-gfx-" + Guid.NewGuid().ToString("N"));
    string Backups => Path.Combine(_dir, "backups");

    public GraphicsPresetsTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    // As DS3 writes it: UTF-16 LE with a BOM, the first element on the <config> line, CRLF.
    const string Ds3 = "<?xml version=\"1.0\" encoding=\"UTF-16\" ?>\r\n<config><ScreenMode>WINDOW</ScreenMode>\r\n"
        + "<Resolution-WindowScreenWidth>1920</Resolution-WindowScreenWidth>\r\n<Resolution-WindowScreenHeight>1080</Resolution-WindowScreenHeight>\r\n"
        + "<Resolution-FullScreenWidth>2560</Resolution-FullScreenWidth>\r\n<Resolution-FullScreenHeight>1440</Resolution-FullScreenHeight>\r\n"
        + "<QualitySetting>MAX</QualitySetting>\r\n</config>\r\n";
    const string Ds2 = "<?xml version=\"1.0\" encoding=\"UTF-16\" ?>\r\n<config><Resolution-WindowScreenWidth>1280</Resolution-WindowScreenWidth>\r\n"
        + "<Resolution-WindowScreenHeight>720</Resolution-WindowScreenHeight>\r\n<Resolution-FullScreenWidth>2560</Resolution-FullScreenWidth>\r\n"
        + "<Resolution-FullScreenHeight>1440</Resolution-FullScreenHeight>\r\n<FullScreen>ON</FullScreen>\r\n<SSAO>HIGH</SSAO>\r\n</config>\r\n";

    string Write(string name, string text)
    {
        string path = Path.Combine(_dir, name);
        File.WriteAllBytes(path, [.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes(text)]);
        return path;
    }

    static string Text(string path)
    {
        var b = File.ReadAllBytes(path);
        Assert.Equal(0xFF, b[0]);
        Assert.Equal(0xFE, b[1]);
        return Encoding.Unicode.GetString(b, 2, b.Length - 2);
    }

    [Fact]
    public void Ds3_reads_mode_and_sizes()
    {
        var s = GameGraphicsConfig.Read(Game.Ds3, Write("GraphicsConfig.xml", Ds3));
        Assert.Equal(new GraphicsState(WindowMode.Windowed, new(1920, 1080), new(2560, 1440)), s);
        Assert.Equal(new Resolution(1920, 1080), s!.Size);
    }

    [Fact]
    public void Keeping_the_games_settings_writes_nothing()
    {
        string path = Write("GraphicsConfig.xml", Ds3);
        var before = File.ReadAllBytes(path);
        Assert.Equal("as set", GameGraphicsConfig.Apply(Game.Ds3, new GamePreset(), insideLauncher: false, screen: null, path, Backups));
        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.False(Directory.Exists(Backups));
    }

    [Fact]
    public void Ds3_fullscreen_at_a_size_changes_only_those_values_and_backs_up_first()
    {
        string path = Write("GraphicsConfig.xml", Ds3);
        var before = File.ReadAllBytes(path);
        var line = GameGraphicsConfig.Apply(Game.Ds3, new GamePreset { Window = WindowMode.Fullscreen, Size = new(1920, 1080) }, false, null, path, Backups);
        Assert.Equal("fullscreen, fullscreen 1920x1080", line);
        string expected = Ds3.Replace("<ScreenMode>WINDOW<", "<ScreenMode>FULLSCREEN<")
            .Replace("FullScreenWidth>2560<", "FullScreenWidth>1920<").Replace("FullScreenHeight>1440<", "FullScreenHeight>1080<");
        Assert.Equal(expected, Text(path));
        Assert.Equal(before, File.ReadAllBytes(GameGraphicsConfig.OriginalBackup(Game.Ds3, path, Backups)!));
        Assert.Equal(2, Directory.GetFiles(Path.Combine(Backups, "ds3")).Length);
    }

    [Fact]
    public void Inside_the_launcher_a_fullscreen_game_is_set_windowed()
    {
        string path = Write("GraphicsConfig_SOFS.xml", Ds2);
        var line = GameGraphicsConfig.Apply(Game.Ds2, new GamePreset(), insideLauncher: true, screen: null, path, Backups);
        Assert.Equal("windowed", line);
        Assert.Contains("<FullScreen>OFF</FullScreen>", Text(path));
        Assert.Equal(WindowMode.Windowed, GameGraphicsConfig.Read(Game.Ds2, path)!.Window);
    }

    [Fact]
    public void Borderless_is_windowed_at_the_screens_size()
    {
        string path = Write("GraphicsConfig_SOFS.xml", Ds2);
        GameGraphicsConfig.Apply(Game.Ds2, new GamePreset { Window = WindowMode.Borderless, Size = new(1280, 720) }, false, new Resolution(2560, 1440), path, Backups);
        var s = GameGraphicsConfig.Read(Game.Ds2, path)!;
        Assert.Equal(WindowMode.Windowed, s.Window);
        Assert.Equal(new Resolution(2560, 1440), s.WindowSize);
    }

    [Fact]
    public void Restore_puts_the_first_original_back_and_backups_are_capped()
    {
        string path = Write("GraphicsConfig.xml", Ds3);
        var original = File.ReadAllBytes(path);
        for (int i = 0; i < GameGraphicsConfig.KeepBackups + 4; i++)
        {
            GameGraphicsConfig.Apply(Game.Ds3, new GamePreset { Size = new(1280 + i * 8, 720) }, false, null, path, Backups);
            Thread.Sleep(2);
        }
        Assert.Equal(GameGraphicsConfig.KeepBackups + 1, Directory.GetFiles(Path.Combine(Backups, "ds3")).Length);
        Assert.Equal("the game's own settings are back", GameGraphicsConfig.RestoreOriginal(Game.Ds3, path, Backups));
        Assert.Equal(original, File.ReadAllBytes(path));
    }

    [Fact]
    public void Missing_file_and_dsr_are_left_alone()
    {
        Assert.Contains("first start", GameGraphicsConfig.Apply(Game.Ds3, new GamePreset { Window = WindowMode.Fullscreen }, false, null, Path.Combine(_dir, "none.xml"), Backups));
        Assert.Null(GameGraphicsConfig.PathFor(Game.Dsr));
        Assert.False(GameGraphicsConfig.HasFile(Game.Dsr));
    }

    [Fact]
    public void Presets_round_trip_and_caps_fall_back()
    {
        string path = Path.Combine(_dir, "graphics.json");
        var p = new GraphicsPresets();
        p.Set(Game.Ds3, new GamePreset { Window = WindowMode.Borderless, Size = new(1920, 1080), FrameRateCap = 144 });
        p.Set(Game.Ds2, new GamePreset());
        p.Save(path);
        Assert.Contains("\"1920x1080\"", File.ReadAllText(path));
        var back = GraphicsPresets.Load(path);
        Assert.Equal(p.For(Game.Ds3), back.For(Game.Ds3));
        Assert.False(back.Games.ContainsKey(Game.Ds2));
        Assert.Equal(144, back.CapFor(Game.Ds3, 120));
        Assert.Equal(120, back.CapFor(Game.Dsr, 120));
        File.WriteAllText(path, "{ broken");
        Assert.Empty(GraphicsPresets.Load(path).Games);
    }

    [Theory]
    [InlineData("1920x1080", true)]
    [InlineData("2560 x 1440", true)]
    [InlineData("10x10", false)]
    [InlineData("abc", false)]
    public void Resolution_parses(string text, bool ok) => Assert.Equal(ok, Resolution.TryParse(text, out _));
}
