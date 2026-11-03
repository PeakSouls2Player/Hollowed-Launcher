using System.Net;
using System.Net.Http.Headers;

namespace DSCollection.Core.Update;

/// <summary>Where a feed's files come from: a folder (a local test feed, a USB stick) or an HTTPS base URL.</summary>
public abstract class UpdateSource : IDisposable
{
    public abstract string Describe { get; }

    /// <summary>A whole (small) feed file: the channel, its signature, a manifest.</summary>
    public abstract Task<byte[]> GetAsync(string relPath, CancellationToken ct);

    /// <summary>Bytes offset..+length of a feed file.</summary>
    public abstract Task<byte[]> GetRangeAsync(string relPath, long offset, long length, CancellationToken ct);

    public virtual void Dispose() { }

    /// <summary>http(s)://... (HTTPS only, except http://localhost and 127.0.0.1 for tests), file://..., or a folder path.</summary>
    public static UpdateSource Open(string feed, HttpMessageHandler? handler = null)
    {
        if (Uri.TryCreate(feed, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeHttp))
        {
            if (u.Scheme == Uri.UriSchemeHttp && !u.IsLoopback) throw new UpdateException("update feeds must use https://");
            return new HttpUpdateSource(u, handler);
        }
        if (Uri.TryCreate(feed, UriKind.Absolute, out var f) && f.IsFile) return new FolderUpdateSource(f.LocalPath);
        return new FolderUpdateSource(feed);
    }
}

public sealed class FolderUpdateSource(string root) : UpdateSource
{
    public override string Describe => root;

    string Full(string rel)
    {
        string p = Path.GetFullPath(Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar)));
        if (!File.Exists(p)) throw new UpdateException($"the update feed has no {rel}");
        return p;
    }

    public override async Task<byte[]> GetAsync(string relPath, CancellationToken ct) => await File.ReadAllBytesAsync(Full(relPath), ct).ConfigureAwait(false);

    public override async Task<byte[]> GetRangeAsync(string relPath, long offset, long length, CancellationToken ct)
    {
        await using var fs = new FileStream(Full(relPath), FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, true);
        if (offset + length > fs.Length) throw new UpdateException($"{relPath} is shorter than the manifest says");
        fs.Position = offset;
        var buf = new byte[length];
        await fs.ReadExactlyAsync(buf, ct).ConfigureAwait(false);
        return buf;
    }
}

public sealed class HttpUpdateSource : UpdateSource
{
    readonly Uri _base;
    readonly HttpClient _http;
    public int Attempts { get; init; } = 4;

    public HttpUpdateSource(Uri baseUri, HttpMessageHandler? handler = null)
    {
        _base = baseUri.AbsoluteUri.EndsWith('/') ? baseUri : new Uri(baseUri.AbsoluteUri + "/");
        _http = handler is null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
        _http.Timeout = TimeSpan.FromMinutes(5);
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("DSCollection-Updater/1");
    }

    public override string Describe => _base.AbsoluteUri;

    public override Task<byte[]> GetAsync(string relPath, CancellationToken ct) => SendAsync(relPath, null, ct);

    public override Task<byte[]> GetRangeAsync(string relPath, long offset, long length, CancellationToken ct) =>
        SendAsync(relPath, (offset, length), ct);

    async Task<byte[]> SendAsync(string relPath, (long Offset, long Length)? range, CancellationToken ct)
    {
        var uri = new Uri(_base, relPath);
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, uri);
                if (range is { } r) req.Headers.Range = new RangeHeaderValue(r.Offset, r.Offset + r.Length - 1);
                using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                if (resp.StatusCode == HttpStatusCode.NotFound) throw new UpdateException($"the update feed has no {relPath}");
                resp.EnsureSuccessStatusCode();
                var bytes = await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
                if (range is { } rr)
                {
                    // A server that ignores Range sends the whole file (200): cut the piece out of it.
                    if (resp.StatusCode == HttpStatusCode.OK)
                    {
                        if (bytes.LongLength < rr.Offset + rr.Length) throw new UpdateException($"{relPath} is shorter than the manifest says");
                        bytes = bytes.AsSpan((int)rr.Offset, (int)rr.Length).ToArray();
                    }
                    else if (bytes.LongLength != rr.Length) throw new HttpRequestException($"short range read of {relPath}");
                }
                return bytes;
            }
            catch (Exception e) when (attempt < Attempts && !ct.IsCancellationRequested && e is HttpRequestException or IOException or TaskCanceledException)
            {
                await Task.Delay(TimeSpan.FromSeconds(Math.Pow(2, attempt)), ct).ConfigureAwait(false);
            }
        }
    }

    public override void Dispose() => _http.Dispose();
}
