using DSCollection.Core.Common;
using DSCollection.Core.Launch;
using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Launch;
using DSCollection.Launcher.Model.Launch.Classic;
using DSCollection.Launcher.Model.OneCharacter;

namespace DSCollection.Launcher.Model.Tests.ModMount;

/// <summary>The mod mount on every launch path: Collection mounts for the session, Classic recovers and needs a clean folder.</summary>
public sealed class LaunchWiringTests : IDisposable
{
    readonly WiringFixture _f = new();

    public void Dispose() => _f.Dispose();

    LaunchRequest Collection(Game g) => new(g, null, null, null);
    LaunchRequest Classic(Game g) => new(g, null, null, null, PlayMode.Classic);

    /// <summary>The launcher's order: play mode first, then the mount, then the save write (a probe here).</summary>
    (GameLauncher Launcher, ModMountWiring Mods, ProbeStep Save, FakeStarter Starter) Launcher(Func<LaunchRequest, StepResult>? save = null)
    {
        var mods = _f.Mods();
        var launcher = new GameLauncher(_f.Settings) { Me3DataDirectory = _f.DataDir };
        var starter = new FakeStarter();
        launcher.StarterOverride = (_, _) => Task.FromResult<IGameStarter?>(starter);
        launcher.ClassicStarter = new ClassicFake();
        launcher.AddStep(new PlayModeStep(_f.Profiles(), g => ClassicFiles.For(g, _f.Settings, null), mods));
        launcher.AddStep(mods.Step);
        var probe = new ProbeStep("Save sync", save);
        launcher.AddStep(probe);
        return (launcher, mods, probe, starter);
    }

    [Fact]
    public async Task A_collection_launch_of_DSR_mounts_before_the_save_write_and_the_exit_puts_the_folder_back()
    {
        string folder = _f.Folder(Game.Dsr);
        var before = WiringFixture.Snapshot(folder);
        string? seenBySave = null;
        var (launcher, mods, save, starter) = Launcher(r => { seenBySave = _f.Read(Game.Dsr, @"param\GameParam\GameParam.parambnd.dcx"); return StepResult.Done("written"); });
        string? seenAtStart = null;
        starter.OnStart = g => seenAtStart = _f.Read(g, @"parts\WP_A_3000.partsbnd.dcx");

        var outcome = await launcher.LaunchAsync(Collection(Game.Dsr));
        Assert.True(outcome.Started, string.Join("\n", outcome.Log));
        Assert.Equal("MOD GAMEPARAM", seenBySave);
        Assert.Equal("MOD WP 3000", seenAtStart);
        Assert.Contains(outcome.Log, l => l.StartsWith("Mods: Mounted"));
        Assert.True(mods.Status(Game.Dsr).Mounted);

        // The game exits (never seen here): the unmount runs, and the recovery after PostExit covers the unseen game.
        var after = await mods.RunAfterExitAsync(Collection(Game.Dsr), outcome, [], DateTime.UtcNow, findTimeout: TimeSpan.FromMilliseconds(50));
        Assert.Contains(after, l => l.Contains("Unmounted"));
        Assert.Equal(before, WiringFixture.Snapshot(folder));
        Assert.True(mods.Status(Game.Dsr).Clean, string.Join("; ", mods.Status(Game.Dsr).Notes));
        Assert.Equal("MOD GAMEPARAM", File.ReadAllText(Path.Combine(_f.DsrSource, "param", "GameParam", "GameParam.parambnd.dcx")));
    }

    [Fact]
    public async Task The_unmount_step_runs_first_after_the_exit_and_does_not_need_the_read_back()
    {
        var (launcher, mods, _, _) = Launcher();
        Assert.True((await launcher.LaunchAsync(Collection(Game.Ds2))).Started);
        Assert.Equal(WiringFixture.LordranDll, _f.Read(Game.Ds2, "dinput8.dll"));
        Assert.NotNull(new DirectoryInfo(Path.Combine(_f.Folder(Game.Ds2), "lordran")).LinkTarget);
        Assert.Contains("pack=" + _f.Ds2Pack, File.ReadAllText(Path.Combine(_f.Settings.Ds2LordranDir!, "lordran.ini")));

        var r = await mods.UnmountStep.RunAsync(Collection(Game.Ds2), default);
        Assert.True(r.Ok, r.Message);
        Assert.False(File.Exists(Path.Combine(_f.Folder(Game.Ds2), "dinput8.dll")));
        Assert.False(Directory.Exists(Path.Combine(_f.Folder(Game.Ds2), "lordran")));
        // The junction target (the loader writes its log there) survives: the link was removed, not recursed.
        Assert.True(File.Exists(Path.Combine(_f.Settings.Ds2LordranDir!, "lordran.ini")));
        Assert.True(mods.Status(Game.Ds2).Clean);
    }

    [Fact]
    public async Task A_refused_later_step_or_a_failed_start_unmounts_at_once()
    {
        string folder = _f.Folder(Game.Dsr);
        var before = WiringFixture.Snapshot(folder);
        var (launcher, mods, _, _) = Launcher(_ => StepResult.Abort("save refused"));
        var outcome = await launcher.LaunchAsync(Collection(Game.Dsr));
        Assert.False(outcome.Started);
        Assert.Contains(outcome.Log, l => l.StartsWith("Mods: launch did not start, unmounted"));
        Assert.Equal(before, WiringFixture.Snapshot(folder));

        var (l2, _, _, starter) = Launcher();
        starter.Throw = true;
        var o2 = await l2.LaunchAsync(Collection(Game.Ds2));
        Assert.False(o2.Started);
        Assert.Contains(o2.Log, l => l.StartsWith("Could not start"));
        Assert.True(mods.Status(Game.Ds2).Clean, string.Join("; ", mods.Status(Game.Ds2).Notes));
        Assert.True(mods.Status(Game.Dsr).Clean);
    }

    [Fact]
    public async Task A_refused_starter_unmounts_too()
    {
        var (launcher, mods, _, _) = Launcher();
        launcher.StarterOverride = (_, _) => throw new InvalidOperationException("Steam went online");
        var outcome = await launcher.LaunchAsync(Collection(Game.Ds2));
        Assert.False(outcome.Started);
        Assert.Contains(outcome.Log, l => l.StartsWith("Online launch refused"));
        Assert.True(mods.Status(Game.Ds2).Clean);
    }

    [Fact]
    public async Task A_source_replaced_by_a_later_step_is_mounted_again_right_before_the_start()
    {
        // The difficulty writer writes a temp file and renames it over the source: a hard link made earlier keeps the old file.
        string src = Path.Combine(_f.DsrSource, "param", "GameParam", "GameParam.parambnd.dcx");
        var (launcher, mods, _, starter) = Launcher();
        launcher.AddStep(new ProbeStep("Difficulty", _ =>
        {
            File.WriteAllText(src + ".tmp", "MOD GAMEPARAM + DIFFICULTY");
            File.Move(src + ".tmp", src, overwrite: true);
            return StepResult.Done("written");
        }));
        string? seen = null;
        starter.OnStart = g => seen = _f.Read(g, @"param\GameParam\GameParam.parambnd.dcx");
        var outcome = await launcher.LaunchAsync(Collection(Game.Dsr));
        Assert.True(outcome.Started, string.Join("\n", outcome.Log));
        Assert.Equal("MOD GAMEPARAM + DIFFICULTY", seen);
        Assert.True((await mods.UnmountStep.RunAsync(Collection(Game.Dsr), default)).Ok);
        Assert.Equal("STOCK GAMEPARAM", _f.Read(Game.Dsr, @"param\GameParam\GameParam.parambnd.dcx"));
    }

    [Fact]
    public async Task A_missing_source_refuses_before_the_save_write_and_nothing_changes()
    {
        Directory.Delete(_f.DsrSource, true);
        var before = WiringFixture.Snapshot(_f.Folder(Game.Dsr));
        var (launcher, _, save, starter) = Launcher();
        var outcome = await launcher.LaunchAsync(Collection(Game.Dsr));
        Assert.False(outcome.Started);
        Assert.Equal(0, save.Runs);
        Assert.Empty(starter.Started);
        Assert.Contains(outcome.Log, l => l.StartsWith("Mods:") && l.Contains("does not exist"));
        Assert.Equal(before, WiringFixture.Snapshot(_f.Folder(Game.Dsr)));
    }

    [Fact]
    public async Task A_classic_launch_undoes_a_leftover_mount_first_and_switches_only_the_save()
    {
        // A crashed Collection session left DSR mounted.
        var mods = _f.Mods();
        Assert.True(mods.MountFor(Game.Dsr, false).Ok);
        Assert.Equal("MOD GAMEPARAM", _f.Read(Game.Dsr, @"param\GameParam\GameParam.parambnd.dcx"));

        var (launcher, _, save, _) = Launcher();
        var outcome = await launcher.LaunchAsync(Classic(Game.Dsr));
        Assert.Contains(outcome.Log, l => l.StartsWith("Play mode: Classic") && l.Contains("leftover mount undone") && l.Contains("game folder clean"));
        Assert.Equal(0, save.Runs);
        Assert.Equal("STOCK GAMEPARAM", _f.Read(Game.Dsr, @"param\GameParam\GameParam.parambnd.dcx"));
        Assert.False(File.Exists(Path.Combine(_f.Folder(Game.Dsr), "parts", "WP_A_3000.partsbnd.dcx")));
        Assert.True(mods.Status(Game.Dsr).Clean);
    }

    [Fact]
    public async Task A_classic_launch_brings_a_DSR_install_patched_in_place_to_stock_with_a_backup()
    {
        using var f = new WiringFixture(dsrPatchedInPlace: true);
        var mods = f.Mods();
        var launcher = new GameLauncher(f.Settings)
        {
            StarterOverride = (_, _) => throw new InvalidOperationException("not for Classic"),
            ClassicStarter = new ClassicFake(),
        };
        launcher.AddStep(new PlayModeStep(f.Profiles(), g => ClassicFiles.For(g, f.Settings, null), mods));
        var outcome = await launcher.LaunchAsync(new LaunchRequest(Game.Dsr, null, null, null, PlayMode.Classic));
        Assert.Contains(outcome.Log, l => l.StartsWith("Play mode: Classic") && l.Contains("game folder clean"));
        Assert.Equal("STOCK GAMEPARAM", f.Read(Game.Dsr, @"param\GameParam\GameParam.parambnd.dcx"));
        Assert.Equal("STOCK ITEM MSG", f.Read(Game.Dsr, @"msg\ENGLISH\item.msgbnd.dcx"));
        var backups = Directory.GetFiles(Path.Combine(f.DataDir, "mount", "first-run"), "*", SearchOption.AllDirectories);
        Assert.Contains(backups, b => File.ReadAllText(b) == "PATCHED GAMEPARAM (spells+items)");
        Assert.True(File.Exists(Path.Combine(f.Folder(Game.Dsr), "param", "GameParam", "GameParam.parambnd.dcx.before-spells")));
    }

    [Fact]
    public async Task A_classic_launch_refuses_a_stray_mod_loader_and_never_moves_it()
    {
        string dll = WiringFixture.Write(_f.Folder(Game.Ds3), "dinput8.dll", "MOD ENGINE 0.1.13");
        var (launcher, _, _, _) = Launcher();
        var outcome = await launcher.LaunchAsync(Classic(Game.Ds3));
        Assert.False(outcome.Started);
        Assert.Contains(outcome.Log, l => l.StartsWith("Play mode: Classic") && l.Contains("not clean") && l.Contains("dsc mods status ds3"));
        Assert.Equal("MOD ENGINE 0.1.13", File.ReadAllText(dll));
        Assert.False(Directory.Exists(_f.P("profiles", "ds3", "classic", "game")));
    }

    [Fact]
    public async Task A_classic_launch_waits_for_a_running_game_to_be_unmounted()
    {
        var mods = _f.Mods();
        Assert.True(mods.MountFor(Game.Ds2, false).Ok);
        _f.Running.Add(Game.Ds2);
        var (launcher, _, _, _) = Launcher();
        var outcome = await launcher.LaunchAsync(Classic(Game.Ds2));
        Assert.False(outcome.Started);
        Assert.Contains(outcome.Log, l => l.Contains("Deferred"));
        Assert.True(File.Exists(Path.Combine(_f.Folder(Game.Ds2), "dinput8.dll")));
        _f.Running.Clear();
        Assert.Contains(mods.RecoverAll(), l => l.StartsWith("DS2: Unmounted"));
        Assert.True(mods.Status(Game.Ds2).Clean);
    }

    /// <summary>Polish audit: a DS3 mount for a launch without me3 said "DS3 boots through me3 ... (DS3 does not start through
    /// me3 for this launch)" in one line.</summary>
    [Fact]
    public void A_ds3_mount_without_me3_does_not_say_that_ds3_boots_through_me3()
    {
        var before = WiringFixture.Snapshot(_f.Folder(Game.Ds3));
        var r = _f.Mods().MountFor(Game.Ds3, checkMe3: false);
        Assert.True(r.Ok, r.Message);
        Assert.DoesNotContain("boots through me3", r.Message, StringComparison.Ordinal);
        Assert.Contains("nothing goes in the DS3 folder", r.Message, StringComparison.Ordinal);
        Assert.Contains("does not start through me3", r.Message, StringComparison.Ordinal);
        Assert.Equal(before, WiringFixture.Snapshot(_f.Folder(Game.Ds3)));
    }

    [Fact]
    public async Task Ds3_collection_launch_checks_me3_and_writes_nothing_in_the_ds3_folder()
    {
        var before = WiringFixture.Snapshot(_f.Folder(Game.Ds3));
        var (launcher, _, _, _) = Launcher();
        var outcome = await launcher.LaunchAsync(Collection(Game.Ds3));
        Assert.True(outcome.Started, string.Join("\n", outcome.Log));
        Assert.Contains(outcome.Log, l => l.StartsWith("Mods: nothing goes in the DS3 folder; me3 serves"));
        Assert.Equal(before, WiringFixture.Snapshot(_f.Folder(Game.Ds3)));
        Assert.False(File.Exists(ModMountJournalPath(Game.Ds3)));
    }

    string ModMountJournalPath(Game g) => Path.Combine(_f.DataDir, "mount", g.ToString().ToLowerInvariant() + ".json");

    [Fact]
    public async Task Ds3_collection_launch_refuses_without_the_collection_save_so_me3_never_copies_classics()
    {
        File.Delete(Path.Combine(_f.Ds3Account, "BonfireCollection.sl2"));
        var (launcher, _, save, _) = Launcher();
        var outcome = await launcher.LaunchAsync(Collection(Game.Ds3));
        Assert.False(outcome.Started);
        Assert.Equal(0, save.Runs);
        Assert.Contains(outcome.Log, l => l.StartsWith("Mods:") && l.Contains("DS30000.sl2 (Classic's save)"));
        Assert.Equal("CLASSIC SAVE", File.ReadAllText(Path.Combine(_f.Ds3Account, "DS30000.sl2")));
    }

    [Fact]
    public async Task Ds3_collection_launch_refuses_without_steam_or_me3_or_with_a_stray_loader()
    {
        _f.SteamRunning = false;
        var (launcher, _, _, _) = Launcher();
        Assert.Contains((await launcher.LaunchAsync(Collection(Game.Ds3))).Log, l => l.Contains("Steam is not running"));
        _f.SteamRunning = true;
        File.Delete(_f.Me3Exe);
        Assert.Contains((await launcher.LaunchAsync(Collection(Game.Ds3))).Log, l => l.Contains("me3 (Mod Engine 3) is not at"));
        // With a DS3 launch program, me3 is not used: its absence does not matter.
        _f.Settings.For(Game.Ds3).LaunchProgram = _f.P("seamless.exe");
        Assert.True((await launcher.LaunchAsync(Collection(Game.Ds3))).Started);
        WiringFixture.Write(_f.Folder(Game.Ds3), "modengine.ini", "[modengine]");
        var stray = await launcher.LaunchAsync(Collection(Game.Ds3));
        Assert.False(stray.Started);
        Assert.True(File.Exists(Path.Combine(_f.Folder(Game.Ds3), "modengine.ini")));
    }

    [Fact]
    public void A_packaged_process_refuses_a_ds2_mount_whose_junction_target_is_under_appdata()
    {
        // Isolation (round 6): the target must count as "under AppData" and still be inside this run's temp folder, so a
        // regressed refusal can never create a junction target in the real %LocalAppData%. Off Windows LocalAppData is
        // the run folder's XDG_DATA_HOME; on Windows temp is %LocalAppData%\Temp, so the run folder itself qualifies.
        string run = TestDataIsolation.RunFolder;
        string local = AppDataPaths.LocalAppData;
        string? target = new[]
            {
                string.IsNullOrEmpty(local) ? null : Path.Combine(local, "DSCollection-test-never-created", "lordran"),
                Path.Combine(run, "never-created", "lordran"),
            }
            .FirstOrDefault(t => t != null && Under(t, run) && !string.IsNullOrEmpty(local) && Under(t, local));
        if (target == null) return;   // temp is outside LocalAppData here and LocalAppData is real: nothing safe to test with
        _f.Settings.Ds2LordranDir = target;
        var r = _f.Mods(isPackaged: () => true).MountFor(Game.Ds2, false);
        Assert.False(r.Ok);
        Assert.Contains("app package", r.Message);
        Assert.False(Directory.Exists(_f.Settings.Ds2LordranDir));
        Assert.False(File.Exists(Path.Combine(_f.Folder(Game.Ds2), "dinput8.dll")));
    }

    static bool Under(string path, string root) =>
        Path.GetFullPath(path).StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) + Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase);

    [Fact]
    public void Start_up_recovery_in_the_wiring_undoes_a_crash_and_registers_the_mount_before_the_guard()
    {
        var mods = _f.Mods();
        Assert.True(mods.MountFor(Game.Dsr, false).Ok);
        var launcher = new GameLauncher(_f.Settings);
        var svc = new OneCharacterService(new CharacterStore(_f.P("store"))) { FindSave = _ => null };   // isolation: never scan the real save folders
        var wiring = LauncherWiring.Install(launcher, svc, () => SteamOnlineState.Failed("test"), mods: mods);
        Assert.Contains(wiring.Recovered, l => l.StartsWith("DSR: Unmounted"));
        Assert.True(mods.Status(Game.Dsr).Clean);
        Assert.Collection(launcher.Steps,
            s => Assert.Same(mods.Step, s),
            s => Assert.IsType<OfflineGuardStep>(s),
            s => Assert.IsType<OnlineGuardStep>(s),
            s => Assert.IsType<SaveWriteStep>(s));
        Assert.Equal([mods.UnmountStep, wiring.ReadBack], wiring.PostExitSteps(Collection(Game.Dsr)));
        Assert.Empty(wiring.PostExitSteps(Classic(Game.Dsr)));
        Assert.False(mods.Step.RunsIn(PlayMode.Classic));
    }

    [Fact]
    public async Task Recovering_one_game_never_unmounts_another_games_session()
    {
        var mods = _f.Mods();
        Assert.True(mods.MountFor(Game.Dsr, false).Ok);  // e.g. a DSR session Steam is still starting
        Assert.True(mods.MountFor(Game.Ds2, false).Ok);
        // A DS2 launch's first step, and the recovery after a DS2 session, touch DS2 only.
        // (The launcher's own wiring instance runs the post-exit: a second instance stands for another process, whose
        // recovery leaves a live session alone.)
        var (launcher, launcherMods, _, _) = Launcher();
        Assert.True((await launcher.LaunchAsync(Collection(Game.Ds2))).Started);
        await launcherMods.RunAfterExitAsync(Collection(Game.Ds2), new LaunchOutcome(true, [], null), [], DateTime.UtcNow, findTimeout: TimeSpan.FromMilliseconds(50));
        Assert.True(mods.Status(Game.Ds2).Clean);
        Assert.True(mods.Status(Game.Dsr).Mounted);
        // A focus-in recovery skips the games still in a session; start-up recovers everything.
        Assert.Empty(mods.RecoverAll(except: [Game.Dsr]));
        Assert.True(mods.Status(Game.Dsr).Mounted);
        Assert.Contains(mods.RecoverAll(), l => l.StartsWith("DSR: Unmounted"));
        Assert.True(mods.Status(Game.Dsr).Clean);
    }

    [Fact]
    public void The_default_ds3_collection_start_is_me3_unless_a_launch_program_is_set()
    {
        var launcher = new GameLauncher(_f.Settings) { Me3DataDirectory = _f.DataDir };
        var me3 = Assert.IsType<Me3Starter>(launcher.DefaultStarter(Game.Ds3));
        Assert.Contains("me3 launch --profile", me3.Describe(Game.Ds3));
        Assert.IsType<SettingsStarter>(launcher.DefaultStarter(Game.Dsr));
        Assert.IsType<SettingsStarter>(launcher.DefaultStarter(Game.Ds2));
        _f.Settings.For(Game.Ds3).LaunchProgram = _f.P("launch.bat");
        Assert.IsType<SettingsStarter>(launcher.DefaultStarter(Game.Ds3));
    }

    [Fact]
    public void Mod_settings_round_trip_and_default_to_michaels_layout()
    {
        var d = new LauncherSettings();
        var roots = d.ModSourceRoots();
        Assert.Equal(ModSourceRoots.DefaultDsrSource, roots.DsrSource);
        Assert.Equal(ModSourceRoots.DefaultDs2LoaderDir, roots.Ds2LoaderDir);
        Assert.Equal(ModSourceRoots.DefaultDs2Pack, roots.Ds2Pack);
        Assert.Null(roots.Ds2LordranDir);
        Assert.Equal(ModSourceRoots.DefaultDs3Packages, roots.Ds3Packages);
        Assert.Equal(@"C:\Modding\BonfireCollection\tools\me3\v0.13.0\bin\me3.exe", d.Me3Options().Me3Exe);
        Assert.Equal("BonfireCollection.sl2", d.Me3Options().Savefile);
        Assert.Equal(d.ExePathOf(Game.Ds3), d.Me3Options().GameExe);

        string path = _f.P("launcher.json");
        _f.Settings.Ds3Savefile = "Other.sl2";
        _f.Settings.Save(path);
        var back = LauncherSettings.Load(path);
        Assert.Equal(_f.DsrSource, back.ModSourceRoots().DsrSource);
        Assert.Equal(_f.Ds2Loader, back.ModSourceRoots().Ds2LoaderDir);
        Assert.Equal([_f.Ds3Bonfire, _f.Ds3Build], back.ModSourceRoots().Ds3Packages);
        Assert.Equal(_f.Me3Exe, back.Me3Options().Me3Exe);
        Assert.Equal("Other.sl2", back.Me3Options().Savefile);
    }
}
