using System.Net;
using System.Text.Json;

namespace DSCollection.Core.Wiki;

/// <summary>
/// Reads a MediaWiki site through its api.php, politely: one request at a time with a pause between requests,
/// maxlag so a busy wiki can push back, Retry-After honoured, and a User-Agent that names the tool, as the
/// MediaWiki API etiquette asks. Article namespace only.
/// </summary>
public sealed class MediaWikiClient
{
    /// <summary>The most pages one content request may ask for (the API's limit for non-bot users).</summary>
    public const int ContentBatch = 50;

    public const string UserAgent = "DSCollection-Launcher/0.1 (offline wiki cache for a personal Dark Souls launcher; https://github.com/PeakSouls2Player/Hollowed-Launcher)";

    readonly HttpClient _http;
    readonly WikiSource _source;
    readonly TimeSpan _pause;
    DateTime _last = DateTime.MinValue;

    /// <param name="pause">Wait between requests. One second by default; tests pass zero.</param>
    public MediaWikiClient(HttpClient http, WikiSource source, TimeSpan? pause = null)
    {
        _http = http;
        _source = source;
        _pause = pause ?? TimeSpan.FromSeconds(1);
        if (!_http.DefaultRequestHeaders.UserAgent.Any())
            _http.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
    }

    public static HttpClient CreateHttp() =>
        new(new HttpClientHandler { AutomaticDecompression = DecompressionMethods.All }) { Timeout = TimeSpan.FromSeconds(60) };

    /// <summary>Every article (not redirects) with its latest revision id, 500 per request.</summary>
    public async Task<List<(string Title, long Revision)>> ListPagesAsync(CancellationToken ct = default)
    {
        var list = new List<(string, long)>();
        await foreach (var doc in QueryAllAsync(new()
        {
            ["generator"] = "allpages", ["gapnamespace"] = "0", ["gapfilterredir"] = "nonredirects", ["gaplimit"] = "max",
            ["prop"] = "info",
        }, ct))
        {
            if (!doc.RootElement.TryGetProperty("query", out var q) || !q.TryGetProperty("pages", out var pages)) continue;
            foreach (var p in pages.EnumerateArray())
                if (p.TryGetProperty("title", out var t) && p.TryGetProperty("lastrevid", out var r))
                    list.Add((t.GetString()!, r.GetInt64()));
        }
        return list;
    }

    /// <summary>Every redirect in the article namespace as (from, to), so links to old names still open the page.</summary>
    public async Task<List<(string From, string To)>> ListRedirectsAsync(CancellationToken ct = default)
    {
        var list = new List<(string, string)>();
        await foreach (var doc in QueryAllAsync(new()
        {
            ["generator"] = "allpages", ["gapnamespace"] = "0", ["gapfilterredir"] = "nonredirects", ["gaplimit"] = "max",
            ["prop"] = "redirects", ["rdnamespace"] = "0", ["rdlimit"] = "max", ["rdprop"] = "title",
        }, ct))
        {
            if (!doc.RootElement.TryGetProperty("query", out var q) || !q.TryGetProperty("pages", out var pages)) continue;
            foreach (var p in pages.EnumerateArray())
                if (p.TryGetProperty("title", out var to) && p.TryGetProperty("redirects", out var reds))
                    foreach (var r in reds.EnumerateArray())
                        list.Add((r.GetProperty("title").GetString()!, to.GetString()!));
        }
        return list;
    }

    /// <summary>Latest text, revision and visible categories of up to <see cref="ContentBatch"/> pages.</summary>
    public async Task<List<WikiPage>> FetchAsync(IReadOnlyList<string> titles, CancellationToken ct = default)
    {
        if (titles.Count > ContentBatch) throw new ArgumentException($"at most {ContentBatch} titles per request");
        var byTitle = new Dictionary<string, (long Rev, DateTimeOffset Ts, string Text, List<string> Cats)>();
        await foreach (var doc in QueryAllAsync(new()
        {
            ["titles"] = string.Join('|', titles),
            ["prop"] = "revisions|categories", ["rvprop"] = "ids|timestamp|content", ["rvslots"] = "main",
            ["cllimit"] = "max", ["clshow"] = "!hidden",
        }, ct))
        {
            if (!doc.RootElement.TryGetProperty("query", out var q) || !q.TryGetProperty("pages", out var pages)) continue;
            foreach (var p in pages.EnumerateArray())
            {
                if (p.TryGetProperty("missing", out _) || !p.TryGetProperty("title", out var t)) continue;
                string title = t.GetString()!;
                if (!byTitle.TryGetValue(title, out var entry)) entry = (0, default, "", []);
                // Continuations repeat a page with only the next categories; the revision comes once.
                if (p.TryGetProperty("revisions", out var revs) && revs.GetArrayLength() > 0)
                {
                    var rev = revs[0];
                    var slot = rev.GetProperty("slots").GetProperty("main");
                    string text = slot.TryGetProperty("content", out var c) ? c.GetString() ?? "" : "";
                    entry = (rev.GetProperty("revid").GetInt64(), DateTimeOffset.Parse(rev.GetProperty("timestamp").GetString()!), text, entry.Cats);
                }
                if (p.TryGetProperty("categories", out var cats))
                    foreach (var cat in cats.EnumerateArray())
                        entry.Cats.Add(StripNamespace(cat.GetProperty("title").GetString()!));
                byTitle[title] = entry;
            }
        }
        return byTitle.Where(kv => kv.Value.Rev != 0)
            .Select(kv => new WikiPage(_source.Id, kv.Key, kv.Value.Rev, kv.Value.Ts, kv.Value.Cats.Distinct().ToList(), kv.Value.Text))
            .ToList();
    }

    static string StripNamespace(string title) => title.IndexOf(':') is var i and >= 0 ? title[(i + 1)..] : title;

    /// <summary>Runs a query and follows its "continue" blocks until the result is complete.</summary>
    async IAsyncEnumerable<JsonDocument> QueryAllAsync(Dictionary<string, string> query, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        var cont = new Dictionary<string, string>();
        while (true)
        {
            var args = new Dictionary<string, string>(query) { ["action"] = "query" };
            foreach (var kv in cont) args[kv.Key] = kv.Value;
            var doc = await RequestAsync(args, ct);
            yield return doc;
            if (!doc.RootElement.TryGetProperty("continue", out var c)) yield break;
            cont = c.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.ToString());
        }
    }

    async Task<JsonDocument> RequestAsync(Dictionary<string, string> args, CancellationToken ct)
    {
        args["format"] = "json";
        args["formatversion"] = "2";
        args["maxlag"] = "5";
        for (int attempt = 0; ; attempt++)
        {
            var wait = _last + _pause - DateTime.UtcNow;
            if (wait > TimeSpan.Zero) await Task.Delay(wait, ct);
            _last = DateTime.UtcNow;

            // POST keeps 50 long titles out of the URL; the API accepts queries either way.
            using var response = await _http.PostAsync(_source.ApiUrl, new FormUrlEncodedContent(args), ct);
            TimeSpan? retry = response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable
                ? response.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(5 << Math.Min(attempt, 4))
                : null;
            if (retry == null)
            {
                response.EnsureSuccessStatusCode();
                var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
                if (!doc.RootElement.TryGetProperty("error", out var error)) return doc;
                string code = error.TryGetProperty("code", out var cd) ? cd.GetString() ?? "" : "";
                if (code != "maxlag" && code != "ratelimited")
                    throw new InvalidOperationException($"{_source.Name}: {code}: {(error.TryGetProperty("info", out var info) ? info.GetString() : "")}");
                retry = TimeSpan.FromSeconds(5 << Math.Min(attempt, 4));
            }
            if (attempt >= 6) throw new HttpRequestException($"{_source.Name} kept asking to slow down; try again later.");
            await Task.Delay(retry.Value, ct);
        }
    }
}
