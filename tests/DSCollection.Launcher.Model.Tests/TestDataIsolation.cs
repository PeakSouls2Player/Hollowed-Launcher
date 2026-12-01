using System.Runtime.CompilerServices;
using DSCollection.Core.Common;
using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Inventory;
using DSCollection.Launcher.Model.Launch;
using DSCollection.Launcher.Model.Launch.Classic;

namespace DSCollection.Launcher.Model.Tests;

/// <summary>
/// Runs before any test of this assembly: the launcher folder (<see cref="AppDataPaths.Root"/>, DSC_DATA_DIR, and so
/// <see cref="LauncherSettings.DefaultDirectory"/>) becomes a fresh temp folder for this run, so no test can resolve the
/// real %LocalAppData%\DSCollection. Off Windows, HOME and the XDG folders (what .NET's SpecialFolder reads there) move
/// into the same run folder. On Windows the Known Folders (%APPDATA%, Documents) cannot be moved from inside the
/// process (docs/research/packaged-appdata.md, section 8). The run folder is deleted when the process exits.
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
            $"model-{Environment.ProcessId}-{Guid.NewGuid().ToString("N")[..8]}");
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
        Assert.Equal(AppDataPaths.Root, LauncherSettings.DefaultDirectory);
        Assert.StartsWith(Path.GetFullPath(Path.GetTempPath()), AppDataPaths.Root);
    }

    [Fact]
    public void Every_launcher_default_path_is_under_the_temp_root()
    {
        string root = AppDataPaths.Root + Path.DirectorySeparatorChar;
        foreach (var path in new[]
                 {
                     LauncherSettings.DefaultPath, new CharacterStore().Directory + Path.DirectorySeparatorChar,
                     ProfileSwitch.DefaultRoot, FrameGenSettings.DefaultPath, PendingLoadout.PathFor(Game.Ds3),
                     DifficultyStep.LedgerDirectory,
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
                Assert.Throws<TestHostDataException>(() => AppDataPaths.Root);
                Assert.Throws<TestHostDataException>(() => LauncherSettings.DefaultDirectory);
                Assert.Throws<TestHostDataException>(() => LauncherSettings.DefaultPath);
                Assert.Throws<TestHostDataException>(() => LauncherSettings.Load());
                Assert.Throws<TestHostDataException>(() => new CharacterStore());
                Assert.Throws<TestHostDataException>(() => ProfileSwitch.DefaultRoot);
                Assert.Throws<TestHostDataException>(() => FrameGenSettings.DefaultPath);
                Assert.Throws<TestHostDataException>(() => PendingLoadout.PathFor(Game.Dsr));
                Assert.Throws<TestHostDataException>(() => DifficultyStep.LedgerDirectory);
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable(AppDataPaths.OverrideVariable, saved);
        }
        Assert.Equal(Path.GetFullPath(TestDataIsolation.DataDirectory), AppDataPaths.Root);
    }
}
