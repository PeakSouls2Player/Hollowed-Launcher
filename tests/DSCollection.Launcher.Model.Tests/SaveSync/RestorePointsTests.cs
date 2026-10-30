using DSCollection.Core.Launch;
using DSCollection.Core.Migration;
using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Launch;
using Xunit.Abstractions;

namespace DSCollection.Launcher.Model.Tests.SaveSync;

/// <summary>The restore screen's model: restore points kept with every save backup, and putting one back.</summary>
public sealed class RestorePointsTests(ITestOutputHelper output) : IDisposable
{
    readonly SaveSyncFixture _f = new();
    // Slots that hold a character in whichever copies of the saves are in data/saves (DSR slot 4 is MIKEBTC).
    int Ds3Slot => MigrationSaves.Read(Game.Ds3, _f.Ds3).Select(c => c.Slot).Max();
    int Ds2Slot => MigrationSaves.Read(Game.Ds2, _f.Ds2).Select(c => c.Slot).Max();

    public void Dispose() => _f.Dispose();

    RestorePoints Points(Func<Game, bool>? running = null) =>
        new(_f.Store) { IsGameRunning = running ?? (_ => false), UtcNow = _f.Now };

    async Task Launch(Game game, string save, int slot)
    {
        var w = _f.WriteStep();
        var r = await w.RunAsync(new LaunchRequest(game, save, slot, null), default);
        output.WriteLine($"launch {game}: {r.Message}");
        Assert.True(r.Ok, r.Message);
        var rb = await _f.ReadStep().RunAsync(new LaunchRequest(game, save, slot, null), default);
        Assert.True(rb.Ok, rb.Message);
    }

    /// <summary>Every file the restore is about, by SHA-256 (absent files as "-").</summary>
    Dictionary<string, string> State() =>
        new[] { _f.Dsr, _f.Ds3, _f.Ds2, _f.Store.Path }
            .Concat(new[] { Game.Dsr, Game.Ds2, Game.Ds3 }.Select(g => SaveSyncRecord.PathFor(_f.AppData, g)))
            .ToDictionary(p => p, p => File.Exists(p) ? SaveSyncFixture.Sha(p) : "-");

    [SavesFact]
    public async Task Each_backup_keeps_the_launcher_state_and_a_restore_rewinds_every_game_and_can_be_undone()
    {
        string dsr0 = SaveSyncFixture.Sha(_f.Dsr), ds30 = SaveSyncFixture.Sha(_f.Ds3), ds20 = SaveSyncFixture.Sha(_f.Ds2);
        await Launch(Game.Dsr, _f.Dsr, 4);
        var afterDsr = State();
        await Launch(Game.Ds3, _f.Ds3, Ds3Slot);
        await Launch(Game.Ds2, _f.Ds2, Ds2Slot);
        Assert.NotEqual(ds30, SaveSyncFixture.Sha(_f.Ds3));
        Assert.NotEqual(ds20, SaveSyncFixture.Sha(_f.Ds2));
        var latest = State();

        var rp = Points();
        var list = rp.List();
        Assert.Equal(3, list.Count);
        Assert.All(list, p => Assert.True(p.HasState));
        Assert.Equal([Game.Ds2, Game.Ds3, Game.Dsr], list.Select(p => p.Game));
        Assert.Equal("Before launching Dark Souls III", list[1].Reason);
        // The DSR point is from before the master existed; the DS3 one keeps the master made in DSR.
        Assert.False(File.Exists(Path.Combine(list[2].StateDirectory, "character.json")));
        Assert.True(File.Exists(Path.Combine(list[1].StateDirectory, "character.json")));
        var sum = rp.Summarize(list[1]);
        output.WriteLine($"DS3 point: {sum}");
        Assert.Null(sum.Problem);
        Assert.Equal(Ds3Slot, sum.Slot);

        // Back to just before DS3 was launched: DS3 and DS2 (written since) go back to their originals, the character and
        // the records to how they were after DSR.
        var plan = rp.Plan(list[1]);
        Assert.True(plan.Ok, string.Join("; ", plan.Problems));
        Assert.Equal([Game.Ds3, Game.Ds2], plan.Saves.Select(s => s.Game));
        var res = rp.Restore(list[1]);
        output.WriteLine(res.Message);
        foreach (var w in res.Warnings) output.WriteLine($"  warning: {w}");
        Assert.True(res.Ok, res.Message);
        Assert.Empty(res.Warnings);
        Assert.Equal(ds30, SaveSyncFixture.Sha(_f.Ds3));
        Assert.Equal(ds20, SaveSyncFixture.Sha(_f.Ds2));
        Assert.Equal(afterDsr, State());
        Assert.Empty(SaveSyncFixture.Strays(_f.Ds3));
        Assert.Equal(2, res.SafetyBackups.Count);

        // The safety backup is a restore point too: restoring it is the undo.
        var undo = rp.List().First(p => p.Game == Game.Ds3);
        Assert.StartsWith("Before restoring Dark Souls III", undo.Reason);
        var res2 = rp.Restore(undo);
        Assert.True(res2.Ok, res2.Message);
        Assert.Empty(res2.Warnings);
        Assert.Equal(latest, State());

        // And the launcher carries on from there.
        var again = await _f.WriteStep().RunAsync(new LaunchRequest(Game.Ds3, _f.Ds3, Ds3Slot, null), default);
        Assert.True(again.Ok, again.Message);
        _f.AssertRealSavesUnchanged();
    }

    [SavesFact]
    public async Task Back_to_before_the_character_existed_removes_it_and_the_records()
    {
        string dsr0 = SaveSyncFixture.Sha(_f.Dsr);
        await Launch(Game.Dsr, _f.Dsr, 4);
        await Launch(Game.Ds3, _f.Ds3, Ds3Slot);
        var rp = Points();
        var first = rp.List().Last();
        Assert.Equal(Game.Dsr, first.Game);
        var res = rp.Restore(first);
        Assert.True(res.Ok, res.Message);
        Assert.Contains("before the Collection character existed", res.Message);
        Assert.False(_f.Store.Exists);
        Assert.Null(SaveSyncRecord.Load(_f.AppData, Game.Ds3));
        Assert.Null(SaveSyncRecord.Load(_f.AppData, Game.Dsr));
        Assert.Equal(dsr0, SaveSyncFixture.Sha(_f.Dsr));
        // The character as it was is kept with the safety backup.
        Assert.Contains(rp.List(), p => p.Reason?.StartsWith("Before restoring", StringComparison.Ordinal) == true
            && File.Exists(Path.Combine(p.StateDirectory, "character.json")));
    }

    [SavesFact]
    public async Task A_save_played_outside_the_launcher_since_is_left_alone_and_reported()
    {
        await Launch(Game.Dsr, _f.Dsr, 4);
        await Launch(Game.Ds3, _f.Ds3, Ds3Slot);
        await Launch(Game.Dsr, _f.Dsr, 4);
        // DS3 played without the launcher: its file is no longer what the launcher left there.
        var bytes = File.ReadAllBytes(_f.Ds3);
        bytes[^1] ^= 0xFF;
        File.WriteAllBytes(_f.Ds3, bytes);
        string ds3Now = SaveSyncFixture.Sha(_f.Ds3);

        var rp = Points();
        var dsrSecond = rp.List(Game.Dsr)[0];
        var res = rp.Restore(dsrSecond);
        Assert.True(res.Ok, res.Message);
        Assert.Contains(res.Warnings, w => w.StartsWith("DS3 was played outside the launcher", StringComparison.Ordinal));
        Assert.Equal(ds3Now, SaveSyncFixture.Sha(_f.Ds3));
    }

    [SavesFact]
    public async Task Nothing_changes_while_a_game_runs()
    {
        await Launch(Game.Dsr, _f.Dsr, 4);
        await Launch(Game.Ds3, _f.Ds3, Ds3Slot);
        var before = State();
        var rp = Points(g => g == Game.Ds2);
        var res = rp.Restore(rp.List()[0]);
        Assert.False(res.Ok);
        Assert.Contains("is running", res.Message);
        Assert.Equal(before, State());
        Assert.Equal(2, rp.List().Count);
    }

    [SavesFact]
    public async Task Nothing_changes_while_a_game_has_its_classic_save_in_place()
    {
        await Launch(Game.Dsr, _f.Dsr, 4);
        await Launch(Game.Ds3, _f.Ds3, Ds3Slot);
        var before = State();
        var rp = new RestorePoints(_f.Store) { IsGameRunning = _ => false, UtcNow = _f.Now, ClassicInPlace = g => g == Game.Ds3 };
        var res = rp.Restore(rp.List(Game.Ds3)[0]);
        Assert.False(res.Ok);
        Assert.Contains("Classic", res.Message);
        Assert.Equal(before, State());
    }

    [SavesFact]
    public async Task A_backup_without_state_puts_back_only_the_save()
    {
        await Launch(Game.Dsr, _f.Dsr, 4);
        await Launch(Game.Ds3, _f.Ds3, Ds3Slot);
        // A backup from before restore points: no state folder.
        var ds3 = Points().List(Game.Ds3)[0];
        Directory.Delete(ds3.StateDirectory, true);
        string master = SaveSyncFixture.Sha(_f.Store.Path);

        var rp = Points();
        var legacy = rp.List(Game.Ds3)[0];
        Assert.False(legacy.HasState);
        var res = rp.Restore(legacy);
        Assert.True(res.Ok, res.Message);
        Assert.Single(res.Warnings);
        Assert.Equal(SaveSyncFixture.Sha(legacy.BackupPath), SaveSyncFixture.Sha(_f.Ds3));
        Assert.Equal(master, SaveSyncFixture.Sha(_f.Store.Path));
    }

    [Fact]
    public void Pruning_a_backup_removes_its_state_too()
    {
        string dir = Path.Combine(_f.Root, "b");
        string app = Path.Combine(_f.Root, "app");
        Directory.CreateDirectory(app);
        File.WriteAllText(Path.Combine(app, "character.json"), "{}");
        var t = new DateTime(2026, 10, 30, 0, 0, 0, DateTimeKind.Utc);
        for (int i = 0; i < 4; i++) SaveBackups.Create(dir, "x/DS30000.sl2", [1, 2, (byte)i], t.AddMinutes(i), keep: 2, stateFrom: app, reason: $"r{i}");
        var left = SaveBackups.List(dir);
        // The newest two and the first one (kept for good), each with its state; r1's state went with it.
        Assert.Equal(3, left.Count);
        Assert.Equal(3, Directory.GetDirectories(dir).Length);
        Assert.All(left, b => Assert.True(File.Exists(Path.Combine(SaveBackups.StateDirectoryOf(b), "character.json"))));
        Assert.Equal(["r0", "r2", "r3"], left.Select(b => File.ReadAllText(Path.Combine(SaveBackups.StateDirectoryOf(b), SaveBackups.ReasonFile))));
    }
}
