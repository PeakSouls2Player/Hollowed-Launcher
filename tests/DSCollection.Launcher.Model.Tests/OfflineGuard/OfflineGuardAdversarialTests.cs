using System.Diagnostics;
using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Launch;
using DSCollection.Launcher.Model.Tests.SaveSync;

namespace DSCollection.Launcher.Model.Tests.OfflineGuard;

/// <summary>
/// Verify pass on the offline guard: the check before the steps is not enough on its own, because a later step can write
/// the save and Steam can change before the start. The start itself (the guard's StarterOverride) checks again.
/// </summary>
public sealed class OfflineGuardAdversarialTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("dsc-offline-guard-v-").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    static readonly SteamOnlineState Offline = new(SteamMode.Offline, "Steam runs in offline mode for player", []);
    static readonly SteamOnlineState Online = new(SteamMode.Online, "Steam runs online for player (offline mode is off)", []);

    sealed class CountingStarter : IGameStarter
    {
        public int Started;
        public string Describe(Game game) => "steam://rungameid (fake)";
        public Process? Start(Game game) { Started++; return null; }
    }

    sealed class LambdaStep(string name, Action run) : IPreLaunchStep
    {
        public string Name => name;
        public Task<StepResult> RunAsync(LaunchRequest request, CancellationToken cancel) { run(); return Task.FromResult(StepResult.Done("ran")); }
    }

    static Func<Game, CancellationToken, Task<IGameStarter?>> Retail(IGameStarter s) => (_, _) => Task.FromResult<IGameStarter?>(s);

    [Fact]
    public async Task Steam_going_online_after_the_check_stops_the_start_of_a_launcher_written_character()
    {
        var steam = Offline;
        var starter = new CountingStarter();
        var guard = new OfflineGuardStep(() => steam, _ => "the launcher writes your character into this save", Retail(starter));
        var launcher = new GameLauncher(new LauncherSettings()) { StarterOverride = guard.StarterOverride };
        launcher.AddStep(guard);
        launcher.AddStep(new LambdaStep("Save sync", () => steam = Online)); // Steam restarted online during the write
        var outcome = await launcher.LaunchAsync(new LaunchRequest(Game.Dsr, null, null, null));
        Assert.False(outcome.Started, string.Join("\n", outcome.Log));
        Assert.Equal(0, starter.Started);
        Assert.Contains(outcome.Log, l => l.StartsWith("Online launch refused:") && l.Contains("Go Offline"));
        Assert.False(guard.OfflineConfirmedFor(Game.Dsr));
    }

    [Fact]
    public async Task A_save_written_by_a_later_step_is_caught_at_the_start()
    {
        // Before the steps nothing says "launcher-written"; the save-write step then writes the save (its sync record).
        var store = new CharacterStore(_dir);
        var starter = new CountingStarter();
        var guard = new OfflineGuardStep(() => Online, OfflineGuardStep.LauncherWrittenFrom(store), Retail(starter));
        var launcher = new GameLauncher(new LauncherSettings()) { StarterOverride = guard.StarterOverride };
        launcher.AddStep(guard);
        launcher.AddStep(new LambdaStep("Save sync", () =>
            new SaveSyncRecord { Game = Game.Ds2, SavePath = Path.Combine(_dir, "DS2SOFS0000.sl2"), OriginalSha256 = "aa", WrittenSha256 = "bb" }.Save(_dir)));
        var outcome = await launcher.LaunchAsync(new LaunchRequest(Game.Ds2, null, null, null));
        Assert.False(outcome.Started, string.Join("\n", outcome.Log));
        Assert.Equal(0, starter.Started);
    }

    [Fact]
    public async Task A_start_without_a_fresh_check_is_checked_then_and_there()
    {
        // The step did not run (not registered, another start path, or the decision is stale): the start still checks.
        File.WriteAllText(Path.Combine(_dir, "character.json"), "{}");
        var store = new CharacterStore(_dir);
        var starter = new CountingStarter();
        var guard = new OfflineGuardStep(() => Online, OfflineGuardStep.LauncherWrittenFrom(store), Retail(starter));
        await Assert.ThrowsAsync<InvalidOperationException>(() => guard.StarterOverride(Game.Ds3, default));
        Assert.False(guard.LastResult(Game.Ds3)!.Allowed);

        // A vanilla save with no fresh check still starts (online is fine for it).
        var vanilla = new OfflineGuardStep(() => Online, _ => null, Retail(starter));
        Assert.Same(starter, await vanilla.StarterOverride(Game.Ds3, default));

        // Stale decision: Steam was offline 10 minutes ago, it is online now.
        var now = new DateTime(2026, 10, 30, 12, 0, 0, DateTimeKind.Utc);
        var steam = Offline;
        var stale = new OfflineGuardStep(() => steam, _ => "written", Retail(starter)) { UtcNow = () => now };
        Assert.True((await stale.RunAsync(new LaunchRequest(Game.Dsr, null, null, null), default)).Ok);
        now = now.AddMinutes(10);
        steam = Online;
        await Assert.ThrowsAsync<InvalidOperationException>(() => stale.StarterOverride(Game.Dsr, default));
    }

    [Fact]
    public async Task Steam_offline_still_starts_and_the_kept_starter_is_used_once()
    {
        int asked = 0;
        var starter = new CountingStarter();
        var guard = new OfflineGuardStep(() => Offline, _ => "written", (_, _) => { asked++; return Task.FromResult<IGameStarter?>(starter); });
        var launcher = new GameLauncher(new LauncherSettings()) { StarterOverride = guard.StarterOverride };
        launcher.AddStep(guard);
        var outcome = await launcher.LaunchAsync(new LaunchRequest(Game.Ds3, null, null, null));
        Assert.True(outcome.Started, string.Join("\n", outcome.Log));
        Assert.Equal(1, starter.Started);
        Assert.Equal(1, asked);
        Assert.True(guard.OfflineConfirmedFor(Game.Ds3));
    }

    /// <summary>
    /// Real save copy (observed before the fix: the game was started): the earlier, not one-character, save write imports
    /// the selected DS2 slot ('test', slot 4 in the menu) and writes the save in the same launch. Before the steps run there
    /// is no character.json, no loadout and no sync record, so the step itself lets a Steam-online launch through; the start
    /// must then refuse, because the save it would start was just written.
    /// </summary>
    [SavesFact]
    public async Task Real_ds2_copy_written_in_this_launch_is_not_started_online()
    {
        using var f = new SaveSyncFixture();
        var starter = new CountingStarter();
        var guard = new OfflineGuardStep(() => Online, OfflineGuardStep.LauncherWrittenFrom(f.Store), Retail(starter));
        var launcher = new GameLauncher(new LauncherSettings()) { StarterOverride = guard.StarterOverride };
        launcher.AddStep(guard);
        var write = f.WriteStep();
        launcher.AddStep(write);
        string before = SaveSyncFixture.Sha(f.Ds2);
        var outcome = await launcher.LaunchAsync(new LaunchRequest(Game.Ds2, f.Ds2, 3, null));
        string log = string.Join("\n", outcome.Log);
        Assert.Contains("Offline guard: not confirmed offline", log);
        Assert.True(write.LastReport!.Ok, log);
        Assert.NotEqual(before, SaveSyncFixture.Sha(f.Ds2)); // the copy was written in this launch
        Assert.False(outcome.Started, log);
        Assert.Equal(0, starter.Started);
        Assert.Contains("Online launch refused:", log);
        Assert.False(guard.OfflineConfirmedFor(Game.Ds2));
        f.AssertRealSavesUnchanged();
    }
}
