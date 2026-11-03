using DSCollection.Core.Model;
using Godot;

namespace DSCollection.Launcher.UI.Shell;

public partial class BossesPage
{
    /// <summary>From Search: the lord's own page, in its world (the shell has already switched to that world).</summary>
    public void OpenBoss(Game game, string id)
    {
        if (_game != game) Show(game);
        if (BossList.For(game).FirstOrDefault(b => b.Id == id) is { } boss)
            Callable.From(() => { if (IsInstanceValid(this)) OpenDetail(boss); }).CallDeferred();
    }
}
