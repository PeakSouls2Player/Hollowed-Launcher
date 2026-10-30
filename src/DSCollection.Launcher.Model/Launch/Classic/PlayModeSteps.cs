using DSCollection.Core.Model;

namespace DSCollection.Launcher.Model.Launch.Classic;

/// <summary>
/// First step of every launch, in both modes: puts the side the launch is for in place. Collection: the Collection's
/// files back if a Classic session left them out (before the save sync reads anything). Classic: the Classic files in
/// (<see cref="ClassicFiles"/>). A refusal aborts the launch.
/// </summary>
public sealed class PlayModeStep(ProfileSwitch profiles, Func<Game, IReadOnlyList<ClassicEntry>> classicEntries) : IPreLaunchStep
{
    public string Name => "Play mode";

    public bool RunsIn(PlayMode mode) => true;

    public Task<StepResult> RunAsync(LaunchRequest request, CancellationToken cancel) =>
        Task.Run(() =>
        {
            var r = request.Mode == PlayMode.Classic
                ? profiles.ToClassic(request.Game, classicEntries(request.Game))
                : profiles.ToCollection(request.Game);
            string detail = r.Log.Count > 0 ? $" [{string.Join("; ", r.Log)}]" : "";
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
