using DSCollection.Core.Model;

namespace DSCollection.Launcher.Model.Launch.Classic;

/// <summary>
/// First step of every launch, in both modes: puts the side the launch is for in place. Collection: the Collection's
/// files back if a Classic session left them out (before the save sync reads anything). Classic: the Classic files in
/// (<see cref="ClassicFiles"/>). A refusal aborts the launch.
/// With <paramref name="mods"/> (the mod mount), a leftover mount of the game is undone first, in both modes, and a Classic
/// launch also needs the game folder at rest (DSR brought to stock, nothing of a mod in it) before
/// <see cref="ProfileSwitch.ToClassic"/> runs (docs/research/mod-mount.md, section 9).
/// </summary>
public sealed class PlayModeStep(ProfileSwitch profiles, Func<Game, IReadOnlyList<ClassicEntry>> classicEntries, ModMountWiring? mods = null) : IPreLaunchStep
{
    public string Name => "Play mode";

    public bool RunsIn(PlayMode mode) => true;

    public Task<StepResult> RunAsync(LaunchRequest request, CancellationToken cancel) =>
        Task.Run(() =>
        {
            string mounts = "";
            if (mods != null)
            {
                var m = mods.BeforePlayMode(request.Game, request.Mode);
                if (!m.Ok) return StepResult.Abort($"{request.Mode}: {m.Message}");
                mounts = $" [mods: {m.Message}]";
            }
            var r = request.Mode == PlayMode.Classic
                ? profiles.ToClassic(request.Game, classicEntries(request.Game))
                : profiles.ToCollection(request.Game);
            string detail = (r.Log.Count > 0 ? $" [{string.Join("; ", r.Log)}]" : "") + mounts;
            return r.Ok ? StepResult.Done($"{request.Mode}: {r.Message}{detail}") : StepResult.Abort($"{request.Mode}: {r.Message}{detail}");
        }, cancel);
}

/// <summary>After a Classic session: the Collection's files back in place, Classic's progress kept on its side.</summary>
public sealed class SwitchBackStep(ProfileSwitch profiles) : IPostExitStep
{
    public string Name => "Switch back";

    public Task<StepResult> RunAsync(LaunchRequest request, CancellationToken cancel) =>
        Task.Run(() =>
        {
            var r = profiles.ToCollection(request.Game);
            return r.Ok ? StepResult.Done(r.Message) : StepResult.Abort(r.Message);
        }, cancel);
}
