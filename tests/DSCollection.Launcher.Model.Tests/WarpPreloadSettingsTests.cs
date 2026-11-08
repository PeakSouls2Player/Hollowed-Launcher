using DSCollection.Launcher.Model;

namespace DSCollection.Launcher.Model.Tests;

/// <summary>Warp preload is on by default for DSR and DS2 (docs/research/warp-preload.md); DS3 is opt-in.</summary>
public sealed class WarpPreloadSettingsTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("dsc-warp-settings-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    string Write(string json)
    {
        string p = Path.Combine(_dir, $"launcher-{Guid.NewGuid():N}.json");
        File.WriteAllText(p, json);
        return p;
    }

    [Fact]
    public void A_new_settings_object_preloads_dsr_and_ds2_but_not_ds3()
    {
        var s = new LauncherSettings();
        Assert.True(s.WarpPreload);
        Assert.False(s.WarpPreloadDs3);
    }

    [Fact]
    public void A_launcher_json_without_the_keys_gets_the_defaults() =>
        Assert.Equal((true, false), (LauncherSettings.Load(Write("{}")).WarpPreload, LauncherSettings.Load(Write("{}")).WarpPreloadDs3));

    [Fact]
    public void A_launcher_json_can_turn_it_off_and_ds3_on()
    {
        var s = LauncherSettings.Load(Write("{\"WarpPreload\": false, \"WarpPreloadDs3\": true}"));
        Assert.False(s.WarpPreload);
        Assert.True(s.WarpPreloadDs3);
    }
}
