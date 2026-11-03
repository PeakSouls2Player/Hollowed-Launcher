using DSCollection.Core.Graphics;
using DSCollection.Core.Launch;
using DSCollection.Core.Model;
using DSCollection.Launcher.Model;
using Godot;

namespace DSCollection.Launcher.UI.Shell;

/// <summary>
/// Settings, Graphics: the frame rate cap for all games, then each game's own preset (window mode, resolution, its own
/// cap) in graphics.json. Written into the game's own config file before each Collection launch, backed up first
/// (GraphicsStep, GameGraphicsConfig); "Game's own" everywhere writes nothing. DSR keeps its options in its save, so
/// it offers only borderless (styled after its window opens) and its cap.
/// </summary>
public partial class SettingsPage
{
    GraphicsPresets _graphics = new();

    void GraphicsSection(VBoxContainer box)
    {
        _graphics = GraphicsPresets.Load();
        FrameRateCap(box);
        var inside = Ui.Label("", "DimLabel");
        inside.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        void Inside() => inside.Text = _ui.PlayInLauncher
            ? "Play inside the launcher is on: games run windowed inside it, so Window applies when it is off. Resolution and frame rate always apply."
            : "Window and resolution are written into each game's own settings before it starts; its file is backed up first.";
        Inside();
        VisibilityChanged += () => { if (IsVisibleInTree()) Inside(); };
        foreach (var info in GameInfo.All) GamePresetRows(box, info.Game);
        box.AddChild(Ui.Margin(inside, 4, 6, 0, 4));
    }

    void GamePresetRows(VBoxContainer box, Game game)
    {
        bool file = GameGraphicsConfig.HasFile(game);
        box.AddChild(Ui.Margin(Ui.Label(WorldStyle.For(game).Title, "HeaderSmall"), 0, 10, 0, 0));
        var status = Ui.Label("", "DimLabel");
        status.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        var restore = new Button { Text = "Restore the game's own settings", MouseDefaultCursorShape = CursorShape.PointingHand };
        restore.AddThemeFontSizeOverride("font_size", 14);

        // Window
        WindowMode?[] modes = file ? [null, WindowMode.Windowed, WindowMode.Borderless, WindowMode.Fullscreen] : [null, WindowMode.Borderless];
        var window = Pick(box, "Window", modes.Select(m => m switch
        {
            null => "Game's own setting",
            WindowMode.Borderless => "Borderless (whole screen)",
            _ => m.ToString()!,
        }), Array.IndexOf(modes, _graphics.For(game).Window));

        // Resolution (the games with a config file)
        OptionButton? size = null;
        List<Resolution?> sizes = [null];
        if (file)
        {
            var screen = DisplayServer.ScreenGetSize(DisplayServer.WindowGetCurrentScreen());
            var native = new Resolution(screen.X, screen.Y);
            foreach (var r in Resolution.Common.Where(r => r.Width <= native.Width && r.Height <= native.Height)) sizes.Add(r);
            if (!sizes.Contains(native) && native.Width >= 640) sizes.Add(native);
            if (_graphics.For(game).Size is { } kept && !sizes.Contains(kept)) sizes.Add(kept);
            sizes = [null, .. sizes.Skip(1).OrderBy(r => r!.Value.Width * r.Value.Height)];
            size = Pick(box, "Resolution", sizes.Select(r => r is not { } v ? "Game's own setting" : v == native ? $"{v.Width} × {v.Height} (this screen)" : $"{v.Width} × {v.Height}"),
                sizes.IndexOf(_graphics.For(game).Size));
        }

        // Its own frame rate cap
        var caps = new List<int?> { null };
        caps.AddRange(FpsSettings.Choices.Select(c => (int?)c));
        var cap = Pick(box, "Frame rate", caps.Select(c => c is not { } v ? "Same as all games" : v == FpsSettings.Native ? "60 (as shipped)" : $"{v} FPS"),
            caps.IndexOf(_graphics.For(game).FrameRateCap));

        void Refresh()
        {
            var p = _graphics.For(game);
            if (size != null)
            {
                size.Disabled = p.Window == WindowMode.Borderless;
                size.TooltipText = size.Disabled ? "Borderless always uses the screen's own size." : "";
            }
            status.Text = StatusOf(game, p);
            restore.Visible = GameGraphicsConfig.OriginalBackup(game) != null;
        }
        void Changed()
        {
            var p = new GamePreset
            {
                Window = modes[Mathf.Max(0, window.Selected)],
                Size = size == null ? null : sizes[Mathf.Max(0, size.Selected)],
                FrameRateCap = caps[Mathf.Max(0, cap.Selected)],
            };
            _graphics.Set(game, p);
            try { _graphics.Save(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { GD.PushWarning($"graphics.json: {ex.Message}"); }
            Refresh();
        }
        window.ItemSelected += _ => Changed();
        if (size != null) size.ItemSelected += _ => Changed();
        cap.ItemSelected += _ => Changed();
        restore.Pressed += () =>
        {
            status.Text = GameGraphicsConfig.RestoreOriginal(game);
            // The game's own settings are back: the preset stops writing over them (its frame rate stays).
            window.Selected = 0;
            if (size != null) size.Selected = 0;
            _graphics.Set(game, _graphics.For(game) with { Window = null, Size = null });
            try { _graphics.Save(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { GD.PushWarning(ex.Message); }
            restore.Visible = GameGraphicsConfig.OriginalBackup(game) != null;
        };
        box.AddChild(Ui.Margin(status, 4, -2, 0, 0));
        var restoreRow = Ui.HBox(0);
        restoreRow.AddChild(restore);
        box.AddChild(restoreRow);
        Refresh();
        VisibilityChanged += () => { if (IsVisibleInTree()) Refresh(); };
    }

    /// <summary>What the game's file says now, and what the preset will do with it.</summary>
    static string StatusOf(Game game, GamePreset p)
    {
        if (!GameGraphicsConfig.HasFile(game))
            return p.Window == WindowMode.Borderless
                ? "Set the game windowed at your screen's size in its own options once; the launcher takes the frame off when it opens."
                : "Resolution and window mode are in the game's own options.";
        if (GameGraphicsConfig.PathFor(game) is not { } path || GameGraphicsConfig.Read(game, path) is not { } now)
            return "The game writes its settings file on its first start; the preset applies after that.";
        string mode = now.Window == WindowMode.Fullscreen ? "fullscreen" : "windowed";
        return $"Now: {mode}, {now.Size.Width} × {now.Size.Height}.";
    }

    OptionButton Pick(VBoxContainer box, string label, IEnumerable<string> items, int selected)
    {
        var row = Ui.HBox(16);
        var name = Ui.Label(label, "BodyLabel");
        name.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        row.AddChild(name);
        // Clipped, so a long choice at a large text size never pushes the columns off the screen.
        var pick = new OptionButton { MouseDefaultCursorShape = CursorShape.PointingHand, ClipText = true, FitToLongestItem = false, CustomMinimumSize = new Vector2(150, 0) };
        foreach (var item in items) pick.AddItem(item);
        pick.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        pick.SizeFlagsStretchRatio = 1.3f;
        pick.Selected = Mathf.Max(0, selected);
        row.AddChild(pick);
        box.AddChild(row);
        return pick;
    }
}
