using DSCollection.Launcher.Model;
using DSCollection.Launcher.Model.Health;
using Godot;

namespace DSCollection.Launcher.UI.Shell;

/// <summary>
/// Settings > Health check: one button that runs <see cref="HealthCheck"/> (each game's files, the Collection mods and
/// DS2's regulation size, dscboot.dll's server block, Steam offline, the saves) off the main thread and lists every line
/// with its fix. Read-only. It runs once when Settings is first shown, then on the button.
/// </summary>
public partial class SettingsPage
{
    static readonly Color HealthOk = new("8fae6b");
    static readonly Color HealthWarn = new("d6a64a");

    VBoxContainer? _healthRows;
    Label? _healthSummary;
    Button? _healthButton;
    bool _healthRunning, _healthRan;

    void HealthSection(VBoxContainer column)
    {
        var box = Section(column, "Health check");
        var about = Ui.Label("Checks the games, the mods, the server block and your saves before you travel. Nothing is changed.", "DimLabel");
        about.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        box.AddChild(about);
        _healthButton = new Button { Text = "Check now", ThemeTypeVariation = "PrimaryButton", MouseDefaultCursorShape = CursorShape.PointingHand };
        _healthButton.AddThemeFontSizeOverride("font_size", 15);
        _healthButton.Pressed += RunHealthCheck;
        box.AddChild(_healthButton);
        _healthSummary = Ui.Label("", "ItalicLabel");
        _healthSummary.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        box.AddChild(_healthSummary);
        _healthRows = Ui.VBox(8);
        box.AddChild(_healthRows);
        SetupButton(box);
        VisibilityChanged += () => { if (IsVisibleInTree() && !_healthRan) RunHealthCheck(); };
    }

    void RunHealthCheck()
    {
        if (_healthRunning || _healthRows == null) return;
        _healthRunning = _healthRan = true;
        _healthButton!.Disabled = true;
        _healthButton.Text = "Checking…";
        var options = new HealthCheckOptions { Settings = _settings, BootDll = HealthBootDll() };
        Task.Run(() =>
        {
            HealthReport? report = null;
            string? error = null;
            try { report = HealthCheck.Run(options); }
            catch (Exception ex) { error = ex.Message; }
            Callable.From(() => ShowHealth(report, error)).CallDeferred();
        });
    }

    /// <summary>The DLL Travel would inject: the launcher's own search (LauncherRoot.FindBootDll), the source tree's prebuilt copy last.</summary>
    string? HealthBootDll()
    {
        string assemblyDir = Path.GetDirectoryName(typeof(SettingsPage).Assembly.Location) ?? AppContext.BaseDirectory;
        return HealthCheck.FindBootDll(_settings, null,
            Path.Combine(assemblyDir, "dscboot.dll"),
            Path.GetFullPath(Path.Combine(ProjectSettings.GlobalizePath("res://"), "..", "..", "native", "AutoBoot", "prebuilt", "dscboot.dll")));
    }

    void ShowHealth(HealthReport? report, string? error)
    {
        _healthRunning = false;
        if (!IsInstanceValid(this) || _healthRows == null) return;
        _healthButton!.Disabled = false;
        _healthButton.Text = "Check again";
        foreach (var c in _healthRows.GetChildren()) c.QueueFree();
        if (report == null)
        {
            _healthSummary!.Text = $"The check could not run: {error}";
            return;
        }
        _healthSummary!.Text = report.Summary + (report.Worst == HealthStatus.Fail ? " Travel is refused until the failing lines are fixed." : "");
        _healthSummary.AddThemeColorOverride("font_color", Tint(report.Worst));
        // The problems first, so the fixes are on screen; the fine lines after, in one dim list per area.
        foreach (var item in report.Items.Where(i => i.Status != HealthStatus.Ok).OrderByDescending(i => i.Status))
            _healthRows.AddChild(HealthRow(item));
        foreach (var area in report.Items.Where(i => i.Status == HealthStatus.Ok).GroupBy(i => i.Area))
        {
            var line = Ui.Label($"{area.Key}:  " + string.Join("  ·  ", area.Select(i => i.Title)), "DimLabel");
            line.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            line.TooltipText = string.Join("\n", area.Select(i => $"{i.Title}: {i.Detail}"));
            line.MouseFilter = MouseFilterEnum.Pass;
            var row = Ui.HBox(8);
            row.AddChild(Marker(HealthStatus.Ok));
            line.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            row.AddChild(line);
            _healthRows.AddChild(row);
        }
    }

    Control HealthRow(HealthItem item)
    {
        var row = Ui.HBox(8);
        row.AddChild(Marker(item.Status));
        var text = Ui.VBox(2);
        text.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        var title = Ui.Label($"{item.Title}  ·  {(item.Status == HealthStatus.Fail ? "needs fixing" : "worth a look")}", "HeaderSmall");
        title.AddThemeColorOverride("font_color", Tint(item.Status));
        title.AddThemeFontSizeOverride("font_size", 15);
        text.AddChild(title);
        var detail = Ui.Label(item.Detail, "DimLabel");
        detail.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        text.AddChild(detail);
        if (item.Fix is { } fix)
        {
            var f = Ui.Label("Fix: " + fix, "ItalicLabel");
            f.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            text.AddChild(f);
        }
        if (item.Open is { } open && (Directory.Exists(open) || File.Exists(open)))
        {
            var b = new Button { Text = "Open folder", MouseDefaultCursorShape = CursorShape.PointingHand, SizeFlagsHorizontal = SizeFlags.ShrinkBegin };
            b.AddThemeFontSizeOverride("font_size", 13);
            b.Pressed += () => OS.ShellOpen(Directory.Exists(open) ? open : Path.GetDirectoryName(open) ?? open);
            text.AddChild(b);
        }
        row.AddChild(text);
        return row;
    }

    static Control Marker(HealthStatus s)
    {
        var icon = new TextureRect
        {
            Texture = LauncherTheme.Diamond(12, Tint(s)),
            StretchMode = TextureRect.StretchModeEnum.KeepCentered,
            CustomMinimumSize = new Vector2(14, 22),
            SizeFlagsVertical = SizeFlags.ShrinkBegin,
        };
        return icon;
    }

    static Color Tint(HealthStatus s) => s switch
    {
        HealthStatus.Ok => HealthOk,
        HealthStatus.Warn => HealthWarn,
        _ => LauncherTheme.Danger,
    };
}
