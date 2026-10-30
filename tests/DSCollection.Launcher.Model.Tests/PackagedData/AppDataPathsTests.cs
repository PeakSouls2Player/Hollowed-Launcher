using DSCollection.Core.Common;

namespace DSCollection.Launcher.Model.Tests.PackagedData;

public sealed class AppDataPathsTests
{
    [Fact]
    public void The_root_is_the_real_local_app_data_folder_unless_overridden()
    {
        string local = Path.Combine(Path.GetTempPath(), "AppData", "Local");
        Assert.Equal(Path.Combine(local, "DSCollection"), AppDataPaths.RootFor(local, null));
        Assert.Equal(Path.Combine(local, "DSCollection"), AppDataPaths.RootFor(local, ""));
        Assert.Equal(Path.Combine(local, "DSCollection"), AppDataPaths.RootFor(local, "relative/dir")); // only absolute overrides
        string elsewhere = Path.Combine(Path.GetTempPath(), "dsc-data");
        Assert.Equal(elsewhere, AppDataPaths.RootFor(local, elsewhere));
        Assert.Equal(Path.Combine(AppDataPaths.Root, "autoboot"), AppDataPaths.Autoboot);
        Assert.Equal(Path.Combine(AppDataPaths.Root, "difficulty"), AppDataPaths.Difficulty);
    }

    [Theory]
    [InlineData("Claude_1.0.4213.0_x64__pzs8sxrjxfjjc", "Claude_pzs8sxrjxfjjc")]
    [InlineData("Microsoft.WindowsTerminal_1.21.2361.0_x64__8wekyb3d8bbwe", "Microsoft.WindowsTerminal_8wekyb3d8bbwe")]
    [InlineData("not-a-package-name", null)]
    [InlineData(null, null)]
    public void Package_family_name_from_full_name(string? full, string? family) => Assert.Equal(family, AppDataPaths.FamilyNameOf(full));

    [Fact]
    public void A_packaged_process_gets_a_warning_that_names_where_its_files_really_go()
    {
        var packaged = new PackageContext(true, "Claude_1.0.0.0_x64__pzs8sxrjxfjjc", "Claude_pzs8sxrjxfjjc",
            @"C:\Users\player\AppData\Local\Packages\Claude_pzs8sxrjxfjjc\LocalCache\Local", "test");
        string? w = AppDataPaths.WarningFor(packaged, @"C:\Users\player\AppData\Local\DSCollection");

        Assert.NotNull(w);
        Assert.Contains(Path.Combine(@"C:\Users\player\AppData\Local\Packages\Claude_pzs8sxrjxfjjc\LocalCache\Local", "DSCollection"), w);
        Assert.Contains("does not see it", w);
        Assert.Contains(AppDataPaths.OverrideVariable, w);
        Assert.Null(AppDataPaths.WarningFor(PackageContext.Unpackaged("test"), @"C:\Users\player\AppData\Local\DSCollection"));
        Assert.Null(AppDataPaths.WarningFor(packaged, @"C:\Modding\scratch\dsc-data")); // DSC_DATA_DIR outside AppData is not redirected
    }

    [Fact]
    public void Off_Windows_nothing_is_packaged()
    {
        if (OperatingSystem.IsWindows()) return;
        var p = AppDataPaths.Detect();
        Assert.False(p.IsPackaged);
        Assert.Null(p.RedirectedRoot);
        Assert.Null(AppDataPaths.Warning);
    }
}

public sealed class AppDataPathsVerifyTests
{
    [Fact]
    public void A_quoted_override_is_used_not_silently_dropped()
    {
        // cmd's `set DSC_DATA_DIR="C:\Modding\scratch\x"` keeps the quotes; before the fix the run fell back to the real folder.
        string local = Path.Combine(Path.GetTempPath(), "AppData", "Local");
        string elsewhere = Path.Combine(Path.GetTempPath(), "dsc data");
        Assert.Equal(elsewhere, AppDataPaths.RootFor(local, $"\"{elsewhere}\""));
        Assert.Equal(elsewhere, AppDataPaths.RootFor(local, $"  {elsewhere}  "));
    }

    [Fact]
    public void A_drive_relative_override_is_not_taken_as_absolute()
    {
        if (!OperatingSystem.IsWindows()) return; // "C:dsc" only means "relative to C:'s current folder" on Windows
        string local = @"C:\Users\player\AppData\Local";
        Assert.Equal(Path.Combine(local, "DSCollection"), AppDataPaths.RootFor(local, @"C:dsc"));
        Assert.Equal(Path.Combine(local, "DSCollection"), AppDataPaths.RootFor(local, @"\dsc"));
    }

    [Fact]
    public void A_packaged_process_is_warned_when_local_app_data_was_moved_off_the_profile()
    {
        // Folder redirection can put LocalAppData at e.g. D:\Profiles\player\Local, with no "\AppData\" in the path.
        var packaged = new PackageContext(true, "Claude_1.0.0.0_x64__pzs8sxrjxfjjc", "Claude_pzs8sxrjxfjjc", null, "test");
        Assert.NotNull(AppDataPaths.WarningFor(packaged, @"D:\Profiles\player\Local\DSCollection", @"D:\Profiles\player\Local"));
        Assert.Null(AppDataPaths.WarningFor(packaged, @"C:\Modding\scratch\dsc-data", @"D:\Profiles\player\Local"));
    }
}
