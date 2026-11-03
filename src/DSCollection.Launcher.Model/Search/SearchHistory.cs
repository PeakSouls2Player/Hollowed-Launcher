using System.Text.Json;
using System.Text.Json.Serialization;
using DSCollection.Core.Common;

namespace DSCollection.Launcher.Model.Search;

/// <summary>
/// The last things opened from Search (newest first, at most <see cref="Max"/>), shown when the search box is empty.
/// Kept in search-recent.json in the launcher folder; a missing or broken file is an empty history.
/// </summary>
public sealed class SearchHistory
{
    public const int Max = 8;
    public const string FileName = "search-recent.json";
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };

    readonly string? _path;
    readonly List<SearchEntry> _recent;

    public SearchHistory(string? path)
    {
        _path = path;
        _recent = Read(path);
    }

    /// <summary>The launcher's own history (null path, so in memory only, when the launcher folder cannot be resolved).</summary>
    public static SearchHistory Default()
    {
        try { return new SearchHistory(AppDataPaths.Combine(FileName)); }
        catch (InvalidOperationException) { return new SearchHistory(null); }
    }

    public IReadOnlyList<SearchEntry> Recent => _recent;

    public void Remember(SearchEntry e)
    {
        _recent.RemoveAll(r => r.Kind == e.Kind && r.Key == e.Key && r.Game == e.Game);
        _recent.Insert(0, e with { Aliases = null });
        if (_recent.Count > Max) _recent.RemoveRange(Max, _recent.Count - Max);
        Save();
    }

    /// <summary>Drops an entry that no longer exists (a deleted pin).</summary>
    public void Forget(SearchKind kind, string key)
    {
        if (_recent.RemoveAll(r => r.Kind == kind && r.Key == key) > 0) Save();
    }

    void Save()
    {
        if (_path == null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.WriteAllText(_path, JsonSerializer.Serialize(_recent, Json));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    static List<SearchEntry> Read(string? path)
    {
        try
        {
            return path != null && File.Exists(path) ? JsonSerializer.Deserialize<List<SearchEntry>>(File.ReadAllText(path), Json)?.Where(e => e?.Title != null).Take(Max).ToList() ?? [] : [];
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return []; }
    }
}
