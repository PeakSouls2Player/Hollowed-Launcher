using System.Runtime.InteropServices;

namespace DSCollection.Core.Common;

/// <summary>
/// Where this process runs: inside a Windows app package (MSIX) or not. Inside one, Windows writes every NEW file or
/// folder under %LocalAppData% into the package's own folder (Packages\&lt;family&gt;\LocalCache\Local) and only shows it
/// to processes of that package; a changed EXISTING file is written in place (docs/research/packaged-appdata.md).
/// </summary>
/// <param name="IsPackaged">GetCurrentPackageFullName returned a package.</param>
/// <param name="FullName">e.g. Claude_1.0.0.0_x64__pzs8sxrjxfjjc.</param>
/// <param name="FamilyName">e.g. Claude_pzs8sxrjxfjjc: the name of the folder under %LocalAppData%\Packages.</param>
/// <param name="RedirectedLocalAppData">Where new %LocalAppData% files really land (Packages\&lt;family&gt;\LocalCache\Local).</param>
/// <param name="Detail">How this was decided, for the log.</param>
public sealed record PackageContext(bool IsPackaged, string? FullName, string? FamilyName, string? RedirectedLocalAppData, string Detail)
{
    public static PackageContext Unpackaged(string detail) => new(false, null, null, null, detail);

    /// <summary>Where new files under the launcher folder really land when packaged; null when not packaged.</summary>
    public string? RedirectedRoot => RedirectedLocalAppData is { } l ? Path.Combine(l, AppDataPaths.FolderName) : null;
}

/// <summary>
/// The one place that says where the launcher's data folder is: %LocalAppData%\DSCollection, the user's real
/// LocalAppData (never a package's redirected copy), or DSC_DATA_DIR when that is set. Every launcher, Core and dsc path
/// under that folder should start here (the call sites to switch are listed in docs/research/packaged-appdata.md).
/// <para>
/// A program started from a packaged app (the Claude desktop app is one) cannot write new files there: Windows puts them
/// in Packages\Claude_*\LocalCache\Local\DSCollection, which the launcher Michael starts himself never sees. That cannot
/// be undone from inside the package, so <see cref="Warning"/> says so, and
/// <c>Launch/PackagedDataMigration</c> (Launcher.Model) copies the real user state over on an unpackaged start.
/// </para>
/// </summary>
public static class AppDataPaths
{
    public const string FolderName = "DSCollection";

    /// <summary>Environment variable that moves the whole launcher folder (an absolute path). For runs that must not touch
    /// the real folder, or a tool run that hands files to the launcher through a folder outside AppData.</summary>
    public const string OverrideVariable = "DSC_DATA_DIR";

    /// <summary>The package folder pattern of the Claude desktop app under %LocalAppData%\Packages.</summary>
    public const string ClaudePackagePattern = "Claude_*";

    /// <summary>The user's real %LocalAppData% (KF_FLAG_NO_PACKAGE_REDIRECTION, so never a package's private copy).</summary>
    public static string LocalAppData =>
        KnownFolderPath(LocalAppDataId, KfFlagNoPackageRedirection)
        ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

    /// <summary>The launcher folder: DSC_DATA_DIR if set (absolute), else &lt;real LocalAppData&gt;\DSCollection.</summary>
    public static string Root => RootFor(LocalAppData, Environment.GetEnvironmentVariable(OverrideVariable));

    /// <summary><see cref="Root"/> for a given LocalAppData and override value (tests).</summary>
    /// <remarks>Surrounding spaces and quotes are trimmed (cmd's <c>set DSC_DATA_DIR="C:\x"</c> keeps them). Only a fully
    /// qualified path counts: a drive-relative <c>C:x</c> or a rooted <c>\x</c> would depend on the current folder.</remarks>
    public static string RootFor(string localAppData, string? overrideDir) =>
        overrideDir?.Trim().Trim('"').Trim() is { Length: > 0 } o && Path.IsPathFullyQualified(o)
            ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(o))
            : Path.Combine(localAppData, FolderName);

    /// <summary>A path under <see cref="Root"/>.</summary>
    public static string Combine(params string[] parts) => Path.Combine([Root, .. parts]);

    /// <summary>dscboot.dll copies, dscboot.ini, dscboot.log (GameBooter).</summary>
    public static string Autoboot => Combine("autoboot");
    /// <summary>Difficulty ledgers (AreaScaling).</summary>
    public static string Difficulty => Combine("difficulty");
    /// <summary>Wiki copies (WikiStore).</summary>
    public static string Wiki => Combine("wiki");
    /// <summary>Build plans (BuildPlan).</summary>
    public static string Plans => Combine("plans");
    /// <summary>Slot templates, one subfolder per game (SlotTemplate).</summary>
    public static string Templates => Combine("templates");
    /// <summary>Rendered map atlases, one subfolder per game.</summary>
    public static string Maps => Combine("maps");
    /// <summary>Hub map bounds cache.</summary>
    public static string Hubs => Combine("hubs");
    /// <summary>Things this launcher kept from elsewhere (never restore points): archive\packaged-app\&lt;family&gt;\...</summary>
    public static string Archive => Combine("archive");

    // ---------------------------------------------------------------- packaged detection

    static readonly Lazy<PackageContext> Detected = new(() => Detect());

    /// <summary>This process's package context (detected once).</summary>
    public static PackageContext Package => Detected.Value;

    /// <summary>True when this process runs inside an app package, so new files under %LocalAppData% are redirected.</summary>
    public static bool IsPackaged => Package.IsPackaged;

    /// <summary>The warning to print or show when this process is packaged; null when it is not.</summary>
    public static string? Warning => WarningFor(Package, Root, LocalAppData);

    /// <summary>
    /// The warning text for a context. Null when not packaged, or when <paramref name="root"/> is outside AppData (a
    /// DSC_DATA_DIR elsewhere is not redirected).
    /// </summary>
    public static string? WarningFor(PackageContext context, string root, string? localAppData = null)
    {
        if (!context.IsPackaged || !(IsUnderAppData(root) || IsUnder(root, localAppData) || IsUnder(root, RoamingAppData()))) return null;
        string where = context.RedirectedRoot ?? $@"%LocalAppData%\Packages\{context.FamilyName ?? "<package>"}\LocalCache\Local\{FolderName}";
        return $"This program runs inside the Windows app package {context.FullName ?? context.FamilyName ?? "(unknown)"}. " +
               $"Windows keeps every new file it writes under {root} in {where} instead, where the DSCollection launcher you " +
               "start yourself does not see it (an existing file is changed in place). Settings, save-sync records, " +
               "difficulty ledgers, Classic profiles, backups and mount journals written now stay with that package. " +
               "Start the launcher or dsc from Explorer or a normal terminal, or set " + OverrideVariable + " to a folder outside AppData.";
    }

    /// <summary>True for a path inside a profile's AppData (Local, LocalLow or Roaming), which packages redirect.</summary>
    static bool IsUnderAppData(string path) =>
        (path.Replace('/', '\\').TrimEnd('\\') + "\\").Contains(@"\AppData\", StringComparison.OrdinalIgnoreCase);

    /// <summary>True when <paramref name="path"/> is <paramref name="folder"/> or inside it (Windows separators and case).</summary>
    static bool IsUnder(string path, string? folder)
    {
        if (string.IsNullOrEmpty(folder)) return false;
        string p = path.Replace('/', '\\').TrimEnd('\\') + "\\", f = folder.Replace('/', '\\').TrimEnd('\\') + "\\";
        return p.StartsWith(f, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The real roaming AppData (also redirected for a package); null off Windows.</summary>
    static string? RoamingAppData() => OperatingSystem.IsWindows()
        ? KnownFolderPath(RoamingAppDataId, KfFlagNoPackageRedirection) ?? Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData)
        : null;

    /// <summary>Package family name from a full name: Name_Version_Arch_ResourceId_PublisherId to Name_PublisherId.</summary>
    public static string? FamilyNameOf(string? fullName)
    {
        if (string.IsNullOrEmpty(fullName)) return null;
        var parts = fullName.Split('_');
        return parts.Length >= 5 ? $"{parts[0]}_{parts[^1]}" : null;
    }

    /// <summary>The folder a package's tool runs wrote as %LocalAppData%\DSCollection.</summary>
    public static string PackagedCopyOf(string localAppData, string packageFamilyName) =>
        Path.Combine(localAppData, "Packages", packageFamilyName, "LocalCache", "Local", FolderName);

    /// <summary>
    /// Every existing Packages\&lt;pattern&gt;\LocalCache\Local\DSCollection under <paramref name="localAppData"/> (default the
    /// real one), sorted by package folder name. Missing or unreadable folders are left out.
    /// </summary>
    public static IReadOnlyList<string> FindPackagedCopies(string? localAppData = null, string pattern = ClaudePackagePattern)
    {
        localAppData ??= LocalAppData;
        string packages = Path.Combine(localAppData, "Packages");
        var found = new List<string>();
        try
        {
            if (!Directory.Exists(packages)) return found;
            foreach (var app in Directory.EnumerateDirectories(packages, pattern).Order(StringComparer.OrdinalIgnoreCase))
            {
                string copy = Path.Combine(app, "LocalCache", "Local", FolderName);
                if (Directory.Exists(copy)) found.Add(copy);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return found;
    }

    /// <summary>The package family name of a folder found by <see cref="FindPackagedCopies"/> (the Packages\ child), or null.</summary>
    public static string? FamilyOfPackagedCopy(string copy)
    {
        var local = Directory.GetParent(Path.TrimEndingDirectorySeparator(copy));      // ...\LocalCache\Local
        var cache = local?.Parent;                                                     // ...\LocalCache
        var family = cache?.Parent;                                                    // ...\Packages\<family>
        return local?.Name.Equals("Local", StringComparison.OrdinalIgnoreCase) == true
               && cache?.Name.Equals("LocalCache", StringComparison.OrdinalIgnoreCase) == true
               && family?.Parent?.Name.Equals("Packages", StringComparison.OrdinalIgnoreCase) == true
            ? family.Name : null;
    }

    /// <summary>Detects the package context of this process. Never throws.</summary>
    public static PackageContext Detect()
    {
        if (!OperatingSystem.IsWindows()) return PackageContext.Unpackaged("not Windows");
        try
        {
            uint length = 0;
            int rc = GetCurrentPackageFullName(ref length, null);
            if (rc == AppModelErrorNoPackage) return PackageContext.Unpackaged("GetCurrentPackageFullName: no package");
            if (rc != ErrorInsufficientBuffer || length == 0)
                return PackageContext.Unpackaged($"GetCurrentPackageFullName returned {rc}; treated as unpackaged");
            var buffer = new char[length];
            rc = GetCurrentPackageFullName(ref length, buffer);
            if (rc != 0) return PackageContext.Unpackaged($"GetCurrentPackageFullName returned {rc} on the second call");
            string full = new string(buffer).TrimEnd('\0');
            string? family = FamilyNameOf(full);
            string? redirected = KnownFolderPath(LocalAppDataId, KfFlagReturnFilterRedirectionTarget);
            string real = LocalAppData;
            if (redirected is null || Path.GetFullPath(redirected).Equals(Path.GetFullPath(real), StringComparison.OrdinalIgnoreCase))
                redirected = family is null ? null : Path.Combine(real, "Packages", family, "LocalCache", "Local");
            return new PackageContext(true, full, family, redirected, "GetCurrentPackageFullName: " + full);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            // Windows 7 has no package API, so nothing there can be packaged.
            return PackageContext.Unpackaged("no package API (" + ex.GetType().Name + ")");
        }
    }

    // ---------------------------------------------------------------- Win32

    const int AppModelErrorNoPackage = 15700;
    const int ErrorInsufficientBuffer = 122;
    static readonly Guid LocalAppDataId = new("F1B32785-6FBA-4FCF-9D55-7B8E7F157091");
    static readonly Guid RoamingAppDataId = new("3EB685DB-65F9-4CF6-A03A-E3EF65729F3D");
    const uint KfFlagNoPackageRedirection = 0x00010000;
    const uint KfFlagReturnFilterRedirectionTarget = 0x00040000;

    static string? KnownFolderPath(Guid id, uint flags)
    {
        if (!OperatingSystem.IsWindows()) return null;
        IntPtr p = IntPtr.Zero;
        try
        {
            int hr = SHGetKnownFolderPath(ref id, flags, IntPtr.Zero, out p);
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

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int GetCurrentPackageFullName(ref uint packageFullNameLength, [Out] char[]? packageFullName);

    [DllImport("shell32.dll", ExactSpelling = true)]
    static extern int SHGetKnownFolderPath(ref Guid rfid, uint dwFlags, IntPtr hToken, out IntPtr ppszPath);
}
