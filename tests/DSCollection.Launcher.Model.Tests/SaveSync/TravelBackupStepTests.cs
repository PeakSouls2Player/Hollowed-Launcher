using DSCollection.Core.Migration;
using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Launch;
using DSCollection.Launcher.Model.Launch.Classic;

namespace DSCollection.Launcher.Model.Tests.SaveSync;

/// <summary>Backups of every world's saves before each Travel, and Classic restore points.</summary>
public sealed class TravelBackupStepTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("dsc-travelbackup-").FullName;
    DateTime _clock = new(2026, 10, 30, 12, 0, 0, DateTimeKind.Utc);

    string AppData => Path.Combine(_root, "LocalAppData", "DSCollection");
    string Save(Game g) => Path.Combine(_root, "games", g.ToString(), g switch { Game.Dsr => "DRAKS0005.sl2", Game.Ds2 => "DS2SOFS0000.sl2", _ => "BonfireCollection.sl2" });
    string Classic(Game g) => g == Game.Ds3 ? Path.Combine(_root, "games", "Ds3", "DS30000.sl2") : Path.Combine(_root, "profiles", g.ToString(), "classic.sl2");

    DateTime Now() => _clock = _clock.AddSeconds(1);

    public TravelBackupStepTests()
    {
        foreach (var g in new[] { Game.Dsr, Game.Ds2, Game.Ds3 })
        {
            Write(Save(g), $"{g} collection 1");
            Write(Classic(g), $"{g} classic 1");
        }
    }

    public void Dispose() => Directory.Delete(_root, true);

    static void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    TravelBackupStep Step(Func<Game, bool>? running = null, Func<Game, bool>? classicInPlace = null) =>
        new(AppData, Save, Classic) { IsGameRunning = running ?? (_ => false), ClassicInPlace = classicInPlace ?? (_ => false), UtcNow = Now };

    int Count(string dir) => SaveBackups.List(dir).Count;

    [Fact]
    public async Task Every_world_is_backed_up_before_a_travel_and_unchanged_saves_are_not_copied_again()
    {
        Write(Path.Combine(AppData, "character.json"), "{}");
        var r = await Step().RunAsync(new LaunchRequest(Game.Ds2, Save(Game.Ds2), 1, null), default);
        Assert.True(r.Ok, r.Message);

        // Cross Mode: the destination's Collection save is left to the save write's own backup.
        Assert.Equal(1, Count(SaveBackups.DirectoryFor(AppData, Game.Dsr)));
        Assert.Equal(0, Count(SaveBackups.DirectoryFor(AppData, Game.Ds2)));
        Assert.Equal(1, Count(SaveBackups.DirectoryFor(AppData, Game.Ds3)));
        foreach (var g in new[] { Game.Dsr, Game.Ds2, Game.Ds3 })
            Assert.Equal(1, Count(TravelBackupStep.ClassicDirectoryFor(AppData, g)));

        // Collection backups are full restore points; Classic ones are the file alone.
        string dsr = SaveBackups.List(SaveBackups.DirectoryFor(AppData, Game.Dsr)).Single();
        Assert.Equal("Dsr collection 1", File.ReadAllText(dsr));
        Assert.True(File.Exists(Path.Combine(SaveBackups.StateDirectoryOf(dsr), "character.json")));
        Assert.Equal($"Before travelling to {GameInfo.Of(Game.Ds2).Name}", File.ReadAllText(Path.Combine(SaveBackups.StateDirectoryOf(dsr), SaveBackups.ReasonFile)));
        string ds3Classic = SaveBackups.List(TravelBackupStep.ClassicDirectoryFor(AppData, Game.Ds3)).Single();
        Assert.EndsWith("_DS30000.sl2", ds3Classic);
        Assert.False(Directory.Exists(SaveBackups.StateDirectoryOf(ds3Classic)));

        // Nothing changed: nothing is copied. One save changed: only it. DS2's Collection save is still left to the save write.
        var again = Step().BackUp("Before travelling to Dark Souls III", skipCollection: Game.Ds2);
        Assert.Empty(again.Created);
        Write(Classic(Game.Dsr), "Dsr classic 2");
        var third = Step().BackUp("Before travelling to Dark Souls III", skipCollection: Game.Ds2);
        Assert.Equal([TravelBackupStep.ClassicDirectoryFor(AppData, Game.Dsr)], third.Created.Select(Path.GetDirectoryName));
        Assert.Equal("Dsr classic 2", File.ReadAllText(TravelBackupStep.Newest(TravelBackupStep.ClassicDirectoryFor(AppData, Game.Dsr), "classic.sl2")!));
    }

    [Fact]
    public async Task Classic_travel_backs_up_the_destination_too_and_never_stops_the_travel()
    {
        var r = await Step(running: g => g == Game.Dsr).RunAsync(new LaunchRequest(Game.Ds2, Save(Game.Ds2), 1, null, PlayMode.Classic), default);
        Assert.True(r.Ok);
        Assert.Contains("DSR is running", r.Message);
        Assert.Equal(0, Count(SaveBackups.DirectoryFor(AppData, Game.Dsr)));
        Assert.Equal(1, Count(SaveBackups.DirectoryFor(AppData, Game.Ds2)));
        Assert.Equal(1, Count(TravelBackupStep.ClassicDirectoryFor(AppData, Game.Ds2)));
    }

    [Fact]
    public void A_save_whose_Classic_files_are_in_place_is_not_backed_up_as_the_Collection_save()
    {
        var run = Step(classicInPlace: g => g == Game.Ds2).BackUp("x");
        Assert.Equal(0, Count(SaveBackups.DirectoryFor(AppData, Game.Ds2)));
        Assert.Equal(1, Count(TravelBackupStep.ClassicDirectoryFor(AppData, Game.Ds2)));
        Assert.Equal(5, run.Created.Count);
    }

    [Fact]
    public void Old_backups_are_pruned_to_keep_besides_the_first()
    {
        for (int i = 0; i < 6; i++)
        {
            Write(Save(Game.Dsr), $"Dsr collection {i + 2}");
            new TravelBackupStep(AppData, Save, Classic) { IsGameRunning = _ => false, UtcNow = Now, Keep = 3 }.BackUp("x");
        }
        var kept = SaveBackups.List(SaveBackups.DirectoryFor(AppData, Game.Dsr));
        Assert.Equal(4, kept.Count);
        Assert.Equal("Dsr collection 2", File.ReadAllText(kept[0]));
        Assert.Equal("Dsr collection 7", File.ReadAllText(kept[^1]));
    }

    /// <summary>A real DS3 save (data/saves) as the Classic DS30000.sl2: listed as a Classic point, restored on its own.</summary>
    [Fact]
    public void A_Classic_restore_point_puts_back_only_the_Classic_save_and_can_be_undone()
    {
        string? real = ItemCatalog.FindUp("data/saves") is { } d && File.Exists(Path.Combine(d, "DS30000.sl2")) ? Path.Combine(d, "DS30000.sl2") : null;
        if (real == null) return; // no real save here
        File.Copy(real, Classic(Game.Ds3), overwrite: true);
        Write(Path.Combine(AppData, "character.json"), "{\"untouched\":true}");
        string classicSha = SaveSyncFixture.Sha(Classic(Game.Ds3));
        Step().BackUp("Before travelling to Dark Souls III");
        File.AppendAllText(Classic(Game.Ds3), "played since");

        var rp = new RestorePoints(new CharacterStore(AppData, Now)) { IsGameRunning = _ => false, UtcNow = Now, ClassicSavePath = Classic };
        var point = rp.List(Game.Ds3).Single(p => p.Classic);
        Assert.False(point.HasState);
        Assert.Empty(new RestorePoints(new CharacterStore(AppData, Now)).List(Game.Ds3).Where(p => p.Classic));
        var plan = rp.Plan(point);
        Assert.True(plan.Ok, string.Join("; ", plan.Problems));
        Assert.Equal([Classic(Game.Ds3)], plan.Saves.Select(s => s.SavePath));

        var r = rp.Restore(point);
        Assert.True(r.Ok, r.Message);
        Assert.Equal(classicSha, SaveSyncFixture.Sha(Classic(Game.Ds3)));
        Assert.Equal("{\"untouched\":true}", File.ReadAllText(Path.Combine(AppData, "character.json")));
        Assert.Equal("Ds3 collection 1", File.ReadAllText(Save(Game.Ds3)));
        // The Classic save as it was before the restore is a Classic point of its own (the undo).
        var undo = Assert.Single(r.SafetyBackups);
        Assert.Equal(TravelBackupStep.ClassicDirectoryFor(AppData, Game.Ds3), Path.GetDirectoryName(undo));
        Assert.EndsWith("played since", File.ReadAllText(undo));
    }
}
