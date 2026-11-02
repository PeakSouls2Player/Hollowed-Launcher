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

    static bool AutomatedRun =>
        System.Environment.GetEnvironmentVariable("DSC_SCREENSHOT") is { Length: > 0 } || System.Environment.GetEnvironmentVariable("DSC_PAD_SCRIPT") is { Length: > 0 };
}
