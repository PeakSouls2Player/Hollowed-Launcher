using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Launch;

namespace DSCollection.Launcher.Model.Tests.SaveSync;

/// <summary>The rolling history of save backups, "Keep forever" pins, the shared files kept with a restore point and the
/// "After playing" backup.</summary>
public sealed class BackupHistoryTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("dsc-backuphistory-").FullName;

    string AppData => Path.Combine(_root, "LocalAppData", "DSCollection");
    string Save(Game g) => Path.Combine(_root, "games", g.ToString(), g switch { Game.Dsr => "DRAKS0005.sl2", Game.Ds2 => "DS2SOFS0000.sl2", _ => "BonfireCollection.sl2" });

    public void Dispose() => Directory.Delete(_root, true);

    static void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    static string Stamp(DateTime utc) => utc.ToString("yyyyMMdd-HHmmss-fffffff");

    [Fact]
    public void History_keeps_the_newest_then_one_per_day_then_one_per_week_and_the_first_for_good()
    {
        var now = new DateTime(2026, 11, 3, 18, 0, 0, DateTimeKind.Utc);
        var names = new List<string>();
        // 120 days back to now: three backups a day.
        for (int d = 120; d >= 0; d--)
            for (int h = 0; h < 3; h++)
                names.Add(Path.Combine("b", $"{Stamp(now.Date.AddDays(-d).AddHours(9 + h))}_DS2SOFS0000.sl2"));
        var gone = BackupRetention.ToDelete(names, keep: 5, now, _ => false).ToHashSet();
        var kept = names.Where(n => !gone.Contains(n)).ToList();

        Assert.Contains(names[0], kept);                              // the first, for good
        Assert.All(names.TakeLast(5), n => Assert.Contains(n, kept)); // the newest five
        foreach (int d in Enumerable.Range(0, BackupRetention.Days))  // one per day for two weeks: that day's newest
            Assert.Contains(Path.Combine("b", $"{Stamp(now.Date.AddDays(-d).AddHours(11))}_DS2SOFS0000.sl2"), kept);
        // Beyond two weeks only one per week, and nothing between eight weeks and the first.
        var old = kept.Where(n => BackupRetention.StampOf(n) is { } u && (now.Date - u.Date).TotalDays >= BackupRetention.Days).ToList();
        Assert.InRange(old.Count, 7, 8);
        Assert.Single(kept, n => (now.Date - BackupRetention.StampOf(n)!.Value.Date).TotalDays >= BackupRetention.Weeks * 7);
        Assert.True(kept.Count < 5 + BackupRetention.Days + BackupRetention.Weeks + 2);
    }

    [Fact]
    public void A_pinned_backup_is_never_pruned_and_unpinning_lets_it_go()
    {
        string dir = SaveBackups.DirectoryFor(AppData, Game.Ds2);
        var t = new DateTime(2026, 11, 3, 12, 0, 0, DateTimeKind.Utc);
        var made = new List<string>();
        for (int i = 0; i < 4; i++) made.Add(SaveBackups.Create(dir, Save(Game.Ds2), [(byte)i], t = t.AddSeconds(1), keep: 2));
        Assert.Equal(3, SaveBackups.List(dir).Count); // first + newest two
        string pinned = made[3];
        SaveBackups.SetPinned(pinned, true);
        Assert.DoesNotContain(SaveBackups.PinFileOf(pinned), SaveBackups.List(dir)); // the marker is not a backup
        for (int i = 4; i < 8; i++) SaveBackups.Create(dir, Save(Game.Ds2), [(byte)i], t = t.AddSeconds(1), keep: 2);
        Assert.Contains(pinned, SaveBackups.List(dir));
        Assert.Equal(4, SaveBackups.List(dir).Count);

        var point = new RestorePoints(new CharacterStore(AppData)).List(Game.Ds2).Single(p => p.BackupPath == pinned);
        Assert.True(point.Pinned);
        SaveBackups.SetPinned(pinned, false);
        SaveBackups.Create(dir, Save(Game.Ds2), [9], t.AddSeconds(1), keep: 2);
        Assert.DoesNotContain(pinned, SaveBackups.List(dir));
        Assert.False(File.Exists(SaveBackups.PinFileOf(pinned)));
    }

    [Fact]
    public void A_restore_point_keeps_the_shared_character_files()
    {
        Write(Path.Combine(AppData, "character.json"), "{}");
        Write(Path.Combine(AppData, "one-character.json"), "{\"name\":\"MP\"}");
        Write(Save(Game.Dsr), "dsr");
        string b = SaveBackups.Create(SaveBackups.DirectoryFor(AppData, Game.Dsr), Save(Game.Dsr), "dsr"u8.ToArray(), DateTime.UtcNow, 20, AppData, "x");
        Assert.Equal("{\"name\":\"MP\"}", File.ReadAllText(Path.Combine(SaveBackups.StateDirectoryOf(b), "one-character.json")));
        Assert.True(new RestorePoints(new CharacterStore(AppData)).StorageBytes() > 0);
    }

    [Fact]
    public async Task After_playing_backs_up_only_the_game_just_played_and_a_hand_off_then_finds_it_unchanged()
    {
        Write(Path.Combine(AppData, "character.json"), "{}");
        foreach (var g in new[] { Game.Dsr, Game.Ds2, Game.Ds3 }) Write(Save(g), $"{g} 1");
        var clock = new DateTime(2026, 11, 3, 12, 0, 0, DateTimeKind.Utc);
        var travel = new TravelBackupStep(AppData, Save, _ => null) { IsGameRunning = _ => false, UtcNow = () => clock = clock.AddSeconds(1) };

        Write(Save(Game.Ds3), "Ds3 played");
        var r = await new AfterPlayBackupStep(travel).RunAsync(new LaunchRequest(Game.Ds3, Save(Game.Ds3), 0, null), default);
        Assert.True(r.Ok, r.Message);
        string ds3 = SaveBackups.List(SaveBackups.DirectoryFor(AppData, Game.Ds3)).Single();
        Assert.Equal("Ds3 played", File.ReadAllText(ds3));
        Assert.Equal($"After playing {GameInfo.Of(Game.Ds3).Name}", File.ReadAllText(Path.Combine(SaveBackups.StateDirectoryOf(ds3), SaveBackups.ReasonFile)));
        Assert.Empty(SaveBackups.List(SaveBackups.DirectoryFor(AppData, Game.Dsr)));

        // Hand-off DS3 -> DS2: DS3's save is already kept, DSR is backed up for the first time.
        var hand = travel.BackUp("Before travelling to Dark Souls II", skipCollection: Game.Ds2);
        Assert.Contains(Save(Game.Ds3), hand.Unchanged);
        Assert.Single(hand.Created);
    }
}
