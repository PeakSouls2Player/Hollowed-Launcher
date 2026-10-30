using System.Security.Cryptography;
using System.Text;
using DSCollection.Core.Launch;
using DSCollection.Core.Model;

namespace DSCollection.Core.Tests.ModMount;

/// <summary>Fake game folders and mod sources for the three games, under one temp root.</summary>
public sealed class MountFixture : IDisposable
{
    public string Root { get; }
    public string DataDir => P("data");
    public string DsrInstall => P("steam", "DARK SOULS REMASTERED");
    public string DsrSource => P("modding", "GearPort", "out", "dsr");
    public string Ds2Game => P("steam", "Dark Souls II Scholar of the First Sin", "Game");
    public string Ds2Loader => P("modding", "EchoesOfLordran", "game-folder-files", "DS2-Game");
    public string Ds2Pack => P("modding", "EchoesOfLordran", "pack");
    public string Ds3Game => P("steam", "DARK SOULS III", "Game");
    public string Ds3Build => P("modding", "BonfireCollection", "data", "ds3-build");
    public string Ds3Bonfire => P("modding", "BonfireCollection", "data", "ds3-build", "package", "bonfire");

    public bool Running { get; set; }
    public ModSources Sources { get; }

    public const string LordranDll = "LORDRAN LOADER v2.11 (fake)";

    public MountFixture(bool dsrPatchedInPlace = false)
    {
        Root = Path.Combine(Path.GetTempPath(), "dsc-modmount-tests", Guid.NewGuid().ToString("N"));
        // DSR install at stock (or patched in place, as on Michael's PC: stock copies in *.before-spells).
        Write(DsrInstall, "DarkSoulsRemastered.exe", "EXE");
        Write(DsrInstall, @"chr\c0000.anibnd.dcx", "STOCK C0000");
        Write(DsrInstall, @"chr\c0000_dlc.anibnd.dcx", "STOCK C0000 DLC");
        Write(DsrInstall, @"parts\HD_A_1000.partsbnd.dcx", "STOCK PART");
        if (dsrPatchedInPlace)
        {
            Write(DsrInstall, @"param\GameParam\GameParam.parambnd.dcx", "PATCHED GAMEPARAM (spells+items)");
            Write(DsrInstall, @"param\GameParam\GameParam.parambnd.dcx.before-spells", "STOCK GAMEPARAM");
            Write(DsrInstall, @"param\GameParam\GameParam.parambnd.dcx.before-items", "SPELLS-ONLY GAMEPARAM");
            Write(DsrInstall, @"msg\ENGLISH\item.msgbnd.dcx", "PATCHED ITEM MSG");
            Write(DsrInstall, @"msg\ENGLISH\item.msgbnd.dcx.before-spells", "STOCK ITEM MSG");
        }
        else
        {
            Write(DsrInstall, @"param\GameParam\GameParam.parambnd.dcx", "STOCK GAMEPARAM");
            Write(DsrInstall, @"msg\ENGLISH\item.msgbnd.dcx", "STOCK ITEM MSG");
        }
        // GearPort's output: 4 replacing files, 3 new parts, and files that must never be mounted.
        Write(DsrSource, @"param\GameParam\GameParam.parambnd.dcx", "MOD GAMEPARAM");
        Write(DsrSource, @"msg\ENGLISH\item.msgbnd.dcx", "MOD ITEM MSG");
        Write(DsrSource, @"chr\c0000.anibnd.dcx", "MOD C0000");
        Write(DsrSource, @"chr\c0000_dlc.anibnd.dcx", "MOD C0000 DLC");
        Write(DsrSource, @"parts\WP_A_3000.partsbnd.dcx", "MOD WP 3000");
        Write(DsrSource, @"parts\HD_A_3000.partsbnd.dcx", "MOD HD 3000");
        Write(DsrSource, @"parts\HD_A_3000_M.partsbnd.dcx", "MOD HD 3000 M");
        Write(DsrSource, "weapons.tsv", "report");
        Write(DsrSource, @"movesets\report.txt", "report");
        // DS2.
        Write(Ds2Game, "DarkSoulsII.exe", "EXE");
        Write(Ds2Game, "userconfig.properties", "App.Window.X=0");
        Write(Ds2Loader, "dinput8.dll", LordranDll);
        Write(Ds2Pack, "loader.ini", "[loader]");
        Write(Ds2Pack, @"title\enc_regulation.bnd.dcx", "PACK REGULATION");
        // DS3.
        Write(Ds3Game, "DarkSoulsIII.exe", "EXE");
        Write(Ds3Build, "Data0.bdt", "BUILD DATA0");
        Write(Ds3Build, @"msg\engus\item_dlc2.msgbnd.dcx", "BUILD MSG");
        Write(Ds3Bonfire, "Data0.bdt", "BONFIRE DATA0");
        Write(Ds3Bonfire, @"chr\c1000.chrbnd.dcx", "BONFIRE ENEMY");

        Sources = new ModSources(new ModSourceRoots
        {
            DsrSource = DsrSource, Ds2LoaderDir = Ds2Loader, Ds2Pack = Ds2Pack,
            Ds3Packages = [Ds3Bonfire, Ds3Build],
        }, DataDir);
    }

    public string P(params string[] parts) => Path.Combine([Root, .. parts]);

    public static string Native(string rel) => rel.Replace('\\', Path.DirectorySeparatorChar);

    public static string Write(string dir, string rel, string content)
    {
        string path = Path.Combine(dir, Native(rel));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    public DSCollection.Core.Launch.ModMount NewMount(ModMountFileSystem? fs = null, string? dataDir = null) =>
        new(Sources, dataDir ?? DataDir, fs, _ => Running) { Retries = 3, RetryDelay = TimeSpan.Zero };

    public string FolderOf(Game game) => game switch { Game.Dsr => DsrInstall, Game.Ds2 => Ds2Game, _ => Ds3Game };

    public IReadOnlyDictionary<Game, string> AllFolders => new Dictionary<Game, string>
    {
        [Game.Dsr] = DsrInstall, [Game.Ds2] = Ds2Game, [Game.Ds3] = Ds3Game,
    };

    /// <summary>Every entry under <paramref name="dir"/>: "f:sha" for a file, "d" for a folder, "l:target" for a link (not followed).</summary>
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
                else map[rel] = "f:" + Sha(e);
            }
        }
        if (Directory.Exists(dir)) Walk(dir);
        return map;
    }

    public static string Sha(string path) => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));
    public static string ShaOf(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    public static bool SameFile(string a, string b) =>
        ModMountFileSystem.Default.IdOf(a) is { } x && ModMountFileSystem.Default.IdOf(b) is { } y && x == y;

    public void Dispose()
    {
        try { if (Directory.Exists(Root)) Directory.Delete(Root, recursive: true); }
        catch (IOException) { }
    }
}

/// <summary>Thrown by <see cref="FaultyFs"/> to stop the process at a step: no catch, no rollback, as in a crash or power loss.</summary>
public sealed class PowerLoss : Exception;

/// <summary>A file system that crashes after N changes, reports another volume, or keeps some paths locked.</summary>
public sealed class FaultyFs : ModMountFileSystem
{
    public int? CrashAfter { get; set; }
    public int Ops { get; private set; }
    public bool CrossVolume { get; set; }
    /// <summary>(operation, path) → stay locked: throw an IOException like a sharing violation.</summary>
    public Func<string, string, bool>? Locked { get; set; }

    void Op(string name, string path)
    {
        Ops++;
        if (CrashAfter is int n && Ops > n) throw new PowerLoss();
        if (Locked?.Invoke(name, path) == true) throw new IOException($"The process cannot access the file '{path}' because it is being used by another process.");
    }

    public override bool TryCreateHardLink(string link, string source, out string? whyNot)
    {
        Op("link", link);
        if (CrossVolume) { whyNot = "the source is on another volume"; return false; }
        return base.TryCreateHardLink(link, source, out whyNot);
    }
    /// <summary>Paths whose content cannot be read (a sharing violation or access denied on read). Not a change: not counted in <see cref="Ops"/>.</summary>
    public Func<string, bool>? Unreadable { get; set; }
    /// <summary>Crash inside the junction call after its empty folder exists, as Windows' two-step junction creation can leave it.</summary>
    public bool CrashInsideJunction { get; set; }

    public override string Sha256(string path)
    {
        if (Unreadable?.Invoke(path) == true) throw new UnauthorizedAccessException($"Access to the path '{path}' is denied.");
        return base.Sha256(path);
    }
    public override void CreateJunction(string link, string target)
    {
        Op("junction", link);
        if (CrashInsideJunction) { Directory.CreateDirectory(link); throw new PowerLoss(); }
        base.CreateJunction(link, target);
    }
    public override void RemoveLink(string path) { Op("unlink", path); base.RemoveLink(path); }
    public override void Move(string from, string to) { Op("move", from); base.Move(from, to); }
    public override void CopyFile(string from, string to) { Op("copy", to); base.CopyFile(from, to); }
    public override void DeleteFile(string path) { Op("delete", path); base.DeleteFile(path); }
    public override void CreateDirectory(string path) { Op("mkdir", path); base.CreateDirectory(path); }
    public override bool TryDeleteEmptyDirectory(string path) { Op("rmdir", path); return base.TryDeleteEmptyDirectory(path); }
    public override void WriteAllTextAtomic(string path, string text) { Op("journal", path); base.WriteAllTextAtomic(path, text); }
}
