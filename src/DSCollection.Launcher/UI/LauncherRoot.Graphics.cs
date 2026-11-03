using DSCollection.Core.Graphics;
using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Launch;
using DSCollection.Launcher.Model.Launch.Classic;
using DSCollection.Launcher.UI.Shell;
using Godot;

namespace DSCollection.Launcher.UI;

/// <summary>
/// Per-game graphics presets (Settings, Graphics): written into each game's own config right before a Collection launch
/// (GraphicsStep, with backups), the game's own frame rate cap for its boot, and borderless applied to the game's window
/// once it opens when the game plays outside the launcher. Docs: docs/accessibility-graphics.md.
/// </summary>
public partial class LauncherRoot
{
    /// <summary>Called once from _Ready, with the other launch steps.</summary>
    void InstallGraphicsStep() =>
        _launcher.AddStep(new GraphicsStep(() => GraphicsPresets.Load(), () => PlayInLauncher, ScreenSize));

    /// <summary>The size of the screen the launcher is on, for borderless.</summary>
    static Resolution? ScreenSize()
    {
        var s = DisplayServer.ScreenGetSize(DisplayServer.WindowGetCurrentScreen());
        return s.X >= 640 && s.Y >= 360 ? new Resolution(s.X, s.Y) : null;
    }

    /// <summary>This game's frame rate cap for its boot: its own preset, else the launcher-wide one.</summary>
    int FrameRateCapFor(Game game) => GraphicsPresets.Load().CapFor(game, _ui.FrameRateCap);

    /// <summary>After a started launch: a borderless preset outside the launcher takes the frame off the game's window.</summary>
    void AfterLaunchGraphics(LaunchRequest request, DateTime launchedUtc)
    {
        if (!OperatingSystem.IsWindows() || PlayInLauncher || request.Mode == PlayMode.Classic) return;
        if (GraphicsPresets.Load().For(request.Game).Window != WindowMode.Borderless) return;
        _ = BorderlessWindow.ApplyWhenReadyAsync(request.Game, launchedUtc, TimeSpan.FromMinutes(2))
            .ContinueWith(t => GD.Print($"Graphics: {(t.IsCompletedSuccessfully ? t.Result : t.Exception?.GetBaseException().Message)}"));
    }
}
