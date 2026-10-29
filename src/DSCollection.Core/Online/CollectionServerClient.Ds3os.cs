using DSCollection.Core.Model;

namespace DSCollection.Core.Online;

public sealed partial class CollectionServerClient
{
    /// <summary>
    /// Admits this player to the private ds3os server for <paramref name="game"/> and returns
    /// what <see cref="Ds3osLauncher"/> needs. Throws <see cref="CollectionServerException"/>
    /// with a player-facing message when the build is not allowed or the game has no server.
    /// </summary>
    /// <param name="collectionPassword">From <see cref="CollectionPassword.FromModFiles"/>, without a party code.</param>
    public Task<Ds3osJoin> JoinDs3osAsync(Game game, string collectionPassword, CancellationToken ct = default) =>
        SendAsync<Ds3osJoin>(HttpMethod.Post, "ds3os/join", new Ds3osJoinRequest(game.ToString(), collectionPassword), ct);
}
