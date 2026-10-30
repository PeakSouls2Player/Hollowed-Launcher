using DSCollection.Core.Launch;
using DSCollection.Core.Model;
using Xunit;

namespace DSCollection.Core.Tests.Launch;

public class FpsSettingsTests
{
    [Fact]
    public void Native_cap_is_off()
    {
        var ini = new AutoBootSettings { Fps = new FpsSettings() }.ToIni();
        Assert.Contains("[fps]\r\nenabled = 0\r\ncap = 60\r\n", ini);
    }

    [Fact]
    public void Unlocked_cap_names_the_dll()
    {
        var ini = new FpsSettings { Cap = 144, Dll = "dsc-fps-dsr-abc.dll" }.ToIniSection();
        Assert.Equal("[fps]\r\nenabled = 1\r\ncap = 144\r\ndll = dsc-fps-dsr-abc.dll\r\n", ini);
    }

    [Theory]
    [InlineData(0, 60)]
    [InlineData(100, 60)]
    [InlineData(144, 144)]
    [InlineData(200, 165)]
    [InlineData(1000, 240)]
    public void Normalize_picks_an_offered_cap(int cap, int expected) => Assert.Equal(expected, FpsSettings.Normalize(cap));

    [Fact]
    public void Ds2_ini_sets_cap_and_physics_and_keeps_other_keys()
    {
        const string template = "[Framerate]\r\nFPSUnlock = true\r\nFPSLimit = 0\r\nFPSLimitPoint = present\r\nPhysicsFPS = 120\r\nDurabilityFix = true\r\n[Display]\r\nFixAspect = true\r\nVSync = true\r\n";
        var text = FpsSettings.VendoredIniText(Game.Ds2, template, 165);
        Assert.Contains("FPSLimit = 165\r\n", text);
        Assert.Contains("FPSLimitPoint = early\r\n", text);
        Assert.Contains("PhysicsFPS = 165\r\n", text);
        Assert.Contains("FixAspect = false\r\n", text);
        Assert.Contains("VSync = false\r\n", text);
        Assert.Contains("DurabilityFix = true\r\n", text);
    }

    [Fact]
    public void Dsr_ini_sets_max_fps()
    {
        var text = FpsSettings.VendoredIniText(Game.Dsr, "# MaxFPS = 120 comment\r\nMaxFPS = 120\r\nFixMoveDt = true\r\n", 240);
        Assert.Equal("# MaxFPS = 120 comment\r\nMaxFPS = 240\r\nFixMoveDt = true\r\n", text);
    }
}
