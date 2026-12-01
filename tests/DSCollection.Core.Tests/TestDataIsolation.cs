using System.Runtime.CompilerServices;
using DSCollection.Core.Common;
using DSCollection.Core.Difficulty;
using DSCollection.Core.Games;
using DSCollection.Core.Launch;
using DSCollection.Core.Lore;
using DSCollection.Core.Model;
using DSCollection.Core.Planner;
using DSCollection.Core.Wiki;

namespace DSCollection.Core.Tests;

/// <summary>
/// Runs before any test of this assembly: the launcher folder (<see cref="AppDataPaths.Root"/>, DSC_DATA_DIR) becomes a
/// fresh temp folder for this run, so no test can resolve the real %LocalAppData%\DSCollection. Off Windows, HOME and
/// the XDG folders (what .NET's SpecialFolder reads there: LocalApplicationData, ApplicationData, MyDocuments) move
/// into the same run folder. On Windows the Known Folders cannot be moved from inside the process, so a test that
/// asks for the real %APPDATA% or Documents still gets them (docs/research/packaged-appdata.md, section 8).
/// The run folder is deleted when the process exits.
/// </summary>
internal static class TestDataIsolation
{
    /// <summary>tmp/dsc-tests/&lt;assembly&gt;-&lt;pid&gt;-&lt;random&gt;: everything this run may write as "user data".</summary>
    public static string RunFolder { get; private set; } = "";

    /// <summary>The DSC_DATA_DIR of this run (RunFolder/data).</summary>
    public static string DataDirectory { get; private set; } = "";

    /// <summary>
    /// The user folders as they were before this initializer moved HOME and XDG_* (off Windows) - the folders a real
    /// launcher on this machine would use. On Windows they are the real Known Folders, unchanged. Not verified to exist.
    /// </summary>
    public static IReadOnlyList<string> OriginalUserFolders { get; private set; } = [];

    static bool InRepo(string start)
    {
        for (var dir = new DirectoryInfo(start); dir != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "DSCollection.slnx"))) return true;
        return false;
    }

    static string SourceFolder([CallerFilePath] string path = "") => Path.GetDirectoryName(path)!;

#pragma warning disable CA2255 // a test assembly is exactly where a module initializer belongs
    [ModuleInitializer]
#pragma warning restore CA2255
    internal static void Initialize()
    {
        OriginalUserFolders = new[]
            {
                Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolder.ApplicationData,
                Environment.SpecialFolder.MyDocuments, Environment.SpecialFolder.UserProfile,
            }
            .Select(f => Environment.GetFolderPath(f, Environment.SpecialFolderOption.DoNotVerify))
            .Where(f => f.Length > 0).ToArray();
        RunFolder = Path.Combine(Path.GetTempPath(), "dsc-tests",
            $"core-{Environment.ProcessId}-{Guid.NewGuid().ToString("N")[..8]}");
        DataDirectory = Path.Combine(RunFolder, "data");
        Directory.CreateDirectory(DataDirectory);
        // Every temp file and folder a test makes (Path.GetTempPath(): save copies, dsc-dsrw-*, dsc-ds3w-*, servers ...) goes
        // into the run folder too, so it is deleted with it: they were left in the system temp folder (16.7 GB of dsc-*
        // folders on Michael's PC, 2026-11-10). GetTempPath reads TMP/TEMP (Windows) and TMPDIR (elsewhere) on every call.
        foreach (string v in new[] { "TMP", "TEMP", "TMPDIR" }) Environment.SetEnvironmentVariable(v, RunFolder);
        Environment.SetEnvironmentVariable(AppDataPaths.OverrideVariable, DataDirectory);
        Environment.SetEnvironmentVariable("DSC_TEST_HOST", "1");
        // The data lookups (DataFiles/RepoPaths/ItemCatalog FindUp) start at the test dll and the working directory. Built with
        // --artifacts-path outside the repo, neither is inside the repo (no DSCollection.slnx above it) (129 Core + 114 Model failures, 2026-11-07): start
        // them from this project's own folder in the repo instead.
        if (!InRepo(AppContext.BaseDirectory) && !InRepo(Directory.GetCurrentDirectory()))
        {
            Directory.SetCurrentDirectory(SourceFolder());
            // WebApplicationFactory reads MvcTestingAppManifest.json from the working directory: name the server's content root.
            Environment.SetEnvironmentVariable("ASPNETCORE_TEST_CONTENTROOT_DSCOLLECTION_SERVER",
                Path.GetFullPath(Path.Combine(SourceFolder(), "..", "..", "src", "DSCollection.Server")));
        }
        // No test may start a game, me3 or a co-op launcher for real (LaunchGuard: steam:// and anything outside temp).
        Environment.SetEnvironmentVariable(DSCollection.Core.Launch.LaunchGuard.Variable, "1");
        if (!OperatingSystem.IsWindows())
        {
            string home = Path.Combine(RunFolder, "home");
            Set("XDG_DATA_HOME", Path.Combine(home, ".local", "share"));   // SpecialFolder.LocalApplicationData
            Set("XDG_CONFIG_HOME", Path.Combine(home, ".config"));         // SpecialFolder.ApplicationData (saves' %APPDATA%)
            Set("XDG_CACHE_HOME", Path.Combine(home, ".cache"));
            Set("XDG_STATE_HOME", Path.Combine(home, ".local", "state"));
            Set("HOME", home);                                              // UserProfile, MyDocuments (HOME/Documents)
            Directory.CreateDirectory(Path.Combine(home, "Documents"));
        }
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Delete(RunFolder);
        SweepStaleRuns(Path.GetDirectoryName(RunFolder)!);
    }

    /// <summary>
    /// vstest may end the test host before ProcessExit runs (observed: run folders left behind), so each run also removes
    /// the run folders of test processes that no longer exist (only names this class makes, older than ten minutes).
    /// </summary>
    static void SweepStaleRuns(string parent)
    {
        try
        {
            foreach (var dir in Directory.EnumerateDirectories(parent))
            {
                var m = System.Text.RegularExpressions.Regex.Match(Path.GetFileName(dir), "^(core|model)-([0-9]+)-[0-9a-f]{8}$");
                if (!m.Success || dir == RunFolder || DateTime.UtcNow - Directory.GetLastWriteTimeUtc(dir) < TimeSpan.FromMinutes(10)) continue;
                if (IsRunning(int.Parse(m.Groups[2].Value))) continue;
                Delete(dir);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    static bool IsRunning(int pid)
    {
        try { using var p = System.Diagnostics.Process.GetProcessById(pid); return !p.HasExited; }
        catch (ArgumentException) { return false; }
        catch (InvalidOperationException) { return false; }
        // The id now belongs to a process this one may not open (a stale folder whose id was reused): leave its folder.
        catch (System.ComponentModel.Win32Exception) { return true; }
    }

    static void Set(string name, string path)
    {
        Directory.CreateDirectory(path); // GetFolderPath returns "" for a folder that does not exist
        Environment.SetEnvironmentVariable(name, path);
    }

    static void Delete(string folder)
    {
        try { if (folder.Length > 0 && Directory.Exists(folder)) Directory.Delete(folder, true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class TestDataIsolationCollection
{
    /// <summary>Tests that unset DSC_DATA_DIR for a moment run alone, after the parallel ones.</summary>
    public const string Name = "TestDataIsolation (alone)";
}

public sealed class TestDataIsolationTests
{
    [Fact]
    public void This_process_is_a_test_host_and_the_launcher_folder_is_this_runs_temp_folder()
    {
        Assert.True(AppDataPaths.IsTestHost, "the test host was not detected");
        Assert.Equal(Path.GetFullPath(TestDataIsolation.DataDirectory), AppDataPaths.Root);
        Assert.StartsWith(Path.GetFullPath(Path.GetTempPath()), AppDataPaths.Root);
        string real = Path.Combine(AppDataPaths.LocalAppData, AppDataPaths.FolderName);
        Assert.False(AppDataPaths.Root.StartsWith(real, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Every_core_default_folder_is_under_the_temp_root()
    {
        string root = AppDataPaths.Root + Path.DirectorySeparatorChar;
        foreach (var path in new[]
                 {
                     AppDataPaths.Autoboot, AppDataPaths.Difficulty, AppDataPaths.Wiki, AppDataPaths.Plans,
                     AppDataPaths.Templates, AppDataPaths.Maps, AppDataPaths.Hubs, AppDataPaths.Archive,
                     DifficultyWriter.DefaultLedgerDirectory, BuildPlan.DefaultDirectory, NpcQuests.DefaultProgressPath,
                     SlotTemplate.DefaultDirectory(Game.Dsr), SlotTemplate.DefaultPath(Game.Ds2), new SlotTemplateStore().Root,
                     WikiStore.DefaultRoot, DSCollection.Core.Launch.ModMount.DefaultDataDirectory + Path.DirectorySeparatorChar,
                 })
            Assert.StartsWith(root, path);
    }

    [Fact]
    public void Off_windows_the_user_folders_dotnet_reads_are_inside_the_run_folder()
    {
        if (OperatingSystem.IsWindows()) return; // Known Folders cannot be moved in-process (reported, not fixed)
        foreach (var f in new[]
                 {
                     Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolder.ApplicationData,
                     Environment.SpecialFolder.MyDocuments, Environment.SpecialFolder.UserProfile,
                 })
            Assert.StartsWith(TestDataIsolation.RunFolder, Environment.GetFolderPath(f));
        Assert.StartsWith(TestDataIsolation.RunFolder, KnownFoldersRoots().AppData);
        Assert.StartsWith(TestDataIsolation.RunFolder, KnownFoldersRoots().Documents);
    }

    static DSCollection.Core.Saves.SaveRoots KnownFoldersRoots() => DSCollection.Core.Saves.SaveRoots.Current();

    [Theory]
    [InlineData("testhost", "dotnet", "entry assembly testhost")]
    [InlineData("xunit.console", "xunit.console", "entry assembly xunit.console")]
    [InlineData("DSCollection.Core.Tests", "DSCollection.Core.Tests", "entry assembly DSCollection.Core.Tests")]
    [InlineData(null, "vstest.console", "process vstest.console")]
    [InlineData("dsc", "dotnet", null)]
    [InlineData("DSCollection.Launcher", "DSCollection.Launcher", null)]
    public void Test_hosts_are_recognised_by_entry_assembly_and_process_name(string? entry, string? process, string? expected) =>
        Assert.Equal(expected, AppDataPaths.DetectTestHost(entry, process, ["System.Runtime", "DSCollection.Core"], _ => null));

    [Fact]
    public void Test_hosts_are_recognised_by_loaded_runner_assemblies_and_environment_markers()
    {
        Assert.Equal("loaded assembly xunit.core", AppDataPaths.DetectTestHost("dsc", "dotnet", ["xunit.core"], _ => null));
        Assert.Equal("DOTNET_RUNNING_IN_TEST=1",
            AppDataPaths.DetectTestHost("dsc", "dotnet", [], n => n == "DOTNET_RUNNING_IN_TEST" ? "1" : null));
        Assert.Equal("DSC_TEST_HOST=true", AppDataPaths.DetectTestHost("dsc", "dotnet", [], n => n == "DSC_TEST_HOST" ? "true" : null));
        Assert.Null(AppDataPaths.DetectTestHost("dsc", "dotnet", [], n => n == "DOTNET_RUNNING_IN_TEST" ? "0" : null));
        Assert.Null(AppDataPaths.DetectTestHost("dsc", "dotnet", [], n => n == "DSC_TEST_HOST" ? "false" : null));
    }

    [Fact]
    public void Outside_a_test_host_the_real_folder_is_still_the_default()
    {
        string local = Path.Combine(Path.GetTempPath(), "fake-profile", "AppData", "Local");
        Assert.Equal(Path.Combine(local, "DSCollection"), AppDataPaths.ResolveRoot(local, null, testHost: null));
        Assert.Equal(Path.Combine(local, "DSCollection"), AppDataPaths.ResolveRoot(local, "relative", testHost: null));
    }

    [Fact]
    public void In_a_test_host_only_an_absolute_folder_outside_the_real_local_app_data_is_accepted()
    {
        string profile = Path.Combine(Path.GetTempPath(), $"dsc-iso-{Guid.NewGuid():N}");
        string local = Path.Combine(profile, "AppData", "Local");
        string temp = Path.Combine(local, "Temp");      // Windows: %LocalAppData%\Temp is the system temp folder
        const string host = "entry assembly testhost";

        Assert.Throws<TestHostDataException>(() => AppDataPaths.ResolveRoot(local, null, host, temp));
        Assert.Throws<TestHostDataException>(() => AppDataPaths.ResolveRoot(local, "", host, temp));
        Assert.Throws<TestHostDataException>(() => AppDataPaths.ResolveRoot(local, "relative/data", host, temp));
        Assert.Throws<TestHostDataException>(() => AppDataPaths.ResolveRoot(local, Path.Combine(local, "DSCollection"), host, temp));
        Assert.Throws<TestHostDataException>(() => AppDataPaths.ResolveRoot(local, Path.Combine(local, "DSCollection", "x"), host, local));
        Assert.Throws<TestHostDataException>(() => AppDataPaths.ResolveRoot(local, Path.Combine(local, "Packages", "Claude_x", "LocalCache"), host, local));
        Assert.Throws<TestHostDataException>(() => AppDataPaths.ResolveRoot(local, Path.Combine(local, "Other"), host, temp));
        Assert.Throws<TestHostDataException>(() => AppDataPaths.ResolveRoot(local, profile, host, temp)); // contains LocalAppData

        // Outside LocalAppData is not enough: %APPDATA%\DarkSoulsIII (DS3/DS2 saves), Documents\NBGI (DSR saves), the repo
        // or a game folder are refused too. A test host's launcher folder is under the system temp folder or nowhere.
        Assert.Throws<TestHostDataException>(() => AppDataPaths.ResolveRoot(local, Path.Combine(profile, "AppData", "Roaming", "DarkSoulsIII"), host, temp));
        Assert.Throws<TestHostDataException>(() => AppDataPaths.ResolveRoot(local, Path.Combine(profile, "Documents", "NBGI"), host, temp));
        Assert.Throws<TestHostDataException>(() => AppDataPaths.ResolveRoot(local, Path.Combine(profile, "Modding", "DSCollection"), host, temp));

        string inTemp = Path.Combine(temp, "dsc-tests", "run", "data");
        Assert.Equal(inTemp, AppDataPaths.ResolveRoot(local, inTemp, host, temp));
        Assert.Equal(inTemp, AppDataPaths.ResolveRoot(local, $"\"{inTemp}\"", host, temp));
        string elsewhere = Path.Combine(Path.GetTempPath(), $"dsc-iso-other-{Guid.NewGuid():N}");
        Assert.Equal(elsewhere, AppDataPaths.ResolveRoot(local, elsewhere, host, Path.GetTempPath()));
        Assert.Throws<TestHostDataException>(() => AppDataPaths.ResolveRoot(local, elsewhere, host, temp)); // not under that temp
        Assert.False(Directory.Exists(profile));
    }
}

/// <summary>Unsets DSC_DATA_DIR for a moment, so it runs alone (<see cref="TestDataIsolationCollection"/>).</summary>
[Collection(TestDataIsolationCollection.Name)]
public sealed class TestDataIsolationRealRootTests
{
    [Fact]
    public void The_real_launcher_folder_throws_in_the_test_host()
    {
        string? saved = Environment.GetEnvironmentVariable(AppDataPaths.OverrideVariable);
        try
        {
            // The user folders as a real launcher here sees them (off Windows the initializer has moved HOME/XDG, so
            // AppDataPaths.LocalAppData alone would only prove the moved copy is refused): the launcher folder, the DS3
            // save folder under %APPDATA%, and each folder itself.
            string?[] real = [.. TestDataIsolation.OriginalUserFolders.SelectMany(f => new[]
                { f, Path.Combine(f, AppDataPaths.FolderName), Path.Combine(f, "DarkSoulsIII"), Path.Combine(f, "NBGI") })];
            Assert.NotEmpty(real);
            foreach (string? value in (string?[])[null, "", "relative", Path.Combine(AppDataPaths.LocalAppData, AppDataPaths.FolderName), .. real])
            {
                Environment.SetEnvironmentVariable(AppDataPaths.OverrideVariable, value);
                var ex = Assert.Throws<TestHostDataException>(() => AppDataPaths.Root);
                Assert.Contains(AppDataPaths.OverrideVariable, ex.Message);
                Assert.Throws<TestHostDataException>(() => AppDataPaths.Autoboot);
                Assert.Throws<TestHostDataException>(() => AppDataPaths.Combine("launcher.json"));
                Assert.Throws<TestHostDataException>(() => AppDataPaths.Warning);
                Assert.Throws<TestHostDataException>(() => DifficultyWriter.DefaultLedgerDirectory);
                Assert.Throws<TestHostDataException>(() => BuildPlan.DefaultDirectory);
                Assert.Throws<TestHostDataException>(() => NpcQuests.DefaultProgressPath);
                Assert.Throws<TestHostDataException>(() => SlotTemplate.DefaultDirectory(Game.Ds3));
                Assert.Throws<TestHostDataException>(() => WikiStore.DefaultRoot);
                Assert.Throws<TestHostDataException>(() => DSCollection.Core.Launch.ModMount.DefaultDataDirectory);
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable(AppDataPaths.OverrideVariable, saved);
        }
        Assert.Equal(Path.GetFullPath(TestDataIsolation.DataDirectory), AppDataPaths.Root);
    }
}
