using DSCollection.Cli;
using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Launch;

namespace DSCollection.Core.Tests.Cli;

/// <summary>
/// dsc boot's FromSoftware-server check (src/dsc/BootCommand.cs, BootOnlineCheck; round 7 online audit). Before the fix,
/// --classic and --no-mods never probed Steam, and a DS3 boot through me3 skipped the probe. No process is started.
/// </summary>
public sealed class BootOnlineCheckTests
{
    static readonly SteamOnlineState Online = new(SteamMode.Online, "Steam runs online", []);
    static readonly SteamOnlineState Offline = new(SteamMode.Offline, "Steam runs in offline mode", []);
    const string Written = "Classic's DSR save still holds the launcher-written copy 'MWP' in slot 6";

    static string? Check(Game game, bool classic = false, bool noMods = false, bool offline = false, string? written = null,
        SteamOnlineState? steam = null, Action? onProbe = null) =>
        BootOnlineCheck.Refusal(game, classic, noMods, offline, () => written, () => { onProbe?.Invoke(); return steam ?? Online; });

    [Theory]
    [InlineData(Game.Dsr)]
    [InlineData(Game.Ds2)]
    public void A_classic_boot_of_a_save_holding_the_launcher_written_slot_is_refused_with_steam_online(Game game)
    {
        Assert.Contains("launcher-written copy", Check(game, classic: true, written: Written));
        Assert.Null(Check(game, classic: true, written: Written, steam: Offline));
        Assert.Null(Check(game, classic: true, written: Written, offline: true));
    }

    [Fact]
    public void A_classic_boot_of_a_save_without_it_starts_online_and_does_not_need_the_probe()
    {
        int probes = 0;
        Assert.Null(Check(Game.Dsr, classic: true, written: null, onProbe: () => probes++));
        Assert.Equal(0, probes);
    }

    [Theory]
    [InlineData(Game.Dsr)]
    [InlineData(Game.Ds2)]
    [InlineData(Game.Ds3)]
    public void A_no_mods_boot_is_refused_with_steam_online(Game game)
    {
        Assert.Contains("--no-mods", Check(game, noMods: true));
        Assert.Null(Check(game, noMods: true, steam: Offline));
        Assert.Null(Check(game, noMods: true, offline: true));
    }

    [Fact]
    public void A_ds3_collection_boot_through_me3_is_refused_with_steam_online_like_the_launcher()
    {
        Assert.Contains("Collection boot", Check(Game.Ds3));
        Assert.Null(Check(Game.Ds3, steam: Offline));
    }

    [Fact]
    public void A_probe_that_fails_or_cannot_tell_counts_as_online()
    {
        Assert.NotNull(BootOnlineCheck.Refusal(Game.Dsr, false, false, false, () => null, () => throw new IOException("registry")));
        Assert.NotNull(Check(Game.Dsr, steam: SteamOnlineState.Failed("unknown")));
        Assert.NotNull(BootOnlineCheck.Refusal(Game.Dsr, true, false, false, () => throw new IOException("save locked"), () => Online));
    }
}
