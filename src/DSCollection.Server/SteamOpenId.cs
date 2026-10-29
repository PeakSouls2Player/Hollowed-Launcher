using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using DSCollection.Core.Online;

namespace DSCollection.Server;

/// <summary>Checks a Steam OpenID 2.0 callback with Steam and returns the SteamID64, or null when it is not genuine.</summary>
public interface ISteamOpenIdVerifier
{
    Task<string?> VerifyAsync(IReadOnlyDictionary<string, string> openIdParameters, string expectedReturnTo, CancellationToken ct);
}

public sealed partial class SteamOpenIdVerifier(HttpClient http) : ISteamOpenIdVerifier
{
    public const string Endpoint = "https://steamcommunity.com/openid/login";

    [GeneratedRegex(@"^https://steamcommunity\.com/openid/id/(\d{17})$")]
    private static partial Regex ClaimedId();

    public static string BuildLoginUrl(string returnTo, string realm)
    {
        var query = new Dictionary<string, string>
        {
            ["openid.ns"] = "http://specs.openid.net/auth/2.0",
            ["openid.mode"] = "checkid_setup",
            ["openid.return_to"] = returnTo,
            ["openid.realm"] = realm,
            ["openid.identity"] = "http://specs.openid.net/auth/2.0/identifier_select",
            ["openid.claimed_id"] = "http://specs.openid.net/auth/2.0/identifier_select",
        };
        return Endpoint + "?" + string.Join("&", query.Select(kv => $"{Uri.EscapeDataString(kv.Key)}={Uri.EscapeDataString(kv.Value)}"));
    }

    public async Task<string?> VerifyAsync(IReadOnlyDictionary<string, string> p, string expectedReturnTo, CancellationToken ct)
    {
        if (p.GetValueOrDefault("openid.mode") != "id_res"
            || p.GetValueOrDefault("openid.op_endpoint") != Endpoint
            || p.GetValueOrDefault("openid.return_to") != expectedReturnTo)
            return null;

        var match = ClaimedId().Match(p.GetValueOrDefault("openid.claimed_id") ?? "");
        if (!match.Success || p.GetValueOrDefault("openid.identity") != p["openid.claimed_id"])
            return null;

        var check = p.Where(kv => kv.Key.StartsWith("openid.", StringComparison.Ordinal))
            .ToDictionary(kv => kv.Key, kv => kv.Value);
        check["openid.mode"] = "check_authentication";

        using var response = await http.PostAsync(Endpoint, new FormUrlEncodedContent(check), ct);
        if (!response.IsSuccessStatusCode)
            return null;
        var body = await response.Content.ReadAsStringAsync(ct);
        return body.Split('\n').Any(line => line.Trim() == "is_valid:true") ? match.Groups[1].Value : null;
    }
}

/// <summary>
/// Desktop sign-in: the launcher starts a sign-in, opens the browser, and polls with its
/// state until the Steam callback has issued a token.
/// </summary>
public sealed class PendingSignIns
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);
    private readonly ConcurrentDictionary<string, Entry> _entries = new();

    private sealed record Entry(DateTimeOffset Started, SignInResult? Result);

    public string Start()
    {
        Sweep();
        var state = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16));
        _entries[state] = new Entry(DateTimeOffset.UtcNow, null);
        return state;
    }

    public bool IsPending(string state) => _entries.TryGetValue(state, out var e) && e.Result is null && !Expired(e);

    public void Complete(string state, SignInResult result) =>
        _entries.AddOrUpdate(state, _ => new Entry(DateTimeOffset.UtcNow, result), (_, e) => e with { Result = result });

    /// <summary>Null when unknown or expired; Pending when still waiting; otherwise the result, handed out once.</summary>
    public (bool Known, SignInResult? Result) Poll(string state)
    {
        if (!_entries.TryGetValue(state, out var e) || Expired(e))
            return (false, null);
        if (e.Result is null)
            return (true, null);
        _entries.TryRemove(state, out _);
        return (true, e.Result);
    }

    private static bool Expired(Entry e) => DateTimeOffset.UtcNow - e.Started > Lifetime;

    private void Sweep()
    {
        foreach (var (key, e) in _entries)
            if (Expired(e))
                _entries.TryRemove(key, out _);
    }
}
