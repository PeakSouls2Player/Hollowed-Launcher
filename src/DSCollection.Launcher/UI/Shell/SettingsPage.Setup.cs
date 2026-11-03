using Godot;

namespace DSCollection.Launcher.UI.Shell;

/// <summary>Settings > Health check > Run setup again: opens the first-run setup wizard (LauncherRoot.Setup.cs).</summary>
public partial class SettingsPage
{
    public event Action? SetupRequested;

    void SetupButton(VBoxContainer box)
    {
        var b = new Button { Text = "Run setup again", MouseDefaultCursorShape = CursorShape.PointingHand, SizeFlagsHorizontal = SizeFlags.ShrinkBegin };
        b.AddThemeFontSizeOverride("font_size", 15);
        b.TooltipText = "Finds the games, checks Steam and the mods, fixes what it can, and walks through play mode and your character.";
        b.Pressed += () => SetupRequested?.Invoke();
        box.AddChild(b);
    }
}
