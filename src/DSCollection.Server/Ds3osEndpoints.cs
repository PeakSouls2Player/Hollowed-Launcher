using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using DSCollection.Core.Online;

namespace DSCollection.Server;

/// <summary>
/// The private ds3os game servers. Players ask to join through the launcher (signed in, with
/// their Collection build); the ds3os fork then asks <c>/internal/ds3os/admission</c> whether
/// each SteamID that logs in was admitted, and drops everyone else.
/// </summary>
public static class Ds3osEndpoints
{
    public const string KeyHeader = "X-Collection-Key";

    public static void Map(WebApplication app, RouteGroupBuilder api)
    {
        api.MapPost("/ds3os/join", (HttpContext http, Ds3osJoinRequest body, Ds3osAdmissions admissions, ServerSettings settings) =>
        {
            var ds3os = settings.Ds3os;
            if (!ds3os.Servers.TryGetValue(body.Game, out var server) || ds3os.InternalKey.Length == 0)
                return Results.NotFound("There's no private server for that game yet.");
            if (!ds3os.Accepts(body.CollectionPassword))
                return Results.Json("This Collection build isn't allowed on the private server. Update the Collection and try again.",
                    statusCode: StatusCodes.Status403Forbidden);

            var publicKey = server.ReadPublicKey();
            if (publicKey is null)
                return Results.Json("The private server is starting up. Try again in a minute.", statusCode: StatusCodes.Status503ServiceUnavailable);

            var until = DateTimeOffset.UtcNow.Add(ds3os.AdmissionLifetime);
            admissions.Admit(Caller.Of(http), body.Game, body.CollectionPassword, until);

            var hostname = server.LanHostname is { Length: > 0 } lan && IsSameNetwork(ClientAddress(http, ds3os), server)
                ? lan
                : server.Hostname;
            return Results.Ok(new Ds3osJoin(body.Game, server.Name, hostname, server.Port, publicKey, server.GameType, until));
        });

        // Called by the ds3os fork after it has checked the player's Steam ticket.
        app.MapGet("/internal/ds3os/admission", (HttpRequest request, string steamId, string game,
            Ds3osAdmissions admissions, ServerSettings settings) =>
        {
            var ds3os = settings.Ds3os;
            if (ds3os.InternalKey.Length == 0)
                return Results.NotFound();
            if (!FixedTimeEquals(request.Headers[KeyHeader].ToString(), ds3os.InternalKey))
                return Results.Unauthorized();

            var collectionGame = ds3os.Servers.FirstOrDefault(s => s.Value.GameType == game).Key;
            var build = collectionGame is null ? null : admissions.BuildOf(steamId, collectionGame);
            // Re-check the build so dropping it from AcceptedBuilds locks old releases out at once.
            return build is not null && ds3os.Accepts(build)
                ? Results.NoContent()
                : Results.StatusCode(StatusCodes.Status403Forbidden);
        });
    }

    private static IPAddress? ClientAddress(HttpContext http, Ds3osSettings ds3os)
    {
        // Behind Caddy or nginx the connection comes from the proxy; it passes the player's address on.
        if (ds3os.TrustForwardedFor
            && http.Request.Headers["X-Forwarded-For"].ToString().Split(',')[0].Trim() is { Length: > 0 } forwarded
            && IPAddress.TryParse(forwarded, out var address))
            return address;
        return http.Connection.RemoteIpAddress;
    }

    /// <summary>
    /// True when the player is on the server's own network (LAN, or the host PC itself), where the
    /// public address often doesn't loop back through the router.
    /// </summary>
    private static bool IsSameNetwork(IPAddress? client, Ds3osServer server)
    {
        if (client is null)
            return false;
        if (client.IsIPv4MappedToIPv6)
            client = client.MapToIPv4();
        if (IPAddress.IsLoopback(client) || IsPrivate(client))
            return true;
        return server.PublicIp is { Length: > 0 } publicIp && IPAddress.TryParse(publicIp, out var ip) && ip.Equals(client);
    }

    private static bool IsPrivate(IPAddress address)
    {
        if (address.AddressFamily != AddressFamily.InterNetwork)
            return address.IsIPv6SiteLocal || address.IsIPv6UniqueLocal || address.IsIPv6LinkLocal;
        var b = address.GetAddressBytes();
        return b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168);
    }

    private static bool FixedTimeEquals(string a, string b) =>
        CryptographicOperations.FixedTimeEquals(
            SHA256.HashData(Encoding.UTF8.GetBytes(a)), SHA256.HashData(Encoding.UTF8.GetBytes(b)));
}

public sealed class Ds3osSettings
{
    /// <summary>Shared with the ds3os servers (their CollectionAdmissionKey). Empty turns private servers off.</summary>
    public string InternalKey { get; set; } = "";

    /// <summary>
    /// Collection passwords (CollectionPassword.FromModFiles) allowed to play: one per release.
    /// Add the new release's before shipping it; remove old ones to lock those builds out.
    /// </summary>
    public List<string> AcceptedBuilds { get; set; } = [];

    /// <summary>How long a join admits a player. They join again on every launch.</summary>
    public TimeSpan AdmissionLifetime { get; set; } = TimeSpan.FromHours(12);

    /// <summary>Use X-Forwarded-For for the player's address. Only turn on behind your own proxy.</summary>
    public bool TrustForwardedFor { get; set; }

    /// <summary>Keyed by the launcher's game name: "Ds3", "Ds2".</summary>
    public Dictionary<string, Ds3osServer> Servers { get; set; } = [];

    // Blank entries come from unset optional settings (e.g. COLLECTION_PREVIOUS_BUILD) and never match.
    public bool Accepts(string build) =>
        !string.IsNullOrWhiteSpace(build) && AcceptedBuilds.Contains(build, StringComparer.Ordinal);
}

public sealed class Ds3osServer
{
    public string Name { get; set; } = "DSCollection";
    /// <summary>ds3os game type: "DarkSouls3" or "DarkSouls2".</summary>
    public string GameType { get; set; } = "DarkSouls3";
    /// <summary>Public address players connect to (IP or DNS name).</summary>
    public string Hostname { get; set; } = "";
    /// <summary>Address for players on the server's own network, e.g. the host PC's LAN IP. Optional.</summary>
    public string LanHostname { get; set; } = "";
    /// <summary>The router's public IP, so players behind it get LanHostname. Optional.</summary>
    public string PublicIp { get; set; } = "";
    /// <summary>ds3os LoginServerPort.</summary>
    public int Port { get; set; } = 50050;
    /// <summary>The server's RSA public key (PEM). Either this or PublicKeyPath.</summary>
    public string PublicKey { get; set; } = "";
    /// <summary>ds3os's Saved/default/public.key, read on every join so a regenerated key is picked up.</summary>
    public string PublicKeyPath { get; set; } = "";

    public string? ReadPublicKey()
    {
        if (PublicKey.Length > 0)
            return PublicKey;
        if (PublicKeyPath.Length == 0 || !File.Exists(PublicKeyPath))
            return null;
        var key = File.ReadAllText(PublicKeyPath);
        return key.Contains("BEGIN RSA PUBLIC KEY", StringComparison.Ordinal) ? key : null;
    }
}
