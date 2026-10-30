using System.Diagnostics;
using DSCollection.Core.Migration;
using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Launch;
using Xunit.Abstractions;

namespace DSCollection.Launcher.Model.Tests.SaveSync;

/// <summary>
/// Cases found by the adversarial review of the save sync (docs/research/launcher-save-sync.md, "Review"): progress lost on
/// a stale slot, and the read-back after exit racing a launch.
/// </summary>
/// <remarks>
/// Runs alone (<see cref="RealGameProcessCollection"/>): one case starts a real process named DarkSoulsIII, which every
/// DS3 test running beside it would see as "Dark Souls III is running" (1 run in 3 failed so, integration 2026-10-30).
/// </remarks>
[Collection(RealGameProcessCollection.Name)]
public sealed class SaveSyncVerifyTests(ITestOutputHelper output) : IDisposable
{
    readonly SaveSyncFixture _f = new();

    public void Dispose() => _f.Dispose();

    void Log(string what, StepResult r, SaveWriteReport? rep = null)
    {
        output.WriteLine($"{what}: {(r.Ok ? "OK" : "ABORT")} {r.Message}");
        if (rep == null) return;
        foreach (var n in rep.Notes) output.WriteLine($"   note: {n}");
        foreach (var n in rep.Warnings) output.WriteLine($"   warning: {n}");
    }

    /// <summary>Writes <paramref name="souls"/> into the master's slot as the game would after a session (nothing else changes).</summary>
    void PlaySouls(Game game, string save, int slot, long souls)
    {
        var master = _f.Store.Load()!;
        var (plan, rep) = _f.M.Plan(master, game, slot, _f.Slot(game, save, slot), new MigrationOptions());
        Assert.True(rep.Ok, string.Join("; ", rep.Problems));
        string tmp = Path.Combine(_f.Root, $"souls-{game}.sl2");
        Assert.True(SaveWriteStep.DefaultWriter(game, true).Write(save, tmp, plan with { Souls = souls }).Ok);
        File.Copy(tmp, save, overwrite: true);
        File.Delete(tmp);
    }

    [SavesFact]
    public async Task Souls_gained_on_a_stale_slot_outside_the_launcher_are_not_silently_written_over()
    {
        var write = _f.WriteStep();
        var read = _f.ReadStep();
        Assert.True((await write.RunAsync(new LaunchRequest(Game.Ds2, _f.Ds2, 1, null), default)).Ok);   // MIKE becomes the master
        Assert.True((await read.RunAsync(new LaunchRequest(Game.Ds2, _f.Ds2, 1, null), default)).Ok);
        Assert.True((await write.RunAsync(new LaunchRequest(Game.Ds3, _f.Ds3, 2, null), default)).Ok);
        PlaySouls(Game.Ds3, _f.Ds3, 2, 4242);
        Assert.True((await read.RunAsync(new LaunchRequest(Game.Ds3, _f.Ds3, 2, null), default)).Ok);   // the master moves on: DS2 is stale
        // DS2 played outside the launcher: only the souls changed (no level-up, no item).
        var cur = DSCollection.Core.Games.Ds2.Ds2SaveWriter.CurrentPlan(_f.Ds2, 1);
        string tmp = Path.Combine(_f.Root, "ds2-outside.sl2");
        Assert.True(new DSCollection.Core.Games.Ds2.Ds2SaveWriter().Write(_f.Ds2, tmp, cur with { Souls = 99999 }).Ok);
        File.Copy(tmp, _f.Ds2, overwrite: true);
        string sha = SaveSyncFixture.Sha(_f.Ds2);
        string json = File.ReadAllText(_f.Store.Path);

        var r = await write.RunAsync(new LaunchRequest(Game.Ds2, _f.Ds2, 1, null), default);
        Log("stale DS2 with souls gained outside", r, write.LastReport);
        Assert.False(r.Ok, "the 99999 souls in DS2 would be written over with the master's 4242");
        Assert.Contains("souls", r.Message);
        Assert.Equal(sha, SaveSyncFixture.Sha(_f.Ds2));
        Assert.Equal(json, File.ReadAllText(_f.Store.Path));
        Assert.Empty(SaveSyncFixture.Strays(_f.Ds2));
        _f.AssertRealSavesUnchanged();
    }

    [SavesFact]
    public async Task A_stale_slot_whose_souls_are_as_written_is_still_written_over()
    {
        var write = _f.WriteStep();
        var read = _f.ReadStep();
        Assert.True((await write.RunAsync(new LaunchRequest(Game.Ds2, _f.Ds2, 1, null), default)).Ok);
        Assert.True((await write.RunAsync(new LaunchRequest(Game.Ds3, _f.Ds3, 2, null), default)).Ok);
        PlaySouls(Game.Ds3, _f.Ds3, 2, 4242);
        Assert.True((await read.RunAsync(new LaunchRequest(Game.Ds3, _f.Ds3, 2, null), default)).Ok);
        var r = await write.RunAsync(new LaunchRequest(Game.Ds2, _f.Ds2, 1, null), default);
        Log("stale DS2 untouched", r, write.LastReport);
        Assert.True(r.Ok, r.Message);
        Assert.Equal(4242, _f.Slot(Game.Ds2, _f.Ds2, 1).Souls);
        _f.AssertRealSavesUnchanged();
    }

    [SavesFact]
    public async Task A_read_back_still_retrying_after_exit_and_a_launch_do_not_overwrite_each_other()
    {
        var write = _f.WriteStep();
        Assert.True((await write.RunAsync(new LaunchRequest(Game.Ds3, _f.Ds3, 1, null), default)).Ok);   // MWP becomes the master
        PlaySouls(Game.Ds3, _f.Ds3, 1, 3131);

        // The game has just exited and something (the game flushing, a cloud client) still holds the DS3 save: the
        // read-back after exit retries. Meanwhile the player launches DS2.
        var lockStream = new FileStream(_f.Ds3, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var read = new ReadBackStep(_f.Store, _f.M) { UtcNow = _f.Now, Retries = 100, RetryDelay = TimeSpan.FromMilliseconds(50) };
        var readTask = read.RunAsync(new LaunchRequest(Game.Ds3, _f.Ds3, 1, null), default);
        await Task.Delay(300);
        var writeTask = write.RunAsync(new LaunchRequest(Game.Ds2, _f.Ds2, 3, null), default);
        await Task.Delay(1500);
        lockStream.Dispose();
        var rb = await readTask;
        var w = await writeTask;
        Log("read back DS3", rb);
        Log("launch DS2", w, write.LastReport);
        Assert.True(rb.Ok, rb.Message);
        Assert.True(w.Ok, w.Message);

        // Whatever the order, character.json must describe both: the DS3 souls, and the DS2 slot that was written.
        var master = _f.Store.Load()!;
        Assert.Equal(3131, master.Souls);
        Assert.True(master.Links.ContainsKey(Game.Ds2), "the DS2 write was committed and then overwritten by the read-back's older master");
        Assert.Equal(3131, _f.Slot(Game.Ds2, _f.Ds2, 3).Souls);
        _f.AssertRealSavesUnchanged();
    }

    sealed class CountingStep : IPostExitStep
    {
        public int Runs;
        public string Name => "count";
        public Task<StepResult> RunAsync(LaunchRequest request, CancellationToken cancel) { Runs++; return Task.FromResult(StepResult.Done("ran")); }
    }

    /// <summary>
    /// PostExit finds a game started indirectly by its process name and start time. Process.StartTime is local time and
    /// GameProcesses compares it with the time it is given as is, so a UTC launch time never matched west of UTC
    /// (observed before the fix with TZ=America/New_York: "was not seen running", the read-back skipped every time).
    /// A stand-in process named like DS3's exe (a copy of /bin/sleep) plays the game; Linux only.
    /// </summary>
    [Fact]
    public async Task Post_exit_finds_a_game_started_after_a_utc_launch_time_in_any_time_zone()
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/bin/sleep")) return;
        string exe = Path.Combine(_f.Root, "DarkSoulsIII");
        File.Copy("/bin/sleep", exe);
        File.SetUnixFileMode(exe, UnixFileMode.UserRead | UnixFileMode.UserExecute | UnixFileMode.UserWrite);
        var launchedUtc = DateTime.UtcNow;
        using var game = Process.Start(new ProcessStartInfo(exe, "1.5") { UseShellExecute = false })!;
        var step = new CountingStep();
        var log = await PostExit.RunAfterExitAsync(new LaunchRequest(Game.Ds3, null, null, null), new LaunchOutcome(true, [], null), [step],
            launchedUtc, findTimeout: TimeSpan.FromSeconds(10));
        foreach (var l in log) output.WriteLine(l);
        Assert.True(game.HasExited);
        Assert.Equal(1, step.Runs);
    }
}

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class RealGameProcessCollection
{
    /// <summary>Tests that start a process named like a game's exe run alone, after the parallel ones.</summary>
    public const string Name = "Real game process (alone)";
}
