using System.Globalization;
using System.Runtime.InteropServices;
using DSCollection.Core.Model;

namespace DSCollection.Core.Saves;

/// <summary>
/// The two per-user folders the games keep their saves under. On Windows, <see cref="Current"/> asks the shell's Known
/// Folder API (SHGetKnownFolderPath), so a Documents folder that OneDrive or a policy has redirected is found where it really
/// is: on Michael's PC, Documents is C:\Users\player\OneDrive\Documents (observed in his DSR save path), not
/// C:\Users\player\Documents.
/// </summary>
/// <param name="Documents">The Documents known folder (FOLDERID_Documents). DSR saves under NBGI\DARK SOULS REMASTERED.</param>
/// <param name="AppData">The roaming AppData known folder (FOLDERID_RoamingAppData, %APPDATA%). DS2 and DS3 save there.</param>
public sealed record SaveRoots(string Documents, string AppData)
{
    /// <summary>The Windows user this process runs as (the Known Folder API on Windows, .NET's special folders elsewhere).</summary>
    public static SaveRoots Current() => new(KnownFolders.Documents(), KnownFolders.RoamingAppData());

    /// <summary>
    /// Another Windows user's folders, from the profile folder (C:\Users\&lt;name&gt;). The Known Folder API answers only for
    /// the user who runs the process, so this is a guess (inferred, not checked on a real PC): Documents is
    /// &lt;profile&gt;\OneDrive\Documents when that folder holds NBGI (OneDrive's folder backup, as on Michael's PC), else
    /// &lt;profile&gt;\Documents; AppData is &lt;profile&gt;\AppData\Roaming. A redirection to another drive is not found.
    /// </summary>
    public static SaveRoots ForProfile(string profileDir)
    {
        string oneDrive = Path.Combine(profileDir, "OneDrive", "Documents");
        string docs = Directory.Exists(Path.Combine(oneDrive, "NBGI")) ? oneDrive : Path.Combine(profileDir, "Documents");
        return new SaveRoots(docs, Path.Combine(profileDir, "AppData", "Roaming"));
    }
}

/// <summary>What kind of file a save-folder entry is.</summary>
public enum SaveKind
{
    /// <summary>The game's own save: DRAKS0005.sl2, DS2SOFS0000.sl2 or DS30000.sl2.</summary>
    Game,
    /// <summary>Another .sl2 in a game's save folder: a mod's own save such as BonfireCollection.sl2 (or a renamed copy). Listed apart from the game's save.</summary>
    Mod,
    /// <summary>A Seamless Co-op save next to the game's save: the same name with .co2 (the mod's default) or .dscol (the extension DSCollection's co-op session sets).</summary>
    Coop,
}

/// <summary>A save file found in a game's save folder. Nothing is opened; use <see cref="SaveFiles.Detect"/> to read it.</summary>
/// <param name="Folder">The Steam-account folder it is in (null for a file directly in the game's root folder).</param>
public sealed record FoundSave(Game Game, SaveKind Kind, string Path, SaveAccountFolder? Folder, DateTime LastWriteUtc, long Length)
{
    public string FileName => System.IO.Path.GetFileName(Path);

    /// <summary>The 32-bit Steam account id of the folder, the key that matches one Steam user's saves across the three games.</summary>
    public uint? SteamAccountId => Folder?.SteamAccountId;
}

/// <summary>
/// One account folder under a game's save root: DSR names it with the decimal 32-bit Steam account id (Michael's:
/// 12345678, observed); DS2 and DS3 with the 16 hex digits of the 64-bit Steam id (README; inferred from the published
/// layout, the hex folder names have not been seen on Michael's PC here). Both name the same account: SteamID64 =
/// 76561197960265728 (0x0110000100000000) + account id.
/// </summary>
public sealed record SaveAccountFolder(Game Game, string Path, string Name, uint? SteamAccountId)
{
    /// <summary>The 64-bit Steam id, when the folder name is a Steam id.</summary>
    public ulong? SteamId64 => SteamAccountId is uint a ? SaveLocations.SteamId64Base + a : null;

    public bool IsSteamId => SteamAccountId != null;
}

/// <summary>What a scan of the save folders found. Each list is newest first.</summary>
public sealed record SaveScan(
    SaveRoots Roots,
    IReadOnlyList<SaveAccountFolder> Folders,
    IReadOnlyList<FoundSave> Saves,
    IReadOnlyList<FoundSave> ModSaves,
    IReadOnlyList<FoundSave> CoopSaves,
    IReadOnlyList<string> Notes)
{
    /// <summary>Every Steam account id seen in any game's folder names, in ascending order.</summary>
    public IReadOnlyList<uint> SteamAccountIds => Folders.Where(f => f.SteamAccountId != null).Select(f => f.SteamAccountId!.Value).Distinct().Order().ToList();

    /// <summary>The game's own saves of one game, newest first.</summary>
    public IReadOnlyList<FoundSave> SavesOf(Game game) => Saves.Where(s => s.Game == game).ToList();

    public IReadOnlyList<FoundSave> ModSavesOf(Game game) => ModSaves.Where(s => s.Game == game).ToList();

    /// <summary>The newest game save of <paramref name="game"/>, optionally of one Steam account.</summary>
    public FoundSave? Newest(Game game, uint? steamAccountId = null) =>
        Saves.FirstOrDefault(s => s.Game == game && (steamAccountId == null || s.SteamAccountId == steamAccountId));
}

/// <summary>
/// Where each game keeps its saves for one Windows user, and what is there (README "Where the saves are"):
/// <list type="bullet">
/// <item>DSR: Documents\NBGI\DARK SOULS REMASTERED\&lt;Steam account id&gt;\DRAKS0005.sl2 (Documents from the Known Folder API);</item>
/// <item>DS2 SotFS: %APPDATA%\DarkSoulsII\&lt;16 hex digit Steam id&gt;\DS2SOFS0000.sl2;</item>
/// <item>DS3: %APPDATA%\DarkSoulsIII\&lt;16 hex digit Steam id&gt;\DS30000.sl2.</item>
/// </list>
/// Every account folder is listed (one per Steam user who has played on this Windows account), not only the newest.
/// Other .sl2 files in those folders (a mod's save such as BonfireCollection.sl2) are listed separately as
/// <see cref="SaveKind.Mod"/>, and Seamless Co-op saves as <see cref="SaveKind.Coop"/>. Where Bonfire Collection keeps its
/// save is unknown (README); this looks in each account folder and in the game's root folder. Files are only listed,
/// never opened.
/// </summary>
public static class SaveLocations
{
    /// <summary>SteamID64 of account id 0 (individual account, public universe): 0x0110000100000000.</summary>
    public const ulong SteamId64Base = 76561197960265728UL;

    /// <summary>Seamless Co-op save extensions recognised next to a game save (.co2: the mod's default, inferred; .dscol: Core.Online's SeamlessCoopSession).</summary>
    public static IReadOnlyList<string> CoopExtensions { get; } = [".co2", ".dscol"];

    /// <summary>The game's own save file name.</summary>
    public static string GameFileName(Game game) => game switch
    {
        Game.Dsr => "DRAKS0005.sl2",
        Game.Ds2 => "DS2SOFS0000.sl2",
        _ => "DS30000.sl2",
    };

    /// <summary>The folder that holds the account folders: Documents\NBGI\DARK SOULS REMASTERED, %APPDATA%\DarkSoulsII or %APPDATA%\DarkSoulsIII.</summary>
    public static string Root(Game game, SaveRoots roots) => game switch
    {
        Game.Dsr => Path.Combine(roots.Documents, "NBGI", "DARK SOULS REMASTERED"),
        Game.Ds2 => Path.Combine(roots.AppData, "DarkSoulsII"),
        _ => Path.Combine(roots.AppData, "DarkSoulsIII"),
    };

    /// <summary>The account folder name the game uses for a Steam account: decimal account id (DSR) or 16 hex digits of the SteamID64 (DS2, DS3).</summary>
    public static string AccountFolderName(Game game, uint steamAccountId) =>
        game == Game.Dsr ? steamAccountId.ToString(CultureInfo.InvariantCulture) : (SteamId64Base + steamAccountId).ToString("x16", CultureInfo.InvariantCulture);

    /// <summary>Where the game's own save of a Steam account is (whether or not it exists).</summary>
    public static string ExpectedPath(Game game, uint steamAccountId, SaveRoots roots) =>
        Path.Combine(Root(game, roots), AccountFolderName(game, steamAccountId), GameFileName(game));

    /// <summary>
    /// The Steam account id an account folder name stands for, or null when it is not one: DSR a decimal number that fits
    /// 32 bits; DS2 / DS3 16 hex digits whose upper half is 01100001 (individual account, public universe).
    /// </summary>
    public static uint? SteamAccountIdFromFolder(Game game, string folderName)
    {
        if (game == Game.Dsr)
            return folderName.Length is > 0 and <= 10 && folderName.All(char.IsAsciiDigit) && uint.TryParse(folderName, NumberStyles.None, CultureInfo.InvariantCulture, out uint a) ? a : null;
        if (folderName.Length != 16 || !ulong.TryParse(folderName, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out ulong id64)) return null;
        return id64 >> 32 == SteamId64Base >> 32 ? (uint)(id64 & 0xFFFFFFFF) : null;
    }

    /// <summary>Lists the save folders of every game for <paramref name="roots"/> (default: the current Windows user).</summary>
    public static SaveScan ScanAll(SaveRoots? roots = null) => Scan([Game.Dsr, Game.Ds2, Game.Ds3], roots);

    /// <summary>Lists the save folders of one game.</summary>
    public static SaveScan Scan(Game game, SaveRoots? roots = null) => Scan([game], roots);

    public static SaveScan Scan(IEnumerable<Game> games, SaveRoots? roots = null)
    {
        roots ??= SaveRoots.Current();
        var folders = new List<SaveAccountFolder>();
        var found = new List<FoundSave>();
        var notes = new List<string>();
        foreach (var game in games)
        {
            string root = Root(game, roots);
            if (!Directory.Exists(root)) { notes.Add($"{GameNames.Short(game)}: no save folder at {root}"); continue; }
            try
            {
                AddFiles(game, root, null, found, notes);
                foreach (var dir in Directory.EnumerateDirectories(root).Order(StringComparer.OrdinalIgnoreCase))
                {
                    string name = Path.GetFileName(dir);
                    var folder = new SaveAccountFolder(game, dir, name, SteamAccountIdFromFolder(game, name));
                    folders.Add(folder);
                    if (!folder.IsSteamId)
                        notes.Add($"{GameNames.Short(game)}: folder '{name}' in {root} is not named like a Steam id ({(game == Game.Dsr ? "decimal account id" : "16 hex digits")}); listed anyway");
                    AddFiles(game, dir, folder, found, notes);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                notes.Add($"{GameNames.Short(game)}: cannot list {root}: {ex.Message}");
            }
        }
        List<FoundSave> Of(SaveKind k) => found.Where(f => f.Kind == k).OrderByDescending(f => f.LastWriteUtc).ThenBy(f => f.Path, StringComparer.OrdinalIgnoreCase).ToList();
        return new SaveScan(roots, folders, Of(SaveKind.Game), Of(SaveKind.Mod), Of(SaveKind.Coop), notes);
    }

    static void AddFiles(Game game, string dir, SaveAccountFolder? folder, List<FoundSave> found, List<string> notes)
    {
        string gameFile = GameFileName(game);
        string gameBase = Path.GetFileNameWithoutExtension(gameFile);
        try
        {
            foreach (var f in Directory.EnumerateFiles(dir))
            {
                string name = Path.GetFileName(f);
                string ext = Path.GetExtension(name);
                SaveKind? kind =
                    name.Equals(gameFile, StringComparison.OrdinalIgnoreCase) ? SaveKind.Game :
                    ext.Equals(".sl2", StringComparison.OrdinalIgnoreCase) ? SaveKind.Mod :
                    CoopExtensions.Any(e => e.Equals(ext, StringComparison.OrdinalIgnoreCase)) && Path.GetFileNameWithoutExtension(name).Equals(gameBase, StringComparison.OrdinalIgnoreCase) ? SaveKind.Coop :
                    null;
                if (kind == null) continue;
                // Per file: a save that is deleted or replaced between the listing and this read (the game rewriting it)
                // is skipped with a note, and does not hide the other files of the folder.
                try
                {
                    var info = new FileInfo(f);
                    found.Add(new FoundSave(game, kind.Value, f, folder, info.LastWriteTimeUtc, info.Length));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    notes.Add($"{GameNames.Short(game)}: cannot read {f}: {ex.Message}");
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            notes.Add($"{GameNames.Short(game)}: cannot list {dir}: {ex.Message}");
        }
    }

    /// <summary>
    /// The save to use for <paramref name="game"/>: <paramref name="configured"/> when that file exists (any name, any
    /// folder: a mod or co-op save the user picked), else the newest game save found, or with
    /// <paramref name="includeModSaves"/> the newest of the game and mod saves (what the launcher's SaveLocator.Pick
    /// does today for DS3, where it lists BonfireCollection.sl2 with DS30000.sl2).
    /// </summary>
    public static FoundSave? Pick(Game game, string? configured, SaveScan scan, bool includeModSaves = false)
    {
        if (!string.IsNullOrWhiteSpace(configured) && File.Exists(configured))
        {
            var known = scan.Saves.Concat(scan.ModSaves).Concat(scan.CoopSaves)
                .FirstOrDefault(s => s.Game == game && string.Equals(Path.GetFullPath(s.Path), Path.GetFullPath(configured), StringComparison.OrdinalIgnoreCase));
            if (known != null) return known;
            var info = new FileInfo(configured);
            long length;
            try { length = info.Length; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return Pick(game, null, scan, includeModSaves); } // gone since File.Exists
            string? dir = info.DirectoryName;
            string? dirName = dir != null ? Path.GetFileName(dir) : null;
            var folder = dir != null && dirName != null && SteamAccountIdFromFolder(game, dirName) is uint a ? new SaveAccountFolder(game, dir, dirName, a) : null;
            var kind = info.Name.Equals(GameFileName(game), StringComparison.OrdinalIgnoreCase) ? SaveKind.Game
                : CoopExtensions.Any(e => e.Equals(info.Extension, StringComparison.OrdinalIgnoreCase)) ? SaveKind.Coop : SaveKind.Mod;
            return new FoundSave(game, kind, configured, folder, info.LastWriteTimeUtc, length);
        }
        if (!includeModSaves) return scan.Newest(game);
        return scan.Saves.Concat(scan.ModSaves).Where(s => s.Game == game)
            .OrderByDescending(s => s.LastWriteUtc).ThenBy(s => s.Path, StringComparer.OrdinalIgnoreCase).FirstOrDefault();
    }
}

/// <summary>
/// The shell's Known Folder API. On Windows it calls SHGetKnownFolderPath, which returns a redirected folder (OneDrive
/// folder backup, group policy) where it really is. Off Windows, and if the call fails, it falls back to .NET's
/// Environment.GetFolderPath (which itself uses SHGetKnownFolderPath on Windows in .NET Core and later).
/// </summary>
public static class KnownFolders
{
    /// <summary>FOLDERID_Documents.</summary>
    public static readonly Guid DocumentsId = new("FDD39AD0-238F-46AF-ADB4-6C85480369C7");
    /// <summary>FOLDERID_RoamingAppData (%APPDATA%).</summary>
    public static readonly Guid RoamingAppDataId = new("3EB685DB-65F9-4CF6-A03A-E3EF65729F3D");

    public static string Documents() =>
        TestHostFolder("Documents") ?? Get(DocumentsId) ?? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);

    public static string RoamingAppData() =>
        TestHostFolder(Path.Combine("AppData", "Roaming")) ?? Get(RoamingAppDataId) ?? Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

    /// <summary>
    /// In a test host (<see cref="DSCollection.Core.Common.AppDataPaths.IsTestHost"/>) the saves' user folders are
    /// <c>&lt;DSC_DATA_DIR&gt;\test-user\&lt;sub&gt;</c> (not created), so no test can find, read or write the real saves
    /// through <see cref="SaveRoots.Current"/> (round 6, after the 2026-10-30 incident). <c>AppDataPaths.Root</c> throws
    /// when DSC_DATA_DIR is not a safe temp folder, so this fails closed too. Null outside a test host. <see cref="Get"/>
    /// is not redirected: it only returns strings.
    /// </summary>
    static string? TestHostFolder(string sub) =>
        DSCollection.Core.Common.AppDataPaths.IsTestHost
            ? Path.Combine(DSCollection.Core.Common.AppDataPaths.Root, "test-user", sub)
            : null;

    /// <summary>The folder's path for the current user, or null off Windows or when the shell does not know it.</summary>
    public static string? Get(Guid folderId)
    {
        if (!OperatingSystem.IsWindows()) return null;
        IntPtr p = IntPtr.Zero;
        try
        {
            int hr = SHGetKnownFolderPath(ref folderId, 0, IntPtr.Zero, out p);
            return hr == 0 && p != IntPtr.Zero ? Marshal.PtrToStringUni(p) : null;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }
        finally
        {
            if (p != IntPtr.Zero) Marshal.FreeCoTaskMem(p);
        }
    }

    [DllImport("shell32.dll", ExactSpelling = true)]
    static extern int SHGetKnownFolderPath(ref Guid rfid, uint dwFlags, IntPtr hToken, out IntPtr ppszPath);
}
