using Godot;

namespace DSCollection.Launcher.UI;

/// <summary>
/// One launcher at a time (Windows): a second start brings the running one to the front and quits. That includes a
/// launcher that was closed while a game runs and waits hidden for the game's mods to unmount: it comes back and
/// stays open. Screenshot and scripted runs are left out, so they never take over the player's window.
/// </summary>
public partial class LauncherRoot
{
    const string InstanceName = @"Local\DSCollection.Launcher";
    System.Threading.Mutex? _instance;
    System.Threading.CancellationTokenSource? _quitWait;

    /// <summary>False: another launcher is running and was asked to show itself; this one quits without doing anything.</summary>
    bool ClaimSingleInstance()
    {
        if (!OperatingSystem.IsWindows() || AutomatedRun) return true;
        try
        {
            _instance = new System.Threading.Mutex(true, InstanceName, out bool first);
            if (!first)
            {
                _instance.Dispose();
                _instance = null;
                if (System.Threading.EventWaitHandle.TryOpenExisting(InstanceName + ".Show", out var show))
                    using (show) show.Set();
                GD.Print("Launcher: already running; brought it to the front");
                // Nothing below _Ready was set up: no input reaches this one, and it is never seen.
                SetProcessUnhandledInput(false);
                GetWindow().Hide();
                GetTree().Quit();
                return false;
            }
            var wake = new System.Threading.EventWaitHandle(false, System.Threading.EventResetMode.AutoReset, InstanceName + ".Show");
            var waiter = new System.Threading.Thread(() =>
            {
                while (wake.WaitOne()) PerfProbe.Deferred("LauncherRoot.Instance:39", BringBack).CallDeferred();
            }) { IsBackground = true, Name = "Launcher instance" };
            waiter.Start();
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Threading.WaitHandleCannotBeOpenedException or IOException)
        {
            GD.PushWarning($"Launcher: single-instance check unavailable ({ex.Message})");
        }
        return true;
    }

    /// <summary>Another start asked for this launcher: show it, and keep it open if it was waiting hidden to quit.</summary>
    void BringBack()
    {
        if (_quitting)
        {
            _quitWait?.Cancel();
            _quitting = false;
            GD.Print("Mods: close cancelled, the launcher was started again");
        }
        var window = GetWindow();
        window.Show();
        if (window.Mode == Window.ModeEnum.Minimized) window.Mode = _ui.Fullscreen ? Window.ModeEnum.Fullscreen : Window.ModeEnum.Windowed;
        window.GrabFocus();
        DisplayServer.WindowMoveToForeground();
    }
}
