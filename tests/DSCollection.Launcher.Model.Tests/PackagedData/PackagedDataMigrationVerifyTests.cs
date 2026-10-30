using System.Security.Cryptography;
using System.Text.Json.Nodes;
using DSCollection.Core.Common;
using DSCollection.Launcher.Model.Launch;

namespace DSCollection.Launcher.Model.Tests.PackagedData;

/// <summary>
/// Defects found by the adversarial check of the packaged-data migration (docs/research/packaged-appdata.md section 7).
/// Each test failed before its fix.
/// </summary>
public sealed class PackagedDataMigrationVerifyTests : IDisposable
{
    const string Family = "Claude_pzs8sxrjxfjjc";
    readonly string _dir = Directory.CreateTempSubdirectory("dsc-packaged-verify-").FullName;
    string LocalAppData => Path.Combine(_dir, "AppData", "Local");
    string Real => Path.Combine(LocalAppData, "DSCollection");
    string Source => AppDataPaths.PackagedCopyOf(LocalAppData, Family);
    static readonly DateTime T0 = new(2026, 10, 30, 6, 0, 0, DateTimeKind.Utc);
    readonly HashSet<string> _existing = new(StringComparer.OrdinalIgnoreCase);

    readonly List<string> _links = [];

    public void Dispose()
    {
        foreach (var link in _links) Directory.Delete(link); // removes the link only, never what it points at
        Directory.Delete(_dir, true);
    }

    void Put(string root, string rel, string text, DateTime? utc = null)
    {
        string p = Path.Combine(root, rel.Replace('\\', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllText(p, text);
        File.SetLastWriteTimeUtc(p, utc ?? T0);
    }

    bool Has(string root, string rel) => File.Exists(Path.Combine(root, rel.Replace('\\', Path.DirectorySeparatorChar)));

    PackagedDataMigration Migration(PackageContext? package = null, IReadOnlySet<string>? injectors = null) => new(new()
    {
        RealRoot = Real,
        LocalAppData = LocalAppData,
        Package = package ?? PackageContext.Unpackaged("test"),
        KnownDs3osInjectors = injectors ?? new HashSet<string>(),
        PathExists = _existing.Contains,
        UtcNow = () => T0.AddHours(1),
    });

    [Fact]
    public void A_backup_name_with_an_impossible_date_does_not_stop_the_launcher_start()
    {
        Put(Source, @"maps\ds3\atlas.json", "{}");
        Put(Source, @"backups\ds2\20261399-996060-1234567_DS2SOFS0000.sl2", "save");

        var r = Assert.Single(Migration().Run()); // threw FormatException out of Run before the fix

        Assert.True(r.Ran);
        Assert.Contains(r.Archived, a => a.RelativePath.EndsWith("DS2SOFS0000.sl2", StringComparison.Ordinal));
        Assert.True(Has(Real, @"maps\ds3\atlas.json"));
    }

    [Fact]
    public void RunOne_in_a_packaged_process_writes_nothing()
    {
        Put(Source, @"maps\ds3\atlas.json", "{}");
        var packaged = new PackageContext(true, "Claude_1.0.0.0_x64__pzs8sxrjxfjjc", Family, null, "test");

        var r = Migration(package: packaged).RunOne(Source); // the public entry point skipped the packaged guard

        Assert.False(r.Ran);
        Assert.Contains("app package", r.NotRunReason);
        Assert.False(Directory.Exists(Real));
    }

    [Fact]
    public void Settings_that_decide_how_a_game_starts_or_what_goes_into_it_stay_behind()
    {
        string tool = @"C:\Modding\scratch\modmount\fake-launcher.exe";
        string dll = @"C:\Modding\scratch\autoboot-selftest\dscboot.dll";
        string pkg = @"C:\Modding\scratch\modmount\ds3-test-package";
        _existing.UnionWith([tool, dll, pkg, @"C:\Modding\GearPort\out"]);
        Put(Source, "launcher.json", $$"""
            {
              "Games": {
                "Ds3": { "LaunchProgram": {{JsonValue.Create(tool).ToJsonString()}}, "LaunchArguments": "launch -p test.me3", "ClassicExtraFiles": [ "..\\..\\Steam\\steam.exe" ] },
                "Ds2": { "LaunchArguments": "-orphan" }
              },
              "BootDll": {{JsonValue.Create(dll).ToJsonString()}},
              "Ds3Packages": [ {{JsonValue.Create(pkg).ToJsonString()}} ],
              "ModSources": { "Dsr": {{JsonValue.Create(pkg).ToJsonString()}} },
              "Me3Exe": {{JsonValue.Create(tool).ToJsonString()}},
              "GearPortOut": "C:\\Modding\\GearPort\\out"
            }
            """);

        var r = Assert.Single(Migration().Run());

        var json = JsonNode.Parse(File.ReadAllText(Path.Combine(Real, "launcher.json")))!.AsObject();
        Assert.Equal(@"C:\Modding\GearPort\out", (string?)json["GearPortOut"]); // a place on this PC still goes
        foreach (var name in new[] { "BootDll", "Ds3Packages", "ModSources", "Me3Exe" }) Assert.Null(json[name]);
        Assert.Null(json["Games"]); // nothing per game was carried
        foreach (var label in new[] { "Games.Ds3.LaunchProgram", "Games.Ds3.LaunchArguments", "Games.Ds3.ClassicExtraFiles", "Games.Ds2.LaunchArguments", "BootDll", "Ds3Packages", "ModSources", "Me3Exe" })
            Assert.Contains(r.SettingsLeft, s => s.StartsWith(label + ":", StringComparison.Ordinal) && s.Contains("test run"));
    }

    [Fact]
    public void A_save_backup_whose_name_has_bak_is_still_archived()
    {
        Put(Source, @"backups\ds3\20261030-060817-3874594_DS30000.sl2.bak", "the game's own .bak");

        var r = Assert.Single(Migration().Run());

        Assert.Contains(r.Archived, a => a.RelativePath == @"backups\ds3\20261030-060817-3874594_DS30000.sl2.bak");
        Assert.True(Has(Path.Combine(Real, "archive", "packaged-app", Family), @"backups\ds3\20261030-060817-3874594_DS30000.sl2.bak"));
    }

    [SymlinkFact]
    public void Links_in_the_packaged_folder_are_never_followed()
    {
        Put(Source, @"maps\ds3\atlas.json", "{}");
        string outside = Path.Combine(_dir, "outside");
        Put(outside, "secret.png", "not ours");
        try
        {
            _links.Add(Directory.CreateSymbolicLink(Path.Combine(Source, "maps", "loop"), Path.Combine(Source, "maps")).FullName);
            _links.Add(Directory.CreateSymbolicLink(Path.Combine(Source, "icons"), outside).FullName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return; // Windows without the symlink right: nothing to check here
        }

        var r = Assert.Single(Migration().Run()); // followed the loop and copied maps\loop\loop\... before the fix

        Assert.Empty(r.Warnings);
        Assert.True(Has(Real, @"maps\ds3\atlas.json"));
        Assert.False(Directory.Exists(Path.Combine(Real, "maps", "loop")));
        Assert.False(Directory.Exists(Path.Combine(Real, "icons")));
        Assert.Contains(r.Skipped, s => s.Reason.Contains("link"));
    }

    [Fact]
    public void A_known_injector_hash_matches_in_any_case()
    {
        Put(Source, @"ds3os\Injector.dll", "injector bytes");
        string sha = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(Source, "ds3os", "Injector.dll")))); // upper case

        var r = Assert.Single(Migration(injectors: new HashSet<string> { sha }).Run());

        Assert.True(Has(Real, @"ds3os\Injector.dll"));
        Assert.Contains(r.Copied, c => c.Class == "ds3os");
    }
}
