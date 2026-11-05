using DSCollection.Core.Overlay;
using Godot;

namespace DSCollection.Launcher.UI.Shell;

/// <summary>
/// Settings, Minimap: the in-game minimap's look in all three games (ui.json Minimap), written into each boot's
/// [minimap] section (LauncherRoot.BootSettingsFor; the DLL's minimap.cpp). Applies from the next Travel.
/// </summary>
public partial class SettingsPage
{
    // The minimap's own colours (what the player picks for the game), not the launcher's chrome.
    static readonly (string Name, string Hex)[] FrameSwatches =
    [
        ("Gold", MinimapSettings.Gold), ("Silver", "c0c4c8"), ("Ember red", "c0503a"),
        ("Ash grey", "8a8580"), ("Sky blue", "8fb8d8"), ("Verdant green", "7fae6a"),
    ];
    static readonly (string Name, string Hex)[] ArrowSwatches =
    [
        ("Ember gold", MinimapSettings.ArrowGold), ("Bone white", "f2ebdc"), ("Ember red", "e0623e"),
        ("Ash grey", "b0aaa0"), ("Sky blue", "8fc8f0"), ("Verdant green", "8ed07a"),
    ];

    void MinimapSection(VBoxContainer column)
    {
        var box = Section(column, "Minimap");
        var preview = new MinimapPreview { Settings = _ui.Minimap };
        void Set(Func<MinimapSettings, MinimapSettings> change, bool save = true)
        {
            _ui.Minimap = change(_ui.Minimap).Normalized();
            preview.Settings = _ui.Minimap;
            if (save) Commit(); else Changed?.Invoke();
        }

        Toggle(box, "Show minimap", _ui.Minimap.Enabled, v => { _ui.Minimap = _ui.Minimap with { Enabled = v }; preview.Settings = _ui.Minimap; },
            "In a corner of all three games, from the next Travel. F3 in the game hides and shows it.");
        box.AddChild(Ui.Margin(preview, 0, 2, 0, 4));

        var shapes = Enum.GetValues<MinimapShape>();
        var shape = Pick(box, "Shape", shapes.Select(s => s == MinimapShape.Circle ? "Circle" : "Square"), Array.IndexOf(shapes, _ui.Minimap.Shape));
        shape.ItemSelected += i => Set(m => m with { Shape = shapes[(int)i] });

        var sizes = Enum.GetValues<MinimapSize>();
        var size = Pick(box, "Size", sizes.Select(s => s switch
        {
            MinimapSize.Small => "Small",
            MinimapSize.Large => "Large",
            MinimapSize.XLarge => "Extra large",
            _ => "Medium",
        }), Array.IndexOf(sizes, _ui.Minimap.Size));
        size.ItemSelected += i => Set(m => m with { Size = sizes[(int)i] });

        var corners = Enum.GetValues<MinimapCorner>();
        var corner = Pick(box, "Corner", corners.Select(c => c switch
        {
            MinimapCorner.TopLeft => "Top left",
            MinimapCorner.BottomRight => "Bottom right",
            MinimapCorner.BottomLeft => "Bottom left",
            _ => "Top right",
        }), Array.IndexOf(corners, _ui.Minimap.Corner));
        corner.ItemSelected += i => Set(m => m with { Corner = corners[(int)i] });

        Range(box, "Opacity", MinimapSettings.MinOpacity, MinimapSettings.MaxOpacity, 5, _ui.Minimap.Opacity, v => $"{v:0}%",
            v => Set(m => m with { Opacity = (int)Math.Round(v) }, false));
        Range(box, "Zoom", MinimapSettings.MinZoom, MinimapSettings.MaxZoom, 0.25, _ui.Minimap.Zoom, v => $"{v:0.##}×",
            v => Set(m => m with { Zoom = v }, false));

        Swatches(box, "Frame colour", FrameSwatches, () => _ui.Minimap.FrameColor, hex => Set(m => m with { FrameColor = hex }));
        Swatches(box, "Arrow colour", ArrowSwatches, () => _ui.Minimap.ArrowColor, hex => Set(m => m with { ArrowColor = hex }));

        Toggle(box, "Turn with the player", _ui.Minimap.RotateWithPlayer, v => { _ui.Minimap = _ui.Minimap with { RotateWithPlayer = v }; preview.Settings = _ui.Minimap; },
            "The way you move is always up. Off: north is up.");
        Toggle(box, "Show area name", _ui.Minimap.ShowLabel, v => { _ui.Minimap = _ui.Minimap with { ShowLabel = v }; preview.Settings = _ui.Minimap; });
        Toggle(box, "Show frame", _ui.Minimap.ShowFrame, v => { _ui.Minimap = _ui.Minimap with { ShowFrame = v }; preview.Settings = _ui.Minimap; });
        Toggle(box, "Show north marker", _ui.Minimap.ShowCompass, v => { _ui.Minimap = _ui.Minimap with { ShowCompass = v }; preview.Settings = _ui.Minimap; });
        Toggle(box, "Keep clear of the game's HUD", _ui.Minimap.ClearGameHud, v => { _ui.Minimap = _ui.Minimap with { ClearGameHud = v }; preview.Settings = _ui.Minimap; },
            "In the other corners the map moves past each game's own bars, quick slots and souls counter.");

        var reset = new Button { Text = "Reset the minimap's look", MouseDefaultCursorShape = CursorShape.PointingHand };
        reset.AddThemeFontSizeOverride("font_size", 14);
        reset.Pressed += () =>
        {
            Set(m => new MinimapSettings { Enabled = m.Enabled });
            // Rebuilt so every control shows the defaults.
            var card = box.GetParent();
            int at = card.GetIndex();
            var parent = (VBoxContainer)card.GetParent();
            card.QueueFree();
            MinimapSection(parent);
            parent.MoveChild(parent.GetChild(parent.GetChildCount() - 1), at);
        };
        var row = Ui.HBox(0);
        row.AddChild(reset);
        box.AddChild(row);
    }

    /// <summary>A labelled slider between min and max; set is called while it moves, ui.json saved when it stops.</summary>
    void Range(VBoxContainer box, string label, double min, double max, double step, double value, Func<double, string> format, Action<double> set)
    {
        var row = Ui.HBox(16);
        var name = Ui.Label(label, "BodyLabel");
        name.CustomMinimumSize = new Vector2(90, 0);
        row.AddChild(name);
        var s = new HSlider { MinValue = min, MaxValue = max, Step = step, Value = value, SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ShrinkCenter };
        var shown = Ui.Label(format(value), "ValueLabel", HorizontalAlignment.Right);
        shown.CustomMinimumSize = new Vector2(48, 0);
        s.ValueChanged += v => { shown.Text = format(v); set(v); };
        s.DragEnded += _ => _ui.Save();
        s.FocusExited += () => _ui.Save();
        row.AddChild(s);
        row.AddChild(shown);
        box.AddChild(row);
    }

    /// <summary>A row of colour swatches and a custom #RRGGBB field; the chosen one is ringed in the accent.</summary>
    void Swatches(VBoxContainer box, string label, (string Name, string Hex)[] swatches, Func<string> current, Action<string> set)
    {
        box.AddChild(Ui.Label(label, "BodyLabel"));
        var row = Ui.HBox(8);
        var buttons = new List<(Button Button, string Hex)>();
        var custom = new LineEdit { PlaceholderText = "#RRGGBB", MaxLength = 7, CustomMinimumSize = new Vector2(96, 0), TooltipText = "Any colour as #RRGGBB" };
        void Mark()
        {
            foreach (var (b, hex) in buttons)
            {
                bool on = hex == current();
                var fill = new Color(hex);
                b.AddThemeStyleboxOverride("normal", LauncherTheme.Box(fill, on ? LauncherTheme.Bone : LauncherTheme.Border, on ? 2 : 1, 13, 0));
                b.AddThemeStyleboxOverride("hover", LauncherTheme.Box(fill, LauncherTheme.Accent, 2, 13, 0));
                b.AddThemeStyleboxOverride("pressed", LauncherTheme.Box(fill, LauncherTheme.Bone, 2, 13, 0));
                b.AddThemeStyleboxOverride("focus", LauncherTheme.Box(new Color(0, 0, 0, 0), LauncherTheme.Accent, 2, 13, 0));
            }
            if (!custom.HasFocus()) custom.Text = swatches.Any(s => s.Hex == current()) ? "" : "#" + current();
        }
        foreach (var (name, hex) in swatches)
        {
            var b = new Button { CustomMinimumSize = new Vector2(26, 26), TooltipText = name, MouseDefaultCursorShape = CursorShape.PointingHand };
            string chosen = hex;
            b.Pressed += () => { set(chosen); Mark(); };
            buttons.Add((b, hex));
            row.AddChild(b);
        }
        void Custom()
        {
            if (MinimapSettings.NormalizeColor(custom.Text) is { } hex) { set(hex); Mark(); }
            else if (custom.Text.Trim().Length > 0) custom.Text = "#" + current();
        }
        custom.TextSubmitted += _ => Custom();
        custom.FocusExited += Custom;
        row.AddChild(custom);
        box.AddChild(row);
        Mark();
    }
}
