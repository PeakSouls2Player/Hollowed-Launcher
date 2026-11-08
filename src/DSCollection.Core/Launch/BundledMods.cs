namespace DSCollection.Core.Launch;

/// <summary>
/// The Collection mods shipped with the launcher, in a <c>mods\</c> folder beside it (the beta zip's layout):
/// <code>
/// mods\dsr\            GearPort's DSR output, laid out like the DSR install folder
/// mods\ds2\loader\     Echoes of Lordran's install set (dinput8.dll, lordran.ini)
/// mods\ds2\pack\       the Echoes content pack
/// mods\ds3\&lt;n&gt;-...\   me3 packages, loaded in name order (later wins); mods\ds3 itself when it has no subfolders
/// mods\me3\bin\me3.exe Mod Engine 3
/// mods\ds3-data\       unpacked DS3 data for the 3D figures (optional)
/// </code>
/// Each part is used only when it exists; otherwise the producers' folders on the dev PC (C:\Modding\...) stay the
/// defaults. A setting in launcher.json still wins over both. DSC_MODS_DIR points at another mods folder (tests).
/// </summary>
public static class BundledMods
{
    static string? _root;
    static bool _resolved;

    /// <summary>The mods folder: DSC_MODS_DIR, else mods\ next to the launcher's assemblies or next to the exe (one folder up in a Godot export).</summary>
    public static string? Root
    {
        get
        {
            if (_resolved) return _root;
            _resolved = true;
            var candidates = new List<string>();
            if (Environment.GetEnvironmentVariable("DSC_MODS_DIR") is { Length: > 0 } env) candidates.Add(env);
            string baseDir = AppContext.BaseDirectory;
            candidates.Add(Path.Combine(baseDir, "mods"));
            if (Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(baseDir)) is { } up) candidates.Add(Path.Combine(up, "mods"));
            _root = candidates.FirstOrDefault(Directory.Exists);
            if (_root != null)
            {
                // A pack extracted by hand has no copies of its duplicate files yet (the installer makes them): ModsDedup.
                try { ModsDedup.Restore(_root, m => Console.WriteLine(m)); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Console.WriteLine($"Mods: {e.Message}"); }
            }
            return _root;
        }
    }

    /// <summary>Forgets the resolved root (tests).</summary>
    public static void Reset(string? root = null) { _root = root; _resolved = root != null; }

    static string? Dir(params string[] parts) =>
        Root is { } r && Path.Combine([r, .. parts]) is var p && Directory.Exists(p) ? p : null;

    static string? File_(params string[] parts) =>
        Root is { } r && Path.Combine([r, .. parts]) is var p && File.Exists(p) ? p : null;

    public static string? DsrSource => Dir("dsr");
    public static string? Ds2LoaderDir => Dir("ds2", "loader");
    public static string? Ds2Pack => Dir("ds2", "pack");
    public static string? Me3Exe => File_("me3", "bin", "me3.exe");
    public static string? Ds3DataDir => Dir("ds3-data");

    /// <summary>The DS3 packages in load order, or null when mods\ds3 is not there.</summary>
    public static IReadOnlyList<string>? Ds3Packages
    {
        get
        {
            if (Dir("ds3") is not { } ds3) return null;
            var subs = Directory.GetDirectories(ds3).OrderBy(d => Path.GetFileName(d), StringComparer.OrdinalIgnoreCase).ToList();
            return subs.Count > 0 ? subs : [ds3];
        }
    }

    /// <summary>The folder whose files make the co-op password (DS3's mod): mods\ds3 when shipped.</summary>
    public static string? ModRoot => Dir("ds3");
}
