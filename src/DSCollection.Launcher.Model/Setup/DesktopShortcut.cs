using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace DSCollection.Launcher.Model.Setup;

/// <summary>What a desktop shortcut opens: the program, its arguments, the folder it starts in and the icon it shows.</summary>
public sealed record ShortcutSpec(string Target, string Arguments, string WorkingDirectory, string Icon, int IconIndex, string Description);

/// <summary>
/// The launcher's desktop shortcut ("Dark Souls Hollowed Collection.lnk", the sun icon). The setup wizard's Ready step
/// offers it (on by default) and Settings can add it again. An exported build points at its own exe, whose embedded icon
/// is the sun; a development run points at the Godot binary with <c>--path</c> to the project and the project's
/// icon.ico, the same command as C:\Modding\scratch\open-launcher.cmd. A shortcut already on the desktop is never
/// replaced, so a player's own edits (another icon, another name) stay.
/// </summary>
public static class DesktopShortcut
{
    public const string FileName = "Dark Souls Hollowed Collection.lnk";
    public const string Description = "Open the Dark Souls Hollowed Collection launcher";

    /// <summary>The exported launcher: its own exe, started in its own folder, with the icon embedded in it.</summary>
    public static ShortcutSpec ForExe(string exe)
        => new(exe, "", Path.GetDirectoryName(exe) ?? "", exe, 0, Description);

    /// <summary>A development run: the Godot binary running the project folder, with the project's icon.ico.</summary>
    public static ShortcutSpec ForProject(string godotExe, string projectDir)
    {
        string dir = projectDir.TrimEnd('\\', '/');
        return new(godotExe, $"--path \"{dir}\"", dir, Path.Combine(dir, "icon.ico"), 0, Description);
    }

    /// <summary>The user's desktop (follows OneDrive's redirect), or null where there is none.</summary>
    public static string? DesktopFolder()
    {
        string d = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        return d.Length > 0 ? d : null;
    }

    /// <summary>Where the shortcut lives on <paramref name="desktop"/> (default: the user's desktop).</summary>
    public static string? PathOn(string? desktop = null)
        => (desktop ?? DesktopFolder()) is { } d ? Path.Combine(d, FileName) : null;

    public static bool Exists(string? desktop = null) => PathOn(desktop) is { } p && File.Exists(p);

    /// <summary>
    /// Puts the shortcut on the desktop unless one is already there. Returns a line for the log: what it did, or why not.
    /// </summary>
    public static string Ensure(ShortcutSpec spec, string? desktop = null)
    {
        if (!OperatingSystem.IsWindows()) return "Desktop shortcut: Windows only.";
        if (PathOn(desktop) is not { } path) return "Desktop shortcut: no desktop folder.";
        if (File.Exists(path)) return $"Desktop shortcut: already at {path}.";
        try
        {
            Write(spec, path);
            return $"Desktop shortcut: made {path}.";
        }
        catch (Exception ex) when (ex is COMException or IOException or UnauthorizedAccessException or InvalidCastException)
        {
            return $"Desktop shortcut: could not make {path} ({ex.Message}).";
        }
    }

    /// <summary>Writes a .lnk through the shell's own ShellLink object (no PowerShell, no console window).</summary>
    [SupportedOSPlatform("windows")]
    public static void Write(ShortcutSpec spec, string path)
    {
        var link = (IShellLinkW)new ShellLink();
        try
        {
            link.SetPath(spec.Target);
            link.SetArguments(spec.Arguments);
            link.SetWorkingDirectory(spec.WorkingDirectory);
            link.SetIconLocation(spec.Icon, spec.IconIndex);
            link.SetDescription(spec.Description);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            ((IPersistFile)link).Save(path, true);
        }
        finally { Marshal.FinalReleaseComObject(link); }
    }

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    class ShellLink { }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
    interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder file, int cch, IntPtr fd, uint flags);
        void GetIDList(out IntPtr idl);
        void SetIDList(IntPtr idl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder name, int cch);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder dir, int cch);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string dir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder args, int cch);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string args);
        void GetHotkey(out short hotkey);
        void SetHotkey(short hotkey);
        void GetShowCmd(out int show);
        void SetShowCmd(int show);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder path, int cch, out int icon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string path, int icon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string rel, uint reserved);
        void Resolve(IntPtr hwnd, uint flags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string file);
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("0000010b-0000-0000-C000-000000000046")]
    interface IPersistFile
    {
        void GetClassID(out Guid clsid);
        [PreserveSig] int IsDirty();
        void Load([MarshalAs(UnmanagedType.LPWStr)] string file, uint mode);
        void Save([MarshalAs(UnmanagedType.LPWStr)] string file, [MarshalAs(UnmanagedType.Bool)] bool remember);
        void SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string file);
        void GetCurFile([MarshalAs(UnmanagedType.LPWStr)] out string file);
    }
}
