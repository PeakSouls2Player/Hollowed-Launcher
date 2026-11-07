using DSCollection.Core.Model;
using Xunit;

namespace DSCollection.Core.Tests;

/// <summary>
/// A fact that mounts a fake install through the real mount code, which refuses while the real game runs on this PC (it
/// checks the process by name). Skipped then, instead of failing on the machine's state.
/// </summary>
public sealed class GameAtRestFactAttribute : FactAttribute
{
    public GameAtRestFactAttribute(Game game)
    {
        bool running;
        try { running = global::DSCollection.Core.Launch.ModMount.IsGameRunning(game); } catch (Exception) { running = false; }
        if (running) Skip = $"{game} is running on this PC: the mount refuses while it runs";
    }
}
