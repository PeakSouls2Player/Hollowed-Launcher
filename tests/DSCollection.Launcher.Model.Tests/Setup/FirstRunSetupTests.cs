using DSCollection.Core.Launch;
using DSCollection.Core.Model;
using DSCollection.Launcher.Model;
using DSCollection.Launcher.Model.Health;
using DSCollection.Launcher.Model.Launch.Classic;
using DSCollection.Launcher.Model.Setup;

namespace DSCollection.Launcher.Model.Tests.Setup;

public sealed class FirstRunSetupTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("dsc-setup-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    string P(params string[] parts) => Path.Combine([_root, .. parts]);

    static string Touch(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, [1]);
        return path;
    }

    /// <summary>Installs <paramref name="game"/> into a fake library; returns the game's folder.</summary>
    string Install(string library, GameInfo info)
    {
        string folder = Path.Combine(library, "steamapps", "common", info.SteamFolder);
        Touch(Path.Combine(folder, info.ExeRelative.Replace('\\', Path.DirectorySeparatorChar)));
        return folder;
    }

    int? _recorded;
    int[] _live = [];
    bool _steamRunning, _steamInstalled = true;
    readonly List<int> _written = [];

    SetupEnvironment Env(LauncherSettings s, params string[] libraries) => new()
    {
        Settings = s,
        DataDirectory = P("data"),
        Libraries = () => libraries,
        IsRunning = _ => false,
        Health = _ => new HealthReport([new("Mods", Game.Ds3, "DS3 mod", HealthStatus.Ok, "Ready."), new("Offline", null, "Steam offline mode", HealthStatus.Ok, "n/a")], DateTime.UtcNow),
        Steam = new SteamClient
        {
            SteamExe = () => _steamInstalled ? Touch(P("steam", "steam.exe")) : null,
            AnySteamRunning = () => _steamRunning,
            RecordedPid = () => _recorded,
            IsSteamPid = pid => _live.Contains(pid),
            LiveSteamPids = () => _live,
            WritePid = pid => { _written.Add(pid); _recorded = pid; return true; },
        },
        UtcNow = () => new DateTime(2026, 11, 3, 17, 30, 0, DateTimeKind.Utc),
    };

    [Fact]
    public void Finds_games_in_every_library_and_offers_to_remember_them()
    {
        string a = P("libA"), b = P("libB");
        Install(a, GameInfo.Ds3);
        Install(b, GameInfo.Ds2);
        var r = FirstRunSetup.Scan(Env(new LauncherSettings(), a, b));

        Assert.True(r.Games.Single(g => g.Game == Game.Ds3).Found);
        Assert.Contains("libB", r.Games.Single(g => g.Game == Game.Ds2).Where);
        var dsr = r.Games.Single(g => g.Game == Game.Dsr);
        Assert.False(dsr.Found);
        Assert.Equal(HealthStatus.Fail, dsr.Status);
        Assert.True(r.CanFinish);
        Assert.Contains(r.Repairs, x => x.Id == "pin-ds3");
        Assert.Contains(r.Repairs, x => x.Id == "pin-ds2");
    }

    [Fact]
    public void Repair_pins_folders_and_saves_settings()
    {
        string a = P("libA");
        string ds3 = Install(a, GameInfo.Ds3);
        var s = new LauncherSettings();
        var env = Env(s, a);
        var lines = FirstRunSetup.Repair(env, FirstRunSetup.Scan(env));

        Assert.Equal(ds3, s.For(Game.Ds3).InstallDir);
        Assert.NotEmpty(lines);
        Assert.Equal(ds3, LauncherSettings.Load(env.SettingsFile).For(Game.Ds3).InstallDir);
        Assert.DoesNotContain(FirstRunSetup.Scan(env).Repairs, x => x.Id == "pin-ds3");
    }

    [Fact]
    public void A_chosen_folder_that_lost_the_game_moves_to_the_steam_copy()
    {
        string a = P("libA");
        string ds3 = Install(a, GameInfo.Ds3);
        var s = new LauncherSettings();
        s.For(Game.Ds3).InstallDir = P("old", "DARK SOULS III");
        var env = Env(s, a);
        var repair = FirstRunSetup.Scan(env).Repairs.Single(x => x.Id == "game-folder-ds3");
        repair.Apply();
        Assert.Equal(ds3, s.For(Game.Ds3).InstallDir);
    }

    [Fact]
    public void Use_folder_accepts_the_install_folder_its_game_folder_or_the_exe()
    {
        string folder = Install(P("lib"), GameInfo.Ds3);
        var s = new LauncherSettings();
        var env = Env(s);
        Assert.Null(FirstRunSetup.UseFolder(env, Game.Ds3, Path.Combine(folder, "Game")));
        Assert.Equal(folder, s.For(Game.Ds3).InstallDir);
        s.For(Game.Ds3).InstallDir = null;
        Assert.Null(FirstRunSetup.UseFolder(env, Game.Ds3, Path.Combine(folder, "Game", "DarkSoulsIII.exe")));
        Assert.Equal(folder, s.For(Game.Ds3).InstallDir);
        Assert.NotNull(FirstRunSetup.UseFolder(env, Game.Ds3, P("lib")));
    }

    [Fact]
    public void Steam_closed_is_fine_offline_running_is_fine_not_installed_fails()
    {
        var s = new LauncherSettings { SteamRoot = P("nosteam") };
        Assert.Equal(HealthStatus.Ok, FirstRunSetup.Scan(Env(s)).Steam.Status);

        _steamRunning = true; _live = [4242]; _recorded = 0;  // offline mode: real record pid 0
        var running = FirstRunSetup.Scan(Env(s));
        Assert.True(running.Steam.Running);

        _steamRunning = false; _live = []; _steamInstalled = false;
        var none = FirstRunSetup.Scan(Env(s));
        Assert.Equal(HealthStatus.Fail, none.Steam.Status);
        Assert.False(none.CanFinish);
    }

    [Fact]
    public void A_stale_steam_record_is_healed()
    {
        _steamRunning = true; _live = [1832]; _recorded = 30444;
        var env = Env(new LauncherSettings { SteamRoot = P("nosteam") });
        var r = FirstRunSetup.Scan(env);
        Assert.Equal(HealthStatus.Warn, r.Steam.Status);
        FirstRunSetup.Repair(env, r, ["steam-record"]);
        Assert.Equal([1832], _written);
        Assert.Equal(HealthStatus.Ok, FirstRunSetup.Scan(env).Steam.Status);
    }

    [Fact]
    public void Cross_mode_ds3_on_classic_save_switches_to_the_collection_save()
    {
        string dir = P("saves", "0110000100bc614e");
        string classic = Touch(Path.Combine(dir, "DS30000.sl2"));
        string collection = Touch(Path.Combine(dir, "BonfireCollection.sl2"));
        var s = new LauncherSettings { PlayMode = PlayMode.Collection };
        s.For(Game.Ds3).SavePath = classic;
        s.For(Game.Ds2).SavePath = P("gone.sl2");
        var env = Env(s);
        var r = FirstRunSetup.Scan(env);
        FirstRunSetup.Repair(env, r, ["ds3-cross-save", "save-gone-ds2"]);
        Assert.Equal(collection, s.For(Game.Ds3).SavePath);
        Assert.Null(s.For(Game.Ds2).SavePath);
    }

    [Fact]
    public void Stray_ds3_loader_is_moved_to_quarantine_not_deleted()
    {
        string folder = Install(P("lib"), GameInfo.Ds3);
        string dll = Touch(Path.Combine(folder, "Game", "dinput8.dll"));
        var env = Env(new LauncherSettings(), P("lib"));
        var r = FirstRunSetup.Scan(env);
        FirstRunSetup.Repair(env, r, ["ds3-stray-loader"]);
        Assert.False(File.Exists(dll));
        Assert.True(File.Exists(P("data", "setup", "quarantine", "ds3", "20261103-173000", "dinput8.dll")));
    }

    [Fact]
    public void Settings_pointing_at_nothing_are_forgotten()
    {
        var s = new LauncherSettings { BootDll = P("nope.dll"), Me3Exe = P("me3.exe") };
        var env = Env(s);
        FirstRunSetup.Repair(env, FirstRunSetup.Scan(env), ["boot-dll", "me3-exe"]);
        Assert.Null(s.BootDll);
        Assert.Null(s.Me3Exe);
    }

    [Fact]
    public void Shows_on_a_fresh_install_and_not_after_it_was_finished()
    {
        string data = P("fresh");
        Assert.True(FirstRunSetup.IsNeeded(data));
        FirstRunSetup.MarkDone(data, "finished");
        Assert.False(FirstRunSetup.IsNeeded(data));
    }

    [Fact]
    public void An_existing_player_with_a_character_is_not_interrupted()
    {
        string data = P("old");
        Touch(Path.Combine(data, "launcher.json"));
        Touch(Path.Combine(data, "character.json"));
        Assert.False(FirstRunSetup.IsNeeded(data));
    }

    [Fact]
    public void The_mods_step_reuses_the_health_check_without_the_steam_line()
    {
        var r = FirstRunSetup.Scan(Env(new LauncherSettings()));
        Assert.Single(r.Mods);
        Assert.Equal("DS3 mod", r.Mods[0].Title);
    }

    [Fact]
    public void Format_lists_every_section()
    {
        var text = FirstRunSetup.Format(FirstRunSetup.Scan(Env(new LauncherSettings())));
        Assert.Contains("GAMES", text);
        Assert.Contains("STEAM", text);
        Assert.Contains("MODS", text);
    }
}
