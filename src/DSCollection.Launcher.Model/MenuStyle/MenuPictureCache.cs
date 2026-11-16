using System.Text;
using DSCollection.Core.Difficulty;
using DSCollection.Core.Model;
using DSCollection.Core.Wiki;

namespace DSCollection.Launcher.Model.MenuStyle;

/// <summary>
/// The pictures DS2's travel menu shows for another game's areas and bonfires: the Codex's own (the wiki pictures the
/// player's Codex has cached), written per game as travel-pictures.tsv into the menu style cache folder for dscboot.
/// Only paths are written: the pictures stay in the Codex's cache, on the player's PC (WikiImages). A bonfire or area
/// whose Codex picture is not cached yet has an empty column; dscboot then uses the launcher's bonfire art.
///
/// travel-pictures.tsv, tab separated, one line per bonfire of data/difficulty/bonfires.tsv:
///   &lt;bonfire id&gt;  &lt;the bonfire's picture&gt;  &lt;its area's picture&gt;
/// </summary>
public static class MenuPictureCache
{
    public const string FileName = "travel-pictures.tsv";

    /// <summary>Writes every game's file; returns how many bonfires and areas had a Codex picture.</summary>
    public static (int Bonfires, int Areas) BuildAll(WikiLibrary wiki, TierTable table, string root, List<string>? notes = null)
    {
        int bonfires = 0, areas = 0;
        foreach (var game in new[] { Game.Dsr, Game.Ds2, Game.Ds3 })
        {
            try
            {
                var (b, a) = Build(wiki, table.Bonfires.Where(x => x.Game == game).ToList(), game, MenuStyleCache.DirectoryFor(root, game));
                bonfires += b;
                areas += a;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                notes?.Add($"{GameInfo.Of(game).Short}: pictures: {ex.Message}");
            }
        }
        return (bonfires, areas);
    }

    public static (int Bonfires, int Areas) Build(WikiLibrary wiki, IReadOnlyList<BonfireTier> list, Game game, string outDir)
    {
        var areaCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string? Picture(string title)
        {
            if (wiki.PictureOf(title, game) is not { } found) return null;
            return wiki.ImagesOf(found.Page)?.Cached(found.File);
        }
        var sb = new StringBuilder();
        int bonfires = 0, areas = 0;
        foreach (var b in list)
        {
            if (!areaCache.TryGetValue(b.Area, out var area))
            {
                area = Picture(b.Area) ?? "";
                areaCache[b.Area] = area;
                if (area.Length > 0) areas++;
            }
            string bonfire = Picture(b.Name) ?? "";
            if (bonfire.Length > 0) bonfires++;
            sb.Append(b.Id).Append('\t').Append(Clean(bonfire)).Append('\t').Append(Clean(area)).Append('\n');
        }
        Directory.CreateDirectory(outDir);
        string path = Path.Combine(outDir, FileName);
        File.WriteAllText(path + ".tmp", sb.ToString(), new UTF8Encoding(false));
        File.Move(path + ".tmp", path, overwrite: true);
        return (bonfires, areas);
    }

    static string Clean(string s) => s.Replace('\t', ' ').Replace('\n', ' ').Replace('\r', ' ');
}
