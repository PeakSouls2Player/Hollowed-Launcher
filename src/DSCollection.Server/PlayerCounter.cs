using System.Collections.Concurrent;
using DSCollection.Core.Online;

namespace DSCollection.Server;

/// <summary>
/// The live player count: every open launcher beats every 30 s and counts until it leaves or misses three beats.
/// Anonymous and in memory only. Nothing about a player is written to disk, and the count needs no sign-in.
/// </summary>
public sealed class PlayerCounter(TimeProvider clock)
{
    /// <summary>A launcher that stops beating (crash, lost network) drops out after this long.</summary>
    public static readonly TimeSpan Expiry = TimeSpan.FromSeconds(95);
    /// <summary>Launchers one address may count as. Stops one machine inflating the count; a household fits under it.</summary>
    public const int PerAddress = 8;
    /// <summary>Upper bound on tracked launchers, so a flood of made-up ids cannot grow memory without end.</summary>
    public const int MaxTracked = 100_000;

    public static readonly IReadOnlySet<string> Games = new HashSet<string>(StringComparer.Ordinal) { "Dsr", "Ds2", "Ds3" };

    private sealed record Entry(string? Game, string Address, DateTimeOffset LastBeat);

    private readonly ConcurrentDictionary<string, Entry> _entries = new(StringComparer.Ordinal);

    /// <summary>Records a beat. False when the beat is refused (bad id or game, or that address is at its limit).</summary>
    public bool Beat(PlayerHeartbeat beat, string address)
    {
        if (!Guid.TryParseExact(beat.InstallId, "N", out _))
            return false;
        if (beat.Game is { } g && !Games.Contains(g))
            return false;
        var now = clock.GetUtcNow();
        if (!_entries.ContainsKey(beat.InstallId))
        {
            Sweep(now);
            if (_entries.Count >= MaxTracked)
                return false;
            if (_entries.Values.Count(e => e.Address == address) >= PerAddress)
                return false;
        }
        _entries[beat.InstallId] = new Entry(beat.Game, address, now);
        return true;
    }

    public void Leave(string installId) => _entries.TryRemove(installId, out _);

    public PlayerCount Snapshot()
    {
        var now = clock.GetUtcNow();
        Sweep(now);
        var live = _entries.Values.ToList();
        var inGame = Games.ToDictionary(g => g, g => live.Count(e => e.Game == g));
        return new PlayerCount(live.Count, live.Count(e => e.Game is null), inGame, now);
    }

    private void Sweep(DateTimeOffset now)
    {
        foreach (var (id, entry) in _entries)
            if (now - entry.LastBeat > Expiry)
                _entries.TryRemove(id, out _);
    }
}
