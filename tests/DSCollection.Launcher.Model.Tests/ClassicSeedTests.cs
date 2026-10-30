using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Launch;
using DSCollection.Launcher.Model.Launch.Classic;

namespace DSCollection.Launcher.Model.Tests;

/// <summary>
/// Classic's first DSR/DS2 save is the save from before the launcher's first write (the oldest backup), not a copy of the
/// live save, which holds the launcher-written character (audit round 6b). No backup: a plain copy.
/// </summary>
public sealed class ClassicSeedTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("dsc-classic-seed-").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    [Fact]
    public void Classic_starts_from_the_save_before_the_launchers_first_write()
    {
        string launcher = Path.Combine(_dir, "launcher");
        string save = Path.Combine(_dir, "nbgi", "DRAKS0005.sl2");
        Directory.CreateDirectory(Path.GetDirectoryName(save)!);
        File.WriteAllText(save, "own characters + launcher slot");
        string backups = SaveBackups.DirectoryFor(launcher, Game.Dsr);
        var t = new DateTime(2026, 10, 29, 20, 0, 0, DateTimeKind.Utc);
        string first = SaveBackups.Create(backups, save, "own characters only"u8.ToArray(), t, keep: 3);
        SaveBackups.Create(backups, save, "after a write"u8.ToArray(), t.AddHours(1), keep: 3);
        var settings = new LauncherSettings { SteamRoot = Path.Combine(_dir, "steam") };

        var entry = Assert.Single(ClassicFiles.For(Game.Dsr, settings, save, launcher));
        Assert.Equal(ClassicSeed.FromFile, entry.Seed);
        Assert.Equal(first, Assert.Single(entry.SeedFrom!));

        var sw = new ProfileSwitch(Path.Combine(_dir, "profiles"), _ => false);
        Assert.True(sw.ToClassic(Game.Dsr, [entry]).Ok);
        Assert.Equal("own characters only", File.ReadAllText(save));
        Assert.True(sw.ToCollection(Game.Dsr).Ok);
        Assert.Equal("own characters + launcher slot", File.ReadAllText(save));

        var guide = PlayModeGuide.For(Game.Dsr, [entry], save, new ProfileSwitch(Path.Combine(_dir, "profiles2"), _ => false));
        Assert.Contains(guide.Files, f => f.InClassic.Contains("before the launcher first wrote it", StringComparison.Ordinal));

        // Another file's backup is not this save's; no backup at all: a plain copy.
        Assert.Equal(ClassicSeed.CopyOfLive, Assert.Single(ClassicFiles.For(Game.Ds2, settings, Path.Combine(_dir, "ds2", "DS2SOFS0000.sl2"), launcher)).Seed);
        Directory.Delete(backups, true);
        Assert.Equal(ClassicSeed.CopyOfLive, Assert.Single(ClassicFiles.For(Game.Dsr, settings, save, launcher)).Seed);
    }
}
