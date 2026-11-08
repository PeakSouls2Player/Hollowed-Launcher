using Godot;

namespace DSCollection.Launcher.UI;

/// <summary>
/// Whether the developer environment hooks (DSC_PREVIEW_*, DSC_OVERLAY_PREVIEW, DSC_CODEX*, DSC_PLAN, ...) may act:
/// in a debug build (the editor, a debug export) or a screenshot / scripted-input run (DSC_SCREENSHOT, DSC_PAD_SCRIPT,
/// the same test as LauncherRoot.AutomatedRun). In an exported release build they are inert.
/// </summary>
public static class DevHooks
{
    public static bool Enabled => OS.IsDebugBuild() || AutomatedRun;

    /// <summary>
    /// A launcher-only run started by a script beside the player's own launcher and games: a screenshot (DSC_SCREENSHOT), scripted
    /// input (DSC_PAD_SCRIPT), the perf tour (DSC_PERF_TOUR) or any other harness that sets DSC_AUTOMATED=1. It never writes a
    /// save or starts a game, and skips the start-up work that touches the player's real state: the packaged-data migration
    /// and the recoveries of mounts, play-mode files, frame gen, difficulty and the private server (the 11-04 rule: a
    /// launcher-only run's mount recovery could unmount a running game's mod).
    /// </summary>
    public static bool AutomatedRun =>
        Set("DSC_SCREENSHOT") || Set("DSC_PAD_SCRIPT") || Set("DSC_PERF_TOUR") || System.Environment.GetEnvironmentVariable("DSC_AUTOMATED") == "1";

    static bool Set(string name) => System.Environment.GetEnvironmentVariable(name) is { Length: > 0 };
}
