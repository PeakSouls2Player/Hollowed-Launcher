using System.Diagnostics;
using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Launch;
using DSCollection.Launcher.Model.Launch.Classic;

namespace DSCollection.Launcher.Model.Tests;

/// <summary>Classic play mode: the launch path and ProfileSwitch on a fake game folder and save folder.</summary>
public sealed class ClassicModeTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("dsc-classic-").FullName;
    readonly string _game, _saves, _profiles;
    readonly HashSet<Game> _running = [];

    public ClassicModeTests()
    {
        _game = Path.Combine(_dir, "steam", "DARK SOULS III", "Game");
        _saves = Path.Combine(_dir, "appdata", "DarkSoulsIII", "0110000100bc614e");
        _profiles = Path.Combine(_dir, "profiles");
        Directory.CreateDirectory(_game);
        Directory.CreateDirectory(_saves);
    }

    public void Dispose() => Directory.Delete(_dir, true);

    string Dll => Path.Combine(_game, "dinput8.dll");
    string Save => Path.Combine(_saves, "DS30000.sl2");

    ProfileSwitch Switch() => new(_profiles, g => _running.Contains(g));

    IReadOnlyList<ClassicEntry> Entries() =>
    [
        new("game/dinput8.dll", Dll, ClassicSeed.Absent),
        new("game/modengine.ini", Path.Combine(_game, "modengine.ini"), ClassicSeed.Absent),
        new("save/DS30000.sl2", Save, ClassicSeed.CopyOfLive),
    ];

    static void Write(string path, string text) { Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, text); }

    [Fact]
    public void Classic_parks_the_mod_and_gets_its_own_save_and_the_collection_comes_back_byte_for_byte()
    {
        Write(Dll, "mod engine");
        Write(Save, "collection save + my old characters");
        var sw = Switch();

        var r = sw.ToClassic(Game.Ds3, Entries());
        Assert.True(r.Ok, r.Message);
        Assert.False(File.Exists(Dll));
        Assert.Equal("collection save + my old characters", File.ReadAllText(Save)); // Classic starts as a copy
        Assert.Equal(PlayMode.Classic, sw.Active(Game.Ds3));
        Assert.Single(Directory.GetFiles(Path.Combine(_profiles, "ds3", "first-split")));

        File.WriteAllText(Save, "classic progress"); // played normally

        r = sw.ToCollection(Game.Ds3);
        Assert.True(r.Ok, r.Message);
        Assert.Equal("mod engine", File.ReadAllText(Dll));
        Assert.Equal("collection save + my old characters", File.ReadAllText(Save));
        Assert.Equal(PlayMode.Collection, sw.Active(Game.Ds3));
        Assert.Equal("classic progress", File.ReadAllText(sw.ClassicPath(Game.Ds3, "save/DS30000.sl2")!));

        // The Collection plays on; the next Classic launch gets Classic's own save back, not a new copy.
        File.WriteAllText(Save, "collection moved on");
        Assert.True(sw.ToClassic(Game.Ds3, Entries()).Ok);
        Assert.Equal("classic progress", File.ReadAllText(Save));
        Assert.Equal("classic progress", File.ReadAllText(sw.ClassicPath(Game.Ds3, "save/DS30000.sl2")!));
        Assert.True(sw.ToCollection(Game.Ds3).Ok);
        Assert.Equal("collection moved on", File.ReadAllText(Save));
        Assert.Single(Directory.GetFiles(Path.Combine(_profiles, "ds3", "first-split")));
    }

    [Fact]
    public void Nothing_moves_while_the_game_runs()
    {
        Write(Dll, "mod engine");
        Write(Save, "collection");
        var sw = Switch();
        _running.Add(Game.Ds3);
        Assert.False(sw.ToClassic(Game.Ds3, Entries()).Ok);
        Assert.True(File.Exists(Dll));
        _running.Clear();
        Assert.True(sw.ToClassic(Game.Ds3, Entries()).Ok);
        _running.Add(Game.Ds3);
        Assert.False(sw.ToCollection(Game.Ds3).Ok);
        Assert.Contains(sw.Recover([Game.Ds3]), l => l.Contains("still running"));
        Assert.False(File.Exists(Dll));
        _running.Clear();
        Assert.Contains(sw.Recover([Game.Ds3]), l => l.Contains("back in place"));
        Assert.True(File.Exists(Dll));
    }

    [Fact]
    public void Recovery_after_a_crash_mid_classic_keeps_the_classic_progress()
    {
        Write(Dll, "mod engine");
        Write(Save, "collection");
        Assert.True(Switch().ToClassic(Game.Ds3, Entries()).Ok);
        File.WriteAllText(Save, "classic hours of play");

        // Launcher killed during Classic play; a new launcher starts.
        var fresh = Switch();
        Assert.True(fresh.NeedsSwitchBack(Game.Ds3));
        fresh.Recover(GameInfo.All.Select(g => g.Game));
        Assert.Equal("collection", File.ReadAllText(Save));
        Assert.Equal("mod engine", File.ReadAllText(Dll));
        Assert.Equal("classic hours of play", File.ReadAllText(fresh.ClassicPath(Game.Ds3, "save/DS30000.sl2")!));
        Assert.False(fresh.NeedsSwitchBack(Game.Ds3));
    }

    [Fact]
    public void A_switch_cut_short_is_finished_from_the_hashes()
    {
        Write(Dll, "mod engine");
        Write(Save, "collection");
        var sw = Switch();
        Assert.True(sw.ToClassic(Game.Ds3, Entries()).Ok);
        File.WriteAllText(Save, "classic");
        // Simulate a crash during the switch back after the dll went back but before the save did.
        var state = sw.State(Game.Ds3)!;
        File.Copy(Path.Combine(_profiles, "ds3", "collection", "game", "dinput8.dll"), Dll);
        File.WriteAllText(Path.Combine(_profiles, "ds3", "state.json"),
            File.ReadAllText(Path.Combine(_profiles, "ds3", "state.json")).Replace("\"phase\": \"Stable\"", "\"phase\": \"ToCollection\""));
        Assert.Equal(SwitchPhase.ToCollection, sw.State(Game.Ds3)!.Phase);
        Assert.True(sw.ToCollection(Game.Ds3).Ok);
        Assert.Equal("collection", File.ReadAllText(Save));
        Assert.Equal("classic", File.ReadAllText(sw.ClassicPath(Game.Ds3, "save/DS30000.sl2")!));
        Assert.Equal(state.Files.Count, sw.State(Game.Ds3)!.Files.Count);
    }

    [Fact]
    public void A_mod_reinstalled_during_classic_never_becomes_classic()
    {
        Write(Dll, "mod engine v1");
        Write(Save, "collection");
        var sw = Switch();
        Assert.True(sw.ToClassic(Game.Ds3, Entries()).Ok);
        Write(Dll, "mod engine v2"); // copied in by hand while Classic was in place
        Assert.True(sw.ToCollection(Game.Ds3).Ok);
        Assert.Equal("mod engine v1", File.ReadAllText(Dll));
        Assert.Single(Directory.GetFiles(Path.Combine(_profiles, "ds3", "found-during-classic")));
        Assert.True(sw.ToClassic(Game.Ds3, Entries()).Ok);
        Assert.False(File.Exists(Dll));
    }

    [Fact]
    public void Dsr_in_place_patch_needs_a_stock_copy_and_uses_the_oldest_backup()
    {
        string param = Path.Combine(_dir, "dsr", "GameParam.parambnd.dcx");
        Write(param, "items+spells");
        var entries = new List<ClassicEntry> { new("game/param", param, ClassicSeed.FromFile, [param + ".before-spells", param + ".before-items"]) };
        var sw = Switch();
        var refused = sw.ToClassic(Game.Dsr, entries);
        Assert.False(refused.Ok);
        Assert.Contains("no stock copy", refused.Message);
        Assert.Equal("items+spells", File.ReadAllText(param));

        Write(param + ".before-items", "spells only");
        Write(param + ".before-spells", "stock");
        Assert.True(sw.ToClassic(Game.Dsr, entries).Ok);
        Assert.Equal("stock", File.ReadAllText(param));
        Assert.True(sw.ToCollection(Game.Dsr).Ok);
        Assert.Equal("items+spells", File.ReadAllText(param));
    }

    [Fact]
    public void Classic_files_for_each_game()
    {
        var settings = new LauncherSettings { SteamRoot = Path.Combine(_dir, "steam") };
        var ds3 = ClassicFiles.For(Game.Ds3, settings, Save);
        // Mod files are no longer switched: the mod mount keeps the folder vanilla at rest (ModMountWiring).
        Assert.DoesNotContain(ds3, e => e.Id is "game/dinput8.dll" or "game/modengine.ini");
        // DS30000.sl2 is Classic's on both sides (Cross Mode plays only BonfireCollection.sl2): never switched (mount audit).
        Assert.DoesNotContain(ds3, e => e.Id.StartsWith("save/"));
        // The Collection on Bonfire Collection's own save: DS30000.sl2 is already Classic's alone.
        Assert.DoesNotContain(ClassicFiles.For(Game.Ds3, settings, Path.Combine(_saves, "BonfireCollection.sl2")), e => e.Id.StartsWith("save/"));
        Assert.Empty(ClassicFiles.For(Game.Dsr, settings, null));
        Assert.Empty(ClassicFiles.For(Game.Ds2, settings, null));
        settings.For(Game.Ds2).ClassicExtraFiles = [@"Game\lordran.dll"];
        Assert.Contains(ClassicFiles.For(Game.Ds2, settings, null), e => e.Id == "game/Game/lordran.dll");
    }

    sealed class FakeStarter : IGameStarter
    {
        public List<Game> Started { get; } = [];
        public string Describe(Game game) => "fake";
        public Process? Start(Game game) { Started.Add(game); return null; }
    }

    sealed class RecordingStep(string name, List<string> ran) : IPreLaunchStep
    {
        public string Name => name;
        public Task<StepResult> RunAsync(LaunchRequest request, CancellationToken cancel) { ran.Add(name); return Task.FromResult(StepResult.Done("ok")); }
    }

    [Fact]
    public async Task A_classic_launch_skips_save_sync_overrides_and_the_boot_dll()
    {
        Write(Dll, "mod engine");
        Write(Save, "collection");
        var ran = new List<string>();
        var sw = Switch();
        var online = new FakeStarter();
        var steam = new ModMount.ClassicFake();
        var booted = new List<Game>();
        var launcher = new GameLauncher(new LauncherSettings())
        {
            StarterOverride = (_, _) => Task.FromResult<IGameStarter?>(online),
            Booter = (g, start, _) => { booted.Add(g); return Task.FromResult("booted"); },
            ClassicStarter = steam,
        };
        launcher.AddStep(new PlayModeStep(sw, _ => Entries()));
        launcher.AddStep(new RecordingStep("Save sync", ran));

        // Classic: no save sync, Steam not the override, no boot. (The Classic start is a fake: no steam:// URL opens.)
        var classic = await launcher.LaunchAsync(new LaunchRequest(Game.Ds3, null, null, null, PlayMode.Classic));
        Assert.Empty(ran);
        Assert.Empty(online.Started);
        Assert.Equal([Game.Ds3], steam.Started);
        Assert.Empty(booted);
        Assert.Contains(classic.Log, l => l.StartsWith("Starting") && l.Contains("steam://rungameid/374320"));
        Assert.Contains(classic.Log, l => l.StartsWith("Play mode: Classic"));
        Assert.False(File.Exists(Dll));

        // Collection: the Collection's files are back before the save sync runs.
        var coll = await launcher.LaunchAsync(new LaunchRequest(Game.Ds3, null, null, null));
        Assert.True(coll.Started);
        Assert.Equal(["Save sync"], ran);
        Assert.Equal([Game.Ds3], booted);
        Assert.True(File.Exists(Dll));
        Assert.Equal(PlayMode.Collection, sw.Active(Game.Ds3));
    }

    [Fact]
    public async Task Switch_back_runs_after_a_classic_session()
    {
        Write(Dll, "mod engine");
        Write(Save, "collection");
        var sw = Switch();
        Assert.True(sw.ToClassic(Game.Ds3, Entries()).Ok);
        var r = await new SwitchBackStep(sw).RunAsync(new LaunchRequest(Game.Ds3, null, null, null, PlayMode.Classic), default);
        Assert.True(r.Ok, r.Message);
        Assert.True(File.Exists(Dll));
    }

    [Fact]
    public void Play_mode_is_saved_in_the_settings()
    {
        string path = Path.Combine(_dir, "launcher.json");
        new LauncherSettings { PlayMode = PlayMode.Classic }.Save(path);
        Assert.Equal(PlayMode.Classic, LauncherSettings.Load(path).PlayMode);
        Assert.Equal(PlayMode.Collection, new LauncherSettings().PlayMode);
    }

    [Fact]
    public void Ds2_classic_names_echoes_manual_install_and_what_to_do()
    {
        string game = Path.Combine(_dir, "ds2", "Game");
        Directory.CreateDirectory(game);
        Assert.Null(ClassicFiles.ManualInstallProblem(Game.Ds2, game));
        Write(Path.Combine(game, "dinput8.dll"), "echoes loader");
        Directory.CreateDirectory(Path.Combine(game, "lordran"));
        string why = ClassicFiles.ManualInstallProblem(Game.Ds2, game)!;
        Assert.Contains("dinput8.dll and the lordran folder", why);
        Assert.Contains("Move both out", why);
        Assert.Contains("Cross Mode", why);
        Assert.Null(ClassicFiles.ManualInstallProblem(Game.Ds3, game));
        var guide = PlayModeGuide.For(Game.Ds2, [], null, Switch(), game);
        Assert.True(guide.Blocked);
        Assert.Contains("can't start in Classic", guide.Status);
    }
}
