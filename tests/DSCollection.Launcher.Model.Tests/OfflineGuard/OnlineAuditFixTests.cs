using System.Diagnostics;
using DSCollection.Core.Graphics;
using DSCollection.Core.Migration;
using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Launch;
using DSCollection.Launcher.Model.Launch.Classic;
using DSCollection.Launcher.Model.OneCharacter;
using DSCollection.Launcher.Model.Tests.ModMount;
using DSCollection.Launcher.Model.Tests.SaveSync;

namespace DSCollection.Launcher.Model.Tests.OfflineGuard;

/// <summary>
/// Round 7 online audit, the findings fixed in the launch model: a Classic launch is guarded while its save still holds the
/// launcher-written slot; a refused launch says why in its outcome (not a stale save-write question, not the undo lines);
/// a started launch whose game never came up, or whose direct start fell back to steam://, says so. Fake Steam, fake
/// starters and boot functions, temp folders only; the real save copies in data/saves are only read (copied first).
/// </summary>
public sealed class OnlineAuditFixTests : IDisposable
{
    readonly WiringFixture _f = new();
    public void Dispose() => _f.Dispose();

    static readonly SteamOnlineState Online = new(SteamMode.Online, "Steam runs online for player (offline mode is off)", []);
    static readonly SteamOnlineState Offline = new(SteamMode.Offline, "Steam runs in offline mode for player", []);

    sealed class FakeStarter : IGameStarter
    {
        public int Starts;
        public string Describe(Game game) => "fake retail start";
        public Process? Start(Game game) { Starts++; return null; }
    }

    /// <summary>A copy of Michael's DSR save (HAVAL in slot 5) where the Collection plays it, and a sync record that says the
    /// launcher wrote <paramref name="name"/> into slot 5 of it.</summary>
    (CharacterStore Store, string Save) DsrSaveWrittenAs(string name)
    {
        var store = new CharacterStore(_f.P("store"));
        string save = _f.P("docs", "NBGI", "DARK SOULS REMASTERED", "12345678", "DRAKS0005.sl2");
        Directory.CreateDirectory(Path.GetDirectoryName(save)!);
        File.Copy(Path.Combine(SaveSyncFixture.SavesDir!, "DRAKS0005.sl2"), save);
        new SaveSyncRecord
        {
            Game = Game.Dsr, SavePath = save, Slot = 5, CharacterName = name, MasterRevision = 1, WrittenUtc = DateTime.UtcNow,
            OriginalSha256 = "aa", WrittenSha256 = "bb", Provisioned = true,
        }.Save(store.Directory);
        store.Save(new LauncherCharacter { Name = name });
        return (store, save);
    }

    (GameLauncher Launcher, LauncherWiring Wiring, Func<int> Probes) ClassicWired(CharacterStore store, string save, Func<SteamOnlineState> steam)
    {
        int probes = 0;
        var launcher = new GameLauncher(_f.Settings) { Me3DataDirectory = _f.DataDir, ClassicStarter = new ClassicFake() };
        var mods = _f.Mods();
        launcher.AddStep(new PlayModeStep(_f.Profiles(), g => ClassicFiles.For(g, _f.Settings, g == Game.Dsr ? save : null), mods));
        var svc = new OneCharacterService(store, NoSlotProvisioner.Instance) { IsGameRunning = _ => false, FindSave = _ => null };
        var w = LauncherWiring.Install(launcher, svc, () => { probes++; return steam(); }, mods: mods);
        return (launcher, w, () => probes);
    }

    /// <summary>Runs a launch up to the start gate and cancels it there, so no steam:// URL is ever opened.</summary>
    static async Task<(LaunchOutcome? Outcome, bool ReachedGate)> UpToTheGate(GameLauncher launcher, LaunchRequest request)
    {
        using var cts = new CancellationTokenSource();
        var gate = Task.Delay(Timeout.Infinite, cts.Token);
        var run = launcher.LaunchAsync(request, default, gate);
        var first = await Task.WhenAny(run, Task.Delay(TimeSpan.FromSeconds(3)));
        if (first == run) return (await run, false);
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        return (null, true);
    }

    // ---- Classic (finding: a Classic launch skips both guards, its first save is a copy of the Collection's)

    [SavesFact]
    public async Task A_classic_launch_whose_save_still_holds_the_launcher_written_slot_is_refused_with_steam_online()
    {
        var (store, save) = DsrSaveWrittenAs("HAVAL");
        var (launcher, w, probes) = ClassicWired(store, save, () => Online);

        var (outcome, reachedGate) = await UpToTheGate(launcher, new LaunchRequest(Game.Dsr, null, null, null, PlayMode.Classic));

        Assert.False(reachedGate);
        Assert.NotNull(outcome);
        Assert.False(outcome!.Started);
        Assert.Equal("Offline guard", outcome.RefusedBy);
        Assert.Contains("launcher-written copy 'HAVAL'", outcome.Refusal);
        Assert.Contains("delete that character in the game's load menu", outcome.Refusal);
        Assert.DoesNotContain("Seamless Co-op or Private server", outcome.Refusal);
        Assert.True(probes() >= 1);
        Assert.False(w.Guard.LastResult(Game.Dsr)!.Allowed);
    }

    [SavesFact]
    public async Task A_classic_launch_with_the_launcher_written_slot_starts_when_steam_is_offline()
    {
        var (store, save) = DsrSaveWrittenAs("HAVAL");
        var (launcher, w, _) = ClassicWired(store, save, () => Offline);

        var (_, reachedGate) = await UpToTheGate(launcher, new LaunchRequest(Game.Dsr, null, null, null, PlayMode.Classic));

        Assert.True(reachedGate);
        Assert.Equal(OfflineBasis.SteamOffline, w.Guard.LastResult(Game.Dsr)!.Basis);
    }

    [SavesFact]
    public async Task A_classic_launch_whose_save_no_longer_holds_the_launcher_written_character_starts_online_as_usual()
    {
        // The record says the launcher wrote "MWP" into slot 5; the save in place holds HAVAL there (the copy was deleted
        // in the load menu and the slot reused): Classic plays normally.
        var (store, save) = DsrSaveWrittenAs("MWP");
        var (launcher, w, _) = ClassicWired(store, save, () => Online);

        var (_, reachedGate) = await UpToTheGate(launcher, new LaunchRequest(Game.Dsr, null, null, null, PlayMode.Classic));

        Assert.True(reachedGate);
        Assert.Null(w.Guard.LastResult(Game.Dsr)!.LauncherWritten);
        Assert.True(w.Guard.LastResult(Game.Dsr)!.Allowed);
    }

    [Fact]
    public void Classic_ds3_plays_its_own_save_so_a_record_of_the_collection_save_does_not_count()
    {
        var store = new CharacterStore(_f.P("store"));
        new SaveSyncRecord
        {
            Game = Game.Ds3, SavePath = Path.Combine(_f.Ds3Account, "BonfireCollection.sl2"), Slot = 0, CharacterName = "MWP",
            OriginalSha256 = "aa", WrittenSha256 = "bb",
        }.Save(store.Directory);
        Assert.Null(OfflineGuardStep.ClassicWritten(store.Directory, Game.Ds3));
        Assert.Null(OfflineGuardStep.LauncherWrittenFrom(store)(new LaunchRequest(Game.Ds3, null, null, null, PlayMode.Classic)));
    }

    [Fact]
    public void Classic_counts_a_record_that_cannot_be_read_and_a_save_that_cannot_be_read_as_written()
    {
        var store = new CharacterStore(_f.P("store"));
        Directory.CreateDirectory(store.Directory);
        File.WriteAllText(SaveSyncRecord.PathFor(store.Directory, Game.Ds2), "{ not json");
        Assert.Contains("cannot be read", OfflineGuardStep.ClassicWritten(store.Directory, Game.Ds2));

        string save = WiringFixture.Write(_f.P("docs", "NBGI", "DARK SOULS REMASTERED", "1"), "DRAKS0005.sl2", "not a save");
        new SaveSyncRecord { Game = Game.Dsr, SavePath = save, Slot = 6, CharacterName = "MWP", OriginalSha256 = "aa", WrittenSha256 = "bb" }.Save(store.Directory);
        Assert.Contains("could not be read", OfflineGuardStep.ClassicWritten(store.Directory, Game.Dsr));
    }

    // ---- the refusal reaches the outcome (finding: a stale provisioning question or the undo lines replace it)

    [Fact]
    public async Task A_guard_refusal_is_the_outcomes_refusal_even_after_another_games_save_write()
    {
        var store = new CharacterStore(_f.P("store"));
        var steam = Offline;
        var retail = new FakeStarter();
        var launcher = new GameLauncher(_f.Settings) { Me3DataDirectory = _f.DataDir };
        var svc = new OneCharacterService(store, NoSlotProvisioner.Instance) { IsGameRunning = _ => false, FindSave = _ => null };
        var w = LauncherWiring.Install(launcher, svc, () => steam, (_, _) => Task.FromResult<IGameStarter?>(retail));
        await launcher.LaunchAsync(new LaunchRequest(Game.Ds3, null, null, null));
        Assert.Equal(Game.Ds3, w.SaveWrite.LastReport!.Game);

        store.Save(new LauncherCharacter { Name = "MWP" });
        steam = Online;
        int startsBefore = retail.Starts;
        var second = await launcher.LaunchAsync(new LaunchRequest(Game.Dsr, null, null, null));

        Assert.False(second.Started);
        Assert.Equal(w.Guard.Name, second.RefusedBy);
        Assert.NotEqual(w.SaveWrite.Name, second.RefusedBy); // so the call site must not show the save write's question
        Assert.Contains("FromSoftware's servers", second.Refusal);
        Assert.Equal(startsBefore, retail.Starts);
    }

    [Fact]
    public async Task With_mount_and_frame_gen_the_refusal_is_the_guards_whatever_the_undo_lines_after_it()
    {
        var store = new CharacterStore(_f.P("store"));
        store.Save(new LauncherCharacter { Name = "MWP" });
        var launcher = new GameLauncher(_f.Settings) { Me3DataDirectory = _f.DataDir };
        var svc = new OneCharacterService(store, NoSlotProvisioner.Instance) { IsGameRunning = _ => false, FindSave = _ => null };
        var fgSettings = new FrameGenSettings();
        fgSettings.Set(Game.Dsr, true);
        var frameGen = new FrameGenStep(() => fgSettings, () => null, (_, apply) => new FrameGenResult("n", true, apply ? "on (fake)" : "restored (fake)"));
        LauncherWiring.Install(launcher, svc, () => Online, mods: _f.Mods(), frameGen: frameGen, recoverFrameGen: () => "nothing to restore");

        var outcome = await launcher.LaunchAsync(new LaunchRequest(Game.Dsr, null, null, null));

        Assert.False(outcome.Started);
        Assert.Equal("Offline guard", outcome.RefusedBy);
        Assert.Contains("FromSoftware's servers", outcome.Refusal);
        Assert.Contains(outcome.Log, l => l.StartsWith("Mods:", StringComparison.Ordinal)); // the undo lines still follow it
        Assert.Null(outcome.Warning);
    }

    [Fact]
    public async Task A_refused_start_is_the_outcomes_refusal()
    {
        var launcher = new GameLauncher(_f.Settings)
        {
            StarterOverride = (_, _) => throw new InvalidOperationException("the private server is not reachable"),
        };
        var outcome = await launcher.LaunchAsync(new LaunchRequest(Game.Dsr, null, null, null));
        Assert.False(outcome.Started);
        Assert.Equal(GameLauncher.StartRefusal, outcome.RefusedBy);
        Assert.Equal("the private server is not reachable", outcome.Refusal);
    }

    // ---- a started launch that did not arrive (finding: a failed me3 or booted start still shows "You have arrived")

    [Fact]
    public async Task A_boot_after_which_the_game_is_not_running_is_started_with_a_warning()
    {
        var launcher = new GameLauncher(_f.Settings)
        {
            Booter = (_, _, _) => Task.FromResult("Boot: NoResult (The game did not start within 90 seconds.)"),
            IsGameRunning = _ => false,
            GameAppearTimeout = TimeSpan.Zero,
        };
        var outcome = await launcher.LaunchAsync(new LaunchRequest(Game.Dsr, null, null, null));
        Assert.True(outcome.Started); // the start ran: the post-exit wait still recovers the mount
        Assert.Contains("is not running", outcome.Warning);
        Assert.Null(outcome.Refusal);
    }

    [Fact]
    public async Task A_failed_me3_start_names_me3s_output()
    {
        var launcher = new GameLauncher(_f.Settings)
        {
            Me3DataDirectory = _f.DataDir,
            Booter = (_, _, _) => Task.FromResult("Boot: NoResult (The game did not start within 90 seconds.)"),
            IsGameRunning = _ => false,
            GameAppearTimeout = TimeSpan.Zero,
        };
        var outcome = await launcher.LaunchAsync(new LaunchRequest(Game.Ds3, null, null, null));
        Assert.True(outcome.Started);
        Assert.Contains("me3's output", outcome.Warning);
        Assert.Contains("last-launch.log", outcome.Warning);
    }

    [Fact]
    public async Task A_boot_that_arrived_has_no_warning()
    {
        var launcher = new GameLauncher(_f.Settings)
        {
            Booter = (_, _, _) => Task.FromResult("Boot: Ok (in the world)"),
            IsGameRunning = _ => true,
        };
        var outcome = await launcher.LaunchAsync(new LaunchRequest(Game.Dsr, null, null, null));
        Assert.True(outcome.Started);
        Assert.Null(outcome.Warning);
    }

    [Fact]
    public async Task A_game_that_comes_up_after_the_boot_function_returned_has_no_warning()
    {
        int checks = 0;
        var launcher = new GameLauncher(_f.Settings)
        {
            Booter = (_, _, _) => Task.FromResult("Started normally (skip-title boot is off in Settings)."),
            IsGameRunning = _ => ++checks >= 3,
            GameAppearTimeout = TimeSpan.FromSeconds(10),
        };
        var outcome = await launcher.LaunchAsync(new LaunchRequest(Game.Dsr, null, null, null));
        Assert.Null(outcome.Warning);
        Assert.Equal(3, checks);
    }

    // ---- the steam:// fallback (finding: the switch from the direct start is silent)

    [Fact]
    public async Task A_missing_exe_fallback_to_steam_is_the_outcomes_warning()
    {
        File.Delete(_f.Settings.ExePathOf(Game.Dsr));
        var launcher = new GameLauncher(_f.Settings)
        {
            Booter = (_, _, _) => Task.FromResult("Boot: fake (nothing started)"),
            IsGameRunning = _ => true,
        };
        var outcome = await launcher.LaunchAsync(new LaunchRequest(Game.Dsr, null, null, null));
        Assert.True(outcome.Started);
        Assert.Contains("not started directly", outcome.Warning);
        Assert.Contains("so through Steam", outcome.Warning);
    }
}
