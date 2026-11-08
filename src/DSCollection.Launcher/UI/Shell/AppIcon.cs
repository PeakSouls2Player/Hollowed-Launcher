using Godot;

namespace DSCollection.Launcher.UI.Shell;

/// <summary>
/// Puts the Collection's sun on the window and its taskbar button. An exported build carries it in the exe already,
/// but the launcher also runs from the Godot .NET binary (the desktop shortcut, development builds), whose own icon
/// would otherwise show in the taskbar and Alt+Tab.
/// </summary>
public static class AppIcon
{
    public static void Apply()
    {
        try
        {
            if (OS.GetName() == "Windows")
            {
                string ico = ProjectSettings.GlobalizePath("res://icon.ico");
                if (System.IO.File.Exists(ico)) { DisplayServer.SetNativeIcon(ico); return; }
            }
            var tex = ResourceLoader.Exists("res://icon.png") ? GD.Load<Texture2D>("res://icon.png") : null;
            if (tex?.GetImage() is { } img) DisplayServer.SetIcon(img);
        }
        catch (Exception e)
        {
            GD.PushWarning($"App icon: {e.Message}");
        }
    }
}
