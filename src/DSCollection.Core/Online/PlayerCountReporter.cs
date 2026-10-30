using System.Net.Http.Json;

namespace DSCollection.Core.Online;

/// <summary>
/// Keeps this launcher in the Collection server's live player count and brings the count back: a beat every
/// 30 s saying which game is running (null = in the launcher), and a leave on close. Anonymous: the server only
/// sees a random install id. BCL only; Updated fires on a pool thread, so callers marshal to their UI thread.
/// </summary>
public sealed class PlayerCountReporter : IDisposable
{
    public static readonly TimeSpan DefaultInterval = TimeSpan.FromSeconds(30);

    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly string _installId;
    private readonly string _version;
    private readonly Func<string?> _currentGame;
    private readonly TimeSpan _interval;
    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _wake = new(0);
    private Task? _loop;
    private string? _lastGame;

    /// <summary>The latest count; null when the server could not be reached on the last beat.</summary>
    public PlayerCount? Latest { get; private set; }

    /// <summary>After every beat: the count, or null when the server is unreachable.</summary>
    public event Action<PlayerCount?>? Updated;

    /// <param name="currentGame">The game running now ("Dsr", "Ds2", "Ds3") or null; called before each beat.</param>
    public PlayerCountReporter(Uri server, string installId, string collectionVersion, Func<string?> currentGame,
        HttpClient? http = null, TimeSpan? interval = null)
    {
        _ownsHttp = http is null;
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
        _http.BaseAddress ??= server;
        _installId = installId;
        _version = collectionVersion;
        _currentGame = currentGame;
        _interval = interval ?? DefaultInterval;
    }

    /// <summary>Reads the install id from <paramref name="path"/>, making one the first time.</summary>
    public static string InstallIdAt(string path)
    {
        try
        {
            if (File.Exists(path) && File.ReadAllText(path).Trim() is var id && Guid.TryParseExact(id, "N", out _))
                return id;
            var made = Guid.NewGuid().ToString("N");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, made);
            return made;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Unwritable folder: count this run under a throwaway id.
            return Guid.NewGuid().ToString("N");
        }
    }

    public void Start() => _loop ??= Task.Run(() => RunAsync(_stop.Token));

    /// <summary>Beats now instead of at the next tick (a game just started or closed).</summary>
    public void Nudge() => _wake.Release();

    /// <summary>One beat: tells the server which game is running and returns the count (null when unreachable).</summary>
    public async Task<PlayerCount?> BeatAsync(CancellationToken ct = default)
    {
        string? game;
        try { game = _currentGame(); }
        catch { game = _lastGame; }
        _lastGame = game;
        try
        {
            using var response = await _http.PostAsJsonAsync("players/heartbeat",
                new PlayerHeartbeat(_installId, game, _version), ServerJson.Options, ct);
            Latest = response.IsSuccessStatusCode
                ? await response.Content.ReadFromJsonAsync<PlayerCount>(ServerJson.Options, ct)
                : null;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException
                                      && !ct.IsCancellationRequested)
        {
            Latest = null;
        }
        Updated?.Invoke(Latest);
        return Latest;
    }

    private async Task RunAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await BeatAsync(ct);
                // Wakes early on Nudge, or when the running game changed since the beat (checked every 2 s).
                var until = DateTime.UtcNow + _interval;
                while (DateTime.UtcNow < until && !await _wake.WaitAsync(TimeSpan.FromSeconds(2), ct))
                {
                    string? now;
                    try { now = _currentGame(); } catch { now = _lastGame; }
                    if (now != _lastGame) break;
                }
            }
            catch (OperationCanceledException) { return; }
        }
    }

    /// <summary>Stops beating and tells the server this launcher left, so the count drops at once.</summary>
    public async Task LeaveAsync(TimeSpan timeout)
    {
        _stop.Cancel();
        using var cts = new CancellationTokenSource(timeout);
        try
        {
            using var _ = await _http.PostAsJsonAsync("players/leave", new PlayerLeave(_installId), ServerJson.Options, cts.Token);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            // The server drops a silent launcher after Expiry anyway.
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        if (_ownsHttp) _http.Dispose();
    }
}
