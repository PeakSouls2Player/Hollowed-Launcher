using DSCollection.Core.Online;
using DSCollection.Launcher.Model;
using Godot;

namespace DSCollection.Launcher.UI;

/// <summary>
/// The live player count on Home: this launcher beats to the Collection server (which game is running, or none) and
/// shows how many launchers are open and where. Anonymous, a random install id only; off with Settings, Live player count.
/// </summary>
public partial class LauncherRoot
{
    PlayerCountReporter? _players;

    /// <summary>Same server as Multiplayer (DSC_SERVER, else the local test server).</summary>
    static Uri PlayersServer => new(System.Environment.GetEnvironmentVariable("DSC_SERVER") ?? "http://localhost:5080/");

    void ApplyPlayerCount()
    {
        if (_ui.LivePlayerCount == (_players != null)) return;
        if (!_ui.LivePlayerCount)
        {
            var leaving = _players!;
            _players = null;
            _ = leaving.LeaveAsync(TimeSpan.FromSeconds(2)).ContinueWith(_ => leaving.Dispose());
            _home.ShowPlayerCount(null);
            return;
        }
        string id = PlayerCountReporter.InstallIdAt(Path.Combine(LauncherSettings.DefaultDirectory, "install-id"));
        _players = new PlayerCountReporter(PlayersServer, id, CollectionVersion, () => RunningGame()?.ToString());
        var mine = _players;
        _players.Updated += count => PerfProbe.Deferred("LauncherRoot.Players:32", () =>
        {
            if (IsInstanceValid(this) && _players == mine && IsInsideTree()) _home.ShowPlayerCount(count);
        }).CallDeferred();
        _players.Start();
    }

    /// <summary>On close: the count drops at once instead of after the server's expiry. Waits at most 0.8 s.</summary>
    async Task LeavePlayerCountAsync()
    {
        if (_players is not { } leaving) return;
        _players = null;
        await leaving.LeaveAsync(TimeSpan.FromSeconds(0.8));
        leaving.Dispose();
    }
}
