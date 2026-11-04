using DSCollection.Core.Launch;
using Godot;

namespace DSCollection.Launcher.UI.Shell;

/// <summary>
/// Settings, Performance: the in-game frame rate readout (dscboot [perf], native/AutoBoot/src/perfhud.h). Off by default
/// (Michael 2026-11-04); top right over the game, above the minimap; F4 hides and shows it while playing.
/// </summary>
public partial class SettingsPage
{
    static readonly PerfHudDetail[] PerfDetails = [PerfHudDetail.Fps, PerfHudDetail.Standard, PerfHudDetail.Full];

    void PerformanceSection(VBoxContainer column)
    {
        var box = Section(column, "Performance");
        var detail = Pick(box, "Shows", PerfDetails.Select(d => d switch
        {
            PerfHudDetail.Fps => "Frame rate only",
            PerfHudDetail.Full => "Everything",
            _ => "Frame rate and frame time",
        }), Array.IndexOf(PerfDetails, _ui.PerformanceDetail));
        var previewSlot = new MarginContainer();
        previewSlot.AddThemeConstantOverride("margin_left", 4);
        previewSlot.AddThemeConstantOverride("margin_top", 2);

        void Refresh()
        {
            // The choice and the preview show only while it is on.
            detail.GetParent<Control>().Visible = _ui.PerformanceHud;
            foreach (var child in previewSlot.GetChildren()) child.QueueFree();
            if (_ui.PerformanceHud) previewSlot.AddChild(PerfPreview(_ui.PerformanceDetail, FpsSettings.Normalize(_ui.FrameRateCap)));
        }

        // The toggle goes above the choice, so it is built here and moved first.
        var toggle = new CheckButton { Text = "Show performance in game", ButtonPressed = _ui.PerformanceHud, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        toggle.Toggled += v => { _ui.PerformanceHud = v; Commit(); Refresh(); };
        box.AddChild(toggle);
        box.MoveChild(toggle, 2);  // after the caption and rule
        detail.ItemSelected += i => { _ui.PerformanceDetail = PerfDetails[(int)i]; Commit(); Refresh(); };
        box.AddChild(previewSlot);
        Note(box, "Top right over the game, above the minimap. F4 hides and shows it while you play. All three games, from the next Travel.");
        Refresh();
    }

    /// <summary>What the readout looks like over the game, at the current cap with a small dip: same glass, frame and colours as dscboot draws.</summary>
    static Control PerfPreview(PerfHudDetail detail, int cap)
    {
        var amber = new Color("eca048");
        var panel = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ShrinkEnd };
        float radius = detail == PerfHudDetail.Fps ? 17 : 10;
        var style = LauncherTheme.Box(new Color(0.047f, 0.039f, 0.031f, 0.85f), new Color(LauncherTheme.Accent, 0.8f), 1, (int)radius, 10);
        style.ContentMarginLeft = style.ContentMarginRight = detail == PerfHudDetail.Fps ? 14 : 10;
        panel.AddThemeStyleboxOverride("panel", style);

        Label Num(string text, int size, Color colour)
        {
            var l = Ui.Label(text, "ValueLabel");
            l.AddThemeFontSizeOverride("font_size", size);
            l.AddThemeColorOverride("font_color", colour);
            return l;
        }
        Label Small(string text)
        {
            var l = Ui.Label(text, "DimLabel");
            l.AddThemeFontSizeOverride("font_size", 13);
            l.AddThemeColorOverride("font_color", LauncherTheme.TextDim);
            l.SizeFlagsVertical = SizeFlags.ShrinkEnd;
            return l;
        }

        int low = (int)(cap * 0.86);
        if (detail == PerfHudDetail.Fps)
        {
            var pill = Ui.HBox(5);
            pill.AddChild(Num(cap.ToString(), 20, LauncherTheme.Bone));
            pill.AddChild(Small("FPS"));
            panel.AddChild(pill);
            return panel;
        }

        var body = Ui.VBox(2);
        body.CustomMinimumSize = new Vector2(240, 0);
        var top = Ui.HBox(6);
        top.AddChild(Num(cap.ToString(), 30, LauncherTheme.Bone));
        top.AddChild(Small("FPS"));
        var spacer = new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        top.AddChild(spacer);
        var lowBox = Ui.VBox(0);
        lowBox.AddChild(Small("1% LOW"));
        var lowN = Num(low.ToString(), 18, low >= cap * 0.92 ? LauncherTheme.Bone : amber);
        lowN.HorizontalAlignment = HorizontalAlignment.Right;
        lowBox.AddChild(lowN);
        top.AddChild(lowBox);
        body.AddChild(top);

        var times = Ui.HBox(6);
        times.AddChild(Num($"{1000.0 / cap:0.0} ms", 14, LauncherTheme.Text));
        times.AddChild(new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill });
        times.AddChild(Small($"cap {cap}"));
        body.AddChild(times);

        // A frame time line: steady at the cap, one hitch.
        var graph = new Control { CustomMinimumSize = new Vector2(0, 34) };
        graph.Draw += () =>
        {
            var size = graph.Size;
            graph.DrawRect(new Rect2(Vector2.Zero, size), new Color(0, 0, 0, 0.35f));
            float targetY = size.Y - 2 - (size.Y - 4) * 0.5f;
            graph.DrawLine(new Vector2(2, targetY), new Vector2(size.X - 2, targetY), new Color(LauncherTheme.Accent, 0.3f), 1);
            var points = new Vector2[48];
            for (int i = 0; i < points.Length; i++)
            {
                float v = i == 31 ? 0.92f : i == 32 ? 0.66f : 0.5f + 0.04f * Mathf.Sin(i * 1.7f);
                points[i] = new Vector2(2 + (size.X - 4) * i / (points.Length - 1), size.Y - 2 - (size.Y - 4) * v);
            }
            graph.DrawPolyline(points, new Color("e8be6e"), 1.4f, true);
        };
        body.AddChild(graph);

        if (detail == PerfHudDetail.Full)
        {
            var sys = Ui.HBox(14);
            foreach (var (name, value) in new[] { ("CPU", "18%"), ("RAM", "2.6 GB"), ("VRAM", "3.1 GB") })
            {
                var cell = Ui.HBox(5);
                cell.AddChild(Small(name));
                cell.AddChild(Num(value, 14, LauncherTheme.Text));
                sys.AddChild(cell);
            }
            body.AddChild(sys);
        }
        panel.AddChild(body);
        return panel;
    }
}
