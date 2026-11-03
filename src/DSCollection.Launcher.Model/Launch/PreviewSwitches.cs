namespace DSCollection.Launcher.Model.Launch;

/// <summary>
/// Switches for the launcher's scripted runs (the hand-off simulation). Each one is honoured only together with
/// DSC_PREVIEW_GAMEACTIVE, so it can never change a normal run.
/// </summary>
public static class PreviewSwitches
{
    /// <summary>
    /// DSC_PREVIEW_IGNORE_REAL_GAMES=1 with DSC_PREVIEW_GAMEACTIVE set: the simulation's game detection ignores real game
    /// processes, so a game another player has open on the same PC does not hold the simulated session's music and window.
    /// </summary>
    public static bool IgnoreRealGames(Func<string, string?> environment) =>
        environment("DSC_PREVIEW_GAMEACTIVE") is { Length: > 0 } && environment("DSC_PREVIEW_IGNORE_REAL_GAMES") == "1";
}
