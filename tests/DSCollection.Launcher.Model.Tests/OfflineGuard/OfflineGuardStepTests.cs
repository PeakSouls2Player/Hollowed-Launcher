using System.Diagnostics;
using DSCollection.Core.Launch;
using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Launch;

namespace DSCollection.Launcher.Model.Tests.OfflineGuard;

/// <summary>Michael's rule: a launcher-written character never starts on FromSoftware's servers. Fake Steam, fake starters.</summary>
public sealed class OfflineGuardStepTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("dsc-offline-guard-").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    static readonly SteamOnlineState Offline = new(SteamMode.Offline, "Steam runs in offline mode for player", []);
    static readonly SteamOnlineState Online = new(SteamMode.Online, "Steam runs online for player (offline mode is off)", []);
    static readonly SteamOnlineState Unknown = new(SteamMode.Unknown, "Steam is not running", []);

    static LaunchRequest Req(Game g) => new(g, null, null, null);
    static Func<LaunchRequest, string?> Written => _ => "the launcher writes your character into this save";
    static Func<LaunchRequest, string?> NotWritten => _ => null;

    sealed class FakeStarter(string what = "fake") : IGameStarter
    {
        public int Started;
        public string Describe(Game game) => what;
        public Process? Start(Game game) { Started++; return null; }
    }

    sealed class Recorder(string name) : IPreLaunchStep
    {
        public int Runs;
        public string Name => name;
        public Task<StepResult> RunAsync(LaunchRequest request, CancellationToken cancel) { Runs++; return Task.FromResult(StepResult.Done("ran")); }
    }

    static Func<Game, CancellationToken, Task<IGameStarter?>> Override(IGameStarter? s, Action? called = null) =>
        (_, _) => { called?.Invoke(); return Task.FromResult(s); };

    [Fact]
    public async Task A_launcher_written_character_with_Steam_online_is_refused_and_says_how_to_go_offline()
    {
        var g = new OfflineGuardStep(() => Online, Written);
        var r = await g.RunAsync(Req(Game.Dsr), default);
        Assert.False(r.Ok);
        Assert.Contains("FromSoftware's servers", r.Message);
        Assert.Contains("Go Offline", r.Message);
        Assert.Contains("under Multiplayer", r.Message);
        Assert.False(g.OfflineConfirmedFor(Game.Dsr));
        Assert.False(g.LastResult(Game.Dsr)!.Allowed);
    }

    [Theory]
    [InlineData(SteamMode.Online)]
    [InlineData(SteamMode.Unknown)]
    public async Task With_the_in_game_server_block_Steam_state_does_not_matter(SteamMode mode)
    {
        int probes = 0;
        var steam = new SteamOnlineState(mode, "Steam is running but nobody is signed in", []);
        var g = new OfflineGuardStep(() => { probes++; return steam; }, Written) { ServerBlock = _ => true };
        var r = await g.RunAsync(Req(Game.Dsr), default);
        Assert.True(r.Ok, r.Message);
        Assert.Equal(OfflineBasis.ServerBlock, g.LastResult(Game.Dsr)!.Basis);
        Assert.True(g.OfflineConfirmedFor(Game.Dsr));
        Assert.Null(await g.StarterOverride(Game.Dsr, default)); // the retail start goes ahead, checked again without Steam
        Assert.Equal(0, probes);
    }

    [Fact]
    public async Task Classic_is_not_booted_so_the_server_block_does_not_cover_it()
    {
        var g = new OfflineGuardStep(() => Online, Written) { ServerBlock = _ => true };
        var r = await g.RunAsync(new LaunchRequest(Game.Ds2, null, null, null, Launch.Classic.PlayMode.Classic), default);
        Assert.False(r.Ok);
        Assert.Contains("Go Offline", r.Message);
    }

    [Fact]
    public async Task A_server_block_answer_that_throws_counts_as_no_block()
    {
        var g = new OfflineGuardStep(() => Online, Written) { ServerBlock = _ => throw new InvalidOperationException("no booter") };
        Assert.False((await g.RunAsync(Req(Game.Ds3), default)).Ok);
    }

    [Fact]
    public async Task Unknown_Steam_state_counts_as_online()
    {
        Assert.False((await new OfflineGuardStep(() => Unknown, Written).RunAsync(Req(Game.Ds2), default)).Ok);
        // A probe that throws is unknown too.
        var g = new OfflineGuardStep(() => throw new IOException("registry"), Written);
        var r = await g.RunAsync(Req(Game.Ds2), default);
        Assert.False(r.Ok);
        Assert.Contains("could not be read", r.Message);
    }

    [Fact]
    public async Task Steam_offline_lets_it_through_and_confirms_offline_for_the_boot_dll()
    {
        var steam = Offline;
        var g = new OfflineGuardStep(() => steam, Written);
        var r = await g.RunAsync(Req(Game.Ds3), default);
        Assert.True(r.Ok, r.Message);
        Assert.Equal(OfflineBasis.SteamOffline, g.LastResult(Game.Ds3)!.Basis);
        Assert.True(g.OfflineConfirmedFor(Game.Ds3));
        Assert.False(g.OfflineConfirmedFor(Game.Dsr)); // no decision for that game
        // Steam went online between the check and the boot: the boot DLL must not patch.
        steam = Online;
        Assert.False(g.OfflineConfirmedFor(Game.Ds3));
    }

    [Fact]
    public async Task A_vanilla_character_starts_online_but_is_not_confirmed_offline()
    {
        var g = new OfflineGuardStep(() => Online, NotWritten);
        var r = await g.RunAsync(Req(Game.Ds3), default);
        Assert.True(r.Ok, r.Message);
        Assert.False(g.OfflineConfirmedFor(Game.Ds3));
    }

    [Fact]
    public async Task A_failing_launcher_written_check_counts_as_written()
    {
        var g = new OfflineGuardStep(() => Online, _ => throw new UnauthorizedAccessException("denied"));
        var r = await g.RunAsync(Req(Game.Ds3), default);
        Assert.False(r.Ok);
        Assert.Contains("could not be checked", r.Message);
    }

    [Theory]
    [InlineData(OffServerRoute.SeamlessCoop, OfflineBasis.SeamlessCoop)]
    [InlineData(OffServerRoute.PrivateServer, OfflineBasis.PrivateServer)]
    public async Task An_off_server_starter_passes_without_Steam_offline(OffServerRoute route, OfflineBasis basis)
    {
        int asked = 0, probed = 0;
        var starter = new OffServerStarter(route, "co-op", () => null);
        var g = new OfflineGuardStep(() => { probed++; return Online; }, Written, Override(starter, () => asked++));
        var r = await g.RunAsync(Req(Game.Ds3), default);
        Assert.True(r.Ok, r.Message);
        Assert.Equal(basis, g.LastResult(Game.Ds3)!.Basis);
        Assert.True(g.OfflineConfirmedFor(Game.Ds3));
        Assert.Equal(0, probed);
        // The launcher gets the very starter that was checked, and the inner override (private-server admission) ran once.
        Assert.Same(starter, await g.StarterOverride(Game.Ds3, default));
        Assert.Equal(1, asked);
    }

    [Fact]
    public async Task A_starter_that_is_not_marked_off_server_counts_as_retail()
    {
        // e.g. a "Launch program" from Settings, or the old FuncStarter: it may well go online.
        var g = new OfflineGuardStep(() => Online, Written, Override(new FakeStarter("Seamless? unknown")));
        Assert.False((await g.RunAsync(Req(Game.Ds3), default)).Ok);
        // A co-op mode that could not be prepared (override returns null) is the retail start.
        Assert.False((await new OfflineGuardStep(() => Online, Written, Override(null)).RunAsync(Req(Game.Ds3), default)).Ok);
    }

    [Fact]
    public async Task An_override_that_throws_aborts()
    {
        var g = new OfflineGuardStep(() => Offline, Written, (_, _) => throw new InvalidOperationException("Sign in with Steam to use the private server."));
        var r = await g.RunAsync(Req(Game.Ds2), default);
        Assert.False(r.Ok);
        Assert.Contains("Sign in with Steam", r.Message);
        Assert.False(g.OfflineConfirmedFor(Game.Ds2));
    }

    [Fact]
    public async Task A_stale_decision_is_not_offline()
    {
        var now = new DateTime(2026, 10, 30, 12, 0, 0, DateTimeKind.Utc);
        var g = new OfflineGuardStep(() => Offline, Written) { UtcNow = () => now, MaxAge = TimeSpan.FromMinutes(5) };
        Assert.True((await g.RunAsync(Req(Game.Ds3), default)).Ok);
        Assert.True(g.OfflineConfirmedFor(Game.Ds3));
        now = now.AddMinutes(6);
        Assert.False(g.OfflineConfirmedFor(Game.Ds3));
    }

    [Fact]
    public async Task A_co_op_start_that_disappears_after_the_check_is_refused_not_started_retail()
    {
        IGameStarter? current = new OffServerStarter(OffServerRoute.SeamlessCoop, "co-op", () => null);
        var g = new OfflineGuardStep(() => Online, Written, (_, _) => Task.FromResult(current));
        Assert.True((await g.RunAsync(Req(Game.Ds3), default)).Ok);
        Assert.IsAssignableFrom<IOffServerStarter>(await g.StarterOverride(Game.Ds3, default)); // the kept one, used once
        current = null;
        await Assert.ThrowsAsync<InvalidOperationException>(() => g.StarterOverride(Game.Ds3, default));
    }

    [Fact]
    public async Task In_the_launcher_a_refused_launch_runs_no_later_step_and_starts_nothing()
    {
        var starter = new FakeStarter();
        var guard = new OfflineGuardStep(() => Online, Written, Override(starter));
        var write = new Recorder("Save sync");
        var launcher = new GameLauncher(new LauncherSettings()) { StarterOverride = guard.StarterOverride };
        launcher.AddStep(guard);
        launcher.AddStep(write);
        var outcome = await launcher.LaunchAsync(Req(Game.Dsr));
        Assert.False(outcome.Started);
        Assert.Equal(0, write.Runs);
        Assert.Equal(0, starter.Started);
        Assert.Contains(outcome.Log, l => l.StartsWith("Offline guard:") && l.Contains("Go Offline"));
    }

    [Fact]
    public async Task In_the_launcher_the_booter_gets_OfflineConfirmed_from_the_guard()
    {
        int started = 0;
        var coop = new OffServerStarter(OffServerRoute.SeamlessCoop, "Seamless Co-op launch", () => { started++; return null; });
        var guard = new OfflineGuardStep(() => Online, Written, Override(coop));
        AutoBootSettings? boot = null;
        var launcher = new GameLauncher(new LauncherSettings())
        {
            StarterOverride = guard.StarterOverride,
            Booter = (game, start, ct) =>
            {
                boot = AutoBootSettings.DefaultFor(game) with { OfflineConfirmed = guard.OfflineConfirmedFor(game) };
                start();
                return Task.FromResult("Boot: fake");
            },
        };
        launcher.AddStep(guard);
        var outcome = await launcher.LaunchAsync(Req(Game.Ds3));
        Assert.True(outcome.Started, string.Join("\n", outcome.Log));
        Assert.Equal(1, started);
        Assert.NotNull(boot);
        Assert.True(boot!.OfflineConfirmed);
        Assert.True(boot.PatchLogos);
        Assert.Contains(outcome.Log, l => l.Contains("Seamless Co-op launch"));

        // A vanilla character on Steam online: it starts, but the DLL is told it is not offline (input only).
        var plain = new OfflineGuardStep(() => Online, NotWritten);
        var l2 = new GameLauncher(new LauncherSettings())
        {
            StarterOverride = (_, _) => Task.FromResult<IGameStarter?>(new FakeStarter()),
            Booter = (game, start, ct) =>
            {
                boot = AutoBootSettings.DefaultFor(game) with { OfflineConfirmed = plain.OfflineConfirmedFor(game) };
                return Task.FromResult("Boot: fake");
            },
        };
        l2.AddStep(plain);
        Assert.True((await l2.LaunchAsync(Req(Game.Ds2))).Started);
        Assert.False(boot!.OfflineConfirmed);
        Assert.False(boot.PatchLogos);
    }

    // ---- LauncherWrittenFrom

    [Fact]
    public void Nothing_from_the_launcher_is_not_written()
    {
        Assert.Null(OfflineGuardStep.LauncherWrittenFrom(new CharacterStore(_dir))(Req(Game.Ds3)));
    }

    [Fact]
    public void A_kept_character_is_written()
    {
        File.WriteAllText(Path.Combine(_dir, "character.json"), "{}");
        Assert.NotNull(OfflineGuardStep.LauncherWrittenFrom(new CharacterStore(_dir))(Req(Game.Dsr)));
    }

    [Fact]
    public void A_loadout_about_to_be_written_is_written()
    {
        var loadout = new Loadout([null], [null], null, null, null, null, [], []);
        var req = new LaunchRequest(Game.Ds3, Path.Combine(_dir, "DS30000.sl2"), 0, loadout);
        Assert.NotNull(OfflineGuardStep.LauncherWrittenFrom(new CharacterStore(_dir))(req));
        // Also without a save path in the request (the save write then uses the sync record's save).
        Assert.NotNull(OfflineGuardStep.LauncherWrittenFrom(new CharacterStore(_dir))(req with { SavePath = null, Slot = null }));
    }

    [Fact]
    public void A_save_the_launcher_wrote_is_written_and_a_broken_record_counts_as_written()
    {
        var store = new CharacterStore(_dir);
        new SaveSyncRecord { Game = Game.Ds2, SavePath = Path.Combine(_dir, "DS2SOFS0000.sl2"), OriginalSha256 = "aa", WrittenSha256 = "bb" }.Save(_dir);
        Assert.NotNull(OfflineGuardStep.LauncherWrittenFrom(store)(Req(Game.Ds2)));
        Assert.Null(OfflineGuardStep.LauncherWrittenFrom(store)(Req(Game.Dsr)));
        File.WriteAllText(SaveSyncRecord.PathFor(_dir, Game.Dsr), "{ not json");
        Assert.Contains("cannot be read", OfflineGuardStep.LauncherWrittenFrom(store)(Req(Game.Dsr)));
    }
}
