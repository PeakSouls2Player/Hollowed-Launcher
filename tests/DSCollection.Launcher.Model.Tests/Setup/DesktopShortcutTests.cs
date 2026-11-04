using DSCollection.Launcher.Model.Setup;

namespace DSCollection.Launcher.Model.Tests.Setup;

public sealed class DesktopShortcutTests
{
    [Fact]
    public void Exported_build_points_at_its_own_exe_and_icon()
    {
        var s = DesktopShortcut.ForExe(@"C:\Games\DSCollection\DSCollection.exe");
        Assert.Equal(@"C:\Games\DSCollection\DSCollection.exe", s.Target);
        Assert.Equal("", s.Arguments);
        Assert.Equal(s.Target, s.Icon);
        Assert.Equal(0, s.IconIndex);
    }

    [Fact]
    public void Development_run_is_the_open_launcher_cmd_command()
    {
        var s = DesktopShortcut.ForProject(@"C:\Godot\Godot_mono.exe", @"C:\Modding\DSCollection\src\DSCollection.Launcher\");
        Assert.Equal(@"C:\Godot\Godot_mono.exe", s.Target);
        Assert.Equal("--path \"C:\\Modding\\DSCollection\\src\\DSCollection.Launcher\"", s.Arguments);
        Assert.Equal(@"C:\Modding\DSCollection\src\DSCollection.Launcher", s.WorkingDirectory);
        Assert.EndsWith("icon.ico", s.Icon);
    }

    [Fact]
    public void An_existing_shortcut_is_never_replaced()
    {
        string desk = Directory.CreateTempSubdirectory("dsc-desk-").FullName;
        try
        {
            string path = DesktopShortcut.PathOn(desk)!;
            File.WriteAllText(path, "mine");
            Assert.True(DesktopShortcut.Exists(desk));
            string line = DesktopShortcut.Ensure(DesktopShortcut.ForExe(@"C:\x\DSCollection.exe"), desk);
            Assert.Equal("mine", File.ReadAllText(path));
            Assert.Contains(OperatingSystem.IsWindows() ? "already" : "Windows only", line);
        }
        finally { Directory.Delete(desk, recursive: true); }
    }
}
