using DSCollection.Launcher.Model.Pvp;
using DSCollection.Launcher.UI.Render;
using DSCollection.Launcher.UI.Shell;
using Godot;

namespace DSCollection.Launcher.UI.Pvp;

/// <summary>
/// A Boss Mode fighter on a stage (the picker and the lobby line-up): the chr the roster fights as, in the Bosses
/// page's pose and light. Usually that is the Bosses page's own model; where the fight's model is another phase (the
/// Nameless King rides his dragon there, but fights on foot here), the roster's chr alone. No size caption: the
/// boss's name and numbers sit beside every Boss Mode stage, and a small stage's model ran over the caption.
/// </summary>
public static class BossStage
{
    public static async Task<bool> Show(CharacterView stage, BossFighter boss, Func<bool> current)
    {
        stage.Studio = true;
        bool ok;
        var entry = BossList.For(boss.Game).FirstOrDefault(e => e.Id == boss.BossId);
        var models = BossAssets.Entry(boss.Game, boss.BossId)?.Models;
        if (entry != null && models is { Count: > 0 } && models[0].Split('[')[0] == boss.Chr)
            ok = await BossesPage.ShowModel(stage, boss.Game, entry, current, mannequin: false);
        else
        {
            stage.ShowPending();
            var model = await BossAssets.LoadChrAsync(boss.Game, boss.Chr);
            if (!current() || !GodotObject.IsInstanceValid(stage) || !stage.IsInsideTree()) return false;
            ok = model != null;
            if (model != null) stage.ShowItem(model.Part, "", BossAssets.PoseViewYaw(boss.Game, boss.Chr));
        }
        if (ok && GodotObject.IsInstanceValid(stage)) stage.SetStatus("");
        return ok;
    }
}
