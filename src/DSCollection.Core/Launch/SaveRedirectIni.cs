using DSCollection.Core.Model;

namespace DSCollection.Core.Launch;

/// <summary>
/// The dscboot [save] section for a boot that must play a copy of its save (test runs, matches): <c>redirect</c> to the
/// copy, <c>match</c> naming every file the game will open as its save, <c>required = 1</c>. The match is built from what
/// the boot itself configures (DS3: me3's savefile, launcher.json Ds3Savefile; DS2/DSR: their fixed names), so it cannot
/// drift from the profile: on 2026-11-05 a test boot's match said BonfireCollection.sl2 while me3 was told
/// BonfireCollection-master.sl2, and DS3 read the real file. With required = 1 dscboot refuses any other save file and
/// closes the game (native/AutoBoot/src/saveredirect.h).
/// </summary>
public static class SaveRedirectIni
{
    public const string Ds2Save = "DS2SOFS0000.sl2";
    public const string DsrSave = "DRAKS0005.sl2";

    /// <summary>The save file name(s) <paramref name="game"/> opens: DS3 the me3 savefile (default BonfireCollection.sl2).</summary>
    public static IReadOnlyList<string> MatchNames(Game game, string? ds3Savefile) => game switch
    {
        Game.Ds3 => [string.IsNullOrWhiteSpace(ds3Savefile) ? Me3Options.DefaultSavefile : ds3Savefile.Trim()],
        Game.Ds2 => [Ds2Save],
        _ => [DsrSave],
    };

    /// <summary>
    /// The section: <see cref="MatchNames"/> plus <paramref name="extraMatches"/> (names a caller also expects), each once.
    /// Throws for a name with a path separator, a list separator or a line break, and for a copy path with a line break.
    /// </summary>
    public static string Section(Game game, string copy, string? ds3Savefile, IEnumerable<string>? extraMatches = null)
    {
        if (string.IsNullOrWhiteSpace(copy) || copy.IndexOfAny(['\r', '\n']) >= 0)
            throw new ArgumentException("The save copy's path is empty or has a line break.", nameof(copy));
        var names = new List<string>();
        foreach (var n in MatchNames(game, ds3Savefile).Concat(extraMatches ?? []))
        {
            string name = n.Trim();
            if (name.Length == 0) continue;
            if (name.IndexOfAny(['\\', '/', ',', ';', '\r', '\n']) >= 0)
                throw new ArgumentException($"Not a save file name: {name}", nameof(extraMatches));
            if (!names.Contains(name, StringComparer.OrdinalIgnoreCase)) names.Add(name);
        }
        return $"[save]\r\nredirect = {copy}\r\nmatch = {string.Join(", ", names)}\r\nrequired = 1\r\n";
    }
}
