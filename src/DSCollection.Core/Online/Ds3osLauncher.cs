using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;
using DSCollection.Core.Model;

namespace DSCollection.Core.Online;

/// <summary>Fixed facts about running one game on a ds3os server.</summary>
public sealed record Ds3osGame(Game Game, int SteamAppId, IReadOnlyList<Ds3osGame.SupportedExe> Exes)
{
    /// <summary>An exe build the ds3os injector supports, identified the way ds3os's loader does.</summary>
    public sealed record SupportedExe(string Name, string FileVersion, long Size);

    // From ds3os Source/Loader/Config/BuildConfig.cs (ExeLoadConfiguration).
    public static readonly Ds3osGame Ds3 = new(Game.Ds3, 374320,
    [
        new("Dark Souls III 1.15.0.0", "1.15.0.0", 102494368),
        new("Dark Souls III 1.15.1.0", "1.15.1.0", 88982096),
        new("Dark Souls III 1.15.2.0", "1.15.2.0", 88960032),
    ]);

    public static readonly Ds3osGame Ds2 = new(Game.Ds2, 335300,
    [
        new("Dark Souls II SotFS 1.0.2.0", "1,0,2,0", 31605096),
        new("Dark Souls II SotFS 1.0.3.0", "1,0,3,0", 28200992),
    ]);

    public static Ds3osGame For(Game game) => game switch
    {
        Game.Ds3 => Ds3,
        Game.Ds2 => Ds2,
        _ => throw new ArgumentOutOfRangeException(nameof(game), game, "ds3os has no server for this game."),
    };

    /// <summary>The supported build matching this exe, or null if ds3os can't patch it.</summary>
    public SupportedExe? Match(string fileVersion, long size) =>
        Exes.FirstOrDefault(e => e.FileVersion == fileVersion && e.Size == size);
}

/// <summary>
/// Starts DS3 or DS2 against a private ds3os server by injecting ds3os's Injector.dll, the
/// way ds3os's own loader does. The DLL redirects the game to the server and switches it to
/// separate saves (DS30000.sl2 becomes DS30000.ds3os), so retail saves are never touched.
/// </summary>
/// <param name="injectorDllPath">
/// ds3os's Injector.dll. Its folder must be writable: the DLL reads Injector.config from it.
/// </param>
public sealed class Ds3osLauncher(string injectorDllPath)
{
    public const string SaveExtension = ".ds3os";

    public string InjectorDllPath { get; } = Path.GetFullPath(injectorDllPath);
    public string InjectorConfigPath => Path.Combine(Path.GetDirectoryName(InjectorDllPath)!, "Injector.config");

    /// <summary>The save the game uses while on ds3os, for the launcher's save sync.</summary>
    public static string SavePath(string retailSavePath) => Path.ChangeExtension(retailSavePath, SaveExtension);

    /// <summary>The supported build of <paramref name="exePath"/>, or null when ds3os can't run it.</summary>
    public static Ds3osGame.SupportedExe? CheckExe(Game game, string exePath)
    {
        var version = FileVersionInfo.GetVersionInfo(exePath).FileVersion ?? "";
        return Ds3osGame.For(game).Match(version, new FileInfo(exePath).Length);
    }

    /// <summary>Writes the Injector.config the DLL reads on startup. Keys match ds3os's InjectionConfig.</summary>
    public void WriteInjectorConfig(Ds3osJoin join)
    {
        var config = new Dictionary<string, object>
        {
            ["ServerName"] = join.ServerName,
            ["ServerHostname"] = join.Hostname,
            ["ServerPublicKey"] = join.PublicKey,
            ["ServerGameType"] = join.GameType,
            ["ServerPort"] = join.Port,
            ["EnableSeperateSaveFiles"] = true,
        };
        File.WriteAllText(InjectorConfigPath, JsonSerializer.Serialize(config));
    }

    /// <summary>
    /// Starts the game exe and injects the DLL. Use <see cref="Inject"/> instead when something
    /// else (such as a mod loader) has to start the game.
    /// </summary>
    [SupportedOSPlatform("windows")]
    public Process Launch(Game game, string exePath, Ds3osJoin join)
    {
        if (!File.Exists(InjectorDllPath))
            throw new FileNotFoundException("ds3os Injector.dll is missing. Reinstall the Collection.", InjectorDllPath);
        if (CheckExe(game, exePath) is null)
            throw new InvalidOperationException(
                "This game version isn't supported by the private server. Update the game through Steam.");

        var exeDirectory = Path.GetDirectoryName(Path.GetFullPath(exePath))!;
        File.WriteAllText(Path.Combine(exeDirectory, "steam_appid.txt"), Ds3osGame.For(game).SteamAppId.ToString());

        var process = Process.Start(new ProcessStartInfo(exePath) { WorkingDirectory = exeDirectory, UseShellExecute = false })
            ?? throw new InvalidOperationException("The game didn't start.");
        try
        {
            Inject(process, join);
        }
        catch
        {
            process.Kill();
            process.Dispose();
            throw;
        }
        return process;
    }

    /// <summary>Writes the config and loads the DLL into an already running game process.</summary>
    [SupportedOSPlatform("windows")]
    public void Inject(Process process, Ds3osJoin join)
    {
        WriteInjectorConfig(join);

        var path = Encoding.Unicode.GetBytes(InjectorDllPath + "\0");
        var loadLibrary = Native.GetProcAddress(Native.GetModuleHandleW("kernel32.dll"), "LoadLibraryW");
        if (loadLibrary == 0)
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Couldn't find LoadLibraryW.");

        // The game may still be unpacking (SteamStub), so allocation can fail for a moment.
        nint remote = 0;
        for (var i = 0; i < 32 && remote == 0; i++)
        {
            remote = Native.VirtualAllocEx(process.Handle, 0, (nuint)path.Length, Native.MemCommit | Native.MemReserve, Native.PageReadWrite);
            if (remote == 0)
                Thread.Sleep(500);
        }
        if (remote == 0)
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Couldn't allocate memory in the game.");

        if (!Native.WriteProcessMemory(process.Handle, remote, path, (nuint)path.Length, out var written) || written != (nuint)path.Length)
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Couldn't write to the game's memory.");

        var thread = Native.CreateRemoteThread(process.Handle, 0, 0, loadLibrary, remote, 0, 0);
        if (thread == 0)
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Couldn't start the redirect DLL in the game.");
        Native.CloseHandle(thread);
    }

    private static class Native
    {
        public const uint MemCommit = 0x1000, MemReserve = 0x2000, PageReadWrite = 0x04;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern nint GetModuleHandleW(string name);

        [DllImport("kernel32.dll", CharSet = CharSet.Ansi, SetLastError = true)]
        public static extern nint GetProcAddress(nint module, string name);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern nint VirtualAllocEx(nint process, nint address, nuint size, uint type, uint protect);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool WriteProcessMemory(nint process, nint address, byte[] buffer, nuint size, out nuint written);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern nint CreateRemoteThread(nint process, nint attributes, nuint stackSize, nint start, nint parameter, uint flags, nint threadId);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool CloseHandle(nint handle);
    }
}
