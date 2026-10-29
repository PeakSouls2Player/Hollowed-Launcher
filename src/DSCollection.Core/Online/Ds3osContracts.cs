namespace DSCollection.Core.Online;

// Wire types for the private ds3os game servers. Linked into DSCollection.Server like
// ServerContracts.cs, so BCL only.

/// <summary>
/// Asks to play <paramref name="Game"/> ("Ds3" or "Ds2") on the private server.
/// CollectionPassword is <see cref="CollectionPassword.FromModFiles"/>, without a party code.
/// </summary>
public sealed record Ds3osJoinRequest(string Game, string CollectionPassword);

/// <summary>
/// Where to connect, and the server's public key for the redirect DLL. The server admits this
/// player's SteamID until AdmittedUntil; join again before launching to renew it.
/// GameType is ds3os's name for the game ("DarkSouls3" or "DarkSouls2").
/// </summary>
public sealed record Ds3osJoin(
    string Game,
    string ServerName,
    string Hostname,
    int Port,
    string PublicKey,
    string GameType,
    DateTimeOffset AdmittedUntil);
