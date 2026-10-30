using System.Security.Cryptography;
using System.Text;

namespace DSCollection.Core.Wiki;

/// <summary>
/// A wiki's pictures, cached on the player's PC beside its text (wiki\&lt;source&gt;\images). The pictures are mostly
/// FromSoftware's screenshots and art, not under the wikis' text license: they are kept for the player's own use in
/// the Codex, never committed, shipped or shared, and each is shown with a link to its file page on the wiki.
/// </summary>
public sealed class WikiImages
{
    public string Folder { get; }

    public WikiImages(WikiStore store) => Folder = Path.Combine(store.Folder, "images");

    /// <summary>Where a file lives in the cache, whether or not it has been downloaded.</summary>
    public string PathOf(string file)
    {
        string name = WikiImageNames.Safe(file);
        return Path.Combine(Folder, name);
    }

    /// <summary>The cached picture, or null when it is not downloaded (or the wiki has no such file).</summary>
    public string? Cached(string file) => File.Exists(PathOf(file)) ? PathOf(file) : null;

    bool KnownMissing(string file) => File.Exists(PathOf(file) + ".missing");

    /// <summary>The picture, downloading it now if needed. Null when offline or the wiki has no such file.</summary>
    public async Task<string?> GetAsync(MediaWikiClient client, string file, CancellationToken ct = default)
    {
        if (Cached(file) is { } path) return path;
        if (KnownMissing(file)) return null;
        await DownloadAsync(client, [file], ct);
        return Cached(file);
    }

    /// <summary>Downloads every file not cached yet, 50 links per API request. Returns how many were saved.</summary>
    public async Task<int> DownloadAsync(MediaWikiClient client, IEnumerable<string> files, CancellationToken ct = default,
        IProgress<WikiImportProgress>? progress = null)
    {
        var wanted = files.Select(Wikitext.NormalizeFile).Where(f => f.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase).Where(f => Cached(f) == null && !KnownMissing(f)).ToList();
        Directory.CreateDirectory(Folder);
        int saved = 0, done = 0;
        progress?.Report(new("Downloading images", 0, wanted.Count));
        foreach (var batch in wanted.Chunk(MediaWikiClient.ContentBatch))
        {
            var urls = await client.ImageUrlsAsync(batch, ct: ct);
            foreach (var file in batch)
            {
                ct.ThrowIfCancellationRequested();
                if (!urls.TryGetValue(file, out var url))
                {
                    await File.WriteAllTextAsync(PathOf(file) + ".missing", "", ct);
                    continue;
                }
                try
                {
                    var bytes = await client.DownloadAsync(url, ct);
                    string tmp = PathOf(file) + ".tmp";
                    await File.WriteAllBytesAsync(tmp, bytes, ct);
                    File.Move(tmp, PathOf(file), overwrite: true);
                    saved++;
                }
                catch (HttpRequestException) { /* skipped; tried again on the next run */ }
            }
            done += batch.Length;
            progress?.Report(new("Downloading images", done, wanted.Count, batch[^1]));
        }
        return saved;
    }
}

public static class WikiImageNames
{
    /// <summary>A file name safe on Windows, unique per wiki file: the readable name plus a short hash.</summary>
    public static string Safe(string file)
    {
        string n = Wikitext.NormalizeFile(file);
        string ext = Path.GetExtension(n).ToLowerInvariant();
        // A name like 'Patch 1.07 "glitch"' has no real extension: the whole name is the stem.
        if (ext.Length > 6 || !ext.Skip(1).All(char.IsAsciiLetterOrDigit)) ext = "";
        string stem = new((ext.Length == 0 ? n : Path.GetFileNameWithoutExtension(n)).Select(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '(' or ')' ? c : '_').ToArray());
        if (stem.Length > 60) stem = stem[..60];
        string hash = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(n.ToLowerInvariant())))[..8];
        return $"{stem.Trim()}-{hash}{ext}";
    }
}
