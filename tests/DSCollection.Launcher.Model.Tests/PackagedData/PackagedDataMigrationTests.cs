using System.Security.Cryptography;
using System.Text.Json.Nodes;
using DSCollection.Core.Common;
using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Launch;

namespace DSCollection.Launcher.Model.Tests.PackagedData;

/// <summary>
/// The packaged-app folder migration on fake folders laid out like Michael's PC on 2026-10-30
/// (docs/research/packaged-appdata.md): LocalAppData\Packages\Claude_pzs8sxrjxfjjc\LocalCache\Local\DSCollection holds
/// what tool runs wrote, LocalAppData\DSCollection is the real launcher folder.
/// </summary>
public sealed class PackagedDataMigrationTests : IDisposable
{
    const string Family = "Claude_pzs8sxrjxfjjc";
    readonly string _dir = Directory.CreateTempSubdirectory("dsc-packaged-").FullName;
    string LocalAppData => Path.Combine(_dir, "AppData", "Local");
    string Real => Path.Combine(LocalAppData, "DSCollection");
    string Source => AppDataPaths.PackagedCopyOf(LocalAppData, Family);
    static readonly DateTime T0 = new(2026, 10, 30, 6, 0, 0, DateTimeKind.Utc);
    readonly HashSet<string> _existing = new(StringComparer.OrdinalIgnoreCase);

    public void Dispose() => Directory.Delete(_dir, true);

    void Put(string root, string rel, string text, DateTime? utc = null)
    {
        string p = Path.Combine(root, rel.Replace('\\', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllText(p, text);
        File.SetLastWriteTimeUtc(p, utc ?? T0);
    }

    string Read(string root, string rel) => File.ReadAllText(Path.Combine(root, rel.Replace('\\', Path.DirectorySeparatorChar)));
    bool Has(string root, string rel) => File.Exists(Path.Combine(root, rel.Replace('\\', Path.DirectorySeparatorChar)));

    /// <summary>The packaged folder as observed (one or two files per class).</summary>
    void SeedPackaged()
    {
        Put(Source, @"wiki\fandom\pages.jsonl.gz", "fandom pages");
        Put(Source, @"wiki\fandom\redirects.tsv", "a\tb");
        Put(Source, @"wiki\fandom\source.json", "{}");
        Put(Source, @"wiki\fandom\images\a.png", "png");
        Put(Source, @"wiki\ds2wikigg\pages.jsonl.gz", "ds2 pages");
        Put(Source, @"wiki\ds2wikigg\pending.jsonl", "half an import");
        Put(Source, @"maps\ds3\atlas.json", "{\"atlas\":1}");
        Put(Source, @"maps\ds3\floor-0.png", "floor");
        Put(Source, @"icons\v1\a19500000.png", "icon");
        Put(Source, @"themes\README.txt", "themes");
        Put(Source, @"themes\ds3\boxart.png", "art");
        Put(Source, @"hubs\bounds.tsv", "bounds");
        Put(Source, @"ds3os\Injector.dll", "injector bytes");
        Put(Source, "launcher.json", """
            {
              "Games": {
                "Dsr": { "SavePath": "C:\\Users\\player\\OneDrive\\Documents\\NBGI\\DARK SOULS REMASTERED\\12345678\\DRAKS0005.sl2", "Slot": 4 },
                "Ds2": { "SavePath": "C:\\Users\\player\\AppData\\Roaming\\DarkSoulsII\\0110000100bc614e\\DS2SOFS0000.sl2", "Slot": 2, "InstallDir": "D:\\Games\\DS2" },
                "Ds3": { "Slot": 2, "InstallDir": "D:\\Gone\\DS3", "LaunchArguments": "-x" }
              },
              "PlayMode": "Collection",
              "ShownGame": "Dsr",
              "Difficulty": "Hard",
              "SteamRoot": "C:\\Program Files (x86)\\Steam",
              "GearPortOut": "C:\\Modding\\GearPort\\out",
              "Ds3DataDirs": [ "C:\\Modding\\BonfireCollection\\data\\ds3-build", "C:\\Gone" ]
            }
            """);
        _existing.UnionWith([@"D:\Games\DS2", @"C:\Modding\GearPort\out", @"C:\Modding\BonfireCollection\data\ds3-build"]);
        // Test-only state: none of it may reach the real folder.
        Put(Source, "character.json", "{\"name\":\"ACHILLES\"}");
        Put(Source, "sync-ds2.json", """
            { "format": "dscollection-save-sync", "game": "Ds2",
              "savePath": "C:\\Users\\player\\AppData\\Roaming\\DarkSoulsII\\0110000100bc614e\\DS2SOFS0000.sl2", "slot": 2,
              "characterName": "ACHILLES", "writtenUtc": "2026-10-30T03:34:24.0328242Z",
              "backupPath": "C:\\Users\\player\\AppData\\Local\\DSCollection\\backups\\ds2\\20261030-033423-9046587_DS2SOFS0000.sl2" }
            """);
        Put(Source, "pending-loadout-ds3.json", "{}");
        Put(Source, "journey.json", "{}");
        Put(Source, "planner-draft.json", "{}");
        Put(Source, "ui.json", "{}");
        Put(Source, "ui.json.bak-shots2", "{}");
        Put(Source, @"difficulty\ds3.json", "{}");
        Put(Source, @"autoboot\dscboot.ini", "selftest = 1");
        Put(Source, @"autoboot\dscboot-abc.dll", "dll");
        Put(Source, @"templates\ds2\slot-template.json", "{}");
        Put(Source, @"profiles\ds2\classic\x", "x");
        Put(Source, "mystery.dat", "?");
        Put(Source, @"backups\ds2\20261030-033423-9046587_DS2SOFS0000.sl2", "the real DS2 save before the test write");
        Put(Source, @"backups\ds2\20261030-033423-9046587_DS2SOFS0000.sl2.state\reason.txt", "Before launching Dark Souls II");
        Put(Source, @"backups\character\character-20261030-060817-5519407-r1.json", "{}");
    }

    PackagedDataMigration Migration(bool dryRun = false, PackageContext? package = null, IReadOnlySet<string>? injectors = null, bool force = false) => new(new()
    {
        RealRoot = Real,
        LocalAppData = LocalAppData,
        Package = package ?? PackageContext.Unpackaged("test"),
        DryRun = dryRun,
        Force = force,
        KnownDs3osInjectors = injectors ?? new HashSet<string>(),
        PathExists = _existing.Contains,
        UtcNow = () => T0.AddHours(1),
    });

    Dictionary<string, string> HashTree(string root) =>
        Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .ToDictionary(f => Path.GetRelativePath(root, f), f => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(f))) + File.GetLastWriteTimeUtc(f).Ticks);

    [Fact]
    public void Copies_the_caches_into_an_empty_real_folder_and_leaves_test_state_and_the_source_alone()
    {
        SeedPackaged();
        var before = HashTree(Source);

        var r = Assert.Single(Migration().Run());

        Assert.True(r.Ran);
        Assert.Empty(r.Warnings);
        Assert.Equal(Family, r.PackageFamily);
        foreach (var rel in new[] { @"wiki\fandom\pages.jsonl.gz", @"wiki\fandom\images\a.png", @"wiki\ds2wikigg\pages.jsonl.gz", @"maps\ds3\atlas.json",
                     @"maps\ds3\floor-0.png", @"icons\v1\a19500000.png", @"themes\README.txt", @"themes\ds3\boxart.png", @"hubs\bounds.tsv" })
        {
            Assert.True(Has(Real, rel), rel);
            Assert.Equal(Read(Source, rel), Read(Real, rel));
            Assert.Equal(T0, File.GetLastWriteTimeUtc(Path.Combine(Real, rel.Replace('\\', Path.DirectorySeparatorChar)))); // source time kept
        }
        foreach (var rel in new[] { "character.json", "sync-ds2.json", "pending-loadout-ds3.json", "journey.json", "planner-draft.json", "ui.json",
                     "ui.json.bak-shots2", @"difficulty\ds3.json", @"autoboot\dscboot.ini", @"autoboot\dscboot-abc.dll", @"templates\ds2\slot-template.json",
                     @"profiles\ds2\classic\x", "mystery.dat", @"wiki\ds2wikigg\pending.jsonl", @"ds3os\Injector.dll", @"backups\ds2\20261030-033423-9046587_DS2SOFS0000.sl2" })
            Assert.False(Has(Real, rel), rel);
        Assert.Contains(r.Skipped, s => s.What == "autoboot\\" && s.Files == 2);
        Assert.Contains(r.Skipped, s => s.What == "mystery.dat" && s.Reason.Contains("allowlist"));
        Assert.Contains(r.Skipped, s => s.What == "character.json" && s.Reason.Contains("master character"));
        Assert.Contains(r.Skipped, s => s.What == @"ds3os\" && s.Reason.Contains("not verified"));
        Assert.Equal(before, HashTree(Source)); // copy only
        Assert.DoesNotContain(Directory.EnumerateFiles(Real, "*", SearchOption.AllDirectories), f => f.EndsWith(".tmp", StringComparison.Ordinal));
        Assert.True(Has(Real, PackagedDataMigration.MarkerFile));
    }

    [Fact]
    public void Never_replaces_a_newer_real_file_and_replaces_an_older_different_one()
    {
        SeedPackaged();
        Put(Real, @"hubs\bounds.tsv", "newer bounds here", T0.AddMinutes(5));
        Put(Real, @"icons\v1\a19500000.png", "older icon", T0.AddMinutes(-5));
        Put(Real, @"themes\README.txt", "themes", T0.AddMinutes(-5)); // older but the same bytes

        var r = Assert.Single(Migration().Run());

        Assert.Equal("newer bounds here", Read(Real, @"hubs\bounds.tsv"));
        Assert.Equal("icon", Read(Real, @"icons\v1\a19500000.png"));
        Assert.Contains(r.Copied, c => c.RelativePath == @"icons\v1\a19500000.png" && c.ReplacedOlder);
        Assert.DoesNotContain(r.Copied, c => c.RelativePath is @"hubs\bounds.tsv" or @"themes\README.txt");
        Assert.Contains(r.Skipped, s => s.What == @"hubs\" && s.Reason.Contains("newer"));
        Assert.Contains(r.Skipped, s => s.What == @"themes\" && s.Reason.Contains("same file"));
        Assert.Equal(T0.AddMinutes(-5), File.GetLastWriteTimeUtc(Path.Combine(Real, "themes", "README.txt")));
    }

    [Fact]
    public void A_wiki_goes_as_a_whole_only_when_its_download_is_newer()
    {
        SeedPackaged();
        Put(Real, @"wiki\fandom\pages.jsonl.gz", "our newer fandom", T0.AddDays(1));
        Put(Real, @"wiki\fandom\redirects.tsv", "our old redirects", T0.AddDays(-1));

        var r = Assert.Single(Migration().Run());

        Assert.Equal("our newer fandom", Read(Real, @"wiki\fandom\pages.jsonl.gz"));
        Assert.Equal("our old redirects", Read(Real, @"wiki\fandom\redirects.tsv")); // not mixed into our newer copy
        Assert.False(Has(Real, @"wiki\fandom\images\a.png"));
        Assert.Contains(r.Skipped, s => s.What == @"wiki\fandom\" && s.Files == 4);
        Assert.True(Has(Real, @"wiki\ds2wikigg\pages.jsonl.gz"));
        Assert.Contains(r.Skipped, s => s.What == @"wiki\ds2wikigg\" && s.Reason.Contains("unfinished"));
    }

    [Fact]
    public void A_new_launcher_json_gets_only_machine_settings_that_exist_on_this_pc()
    {
        SeedPackaged();

        var r = Assert.Single(Migration().Run());

        var json = JsonNode.Parse(Read(Real, "launcher.json"))!.AsObject();
        Assert.Equal(@"C:\Modding\GearPort\out", (string?)json["GearPortOut"]);
        Assert.Equal([@"C:\Modding\BonfireCollection\data\ds3-build"], json["Ds3DataDirs"]!.AsArray().Select(n => (string?)n));
        Assert.Equal(@"D:\Games\DS2", (string?)json["Games"]!["Ds2"]!["InstallDir"]);
        Assert.Null(json["Games"]!["Ds3"]); // InstallDir D:\Gone\DS3 does not exist; LaunchArguments is a launch choice (stays behind)
        Assert.Contains(r.SettingsLeft, s => s.StartsWith("Games.Ds3.LaunchArguments: decides how a game starts", StringComparison.Ordinal));
        foreach (var name in new[] { "PlayMode", "ShownGame", "Difficulty", "SteamRoot" }) Assert.Null(json[name]); // SteamRoot: the default
        foreach (var g in json["Games"]!.AsObject()) { Assert.Null(g.Value!["Slot"]); Assert.Null(g.Value!["SavePath"]); }
        Assert.Contains(r.SettingsLeft, s => s.StartsWith("Games.Ds2.Slot", StringComparison.Ordinal));
        Assert.Contains(r.SettingsLeft, s => s.StartsWith("Difficulty", StringComparison.Ordinal));
        Assert.Contains(r.SettingsLeft, s => s.StartsWith("Games.Ds3.InstallDir: the path does not exist", StringComparison.Ordinal));

        var loaded = LauncherSettings.Load(Path.Combine(Real, "launcher.json"));
        Assert.Equal(Launch.Classic.PlayMode.Collection, loaded.PlayMode);
        Assert.Equal(Game.Ds3, loaded.ShownGame);
        Assert.Null(loaded.For(Game.Ds2).Slot);
        Assert.Equal(@"D:\Games\DS2", loaded.For(Game.Ds2).InstallDir);
    }

    [Fact]
    public void An_older_real_launcher_json_only_gets_what_it_leaves_unset_and_is_kept_first()
    {
        SeedPackaged();
        Put(Real, "launcher.json", """{ "Games": { "Ds2": { "Slot": 1, "InstallDir": "E:\\Mine\\DS2" } }, "ShownGame": "Ds2", "Unknown": 7 }""", T0.AddHours(-2));

        var r = Assert.Single(Migration().Run());

        var json = JsonNode.Parse(Read(Real, "launcher.json"))!.AsObject();
        Assert.Equal(@"E:\Mine\DS2", (string?)json["Games"]!["Ds2"]!["InstallDir"]); // ours wins
        Assert.Equal(1, (int)json["Games"]!["Ds2"]!["Slot"]!);
        Assert.Equal("Ds2", (string?)json["ShownGame"]);
        Assert.Equal(7, (int)json["Unknown"]!);
        Assert.Equal(@"C:\Modding\GearPort\out", (string?)json["GearPortOut"]);
        Assert.Contains("Games.Ds2.InstallDir: already set here", r.SettingsLeft);
        string kept = Assert.Single(Directory.GetFiles(Path.Combine(Real, "archive", "packaged-app", Family), "launcher.json.before-migration-*"));
        Assert.Contains("E:\\\\Mine", File.ReadAllText(kept));
    }

    [Fact]
    public void A_newer_real_launcher_json_is_not_touched()
    {
        SeedPackaged();
        Put(Real, "launcher.json", "{}", T0.AddHours(2));

        var r = Assert.Single(Migration().Run());

        Assert.Equal("{}", Read(Real, "launcher.json"));
        Assert.Empty(r.SettingsFilled);
        Assert.Contains(r.SettingsLeft, s => s.Contains("newer"));
    }

    [Fact]
    public void Backups_are_archived_as_evidence_not_as_restore_points_and_reported()
    {
        SeedPackaged();

        var r = Assert.Single(Migration().Run());

        string archived = Path.Combine(Real, "archive", "packaged-app", Family, "backups", "ds2", "20261030-033423-9046587_DS2SOFS0000.sl2");
        Assert.Equal("the real DS2 save before the test write", File.ReadAllText(archived));
        Assert.True(File.Exists(Path.Combine(Path.GetDirectoryName(archived)!, "20261030-033423-9046587_DS2SOFS0000.sl2.state", "reason.txt")));
        Assert.Equal(3, r.Archived.Count);
        Assert.Empty(SaveBackups.List(SaveBackups.DirectoryFor(Real, Game.Ds2)));
        Assert.Empty(new RestorePoints(new CharacterStore(Real)).List());
        Assert.Contains(r.Notices, n => n.Contains("Dark Souls II: Scholar of the First Sin save DS2SOFS0000.sl2 from 2026-10-30 03:34 UTC") && n.Contains(archived) && n.Contains("Before launching"));
        Assert.Contains(r.Notices, n => n.Contains("wrote ACHILLES into slot 2") && n.Contains(archived));
    }

    [Fact]
    public void Runs_once_per_source_change()
    {
        SeedPackaged();
        Assert.True(Assert.Single(Migration().Run()).Ran);

        var again = Assert.Single(Migration().Run());
        Assert.False(again.Ran);
        Assert.Contains("already migrated", again.NotRunReason);

        // Test-only churn does not count as a change.
        Put(Source, @"autoboot\dscboot.log", "more log", T0.AddHours(3));
        Assert.False(Assert.Single(Migration().Run()).Ran);

        Put(Source, @"maps\ds3\atlas.json", "{\"atlas\":2}", T0.AddHours(3));
        var changed = Assert.Single(Migration().Run());
        Assert.True(changed.Ran);
        Assert.Equal(@"maps\ds3\atlas.json", Assert.Single(changed.Copied).RelativePath);
        Assert.Empty(changed.Archived); // already archived, same bytes
        Assert.Single(PackagedDataMigration.History(Real)); // one record per source
    }

    [Fact]
    public void A_failed_copy_is_tried_again_at_the_next_start()
    {
        SeedPackaged();
        Directory.CreateDirectory(Path.Combine(Real, "hubs", "bounds.tsv")); // a folder in the way

        var r = Assert.Single(Migration().Run());
        Assert.Contains(r.Warnings, w => w.Contains("bounds.tsv"));

        Directory.Delete(Path.Combine(Real, "hubs", "bounds.tsv"));
        var retry = Assert.Single(Migration().Run());
        Assert.True(retry.Ran);
        Assert.Equal(@"hubs\bounds.tsv", Assert.Single(retry.Copied).RelativePath);
    }

    [Fact]
    public void A_packaged_process_never_migrates_and_a_dry_run_writes_nothing()
    {
        SeedPackaged();
        var packaged = new PackageContext(true, "Claude_1.0.0.0_x64__pzs8sxrjxfjjc", Family, Path.Combine(LocalAppData, "Packages", Family, "LocalCache", "Local"), "test");

        var p = Assert.Single(Migration(package: packaged).Run());
        Assert.False(p.Ran);
        Assert.Contains("app package", p.NotRunReason);
        Assert.False(Directory.Exists(Real));

        var dry = Assert.Single(Migration(dryRun: true).Run());
        Assert.True(dry.Ran);
        Assert.NotEmpty(dry.Copied);
        Assert.NotEmpty(dry.SettingsFilled);
        Assert.Contains(dry.Notices, n => n.Contains("would be kept"));
        Assert.False(Directory.Exists(Real));
        Assert.Contains(dry.Summary(), l => l.Contains("would copy"));
    }

    [Fact]
    public void The_ds3os_injector_is_copied_only_when_its_hash_is_a_known_release()
    {
        SeedPackaged();
        string sha = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(Path.Combine(Source, "ds3os", "Injector.dll"))));

        var r = Assert.Single(Migration(injectors: new HashSet<string> { sha }).Run());

        Assert.Contains(r.Copied, c => c.Class == "ds3os" && c.Sha256 == sha);
        Assert.True(Has(Real, @"ds3os\Injector.dll"));
    }

    [Fact]
    public void Only_Claude_package_folders_are_searched()
    {
        SeedPackaged();
        Put(AppDataPaths.PackagedCopyOf(LocalAppData, "SomeOtherApp_abc"), "launcher.json", "{}");
        Directory.CreateDirectory(Path.Combine(LocalAppData, "Packages", "Claude_other", "LocalCache", "Local")); // no DSCollection

        var found = AppDataPaths.FindPackagedCopies(LocalAppData);

        Assert.Equal([Source], found);
        Assert.Equal(Family, AppDataPaths.FamilyOfPackagedCopy(found[0]));
        Assert.Null(AppDataPaths.FamilyOfPackagedCopy(Real));
        Assert.Empty(AppDataPaths.FindPackagedCopies(Path.Combine(_dir, "nowhere")));
    }
}
