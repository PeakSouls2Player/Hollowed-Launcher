using DSCollection.Core.Launch;
using Xunit;

namespace DSCollection.Core.Tests.Launch;

public class PerfHudSettingsTests
{
    [Fact]
    public void Off_by_default_no_section()
    {
        var ini = new AutoBootSettings().ToIni();
        Assert.DoesNotContain("[perf]", ini);
        Assert.False(new PerfHudSettings().Enabled);
    }

    [Fact]
    public void On_writes_detail_and_target()
    {
        var ini = new AutoBootSettings { PerfHud = new PerfHudSettings { Enabled = true, Detail = PerfHudDetail.Full, Target = 120 } }.ToIni();
        Assert.Contains("[perf]\r\nenabled = 1\r\ndetail = full\r\ntarget = 120\r\n", ini);
    }

    [Theory]
    [InlineData("fps", PerfHudDetail.Fps)]
    [InlineData("Standard", PerfHudDetail.Standard)]
    [InlineData("FULL", PerfHudDetail.Full)]
    public void Detail_names_round_trip(string name, PerfHudDetail detail)
    {
        Assert.Equal(detail, PerfHudSettings.ParseDetail(name));
        Assert.Equal(name.ToLowerInvariant(), PerfHudSettings.DetailName(detail));
    }

    [Fact]
    public void Unknown_detail_is_a_usage_error() => Assert.Throws<ArgumentException>(() => PerfHudSettings.ParseDetail("max"));

    [Fact]
    public void Target_is_clamped() =>
        Assert.Contains("target = 20\r\n", new PerfHudSettings { Enabled = true, Target = 0 }.ToIniSection());
}
