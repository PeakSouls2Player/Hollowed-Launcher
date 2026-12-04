using DSCollection.Core.Graphics;
using DSCollection.Core.Model;

namespace DSCollection.Launcher.Model.Launch;

/// <summary>
/// Before a Collection launch: writes the game's graphics preset (Settings, Graphics: window mode and resolution) into
/// its own config file, backed up first (<see cref="GameGraphicsConfig"/>). Playing inside the launcher needs the game
/// windowed, so a fullscreen game is set windowed for it. Never refuses a launch: a file it cannot write is left as it
/// is and the log says why. DSR keeps its options in its save, so nothing is written for it.
/// </summary>
/// <param name="presets">Read at each launch, so a change in Settings counts from the next Travel.</param>
/// <param name="insideLauncher">The game will play inside the launcher's window.</param>
/// <param name="screen">The screen's size, for borderless.</param>
public sealed class GraphicsStep(Func<GraphicsPresets> presets, Func<bool> insideLauncher, Func<Resolution?> screen) : IPreLaunchStep
{
    public string Name => "Graphics";

    public Task<StepResult> RunAsync(LaunchRequest request, CancellationToken cancel) =>
        Task.Run(() =>
        {
            var game = request.Game;
            if (!GameGraphicsConfig.HasFile(game)) return StepResult.Done($"{GameInfo.Of(game).Label}: options live in its save; window styled after it opens");
            var line = GameGraphicsConfig.Apply(game, presets().For(game), insideLauncher(), screen());
            return StepResult.Done($"{GameInfo.Of(game).Label}: {line}");
        }, cancel);
}
