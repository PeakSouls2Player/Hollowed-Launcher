using System.Globalization;
using System.Text;
using DSCollection.Core.Model;

namespace DSCollection.Core.Maps;

/// <summary>
/// labels.txt next to a world's minimap files (%LocalAppData%\DSCollection\maps\&lt;game&gt;\), read by dscboot's minimap
/// (minimap_labels.cpp) to name where the player is instead of the raw map id: the nearest bonfire's name when one is
/// close, else the area that bonfire belongs to, else the map's own area name. Built from the player's atlas.json
/// (bonfire positions) and the launcher's data: data/difficulty/bonfires.tsv (names and areas), data/map/bonfire-areas.tsv
/// (areas of the bonfires bonfires.tsv leaves out), data/map/&lt;game&gt;-maps.tsv (map names and areas) and
/// data/bosses/&lt;game&gt;.tsv (a bonfire named after its boss is shown by its area instead).
/// <para>
/// File (UTF-8, tab separated, "#" comments): "area &lt;mapid&gt; &lt;label&gt; &lt;split&gt;" per map (split 1: the map holds several areas, so away from a bonfire the nearest bonfire's area names the place), then
/// "bonfire &lt;mapid&gt; &lt;x&gt; &lt;y&gt; &lt;z&gt; &lt;name&gt; &lt;area&gt;" per bonfire in game coordinates (the atlas
/// stores moved positions for maps laid out apart; the offset is taken back off). name may be empty (area only).
/// </para>
/// </summary>
public static class MinimapLabels
{
    public const string FileName = "labels.txt";

    public sealed record Bonfire(string Map, float X, float Y, float Z, string Name, string Area);

    public sealed record Labels(IReadOnlyDictionary<string, (string Label, bool Split)> Areas, IReadOnlyList<Bonfire> Bonfires);

    static string GameKey(Game game) => game switch { Game.Dsr => "DSR", Game.Ds2 => "DS2", _ => "DS3" };

    static IEnumerable<string[]> Rows(string path)
    {
        foreach (var line in File.ReadLines(path))
            if (line.Length > 0 && !line.StartsWith('#')) yield return line.Split('\t');
    }

    /// <summary>
    /// The labels for one game from its atlas and the data files (each may be null when missing; the result is then
    /// thinner, never wrong). Bonfires nothing names are left out.
    /// </summary>
    public static Labels Build(Game game, MapAtlas atlas, string? bonfiresTsv, string? bonfireAreasTsv, string? mapsTsv, string? bossesTsv)
    {
        string key = GameKey(game);
        var named = new Dictionary<int, (string Name, string Area)>();
        if (bonfiresTsv != null && File.Exists(bonfiresTsv))
            foreach (var f in Rows(bonfiresTsv))
                if (f.Length >= 5 && f[0] == key && int.TryParse(f[1], out int id))
                    named[game == Game.Ds3 ? Ds3AtlasId(f[2], id) : id] = (f[3], f[4]);
        if (bonfireAreasTsv != null && File.Exists(bonfireAreasTsv))
            foreach (var f in Rows(bonfireAreasTsv))
                if (f.Length >= 3 && f[0] == key && int.TryParse(f[1], out int id) && !named.ContainsKey(id))
                    named[id] = ("", f[2]);
        var bosses = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (bossesTsv != null && File.Exists(bossesTsv))
            foreach (var f in Rows(bossesTsv).Skip(1))
                if (f.Length >= 2) bosses.Add(Plain(f[1]));

        var entries = mapsTsv != null && File.Exists(mapsTsv)
            ? MapAtlas.Entries(mapsTsv).ToDictionary(e => e.Id, StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, MapAtlas.MapEntry>(StringComparer.OrdinalIgnoreCase);
        var areas = new Dictionary<string, (string, bool)>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in atlas.Maps)
        {
            var list = entries.TryGetValue(m.Id, out var e) && e.Areas.Count > 0 ? e.Areas : m.Areas;
            string name = entries.TryGetValue(m.Id, out var e2) && e2.Name.Length > 0 ? e2.Name : m.Name;
            // One area: its own name (Cemetery of Ash's map is "Firelink Shrine & ..."; one-area maps read best as the area).
            areas[m.Id] = (list.Count == 1 ? list[0] : name, list.Count > 1);
        }

        var offsets = atlas.Maps.ToDictionary(m => m.Id, m => (m.OffsetX, m.OffsetZ), StringComparer.OrdinalIgnoreCase);
        var bonfires = new List<Bonfire>();
        var seen = new HashSet<int>();
        foreach (var b in atlas.Bonfires)
        {
            if (!named.TryGetValue(b.Id, out var n) || !seen.Add(b.Id)) continue;
            var (ox, oz) = offsets.TryGetValue(b.Map, out var o) ? o : (0f, 0f);
            // "Iudex Gundyr" names a fight, not a place: show the area there.
            string name = bosses.Contains(Plain(n.Name)) ? "" : n.Name;
            bonfires.Add(new Bonfire(b.Map, b.X - ox, b.Y, b.Z - oz, name, n.Area));
        }
        return new Labels(areas, bonfires);
    }

    /// <summary>DS3's atlas lists a bonfire by its entity + 1000, which is the entity its lit flag maps to (BonfireBoot).</summary>
    static int Ds3AtlasId(string litFlag, int row)
    {
        try { return uint.TryParse(litFlag, out uint flag) ? Launch.BonfireBoot.Ds3EntityFromLitFlag(flag) : -1 - row; }
        catch (ArgumentOutOfRangeException) { return -1 - row; }
    }

    /// <summary>Boss and bonfire names compared without a leading "The" and punctuation.</summary>
    static string Plain(string s)
    {
        s = s.Trim();
        if (s.StartsWith("The ", StringComparison.OrdinalIgnoreCase)) s = s[4..];
        return new string(s.Where(char.IsLetterOrDigit).ToArray());
    }

    public static string Format(Labels labels)
    {
        static string F(float v) => v.ToString("0.##", CultureInfo.InvariantCulture);
        static string Clean(string s) => s.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');
        var sb = new StringBuilder("# Written by the launcher (MinimapLabels) for dscboot's minimap label. Game coordinates.\n");
        foreach (var (map, (label, split)) in labels.Areas.OrderBy(a => a.Key, StringComparer.Ordinal))
            sb.Append("area\t").Append(map).Append('\t').Append(Clean(label)).Append(split ? "\t1\n" : "\t0\n");
        foreach (var b in labels.Bonfires)
            sb.Append("bonfire\t").Append(b.Map).Append('\t').Append(F(b.X)).Append('\t').Append(F(b.Y)).Append('\t').Append(F(b.Z))
                .Append('\t').Append(Clean(b.Name)).Append('\t').Append(Clean(b.Area)).Append('\n');
        return sb.ToString();
    }

    /// <summary>
    /// Writes <see cref="FileName"/> into <paramref name="atlasDir"/> when it holds an atlas, finding each data file upwards
    /// from the <paramref name="starts"/> folders (a build output may hold only part of data\). False when there is no
    /// atlas or no bonfire list; never throws for missing or unreadable files, since a missing label only costs the
    /// minimap its names.
    /// </summary>
    public static bool TryWrite(Game game, string atlasDir, params string?[] starts)
    {
        try
        {
            string g = game.ToString().ToLowerInvariant();
            string? bonfires = FindData(starts, "difficulty", "bonfires.tsv");
            if (bonfires == null || MapAtlas.Load(atlasDir) is not { } atlas) return false;
            var labels = Build(game, atlas, bonfires, FindData(starts, "map", "bonfire-areas.tsv"),
                FindData(starts, "map", $"{g}-maps.tsv"), FindData(starts, "bosses", $"{g}.tsv"));
            string text = Format(labels);
            string path = Path.Combine(atlasDir, FileName);
            if (File.Exists(path) && File.ReadAllText(path) == text) return true;
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, text, new UTF8Encoding(false));
            File.Move(tmp, path, overwrite: true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or ArgumentException)
        {
            return false;
        }
    }

    /// <summary>data\&lt;parts&gt;, looked for upwards from each start folder in turn.</summary>
    public static string? FindData(IEnumerable<string?> starts, params string[] parts)
    {
        foreach (var start in starts)
        {
            if (string.IsNullOrEmpty(start)) continue;
            for (var dir = new DirectoryInfo(start); dir != null; dir = dir.Parent)
            {
                string candidate = Path.Combine([dir.FullName, "data", .. parts]);
                if (File.Exists(candidate)) return candidate;
            }
        }
        return null;
    }

    /// <summary>Where the launcher keeps its atlases (MapPage.AtlasDir); dscboot reads the real one (minimap.cpp's default dir).</summary>
    public static string MapsRoot => Common.AppDataPaths.Combine("maps");
}
