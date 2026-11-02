using System.Runtime.Versioning;

namespace DSCollection.Launcher.Model.Launch;

/// <summary>
/// Where Steam keeps its games: the Steam folder (from the setting, then Steam's own registry value HKCU\Software\Valve\Steam
/// SteamPath on Windows) and every library listed in its steamapps\libraryfolders.vdf. A game installed in a second library
/// (D:\SteamLibrary, ...) is found there.
/// </summary>
public static class SteamLibraries
{
    /// <summary>
    /// The library folders (each holding steamapps\common), in search order: each Steam root itself, then the libraries its
    /// libraryfolders.vdf lists. <paramref name="useRegistry"/> adds Steam's registered install folder after
    /// <paramref name="steamRoot"/> (Windows only).
    /// </summary>
    public static IReadOnlyList<string> Find(string? steamRoot, bool useRegistry)
    {
        var roots = new List<string>();
        if (steamRoot is { Length: > 0 }) roots.Add(steamRoot);
        if (useRegistry && OperatingSystem.IsWindows() && RegistrySteamPath() is { Length: > 0 } registered) roots.Add(registered);

        var libraries = new List<string>();
        foreach (var root in roots)
        {
            libraries.Add(root);
            string vdf = Path.Combine(root, "steamapps", "libraryfolders.vdf");
            try
            {
                if (File.Exists(vdf)) libraries.AddRange(ParseLibraryFolders(File.ReadAllText(vdf)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return libraries.Where(l => l.Length > 0).Select(Normalize).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>The first library holding steamapps\common\<paramref name="steamFolder"/>, as that game folder; null when none does.</summary>
    public static string? FindGame(IEnumerable<string> libraries, string steamFolder) =>
        libraries.Select(l => Path.Combine(l, "steamapps", "common", steamFolder)).FirstOrDefault(Directory.Exists);

    /// <summary>
    /// The library paths in a libraryfolders.vdf: every "path" value (the current format, one block per library), and the
    /// bare numbered values of the older format ("1" "D:\\SteamLibrary"). A file that does not parse lists none.
    /// </summary>
    public static List<string> ParseLibraryFolders(string vdf)
    {
        List<KeyValuePair<string, object>> top;
        try { top = VdfText.Parse(vdf); }
        catch (FormatException) { return []; }
        var paths = new List<string>();
        foreach (var root in top)
        {
            if (root.Value is not List<KeyValuePair<string, object>> libraries) continue;
            foreach (var library in libraries)
            {
                if (library.Value is string old && library.Key.Length > 0 && library.Key.All(char.IsAsciiDigit)) paths.Add(old);
                else if (library.Value is List<KeyValuePair<string, object>> fields)
                    paths.AddRange(fields.Where(f => f.Key.Equals("path", StringComparison.OrdinalIgnoreCase)).Select(f => f.Value).OfType<string>());
            }
        }
        return paths.Where(p => p.Length > 0).ToList();
    }

    static string Normalize(string path)
    {
        string p = path.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
        return Path.TrimEndingDirectorySeparator(p);
    }

    [SupportedOSPlatform("windows")]
    static string? RegistrySteamPath()
    {
        try
        {
            using var steam = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(SteamSources.SteamKey);
            return steam?.GetValue("SteamPath") as string;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { return null; }
    }
}
