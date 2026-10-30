using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using DSCollection.Core.Model;

namespace DSCollection.Core.Wiki;

/// <summary>What the Codex records about one imported wiki, shown in its credits.</summary>
public sealed record WikiSourceInfo(
    string Id, string Name, string PageUrl, string License, string LicenseUrl,
    DateTimeOffset RetrievedUtc, int Pages, int Redirects, bool Complete, string Method);

/// <summary>
/// One wiki's copy on disk, in %LocalAppData%\DSCollection\wiki\&lt;source id&gt;\:
/// pages.jsonl.gz (one page per line), redirects.tsv (from, to), source.json (credits) and, while an import runs,
/// pending.jsonl (pages fetched so far, so an interrupted import picks up where it stopped).
/// The copy lives on the player's PC only; nothing from a wiki is kept in the repo.
/// </summary>
public sealed class WikiStore
{
    public string Folder { get; }

    public WikiStore(string folder) => Folder = folder;

    public static string DefaultRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DSCollection", "wiki");

    /// <summary>
    /// Copies in a wiki that was downloaded by a tool started from a Windows packaged app (the Claude app): Windows
    /// keeps what such programs write under AppData in the app's own folder (Packages\&lt;app&gt;\LocalCache\Local),
    /// where a launcher started normally cannot see it. A copy is taken when it is newer than the one here; pictures
    /// already here are kept. Returns the sources copied.
    /// </summary>
    public static List<string> AdoptPackagedCopies(string? root = null, string? localAppData = null)
    {
        var adopted = new List<string>();
        localAppData ??= Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        root ??= DefaultRoot;
        string packages = Path.Combine(localAppData, "Packages");
        if (!Directory.Exists(packages)) return adopted;
        foreach (var app in Directory.EnumerateDirectories(packages))
        {
            string wiki = Path.Combine(app, "LocalCache", "Local", "DSCollection", "wiki");
            if (!Directory.Exists(wiki) || Path.GetFullPath(wiki).Equals(Path.GetFullPath(root), StringComparison.OrdinalIgnoreCase)) continue;
            foreach (var from in Directory.EnumerateDirectories(wiki))
            {
                string to = Path.Combine(root, Path.GetFileName(from));
                var theirs = new FileInfo(Path.Combine(from, "pages.jsonl.gz"));
                var ours = new FileInfo(Path.Combine(to, "pages.jsonl.gz"));
                if (!theirs.Exists || (ours.Exists && ours.LastWriteTimeUtc >= theirs.LastWriteTimeUtc && ours.Length > 0)) continue;
                CopyTree(from, to);
                adopted.Add(Path.GetFileName(from));
            }
        }
        return adopted;
    }

    static void CopyTree(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var file in Directory.EnumerateFiles(from))
        {
            string name = Path.GetFileName(file);
            if (name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)) continue;
            string target = Path.Combine(to, name);
            // Pictures never change under one name: keep ours. The text files are replaced.
            if (Path.GetFileName(from) == "images" && File.Exists(target)) continue;
            File.Copy(file, target, overwrite: true);
        }
        foreach (var dir in Directory.EnumerateDirectories(from)) CopyTree(dir, Path.Combine(to, Path.GetFileName(dir)));
    }

    public static WikiStore For(WikiSource source, string? root = null) => new(Path.Combine(root ?? DefaultRoot, source.Id));

    string PagesPath => Path.Combine(Folder, "pages.jsonl.gz");
    string PendingPath => Path.Combine(Folder, "pending.jsonl");
    string RedirectsPath => Path.Combine(Folder, "redirects.tsv");
    string InfoPath => Path.Combine(Folder, "source.json");

    public bool Exists => File.Exists(PagesPath);

    static readonly JsonSerializerOptions Json = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
    };

    public WikiSourceInfo? LoadInfo() =>
        File.Exists(InfoPath) ? JsonSerializer.Deserialize<WikiSourceInfo>(File.ReadAllText(InfoPath), Json) : null;

    public IEnumerable<WikiPage> LoadPages()
    {
        if (!Exists) yield break;
        using var reader = new StreamReader(new GZipStream(File.OpenRead(PagesPath), CompressionMode.Decompress), Encoding.UTF8);
        while (reader.ReadLine() is { } line)
            if (line.Length > 0 && JsonSerializer.Deserialize<WikiPage>(line, Json) is { } page)
                yield return page;
    }

    /// <summary>Pages fetched by an import that did not finish.</summary>
    public IEnumerable<WikiPage> LoadPending()
    {
        if (!File.Exists(PendingPath)) yield break;
        foreach (var line in File.ReadLines(PendingPath))
        {
            WikiPage? page = null;
            // The last line of an interrupted import can be cut short.
            try { page = JsonSerializer.Deserialize<WikiPage>(line, Json); } catch (JsonException) { }
            if (page != null) yield return page;
        }
    }

    public List<(string From, string To)> LoadRedirects() =>
        !File.Exists(RedirectsPath) ? [] : File.ReadLines(RedirectsPath)
            .Select(l => l.Split('\t')).Where(f => f.Length == 2).Select(f => (f[0], f[1])).ToList();

    /// <summary>Appends fetched pages to pending.jsonl and flushes, so a crash loses at most the batch in flight.</summary>
    public void AppendPending(IEnumerable<WikiPage> pages)
    {
        Directory.CreateDirectory(Folder);
        using var w = new StreamWriter(PendingPath, append: true, Encoding.UTF8);
        foreach (var p in pages) w.WriteLine(JsonSerializer.Serialize(p, Json));
    }

    /// <summary>Writes the finished copy (replacing the old one in one move) and clears pending.jsonl.</summary>
    public void Commit(IEnumerable<WikiPage> pages, IEnumerable<(string From, string To)> redirects, WikiSourceInfo info)
    {
        Directory.CreateDirectory(Folder);
        string tmp = PagesPath + ".tmp";
        int count = 0;
        using (var w = new StreamWriter(new GZipStream(File.Create(tmp), CompressionLevel.SmallestSize), Encoding.UTF8))
            foreach (var p in pages.OrderBy(p => p.Title, StringComparer.Ordinal))
            {
                w.WriteLine(JsonSerializer.Serialize(p, Json));
                count++;
            }
        File.Move(tmp, PagesPath, overwrite: true);
        var reds = redirects.ToList();
        File.WriteAllLines(RedirectsPath, reds.Select(r => $"{Clean(r.From)}\t{Clean(r.To)}"));
        File.WriteAllText(InfoPath, JsonSerializer.Serialize(info with { Pages = count, Redirects = reds.Count }, new JsonSerializerOptions(Json) { WriteIndented = true }));
        if (File.Exists(PendingPath)) File.Delete(PendingPath);
    }

    static string Clean(string s) => s.Replace('\t', ' ').Replace('\n', ' ').Replace('\r', ' ');

    /// <summary>Deletes the copy (Settings: "remove downloaded wiki").</summary>
    public void Delete()
    {
        if (Directory.Exists(Folder)) Directory.Delete(Folder, recursive: true);
    }
}

/// <summary>Which pictures an import downloads: none, each page's main (infobox) picture, or every picture.
/// Pictures not downloaded are fetched when their page is opened.</summary>
public enum WikiImageScope { None, Main, All }

/// <summary>Progress of an import: <paramref name="Done"/> of <paramref name="Total"/> in the current phase.</summary>
public sealed record WikiImportProgress(string Phase, int Done, int Total, string? Detail = null);

/// <summary>Copies a wiki into a <see cref="WikiStore"/>: the whole wiki the first time, then only changed pages.</summary>
public static class WikiImporter
{
    /// <summary>
    /// Lists the wiki's pages, fetches the ones that are new or changed since the last import (or were not reached by an
    /// interrupted one), drops pages the wiki deleted, and commits. <paramref name="maxPages"/> limits a trial run.
    /// </summary>
    public static async Task<WikiSourceInfo> ImportAsync(
        WikiSource source, MediaWikiClient client, WikiStore store,
        IProgress<WikiImportProgress>? progress = null, int? maxPages = null, CancellationToken ct = default,
        WikiImageScope images = WikiImageScope.Main)
    {
        var have = new Dictionary<string, WikiPage>(StringComparer.Ordinal);
        foreach (var p in store.LoadPages()) have[p.Title] = p;
        foreach (var p in store.LoadPending()) have[p.Title] = p;

        progress?.Report(new("Listing pages", 0, 0));
        var listed = await client.ListPagesAsync(ct);
        if (maxPages is int max) listed = listed.Take(max).ToList();
        var wanted = listed.Where(l => !have.TryGetValue(l.Title, out var p) || p.RevisionId != l.Revision).Select(l => l.Title).ToList();

        int done = 0;
        progress?.Report(new("Downloading pages", 0, wanted.Count));
        foreach (var batch in wanted.Chunk(MediaWikiClient.ContentBatch))
        {
            var pages = (await client.FetchAsync(batch, ct)).Select(p => WikiClassifier.Classify(p, source.DefaultGame)).ToList();
            store.AppendPending(pages);
            foreach (var p in pages) have[p.Title] = p;
            done += batch.Length;
            progress?.Report(new("Downloading pages", done, wanted.Count, batch[^1]));
        }

        progress?.Report(new("Listing redirects", 0, 0));
        // Redirects only help old link names resolve: without them the copy is still worth keeping.
        List<(string From, string To)> redirects;
        try { redirects = await client.ListRedirectsAsync(ct); }
        catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException)
        {
            progress?.Report(new("Redirects skipped", 0, 0, ex.Message));
            redirects = store.LoadRedirects();
        }

        var keep = listed.Select(l => l.Title).ToHashSet(StringComparer.Ordinal);
        var info = Info(source, complete: maxPages == null, method: "api");
        store.Commit(have.Values.Where(p => keep.Contains(p.Title)), redirects, info);
        if (images != WikiImageScope.None)
        {
            // Text first, so a stopped picture download still leaves a usable wiki; pictures resume on the next run.
            var files = have.Values.Where(p => keep.Contains(p.Title))
                .SelectMany(p => Wikitext.Render(p.Wikitext).Images.Take(images == WikiImageScope.All ? int.MaxValue : 1));
            await new WikiImages(store).DownloadAsync(client, files, ct, progress);
        }
        progress?.Report(new("Done", wanted.Count, wanted.Count));
        return store.LoadInfo()!;
    }

    /// <summary>
    /// Imports a MediaWiki XML export (the wiki's own database dump, .xml or .xml.gz): no requests to the wiki at all.
    /// Fandom offers these on each wiki's Special:Statistics page.
    /// </summary>
    public static WikiSourceInfo ImportDump(WikiSource source, string dumpPath, WikiStore store, IProgress<WikiImportProgress>? progress = null)
    {
        using var file = File.OpenRead(dumpPath);
        using Stream stream = dumpPath.EndsWith(".gz", StringComparison.OrdinalIgnoreCase) ? new GZipStream(file, CompressionMode.Decompress) : file;
        var pages = new List<WikiPage>();
        var redirects = new List<(string, string)>();
        foreach (var entry in WikiDumpReader.Read(stream, source.Id))
        {
            if (entry.RedirectTo is { } to) redirects.Add((entry.Page.Title, to));
            else pages.Add(WikiClassifier.Classify(entry.Page, source.DefaultGame));
            if (pages.Count % 500 == 0) progress?.Report(new("Reading dump", pages.Count, 0));
        }
        store.Commit(pages, redirects, Info(source, complete: true, method: "dump " + Path.GetFileName(dumpPath)));
        return store.LoadInfo()!;
    }

    static WikiSourceInfo Info(WikiSource s, bool complete, string method) =>
        new(s.Id, s.Name, s.PageUrl, s.License, s.LicenseUrl, DateTimeOffset.UtcNow, 0, 0, complete, method);
}
