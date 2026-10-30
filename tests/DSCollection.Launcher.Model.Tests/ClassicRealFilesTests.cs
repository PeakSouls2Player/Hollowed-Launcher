using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Launch.Classic;
using Xunit.Abstractions;

namespace DSCollection.Launcher.Model.Tests;

/// <summary>
/// Classic mode against copies of the real files on this PC (set DSC_REAL_FILES=1): the entries ClassicFiles picks from
/// launcher.json and the installs, then a full Classic round trip on copies in a temp folder. Only reads the real files.
/// </summary>
public sealed class ClassicRealFilesTests(ITestOutputHelper output) : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("dsc-classic-real-").FullName;

    public void Dispose() => Directory.Delete(_dir, true);

    public sealed class RealFilesFact : FactAttribute
    {
        public RealFilesFact()
        {
            if (Environment.GetEnvironmentVariable("DSC_REAL_FILES") != "1") Skip = "set DSC_REAL_FILES=1 to run against copies of this PC's real files";
        }
    }

    [RealFilesFact]
    public void Round_trip_on_copies_of_the_real_files()
    {
        var settings = LauncherSettings.Load();
        var sw = new ProfileSwitch(Path.Combine(_dir, "profiles"), _ => false);
        foreach (var info in GameInfo.All)
        {
            var game = info.Game;
            string? collectionSave = ClassicFiles.CollectionSaveOf(game, settings);
            var real = ClassicFiles.For(game, settings, collectionSave);
            output.WriteLine($"== {info.Short}: Collection save {collectionSave ?? "(none)"}");

            // Each entry and its seeds, copied into the sandbox under the same relative names.
            string box = Path.Combine(_dir, info.Short);
            string Map(string p) => Path.Combine(box, "f" + Math.Abs(StringComparer.OrdinalIgnoreCase.GetHashCode(p)) + "_" + Path.GetFileName(p));
            var entries = new List<ClassicEntry>();
            var original = new Dictionary<string, byte[]?>();
            foreach (var e in real)
            {
                string? seed = e.SeedFrom?.FirstOrDefault(File.Exists);
                output.WriteLine($"  {e.Id}: {(File.Exists(e.LivePath) ? "present" : "absent")} at {e.LivePath}; Classic {e.Seed}{(e.Seed == ClassicSeed.FromFile ? " from " + (seed ?? "NOTHING FOUND") : "")}");
                Directory.CreateDirectory(box);
                string live = Map(e.LivePath);
                if (File.Exists(e.LivePath)) File.Copy(e.LivePath, live);
                original[e.Id] = File.Exists(live) ? File.ReadAllBytes(live) : null;
                var seeds = e.SeedFrom?.Select(s => { string m = Map(s); if (File.Exists(s)) File.Copy(s, m); return m; }).ToList();
                entries.Add(e with { LivePath = live, SeedFrom = seeds });
            }

            var r = sw.ToClassic(game, entries);
            output.WriteLine($"  to Classic: {r.Message}");
            Assert.True(r.Ok, r.Message);
            foreach (var e in entries)
            {
                if (e.Seed == ClassicSeed.Absent) Assert.False(File.Exists(e.LivePath), e.Id);
                if (e.Seed == ClassicSeed.CopyOfLive) Assert.Equal(original[e.Id], File.ReadAllBytes(e.LivePath));
                if (e.Seed == ClassicSeed.FromFile && original[e.Id] != null)
                    Assert.Equal(File.ReadAllBytes(e.SeedFrom!.First(File.Exists)), File.ReadAllBytes(e.LivePath));
            }

            // Play: the Classic save changes.
            var save = entries.FirstOrDefault(e => e.Seed == ClassicSeed.CopyOfLive);
            if (save != null) File.AppendAllText(save.LivePath, "played");

            r = sw.ToCollection(game);
            output.WriteLine($"  back to Collection: {r.Message}");
            Assert.True(r.Ok, r.Message);
            foreach (var e in entries)
            {
                if (original[e.Id] == null) Assert.False(File.Exists(e.LivePath), e.Id);
                else Assert.Equal(original[e.Id], File.ReadAllBytes(e.LivePath));
            }
            if (save != null)
                Assert.EndsWith("played", File.ReadAllText(sw.ClassicPath(game, save.Id)!));
        }
    }
}
