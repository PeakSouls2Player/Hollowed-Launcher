namespace DSCollection.Core.Online;

// Wire types for the live player count. Linked into DSCollection.Server like ServerContracts.cs:
// BCL only, no launcher types. Games travel as the Game enum's names ("Dsr", "Ds2", "Ds3").

/// <summary>
/// One launcher saying it is open. InstallId is a random id the launcher made for itself (no account, no Steam id);
/// Game is the game running now, null while the player sits in the launcher.
/// </summary>
public sealed record PlayerHeartbeat(string InstallId, string? Game, string CollectionVersion);

public sealed record PlayerLeave(string InstallId);

/// <summary>How many launchers are open right now, and which game each of them is in.</summary>
public sealed record PlayerCount(int Online, int InLauncher, IReadOnlyDictionary<string, int> InGame, DateTimeOffset At)
{
    public int Playing(string game) => InGame.GetValueOrDefault(game);
}
