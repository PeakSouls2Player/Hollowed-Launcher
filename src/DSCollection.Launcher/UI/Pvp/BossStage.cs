using DSCollection.Launcher.Model.Pvp;
using DSCollection.Launcher.UI.Render;
using Godot;

namespace DSCollection.Launcher.UI.Pvp;

/// <summary>
/// A Boss Mode fighter on a stage (the picker and the lobby line-up): the roster's own chr and NpcParam row, in the
/// Bosses page's pose and light. The row matters: Champion Gundyr shares Iudex Gundyr's model but not the Pus of Man,
/// and the Nameless King fights on foot (c5010) where the Bosses page shows him on his dragon (c5030). Framed with
/// room round the model, since lobby seats are small and narrow, and no size caption (the model ran over it; the
/// boss's name and numbers sit beside every Boss Mode stage).
/// </summary>
public static class BossStage
{
    /// <summary>How much wider than the model the stage frames it.</summary>
    const float Room = 1.3f;

    public static async Task<bool> Show(CharacterView stage, BossFighter boss, Func<bool> current)
    {
        stage.Studio = true;
        stage.ShowPending();
        var model = await BossAssets.LoadNpcAsync(boss.Game, boss.Chr, boss.NpcId);
        if (!current() || !GodotObject.IsInstanceValid(stage) || !stage.IsInsideTree() || model == null) return false;
        // The Bosses page's turn and effects when this is its model; the pose's own suggested turn otherwise.
        var entry = BossAssets.Entry(boss.Game, boss.BossId);
        bool same = entry is { Models.Count: > 0 } && entry.Models[0].Split('[')[0] == boss.Chr;
        float yaw = same ? Mathf.DegToRad(entry!.ViewYaw) : BossAssets.PoseViewYaw(boss.Game, boss.Chr);
        // Every boss is scaled so its largest side is StageSize: frame a little more than that.
        stage.ShowItem(model.Part, "", yaw, frameAs: BossAssets.StageSize * Room);
        if (same) BossFx.Attach(stage, boss.Game, boss.BossId, model.Part);
        return true;
    }
}
