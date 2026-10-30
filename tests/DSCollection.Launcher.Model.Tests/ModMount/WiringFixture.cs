using System.Diagnostics;
using System.Security.Cryptography;
using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Launch;
using DSCollection.Launcher.Model.Launch.Classic;

namespace DSCollection.Launcher.Model.Tests.ModMount;

/// <summary>
/// Fake Steam installs, mod sources, me3 and DS3 save folder under one temp root, with launcher settings pointing at them,
/// for the launch wiring of the mod mount (Linux: hard links via link(2), junctions as symlinks).
/// </summary>
public sealed class WiringFixture : IDisposable
{
    public string Root { get; } = Directory.CreateTempSubdirectory("dsc-modwiring-").FullName;
    public string DataDir => P("data");
    public string DsrSource => P("modding", "GearPort", "out", "dsr");
    public string Ds2Loader => P("modding", "EchoesOfLordran", "game-folder-files", "DS2-Game");
    public string Ds2Pack => P("modding", "EchoesOfLordran", "pack");
    public string Ds3Build => P("modding", "BonfireCollection", "data", "ds3-build");
    public string Ds3Bonfire => P("modding", "BonfireCollection", "data", "ds3-build", "package", "bonfire");
    public string Me3Exe => P("modding", "me3", "me3.exe");
    public string Ds3SaveRoot => P("appdata", "DarkSoulsIII");
    public string Ds3Account => Path.Combine(Ds3SaveRoot, "0110000100bc614e");

    public LauncherSettings Settings { get; }
    public HashSet<Game> Running { get; } = [];
    public bool SteamRunning { get; set; } = true;

    public const string LordranDll = "LORDRAN LOADER v2.11 (fake)";

    public WiringFixture(bool dsrPatchedInPlace = false)
    {
        Settings = new LauncherSettings
        {
            SteamRoot = P("steam"),
            ModSources = new() { [Game.Dsr] = DsrSource, [Game.Ds2] = Ds2Loader },
            Ds2Pack = Ds2Pack,
            Ds2LordranDir = P("data", "mods", "ds2", "lordran"),
            Ds3Packages = [Ds3Bonfire, Ds3Build],
            Me3Exe = Me3Exe,
        };
        string dsr = Settings.ExeDirOf(Game.Dsr);
        Write(dsr, "DarkSoulsRemastered.exe", "EXE");
        Write(dsr, @"chr\c0000.anibnd.dcx", "STOCK C0000");
        Write(dsr, @"chr\c0000_dlc.anibnd.dcx", "STOCK C0000 DLC");
        Write(dsr, @"parts\HD_A_1000.partsbnd.dcx", "STOCK PART");
        if (dsrPatchedInPlace)
        {
            Write(dsr, @"param\GameParam\GameParam.parambnd.dcx", "PATCHED GAMEPARAM (spells+items)");
            Write(dsr, @"param\GameParam\GameParam.parambnd.dcx.before-spells", "STOCK GAMEPARAM");
            Write(dsr, @"msg\ENGLISH\item.msgbnd.dcx", "PATCHED ITEM MSG");
            Write(dsr, @"msg\ENGLISH\item.msgbnd.dcx.before-spells", "STOCK ITEM MSG");
        }
        else
        {
            Write(dsr, @"param\GameParam\GameParam.parambnd.dcx", "STOCK GAMEPARAM");
            Write(dsr, @"msg\ENGLISH\item.msgbnd.dcx", "STOCK ITEM MSG");
        }
        Write(DsrSource, @"param\GameParam\GameParam.parambnd.dcx", "MOD GAMEPARAM");
        Write(DsrSource, @"msg\ENGLISH\item.msgbnd.dcx", "MOD ITEM MSG");
        Write(DsrSource, @"chr\c0000.anibnd.dcx", "MOD C0000");
        Write(DsrSource, @"chr\c0000_dlc.anibnd.dcx", "MOD C0000 DLC");
        Write(DsrSource, @"parts\WP_A_3000.partsbnd.dcx", "MOD WP 3000");
        Write(DsrSource, "weapons.tsv", "report");

        Write(Settings.ExeDirOf(Game.Ds2), "DarkSoulsII.exe", "EXE");
        Write(Ds2Loader, "dinput8.dll", LordranDll);
        Write(Ds2Pack, "loader.ini", "[loader]");
        Write(Ds2Pack, @"title\enc_regulation.bnd.dcx", "PACK REGULATION");

        Write(Settings.ExeDirOf(Game.Ds3), "DarkSoulsIII.exe", "EXE");
        Write(Ds3Build, "Data0.bdt", "BUILD DATA0");
        Write(Ds3Bonfire, "Data0.bdt", "BONFIRE DATA0");
        Write(Path.GetDirectoryName(Me3Exe)!, "me3.exe", "fake me3");
        Write(Ds3Account, "DS30000.sl2", "CLASSIC SAVE");
        Write(Ds3Account, "BonfireCollection.sl2", "COLLECTION SAVE");
    }

    public void Dispose()
    {
        try { TestTree.Delete(Root); } catch (IOException) { }
    }

    public string P(params string[] parts) => Path.Combine([Root, .. parts]);

    public string Folder(Game g) => Settings.ExeDirOf(g);

    public ModMountWiring Mods(Func<bool>? isPackaged = null) => new ModMountWiring(Settings, DataDir, g => Running.Contains(g))
    {
        Retries = 2,
        RetryDelay = TimeSpan.Zero,
        ExitSettle = TimeSpan.Zero,
        Ds3SaveRoot = Ds3SaveRoot,
        IsSteamRunning = () => SteamRunning,
    }.With(isPackaged ?? (() => false));

    public ProfileSwitch Profiles() => new(P("profiles"), g => Running.Contains(g));

    public static string Write(string dir, string rel, string content)
    {
        string path = Path.Combine(dir, rel.Replace('\\', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    public string Read(Game g, string rel) => File.ReadAllText(Path.Combine(Folder(g), rel.Replace('\\', Path.DirectorySeparatorChar)));

    /// <summary>Every entry under the folder: "f:sha" for a file, "d" for a folder, "l:target" for a link (not followed).</summary>
    public static SortedDictionary<string, string> Snapshot(string dir)
    {
        var map = new SortedDictionary<string, string>(StringComparer.Ordinal);
        void Walk(string d)
        {
            foreach (var e in Directory.EnumerateFileSystemEntries(d))
            {
                string rel = Path.GetRelativePath(dir, e);
                var fi = new FileInfo(e);
                if (fi.LinkTarget is { } t) map[rel] = "l:" + t;
                else if (Directory.Exists(e)) { map[rel] = "d"; Walk(e); }
                else map[rel] = "f:" + Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(e)));
            }
        }
        if (Directory.Exists(dir)) Walk(dir);
        return map;
    }
}

static class WiringExtensions
{
    public static ModMountWiring With(this ModMountWiring w, Func<bool> isPackaged)
    {
        w.IsPackaged = isPackaged;
        return w;
    }
}

/// <summary>A starter that records what it started and starts nothing.</summary>
public sealed class FakeStarter : IGameStarter
{
    public List<Game> Started { get; } = [];
    public Action<Game>? OnStart { get; set; }
    public bool Throw { get; set; }
    public string Describe(Game game) => "fake start";
    public Process? Start(Game game)
    {
        if (Throw) throw new InvalidOperationException("fake start failed");
        OnStart?.Invoke(game);
        Started.Add(game);
        return null;
    }
}

/// <summary>
/// A Classic start (<see cref="GameLauncher.ClassicStarter"/>) that describes the steam:// URL Steam would get and opens
/// nothing: without it a Classic launch that reaches the start opens the real game through Steam.
/// </summary>
public sealed class ClassicFake : IGameStarter
{
    public List<Game> Started { get; } = [];
    public string Describe(Game game) => SteamStarter.StartInfo(game).FileName;
    public Process? Start(Game game) { Started.Add(game); return null; }
}

/// <summary>A pre-launch step that records the call and can check the game folder or refuse.</summary>
public sealed class ProbeStep(string name, Func<LaunchRequest, StepResult>? run = null) : IPreLaunchStep
{
    public string Name => name;
    public int Runs { get; private set; }
    public Task<StepResult> RunAsync(LaunchRequest request, CancellationToken cancel)
    {
        Runs++;
        return Task.FromResult(run?.Invoke(request) ?? StepResult.Done("ok"));
    }
}
