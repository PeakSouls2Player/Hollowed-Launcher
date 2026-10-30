using System.Diagnostics;
using DSCollection.Core.Launch;
using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Launch;
using DSCollection.Launcher.Model.Launch.Classic;
using DSCollection.Launcher.Model.Tests.ModMount;

namespace DSCollection.Launcher.Model.Tests.DirectStart;

/// <summary>
/// The Collection start of DSR and DS2 from their exe (docs/research/direct-start.md): which starter GameLauncher picks, the
/// fall back to Steam with a note, the refusal without Steam (which undoes the mount), and on Linux a real start of a
/// stand-in exe through the whole launch, with the mount in place and the folder vanilla again afterwards.
/// </summary>
public sealed class DirectStartLaunchTests : IDisposable
{
    readonly WiringFixture _f = new();

    public void Dispose() => _f.Dispose();

    static LaunchRequest Collection(Game g) => new(g, null, null, null);

    GameLauncher Plain(bool steamRunning = true) =>
        new(_f.Settings) { Me3DataDirectory = _f.DataDir, IsSteamRunning = () => steamRunning };

    (GameLauncher Launcher, ModMountWiring Mods) WithMods(bool steamRunning)
    {
        var mods = _f.Mods();
        var launcher = Plain(steamRunning);
        launcher.AddStep(new PlayModeStep(_f.Profiles(), g => ClassicFiles.For(g, _f.Settings, null), mods));
        launcher.AddStep(mods.Step);
        return (launcher, mods);
    }

    [Theory]
    [InlineData(Game.Dsr, "570940")]
    [InlineData(Game.Ds2, "335300")]
    public void With_the_exe_in_place_the_collection_default_is_the_direct_start(Game game, string id)
    {
        var starter = Assert.IsType<SettingsStarter>(Plain().DefaultStarter(game));
        Assert.Equal(StartRoute.Direct, starter.Route(game));
        var si = starter.StartInfo(game);
        Assert.Equal(Path.GetFullPath(_f.Settings.ExePathOf(game)), si.FileName);
        Assert.Equal(_f.Settings.ExeDirOf(game), si.WorkingDirectory);
        Assert.False(si.UseShellExecute);
        Assert.Equal(id, si.Environment["SteamAppId"]);
        Assert.Equal(id, si.Environment["SteamGameId"]);
        Assert.Contains("directly", starter.Describe(game));
        Assert.Contains($"SteamAppId={id}", starter.Describe(game));
    }

    [Fact]
    public void A_missing_exe_falls_back_to_steam_with_a_note_and_off_is_plain_steam()
    {
        File.Delete(_f.Settings.ExePathOf(Game.Dsr));
        var starter = Assert.IsType<SettingsStarter>(Plain().DefaultStarter(Game.Dsr));
        Assert.Equal(StartRoute.Steam, starter.Route(Game.Dsr));
        Assert.Equal("steam://rungameid/570940", starter.StartInfo(Game.Dsr).FileName);
        Assert.Contains("not started directly", starter.Describe(Game.Dsr));
        Assert.Contains(_f.Settings.ExePathOf(Game.Dsr), starter.Describe(Game.Dsr));

        var off = Plain();
        off.DirectStartOptions = DirectStartOptions.Off;
        var steam = Assert.IsType<SettingsStarter>(off.DefaultStarter(Game.Ds2));
        Assert.Equal(StartRoute.Steam, steam.Route(Game.Ds2));
        Assert.Equal("steam://rungameid/335300", steam.Describe(Game.Ds2));
    }

    [Fact]
    public void A_launch_program_wins_and_ds3_stays_on_me3()
    {
        _f.Settings.For(Game.Ds2).LaunchProgram = _f.P("my-launcher.bat");
        var launcher = Plain();
        Assert.Equal(StartRoute.Program, Assert.IsType<SettingsStarter>(launcher.DefaultStarter(Game.Ds2)).Route(Game.Ds2));
        Assert.IsType<Me3Starter>(launcher.DefaultStarter(Game.Ds3));
        // the one-argument SettingsStarter never starts an exe directly (what older callers built)
        Assert.Equal(StartRoute.Steam, new SettingsStarter(_f.Settings).Route(Game.Dsr));
    }

    [Fact]
    public async Task The_starter_override_comes_first()
    {
        var launcher = Plain();
        var seamless = new OffServerStarter(OffServerRoute.SeamlessCoop, "ds2sc_launcher.exe", () => null);
        launcher.StarterOverride = (g, _) => Task.FromResult<IGameStarter?>(g == Game.Ds2 ? seamless : null);
        Assert.Same(seamless, await launcher.StarterForAsync(Game.Ds2));
        Assert.Equal(StartRoute.Direct, Assert.IsType<SettingsStarter>(await launcher.StarterForAsync(Game.Dsr)).Route(Game.Dsr));
    }

    [Theory]
    [InlineData(Game.Dsr)]
    [InlineData(Game.Ds2)]
    public async Task Without_steam_the_launch_is_refused_the_mount_is_undone_and_the_folder_is_untouched(Game game)
    {
        string folder = _f.Folder(game);
        var before = WiringFixture.Snapshot(folder);
        var (launcher, mods) = WithMods(steamRunning: false);
        bool booted = false;
        launcher.Booter = (_, start, _) => { booted = true; start(); return Task.FromResult("Boot: Ok"); };

        var outcome = await launcher.LaunchAsync(Collection(game));

        Assert.False(outcome.Started);
        Assert.Contains(outcome.Log, l => l.StartsWith("Mods: Mounted"));
        Assert.Contains(outcome.Log, l => l.StartsWith("Could not start: Steam is not running."));
        Assert.Contains(outcome.Log, l => l.StartsWith("Mods: launch did not start, unmounted"));
        Assert.True(booted); // the start ran inside the booter and threw before anything started
        Assert.Equal(before, WiringFixture.Snapshot(folder));
        Assert.True(mods.Status(game).Clean, string.Join("; ", mods.Status(game).Notes));
        Assert.False(File.Exists(Path.Combine(folder, "steam_appid.txt")));
    }

    /// <summary>
    /// Linux stand-in for DarkSoulsII.exe: a script that records the app id variables, its working directory and whether
    /// the mounted loader is next to it. The whole Collection launch runs (mount, start through the booter hook, exit,
    /// unmount); the folder is byte-identical to before and holds no steam_appid.txt (observed on Linux).
    /// </summary>
    [Fact]
    public async Task A_direct_ds2_start_sees_the_mount_and_the_app_id_and_the_folder_rests_vanilla()
    {
        if (OperatingSystem.IsWindows()) return; // the stand-in is a POSIX script
        string seen = _f.P("out", "seen.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(seen)!);
        string exe = _f.Settings.ExePathOf(Game.Ds2);
        File.WriteAllText(exe,
            $"#!/bin/sh\n{{ echo \"$SteamAppId $SteamGameId\"; pwd; test -f dinput8.dll && echo loader; }} > '{seen}.tmp'\nmv '{seen}.tmp' '{seen}'\n");
        File.SetUnixFileMode(exe, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        string folder = _f.Folder(Game.Ds2);
        var before = WiringFixture.Snapshot(folder);

        var (launcher, mods) = WithMods(steamRunning: true);
        Process? game = null;
        launcher.Booter = (_, start, _) => { game = start(); game!.WaitForExit(10_000); return Task.FromResult("Boot: skipped (test)"); };
        var outcome = await launcher.LaunchAsync(Collection(Game.Ds2));

        Assert.True(outcome.Started, string.Join("\n", outcome.Log));
        Assert.Contains(outcome.Log, l => l.StartsWith("Starting Dark Souls II") && l.Contains("directly") && l.Contains("SteamAppId=335300"));
        Assert.NotNull(game);
        game!.Dispose();
        var lines = File.ReadAllLines(seen);
        Assert.Equal("335300 335300", lines[0]);
        Assert.Equal(folder, lines[1]);
        Assert.Equal("loader", lines[2]); // Echoes' dinput8.dll was mounted when the exe started

        var after = await mods.RunAfterExitAsync(Collection(Game.Ds2), outcome, [], DateTime.UtcNow, findTimeout: TimeSpan.FromMilliseconds(50));
        // Adversarial pass: the stand-in has exited and the outcome carries no process (the booter path), so the post-exit
        // wait never sees the game and its unmount step does not run; the folder comes back through ModMountWiring's
        // recovery in its finally (observed). Asserted as such, so this test cannot pass for the wrong reason.
        Assert.Contains(after, l => l.Contains("was not seen running"));
        Assert.Contains(after, l => l.StartsWith("Mod mount recovery: Unmounted"));
        Assert.Equal(before, WiringFixture.Snapshot(folder));
        Assert.True(mods.Status(Game.Ds2).Clean, string.Join("; ", mods.Status(Game.Ds2).Notes));
    }
}
