using System.Runtime.CompilerServices;
using DSCollection.Core.Update;

namespace DSCollection.Launcher.Update;

/// <summary>
/// The launcher's self-update helper (Core/Update/LauncherSelfUpdate.cs). A copy of the launcher started as
/// <c>DSCollection.exe --headless</c> with DSC_UPDATE_APPLY=&lt;install&gt;|&lt;pid&gt; does the swap here, when
/// Godot loads this assembly and before any scene: it never shows a window, then exits. Every other start returns at once.
/// </summary>
static class UpdateHelperEntry
{
#pragma warning disable CA2255 // the helper must run before Godot loads the main scene
    [ModuleInitializer]
#pragma warning restore CA2255
    internal static void Run()
    {
        if (LauncherSelfUpdate.HelperJob(Environment.GetEnvironmentVariable(LauncherSelfUpdate.ApplyVariable)) is not { } a) return;
        // The launcher it starts must not inherit the job.
        Environment.SetEnvironmentVariable(LauncherSelfUpdate.ApplyVariable, null);
        var result = LauncherSelfUpdate.RunHelper(a.Root, a.WaitPid);
        // The helper's own temp copy is left for %TEMP% cleanup: a running exe cannot delete itself.
        Environment.Exit(result is LauncherSelfUpdate.HelperResult.Updated or LauncherSelfUpdate.HelperResult.Refused ? 0 : 1);
    }
}
